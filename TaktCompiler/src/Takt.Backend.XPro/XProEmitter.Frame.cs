using Takt.Compiler.IR;

namespace Takt.Backend.XPro;

/// <summary>
/// O10: layout of the frame (Y) of a POU. Every activation of a method gets a frame of its own (<c>LINK</c>), but all
/// methods of a type use one frame structure. Its members are therefore shared:
/// <list type="bullet">
/// <item>between the methods – the structure needs the largest demand of one method, not the sum of all of them. This is
/// independent of the call graph (calls, events, interface calls), because no two activations share a frame;</item>
/// <item>within a method – scalar and pointer temporaries of the compiler whose lifetimes do not overlap, as found by a
/// liveness analysis of the IR. A temporary whose address is taken, or which may be read before it is written, keeps its
/// own member. User locals, strings, arrays and structs keep their own member within the method.</item>
/// </list>
/// The IR is not rewritten: only the member which a local names changes.
/// <para>
/// A method does not allocate the whole structure: its <c>LINK</c> takes only the members up to the last one it uses
/// (the system stack of the K series is small). Scalars come first and strings last, so that a method without strings
/// does not pay for those of its neighbours. A part of the structure is declared as a structure of its own with the same
/// leading members, so that MosaicL computes its size and the backend does not have to know the layout rules.
/// </para>
/// </summary>
public sealed partial class XProEmitter
{
    private readonly Dictionary<string, List<(string Name, IrType Type)>> _frames = new(StringComparer.Ordinal);

    /// <summary>Per function: how many leading members of its frame structure it needs (0 = none).</summary>
    private readonly Dictionary<string, int> _frameEnds = new(StringComparer.Ordinal);

    /// <summary>
    /// Members of the frame of <paramref name="pou"/>, whose methods are <paramref name="functions"/>. Computed once,
    /// before the first local of these functions is named. A member is called after the first local which uses it.
    /// </summary>
    private List<(string Name, IrType Type)> FrameMembers(string pou, IEnumerable<IrFunction> functions)
    {
        if (_frames.TryGetValue(pou, out var known)) return known;
        var members = new List<(string Name, IrType Type)>();
        var slots = new Dictionary<(string Kind, int Rank), int>();
        var methods = functions.ToList();
        foreach (var f in methods)
        {
            var share = SharedTemporaries(f);
            var own = f.Locals.Where(l => !share.ContainsKey(l.Name)).ToList();
            // Strings of any capacity share by size: the n-th largest one of every method uses the n-th string member.
            var strings = own.Where(l => l.Type is IrStringType).OrderByDescending(l => StringStorageSize((IrStringType)l.Type));
            var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var local in strings.Concat(own.Where(l => l.Type is not IrStringType)))
            {
                var kind = local.Type is IrStringType ? "" : MemberDeclaration(local.Type, "_", f.Location);
                var rank = ranks.GetValueOrDefault(kind);
                ranks[kind] = rank + 1;
                var name = UniqueLocalName(f, local.Name);
                if (!slots.TryGetValue((kind, rank), out var slot))
                {
                    slots[(kind, rank)] = slot = members.Count;
                    members.Add((name, local.Type));
                }
                else if (local.Type is IrStringType text && StringStorageSize(text) > StringStorageSize((IrStringType)members[slot].Type))
                {
                    members[slot] = (members[slot].Name, text);
                }

                _localNames[(f.Name, local.Name)] = members[slot].Name;
            }

            foreach (var (local, representative) in share) _localNames[(f.Name, local)] = _localNames[(f.Name, representative)];
        }

        // Stable: within a group the members stay in the order in which the methods asked for them.
        members = members.OrderBy(m => FrameGroup(m.Type)).ToList();
        var positions = members.Select((m, i) => (m.Name, i)).ToDictionary(m => m.Name, m => m.i, StringComparer.Ordinal);
        foreach (var f in methods)
        {
            _frameEnds[f.Name] = f.Locals.Select(l => positions[_localNames[(f.Name, l.Name)]] + 1).DefaultIfEmpty(0).Max();
        }

