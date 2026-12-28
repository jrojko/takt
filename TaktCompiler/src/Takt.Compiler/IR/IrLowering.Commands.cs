using System.Collections.Immutable;
using Takt.Compiler.Exports;
using Takt.Compiler.Symbols;
using Takt.Syntax.Text;

namespace Takt.Compiler.IR;

/// <summary>
/// The PLC serves HA first, then the leased web slots. Only the PLC updates tickets and receipts.
/// A request carries the boot stamp, ticket and client nonce in the same write as its payload.
/// </summary>
public sealed partial class IrLowering
{
    private readonly List<IrPublicCell> _commandCells = [];
    private readonly List<(CommandEntry Entry, DeviceInstance Instance, DeviceExportMember Member)> _commandEntries = [];
    private readonly List<string> _mailboxes = [];
    private int _commandArguments;
    private IrCommands? _commands;

    private static IrPublicPlace MailboxPlace(string client, string member, IrType type) =>
        new(ExportPath(CommandMailbox.Root, client, member), type);

    private static readonly IrType UShortType = new IrScalarType(IrScalar.UShort);

    /// <summary>The command table and the mailbox cells, after <see cref="PlanExport"/> (only instances laid out by it have commands).</summary>
    private void PlanCommands()
    {
        if (_export is null) return;
        var id = 0;
        foreach (var instance in _c.DeviceExports.Instances)
        {
            var device = instance.Device;
            foreach (var member in device.Members.Where(r => r.Kind != DeviceExportMemberKind.Status))
            {
                ImmutableArray<CommandParameter> parameters;
                if (member.Kind == DeviceExportMemberKind.Control)
                {
                    parameters = [Parameter("value", member.Type!, member.Min, member.Max, member.Location)];
                }
                else
                {
                    var spec = device.Profile.Command(member.Name)!;
                    parameters = [.. member.Parameters.Select((p, i) =>
                    {
                        // the range of a parameter is the one of the property with the same name (set_position(position, tilt))
                        var name = spec.Parameters[i].Name;
                        var same = device.Member(name) is { Kind: not DeviceExportMemberKind.Command } r ? r : null;
                        return Parameter(name, p.Type, same?.Min, same?.Max, p.Location);
                    })];
                }

                var entry = new CommandEntry(++id, instance.Symbol, member.Name, member.Kind == DeviceExportMemberKind.Control ? "control" : "command",
                    member.Member, instance.Targets, parameters);
                _commandEntries.Add((entry, instance, member));
            }
        }

        PlanContractCommands(ref id);
        if (id == 0) return;
        PlanDirectWrites(_c.Program!);
        var dispatched = _commandEntries.Select(e => (e.Entry.Targets, Arguments: e.Entry.Parameters.Length))
            .Concat(_dispatchedContracts.Select(e => (e.Entry.Targets, Arguments: e.Parameters.Count))).ToList();
        if (dispatched.Count > ushort.MaxValue) Error(SourceSpan.None, $"{dispatched.Count} commands (the command id is a UINT, D-090)");
        _commandArguments = dispatched.Select(c => c.Arguments).Append(1).Max();
        if (_commandArguments > 6) Error(SourceSpan.None, "a command accepts at most six arguments");
        foreach (var root in _publics.Cells.Select(c => c.Path[0]).Where(p => IecNameComparer.Instance.Equals(p.Name, CommandMailbox.Root)).Take(1))
        {
            Error(_publics.Cells.First(c => c.Path[0].Name == root.Name).Location, $"the published name '{root.Name}', which is the command mailbox (D-090)");
        }

        foreach (var client in new[] { ExportTargets.HomeAssistant, ExportTargets.Web })
        {
            if (!dispatched.Any(c => c.Targets.HasFlag(client))) continue;
            if (client == ExportTargets.HomeAssistant) _mailboxes.Add(CommandMailbox.HomeAssistant);
            else for (int i = 1; i <= _c.Options.Export.WebMailboxes; i++)
                _mailboxes.Add(i == 1 ? CommandMailbox.Web : CommandMailbox.Web + i);
        }

        foreach (var mailbox in _mailboxes)
        foreach (var (member, type) in MailboxMembers())
            _commandCells.Add(new IrPublicCell(MailboxPlace(mailbox, member, type).Path, type, false, false));

        _commands = new IrCommands([.. _mailboxes], _commandArguments, [.. _commandEntries.Select(e => e.Entry), .. _contractCommands.Select(e => e.Entry)]);
    }

