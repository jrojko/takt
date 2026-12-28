using Antlr4.Runtime;
using Takt.Syntax.Generated;
using Takt.Syntax.Ast;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Text;

namespace Takt.Syntax.Parsing;

/// <summary>Blanks directives and inactive source without changing UTF-16 offsets or line breaks.</summary>
internal sealed class Preprocessor(SourceText source, DiagnosticBag diagnostics, IReadOnlyCollection<string> defines)
{
    private sealed class Branch(bool parentActive, bool condition, SourceSpan opening)
    {
        public bool ParentActive { get; } = parentActive;
        public bool Active { get; set; } = parentActive && condition;
        public bool Taken { get; set; } = condition;
        public bool HadElse { get; set; }
        public SourceSpan Opening { get; } = opening;
    }

    private enum LexicalState { Code, BlockComment, RawString }

    private readonly HashSet<string> _symbols = new(defines, StringComparer.Ordinal) { "TAKT" };
    private readonly List<PreprocessorSymbolChange> _symbolChanges = [];
    private readonly Stack<Branch> _branches = new();
    private LexicalState _state;

    private bool Active => !_branches.TryPeek(out var branch) || branch.Active;
    internal IReadOnlyList<PreprocessorSymbolChange> SymbolChanges => _symbolChanges;

    internal static bool CanDefine(string name) =>
        name is not ("true" or "false" or "TAKT" or "FOXTROT_2" or "FOXTROT_K" or "FOXTROT_L")
        && IsIdentifier(name.AsSpan());

    public string Run(List<InactiveRange>? inactiveRanges = null)
    {
        var content = source.Content;
        if (!content.Contains('#')) return content;

        char[]? result = null;
        int line = 1;
        for (int start = 0; start < content.Length; line++)
        {
            int length = content.AsSpan(start).IndexOfAny('\r', '\n');
            int contentEnd = length < 0 ? content.Length : start + length;
            int end = contentEnd;
            if (end + 1 < content.Length && content[end] == '\r' && content[end + 1] == '\n') end++;
            var text = content.AsSpan(start, contentEnd - start);
            int indent = 0;
            while (indent < text.Length && text[indent] is ' ' or '\t') indent++;

            bool active = Active;
            bool directive = indent < text.Length && text[indent] == '#' && (!active || _state == LexicalState.Code);
            if (directive)
            {
                var at = new SourceSpan(source.FilePath, line, indent + 1, line, text.Length + 1, start + indent, contentEnd);
                ProcessDirective(text[(indent + 1)..].Trim(), at, active);
            }
            else if (!active && start < contentEnd)
            {
                inactiveRanges?.Add(new InactiveRange(start, contentEnd));
            }
            if (directive || !active)
            {
                result ??= content.ToCharArray();
                result.AsSpan(start, contentEnd - start).Fill(' ');
            }
            else
            {
                ScanActiveLine(text);
            }

            start = end + 1;
        }

        foreach (var block in _branches)
        {
            Error(block.Opening, "missing #endif for this #if");
        }

        return result is null ? content : new string(result);
    }

    private void ProcessDirective(ReadOnlySpan<char> text, SourceSpan at, bool active)
    {
        int end = 0;
        while (end < text.Length && IsIdentifierPart(text[end])) end++;
        var name = text[..end];
        var argument = text[end..].TrimStart();
        if (name is "error" or "warning")
        {
            if (active)
            {
                var descriptor = name is "error" ? SyntaxErrors.PreprocessorError : SyntaxErrors.PreprocessorWarning;
                diagnostics.Add(descriptor.Create(at, argument.ToString()));
            }
            return;
        }

        int comment = argument.IndexOf("//", StringComparison.Ordinal);
        if (comment >= 0) argument = argument[..comment];
        argument = argument.TrimEnd();
        switch (name)
        {
            case "if":
                _branches.Push(new Branch(active, Condition(argument, at), at));
                break;
            case "elif":
            case "else":
            case "endif":
                MoveBranch(name, argument, at);
                break;
            case "region":
            case "endregion":
                // Regions are source annotations. The scan already blanks the directive line.
                break;
            case "define" or "undef" when active:
            {
                var symbol = argument.ToString();
                if (!CanDefine(symbol))
                {
                    Error(at, $"#{name} requires an identifier other than a reserved symbol");
                }
                else if (name is "define")
                {
                    _symbols.Add(symbol);
                    _symbolChanges.Add(new PreprocessorSymbolChange(at.EndOffset, symbol, IsDefined: true));
                }
                else
                {
                    _symbols.Remove(symbol);
                    _symbolChanges.Add(new PreprocessorSymbolChange(at.EndOffset, symbol, IsDefined: false));
                }
                break;
            }
            default:
                if (active) Error(at, $"unknown directive '#{name}'");
                break;
        }
    }