        _frames[pou] = members;
        return members;
    }

    /// <summary>Order of the frame: single values, then arrays and structures, then strings and arrays of strings.</summary>
    private static int FrameGroup(IrType type) => type switch
    {
        IrScalarType or IrPointerType => 0,
        IrStringType or IrArrayType { Element: IrStringType } => 2,
        _ => 1,
    };

    /// <summary>
    /// Operand of the <c>LINK</c> of <paramref name="f"/>. The frame of an <c>[IecExport]</c> adapter is a VAR_TEMP section
    /// whose structure the ST compiler declares, so a method with locals there still takes the whole of it.
    /// </summary>
    private string FrameSize(IrFunction f, string pou)
    {
        var end = _frameEnds[f.Name];
        if (end == 0) return "0";
        return _inAdapter || end == _frames[pou].Count
            ? $"__SizeOf({XProNames.TempStruct(pou)})"
            : $"__SizeOf({XProNames.FrameStruct(pou, end)})";
    }

    private string LocalName(IrFunction f, string local) => _localNames[(f.Name, local)];

    /// <summary>
    /// Temporaries which need no member of their own: local → the earlier temporary of the same method whose member it
    /// uses. Greedy colouring of the interference graph: a write interferes with every temporary which is live after it,
    /// except the written one. A temporary read by that very statement and not later may share, because the backend
    /// evaluates the value completely before it stores it.
    /// </summary>
    private Dictionary<string, string> SharedTemporaries(IrFunction f)
    {
        var shared = new Dictionary<string, string>(StringComparer.Ordinal);
        var candidates = new Dictionary<string, int>(StringComparer.Ordinal);
        var names = new List<IrVariable>();
        foreach (var local in f.Locals)
        {
            if (local.Type is not (IrScalarType or IrPointerType) || !IsCompilerTemporary(local.Name)) continue;
            candidates[local.Name] = names.Count;
            names.Add(local);
        }

        if (names.Count < 2) return shared;

        var body = f.Body;
        var uses = new List<int>[body.Length];
        var definitions = new int[body.Length];
        var excluded = new bool[names.Count];
        var labels = new Dictionary<int, int>();
        for (var i = 0; i < body.Length; i++)
        {
            if (body[i] is IrLabel label) labels[label.Id] = i;
            var used = new List<int>();
            var definition = body[i] is IrAssign { Target: IrLocalPlace target } && candidates.TryGetValue(target.Name, out var d) ? d : -1;
            // Only the first visit of the target is the write. The same place object may also occur in the value
            // (sum = sum + x), where it is a read.
            var skipTarget = definition >= 0;
            Walk(body[i], expression =>
            {
                if (expression is IrAddressOf { Place: IrLocalPlace address } && candidates.TryGetValue(address.Name, out var x))
                    excluded[x] = true;
            }, place =>
            {
                if (skipTarget) skipTarget = false;   // the walk visits the target of an assignment first
                else if (place is IrLocalPlace local && candidates.TryGetValue(local.Name, out var x)) used.Add(x);
            });
            uses[i] = used;
            definitions[i] = definition;
        }

        // Backward data flow: liveIn = uses + (liveOut − definition), until nothing changes.
        var liveIn = new HashSet<int>[body.Length + 1];
        for (var i = 0; i <= body.Length; i++) liveIn[i] = [];
        HashSet<int> LiveOut(int i)
        {
            var result = new HashSet<int>();
            switch (body[i])
            {
                case IrReturn:
                    break;
                case IrJump jump:
                    result.UnionWith(liveIn[labels[jump.Target]]);
                    break;
                case IrJumpIfFalse jump:
                    result.UnionWith(liveIn[i + 1]);
                    result.UnionWith(liveIn[labels[jump.Target]]);
                    break;
                default:
                    result.UnionWith(liveIn[i + 1]);
                    break;
            }

            return result;
        }

        for (var changed = true; changed;)
        {
            changed = false;
            for (var i = body.Length - 1; i >= 0; i--)
            {
                var live = LiveOut(i);
                if (definitions[i] >= 0) live.Remove(definitions[i]);
                live.UnionWith(uses[i]);
                if (live.SetEquals(liveIn[i])) continue;
                liveIn[i] = live;
                changed = true;
            }
        }

        // Live at the entry: read on some path before any write.
        foreach (var x in liveIn[0]) excluded[x] = true;

        var interference = new HashSet<int>[names.Count];
        for (var x = 0; x < names.Count; x++) interference[x] = [];
        for (var i = 0; i < body.Length; i++)
        {
            if (definitions[i] is not (>= 0 and var d)) continue;
            foreach (var x in LiveOut(i))
            {
                if (x == d) continue;
                interference[d].Add(x);
                interference[x].Add(d);
            }
        }

        var colours = new List<(string Kind, int Representative, HashSet<int> Interference)>();
        for (var x = 0; x < names.Count; x++)
        {
            if (excluded[x]) continue;
            var kind = MemberDeclaration(names[x].Type, "_", f.Location);
            var colour = colours.FindIndex(c => c.Kind == kind && !c.Interference.Contains(x));
            if (colour < 0)
            {
                colours.Add((kind, x, [.. interference[x]]));
            }
            else
            {
                shared[names[x].Name] = names[colours[colour].Representative].Name;
                colours[colour].Interference.UnionWith(interference[x]);
            }
        }

        return shared;
    }

    /// <summary>
    /// Temporaries of the lowering (<c>__t</c>, <c>__i</c>) and of the expression split (<c>__d</c>). The name only selects
    /// what is worth sharing; the analysis does not rely on it.
    /// </summary>
    private static bool IsCompilerTemporary(string name) =>
        name.Length > 3 && name.StartsWith("__", StringComparison.Ordinal) && name[2] is 't' or 'i' or 'd' && char.IsAsciiDigit(name[3]);
}