    // Only the claim and the contiguous epoch … seq request are client inputs.
    private IEnumerable<(string Member, IrType Type)> MailboxMembers()
    {
        yield return (CommandMailbox.Ack, UShortType);
        yield return (CommandMailbox.Result, UShortType);
        foreach (var word in CommandMailbox.Words) yield return (word, IrTypes.UInt);
        yield return (CommandMailbox.Command, UShortType);
        for (var i = 0; i < _commandArguments; i++) yield return (CommandMailbox.Argument(i), IrTypes.Double);
        yield return (CommandMailbox.Sequence, UShortType);
    }

    private CommandParameter Parameter(string name, TypeSymbol type, double? min, double? max, SourceSpan at)
    {
        var builtin = type switch
        {
            BuiltinTypeSymbol b => b,
            NominalScalarTypeSymbol { Underlying: BuiltinTypeSymbol u } => u,
            _ => throw new InvalidOperationException($"command parameter of type {type.DisplayName}"),   // DeviceProfiles.Accepts
        };
        var (kind, low, high) = builtin switch
        {
            { Kind: BuiltinKind.Bool } => (CommandValueKind.Bool, 0d, 1d),
            { IsInteger: true } => (CommandValueKind.Integer, (double)builtin.IntegerRange.Min, (double)builtin.IntegerRange.Max),
            { Kind: BuiltinKind.Float } => (CommandValueKind.Real, -(double)float.MaxValue, (double)float.MaxValue),
            _ => (CommandValueKind.Real, double.MinValue, double.MaxValue),
        };
        return new CommandParameter(name, IecType(MapType(type, at)), kind, Math.Max(low, min ?? low), Math.Min(high, max ?? high));
    }

    private string DispatcherName(ComponentTypeSymbol program) => $"{program.FullName}.<command>";