    private void MoveBranch(ReadOnlySpan<char> name, ReadOnlySpan<char> argument, SourceSpan at)
    {
        if (!_branches.TryPeek(out var branch))
        {
            Error(at, $"#{name} without a matching #if");
            return;
        }
        if (name is "endif")
        {
            if (!argument.IsEmpty) Error(at, "#endif takes no argument");
            _branches.Pop();
            return;
        }
        if (branch.HadElse)
        {
            Error(at, $"#{name} is not allowed after #else");
            branch.Active = false;
            return;
        }

        bool condition;
        if (name is "else")
        {
            if (!argument.IsEmpty) Error(at, "#else takes no argument");
            branch.HadElse = true;
            condition = true;
        }
        else
        {
            condition = Condition(argument, at);
        }
        branch.Active = branch.ParentActive && !branch.Taken && condition;
        branch.Taken |= condition;
    }

    private bool Condition(ReadOnlySpan<char> text, SourceSpan at)
    {
        var parser = new ConditionReader(text, _symbols);
        if (parser.TryRead(out var value)) return value;
        Error(at, "expected a boolean preprocessor expression");
        return false;
    }

    private void Error(SourceSpan at, string text) => diagnostics.Error(SyntaxErrors.PreprocessorDirective, at, text);

    // Ordinary quoted strings and line comments end on this line. The two multiline
    // constructs must suppress directives until their actual closing delimiter.
    private void ScanActiveLine(ReadOnlySpan<char> line)
    {
        int i = 0;
        while (i < line.Length)
        {
            if (_state != LexicalState.Code)
            {
                var end = _state == LexicalState.BlockComment ? "*/" : "\"\"\"";
                int close = line[i..].IndexOf(end, StringComparison.Ordinal);
                if (close < 0) return;
                i += close + end.Length;
                _state = LexicalState.Code;
            }
            else if (line[i..].StartsWith("//", StringComparison.Ordinal))
            {
                return;
            }
            else if (line[i..].StartsWith("/*", StringComparison.Ordinal))
            {
                i += 2;
                _state = LexicalState.BlockComment;
            }
            else if (line[i..].StartsWith("\"\"\"", StringComparison.Ordinal))
            {
                i += 3;
                _state = LexicalState.RawString;
            }
            else if (line[i..].StartsWith("$\"", StringComparison.Ordinal) && !line[i..].StartsWith("$\"\"\"", StringComparison.Ordinal))
            {
                // Use the grammar's HoleString and brace rules, including quoted comment markers.
                var lexer = new TaktLexer(new AntlrInputStream(line[i..].ToString()));
                lexer.RemoveErrorListeners();
                var token = lexer.NextToken();
                if (token.Type != TaktLexer.InterpolatedString) return;
                i += token.StopIndex + 1;
            }
            else if (line[i++] == '"')
            {
                while (i < line.Length)
                {
                    char c = line[i++];
                    if (c == '"') break;
                    if (c == '\\' && i < line.Length) i++;
                }
            }
        }
    }

    private static bool IsIdentifierStart(char c) => char.IsAsciiLetter(c) || c == '_';
    private static bool IsIdentifierPart(char c) => IsIdentifierStart(c) || char.IsAsciiDigit(c);

    private static bool IsIdentifier(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || !IsIdentifierStart(text[0])) return false;
        foreach (var c in text[1..])
        {
            if (!IsIdentifierPart(c)) return false;
        }
        return true;
    }

    private ref struct ConditionReader(ReadOnlySpan<char> text, HashSet<string> symbols)
    {
        private ReadOnlySpan<char> _remaining = text;
        private bool _valid = true;
        private int _depth;

        public bool TryRead(out bool value)
        {
            value = Or();
            return _valid && _remaining.Trim().IsEmpty;
        }

        private bool Or()
        {
            bool value = And();
            while (Take("||")) value |= And();
            return value;
        }

        private bool And()
        {
            bool value = Equality();
            while (Take("&&")) value &= Equality();
            return value;
        }

        private bool Equality()
        {
            bool value = Unary();
            while (true)
            {
                if (Take("==")) value = value == Unary();
                else if (Take("!=")) value = value != Unary();
                else return value;
            }
        }

        private bool Unary()
        {
            bool negate = false;
            while (Take("!")) negate = !negate;
            return negate ^ Primary();
        }

        private bool Primary()
        {
            if (Take("("))
            {
                // Bound the recursion depth independently of the input line length.
                if (++_depth > 128)
                {
                    _valid = false;
                    _remaining = [];
                    return false;
                }
                bool value = Or();
                if (!Take(")")) _valid = false;
                _depth--;
                return value;
            }

            if (_remaining.IsEmpty || !IsIdentifierStart(_remaining[0]))
            {
                _valid = false;
                return false;
            }
            int end = 1;
            while (end < _remaining.Length && IsIdentifierPart(_remaining[end])) end++;
            var identifier = _remaining[..end];
            _remaining = _remaining[end..];
            return identifier is "true" || (identifier is not "false" && symbols.Contains(identifier.ToString()));
        }

        private bool Take(string token)
        {
            _remaining = _remaining.TrimStart();
            if (!_remaining.StartsWith(token, StringComparison.Ordinal)) return false;
            _remaining = _remaining[token.Length..];
            return true;
        }
    }
}