    /// <summary>The shared dispatcher and the method that serves the mailboxes at the start of the cycle.</summary>
    private void LowerCommands(ComponentTypeSymbol program)
    {
        if (_mailboxes.Count == 0) return;   // D-107: the clients write every command themselves
        LowerDispatcher(program);

        var body = ImmutableArray.CreateBuilder<IrStmt>();
        var result = new IrLocalPlace("result", IrTypes.UInt);
        var label = 0;
        var now = new IrLoad(new IrExternPlace(FunctionLowering.Counter1Ms, IrTypes.UInt));
        static IrConst U(long value) => new(IrTypes.UInt, value);
        static IrBinary Test(IrExpr left, IrBinaryOp op, IrExpr right) => new(op, left, right, IrTypes.Bool);
        foreach (var client in _mailboxes)
        {
            bool web = client != CommandMailbox.HomeAssistant;
            IrPublicPlace Member(string name, IrType type) => MailboxPlace(client, name, type);
            IrPublicPlace Word(string name) => Member(name, IrTypes.UInt);
            IrLoad Read(string name) => new(Word(name));
            void Set(string name, IrExpr value) => body.Add(new IrAssign(Word(name), value));
            void Retire()
            {
                Set(CommandMailbox.Ticket, new IrBinary(IrBinaryOp.Add, Read(CommandMailbox.Ticket), U(1), IrTypes.UInt));
                if (web) Set(CommandMailbox.Owner, U(0));
            }

            var seq = Member(CommandMailbox.Sequence, UShortType);
            var ack = Member(CommandMailbox.Ack, UShortType);
            var cmd = Member(CommandMailbox.Command, UShortType);
            var args = Enumerable.Range(0, _commandArguments).Select(i => Member(CommandMailbox.Argument(i), IrTypes.Double)).ToArray();
            var check = label++;
            var call = label++;
            var done = label++;
            var clear = label++;
            var reserve = label++;
            var finish = label++;
            if (web)
            {
                Require(body, Test(Read(CommandMailbox.Owner), IrBinaryOp.Ne, U(0)), check);
                var elapsed = new IrBinary(IrBinaryOp.Sub, now, Read(CommandMailbox.Since), IrTypes.UInt);
                Require(body, Test(elapsed, IrBinaryOp.Ge, U(CommandMailbox.LeaseMilliseconds)), check);
                Retire();
                body.Add(new IrLabel(check));
            }

            var command = new IrConvert(new IrLoad(cmd), IrTypes.UInt);
            var pending = Test(new IrConvert(new IrLoad(seq), IrTypes.UInt), IrBinaryOp.Ne, new IrConvert(new IrLoad(ack), IrTypes.UInt));
            var token = Read(CommandMailbox.Token);
            var revision = Read(CommandMailbox.Revision);
            var dirty = Test(Test(command, IrBinaryOp.Ne, U(0)), IrBinaryOp.Or, Test(revision, IrBinaryOp.Ne, U(0)));
            Require(body, Test(pending, IrBinaryOp.Or, Test(dirty, IrBinaryOp.Or, Test(token, IrBinaryOp.Ne, U(0)))), reserve);
            Require(body, pending, clear);
            Require(body, Test(token, IrBinaryOp.Ne, U(0)), clear);
            Require(body, Test(Read(CommandMailbox.Epoch), IrBinaryOp.Eq, Read(CommandMailbox.Boot)), clear);
            Require(body, Test(Read(CommandMailbox.Grant), IrBinaryOp.Eq, Read(CommandMailbox.Ticket)), clear);
            if (web) Require(body, Test(token, IrBinaryOp.Eq, Read(CommandMailbox.Owner)), clear);

            Require(body, Test(revision, IrBinaryOp.Ne, new IrLoad(new IrExternPlace(RevisionSymbol, IrTypes.UInt))), call);
            body.Add(new IrAssign(result, U((long)CommandResult.Revision)));
            body.Add(new IrJump(done));
            body.Add(new IrLabel(call));
            body.Add(new IrAssign(result, new IrCall(DispatcherName(program), new IrThisPlace(new IrStructType(program.FullName)),
                [command, .. args.Select(a => (IrExpr)new IrLoad(a)), U((long)(web ? ExportTargets.Web : ExportTargets.HomeAssistant))], IrTypes.UInt)));
            body.Add(new IrLabel(done));
            body.Add(new IrAssign(Member(CommandMailbox.Result, UShortType), new IrConvert(new IrLoad(result), UShortType, Explicit: true)));
            Set(CommandMailbox.AckTicket, Read(CommandMailbox.Ticket));
            Set(CommandMailbox.AckToken, token);
            body.Add(new IrAssign(ack, new IrLoad(seq)));
            Retire();

            // Stale input cannot change the receipt or cancel another client's lease.
            body.Add(new IrLabel(clear));
            body.Add(new IrAssign(seq, new IrLoad(ack)));
            body.Add(new IrAssign(cmd, new IrConst(UShortType, 0L)));
            foreach (var word in new[] { CommandMailbox.Epoch, CommandMailbox.Grant, CommandMailbox.Token, CommandMailbox.Revision })
                Set(word, U(0));
            foreach (var a in args) body.Add(new IrAssign(a, D(double.NaN)));
            body.Add(new IrLabel(reserve));
            if (web)
            {
                // A claim cannot authorize a command in the same scan.
                Require(body, Test(Read(CommandMailbox.Owner), IrBinaryOp.Eq, U(0)), finish);
                Require(body, Test(Read(CommandMailbox.Claim), IrBinaryOp.Ne, U(0)), finish);
                Set(CommandMailbox.Owner, Read(CommandMailbox.Claim));
                Set(CommandMailbox.Since, now);
                body.Add(new IrLabel(finish));
                Set(CommandMailbox.Claim, U(0));
            }
        }

        var name = $"{program.FullName}.<commands>";
        IrVariable[] locals = [new(result.Name, result.Type)];
        _functions.Add(new IrFunction(name, IrFunctionKind.Method, program.FullName, IrTypes.Void, [], [.. locals],
            body.ToImmutable(), SourceSpan.None));
        _cycleBefore.Add(name);
    }

    /// <summary>
    /// <c>&lt;command&gt;(cmd, arg1 … argN, client) : result</c>: finds the command, checks that the client may send it and that every
    /// argument it needs is a finite whole number (integer, bool) inside its range, converts the arguments and calls the setter or
    /// method. Nothing is called when any check fails.
    /// </summary>
    private void LowerDispatcher(ComponentTypeSymbol program)
    {
        var name = DispatcherName(program);
        var body = ImmutableArray.CreateBuilder<IrStmt>();
        var cmd = new IrParamPlace(name, "cmd", IrTypes.UInt);
        var client = new IrParamPlace(name, "client", IrTypes.UInt);
        var parameters = ImmutableArray.CreateBuilder<IrVariable>();
        parameters.Add(new IrVariable(cmd.Name, cmd.Type));
        var locals = ImmutableArray.CreateBuilder<IrVariable>();
        var values = new IrLocalPlace[_commandArguments];
        for (var i = 0; i < values.Length; i++)
        {
            var arg = CommandMailbox.Argument(i);
            parameters.Add(new IrVariable(arg, IrTypes.Double));
            values[i] = new IrLocalPlace("x" + (i + 1), IrTypes.Double);
            locals.Add(new IrVariable(values[i].Name, values[i].Type));
            // REAL/LREAL classification reads the bytes of a local (EmitRealClassification)
            body.Add(new IrAssign(values[i], new IrLoad(new IrParamPlace(name, arg, IrTypes.Double))));
        }

        parameters.Add(new IrVariable(client.Name, client.Type));
        IrExpr U(long value) => new IrConst(IrTypes.UInt, value);
        IrExpr D(double value) => new IrConst(IrTypes.Double, value);
        IrStmt Return(CommandResult value) => new IrReturn(U((long)value));
        var label = 0;
        var argument = label++;
        var range = label++;
        var whole = label++;
        foreach (var (entry, instance, member) in _commandEntries)
        {
            var next = label++;
            body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Eq, new IrLoad(cmd), U(entry.Id), IrTypes.Bool), next));
            if (entry.Targets != (ExportTargets.Web | ExportTargets.HomeAssistant))
            {
                var allowed = label++;
                body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Ne, new IrLoad(client), U((long)entry.Targets), IrTypes.Bool), allowed));
                body.Add(Return(CommandResult.Unknown));
                body.Add(new IrLabel(allowed));
            }

            TypeSymbol[] types = member.Kind == DeviceExportMemberKind.Control ? [member.Type!] : [.. member.Parameters.Select(p => p.Type)];
            var arguments = ImmutableArray.CreateBuilder<IrExpr>();
            for (var i = 0; i < entry.Parameters.Length; i++)
            {
                var p = entry.Parameters[i];
                var x = new IrLoad(values[i]);
                body.Add(new IrJumpIfFalse(new IrUnary(IrUnaryOp.IsFinite, x, IrTypes.Bool), argument));
                if (p.Kind != CommandValueKind.Real)
                {
                    body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Eq, new IrUnary(IrUnaryOp.FloorDouble, x, IrTypes.Double), x, IrTypes.Bool), whole));
                }

                if (p.Min > double.MinValue) body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Ge, x, D(p.Min), IrTypes.Bool), range));
                if (p.Max < double.MaxValue) body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Le, x, D(p.Max), IrTypes.Bool), range));
                var target = MapType(types[i], member.Location);
                arguments.Add(p.Kind switch
                {
                    CommandValueKind.Bool => new IrBinary(IrBinaryOp.Ne, x, D(0), IrTypes.Bool),
                    _ when target == IrTypes.Double => x,
                    _ => new IrConvert(x, target, Explicit: true),
                });
            }

            var (instancePlace, _) = InstancePlace(program, instance.Path);
            var method = member.Kind == DeviceExportMemberKind.Control ? member.Setter! : member.Method!;
            body.Add(new IrEval(new IrCall(MethodName(method), instancePlace, arguments.ToImmutable(), IrTypes.Void)));
            body.Add(Return(CommandResult.Ok));
            body.Add(new IrLabel(next));
        }

        void Contract(ContractDispatch dispatch, Func<ImmutableArray<PathSegment>, IrPlace> receiver)
        {
            if (dispatch.Entry.Targets == ExportTargets.Web)
            {
                var allowed = label++;
                body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Ne, new IrLoad(client), U((long)ExportTargets.Web), IrTypes.Bool), allowed));
                body.Add(Return(CommandResult.Unknown));
                body.Add(new IrLabel(allowed));
            }
            LowerContractDispatch(receiver, dispatch, values, body, locals, argument, range, whole, ref label);
            body.Add(Return(CommandResult.Ok));
        }

        for (var i = 0; i < _dispatchedContracts.Count;)
        {
            var next = label++;
            if (ArrayBlock(program, i) is not { } block)
            {
                var dispatch = _dispatchedContracts[i++];
                Require(body, new IrBinary(IrBinaryOp.Eq, new IrLoad(cmd), U(dispatch.Entry.Id), IrTypes.Bool), next);
                Contract(dispatch, path => InstancePlace(program, path).Place);
                body.Add(new IrLabel(next));
                continue;
            }

            // The ids of a block run element by element, so the position of the id gives the element and its command.
            // An id below the block wraps around to a large position.
            var first = _dispatchedContracts[i].Entry.Id;
            var position = new IrLocalPlace($"pos{first}", IrTypes.UInt);
            var self = new IrLocalPlace($"self{first}", new IrPointerType(block.Element.Type));
            locals.Add(new IrVariable(position.Name, position.Type));
            locals.Add(new IrVariable(self.Name, self.Type));
            body.Add(new IrAssign(position, new IrBinary(IrBinaryOp.Sub, new IrLoad(cmd), U(first), IrTypes.UInt)));
            Require(body, new IrBinary(IrBinaryOp.Lt, new IrLoad(position), U((long)block.Commands * block.Count), IrTypes.Bool), next);
            IrExpr index = new IrLoad(position);
            if (block.Commands > 1) index = new IrBinary(IrBinaryOp.Div, index, U(block.Commands), IrTypes.UInt);
            if (block.FirstIndex > 0) index = new IrBinary(IrBinaryOp.Add, index, U(block.FirstIndex), IrTypes.UInt);
            body.Add(new IrAssign(self, new IrAddressOf(block.Element with { Index = new IrConvert(index, IrTypes.Int, Explicit: true), IndexInRange = true })));
            if (block.Commands > 1)
                body.Add(new IrAssign(position, new IrBinary(IrBinaryOp.Rem, new IrLoad(position), U(block.Commands), IrTypes.UInt)));
            var element = new IrDerefPlace(new IrLoad(self), block.Element.Type);
            for (var k = 0; k < block.Commands; k++)
            {
                var other = label++;
                if (k < block.Commands - 1) Require(body, new IrBinary(IrBinaryOp.Eq, new IrLoad(position), U(k), IrTypes.Bool), other);
                Contract(_dispatchedContracts[i + k], path => InstancePlace(element, block.Type, path.Skip(block.Depth + 1)).Place);
                body.Add(new IrLabel(other));
            }
            body.Add(new IrLabel(next));
            i += block.Commands * block.Count;
        }

        body.Add(Return(CommandResult.Unknown));
        body.Add(new IrLabel(argument));
        body.Add(Return(CommandResult.Argument));
        body.Add(new IrLabel(range));
        body.Add(Return(CommandResult.Range));
        body.Add(new IrLabel(whole));
        body.Add(Return(CommandResult.Value));
        _functions.Add(new IrFunction(name, IrFunctionKind.Method, program.FullName, IrTypes.UInt, parameters.ToImmutable(), locals.ToImmutable(),
            body.ToImmutable(), SourceSpan.None));
    }
}
