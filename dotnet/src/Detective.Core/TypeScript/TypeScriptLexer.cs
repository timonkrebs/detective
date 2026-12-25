namespace Detective.Core.TypeScript;

internal enum TokenKind { Name, Punctuation, String, Template, Regex }

/// <summary>
/// A name also stands for a keyword or a number. Strings and templates come without their quotes.
/// The code in a template is between a <c>${</c> and a <c>}</c>.
/// </summary>
internal readonly record struct Token(TokenKind Kind, string Text, bool IsAfterSpace, bool IsOnNewLine)
{
    public bool Opens => Kind == TokenKind.Punctuation && Text is "(" or "[" or "{" or TypeScriptLexer.CodeInTemplate;

    public bool Closes => Kind == TokenKind.Punctuation && Text is ")" or "]" or "}";

    public bool Is(string text) => Kind is TokenKind.Name or TokenKind.Punctuation && Text == text;
}

/// <summary>
/// Splits TypeScript into tokens and leaves out comments. That is enough to find imports and
/// branches, and it needs neither Node nor the packages of the analyzed repository.
/// </summary>
internal sealed class TypeScriptLexer
{
    public const string CodeInTemplate = "${";
    private const string Condition = "if (";

    // Longer ones first. All other operators can stay split into their characters.
    private static readonly string[] Operators = { "...", "??=", "&&=", "||=", "=>", "?.", "??", "&&", "||", "++", "--" };

    private static readonly HashSet<string> KeywordsBeforeValues = new()
    {
        "return", "typeof", "instanceof", "in", "of", "new", "delete", "void", "throw", "case", "do", "else", "yield", "await", "default",
    };

    private readonly string _code;
    private readonly List<Token> _tokens = new();
    private readonly Stack<string> _open = new();
    private int _position;
    private int _end; // of the last token
    private bool _isAfterCondition;

    private TypeScriptLexer(string code) => _code = code;

    public static List<Token> Tokenize(string code)
    {
        var lexer = new TypeScriptLexer(code);
        if (lexer.IsAt("#!")) lexer.SkipLine();
        while (lexer._position < code.Length) lexer.ReadNext();
        return lexer._tokens;
    }

    private void ReadNext()
    {
        var c = _code[_position];
        if (char.IsWhiteSpace(c) || c == '\uFEFF') _position++;
        else if (IsAt("//")) SkipLine();
        else if (IsAt("/*")) SkipComment();
        else if (IsNamePart(c)) Add(TokenKind.Name, EndOfName(_position));
        else if (c is '\'' or '"') ReadString(c);
        else if (c == '`' || (c == '}' && _open.TryPeek(out var open) && open == CodeInTemplate)) ReadTemplate();
        else if (c == '/' && IsValueExpected() && EndOfRegex() is { } end) Add(TokenKind.Regex, end);
        else ReadPunctuation();
    }

    private void ReadString(char quote)
    {
        var end = _position + 1;
        // Ends with the line at the latest, so that a mistake does not affect the rest of the file.
        while (end < _code.Length && _code[end] != quote && _code[end] != '\n')
        {
            if (_code[end] != '\\') end++;
            else end += string.CompareOrdinal(_code, end + 1, "\r\n", 0, 2) == 0 ? 3 : 2;
        }
        Add(TokenKind.String, end + 1, opening: 1, closing: 1);
    }

    /// <summary>Reads up to the end of the template or to the next <c>${</c>, whose code follows as normal tokens.</summary>
    private void ReadTemplate()
    {
        var opening = 1;
        if (_code[_position] == '}')
        {
            opening = 0;
            _open.Pop();
            Add(TokenKind.Punctuation, _position + 1);
        }

        var end = _position + opening;
        while (end < _code.Length && _code[end] != '`')
        {
            if (string.CompareOrdinal(_code, end, CodeInTemplate, 0, 2) == 0)
            {
                _open.Push(CodeInTemplate);
                Add(TokenKind.Template, end, opening);
                Add(TokenKind.Punctuation, end + CodeInTemplate.Length);
                return;
            }
            end += _code[end] == '\\' ? 2 : 1;
        }
        Add(TokenKind.Template, end + 1, opening, closing: 1);
    }

    private void ReadPunctuation()
    {
        var text = Array.Find(Operators, IsAt) ?? _code[_position].ToString();
        // "a ?.5 : 1" has a number in it.
        if (text == "?." && _position + 2 < _code.Length && char.IsDigit(_code[_position + 2])) text = "?";

        if (text is "(" or "[" or "{")
            _open.Push(text == "(" && _tokens.Count > 0 && _tokens[^1].Text is "if" or "while" or "for" ? Condition : text);
        else if (text is ")" or "]" or "}" && _open.TryPop(out var open))
            _isAfterCondition = open == Condition;
        Add(TokenKind.Punctuation, _position + text.Length);
    }

    /// <summary>A slash divides after a value; everywhere else it starts a regular expression.</summary>
    private bool IsValueExpected()
    {
        var i = _tokens.Count - 1;
        while (i >= 0 && _tokens[i].Is("!")) i--; // "a! / b", but "return !/b/"
        if (i < 0) return true;
        return _tokens[i].Kind switch
        {
            TokenKind.Name => KeywordsBeforeValues.Contains(_tokens[i].Text) && (i == 0 || !_tokens[i - 1].Is(".")), // a.default
            TokenKind.Punctuation => _tokens[i].Text switch
            {
                ")" => _isAfterCondition,
                "]" or "++" or "--" => false,
                _ => true,
            },
            _ => false,
        };
    }

    /// <summary>Null when there is no end on this line: then it is a division after all.</summary>
    private int? EndOfRegex()
    {
        var isInBrackets = false;
        for (var i = _position + 1; i < _code.Length && _code[i] != '\n'; i++)
        {
            if (_code[i] == '\\') i++;
            else if (_code[i] == '[') isInBrackets = true;
            else if (_code[i] == ']') isInBrackets = false;
            else if (_code[i] == '/' && !isInBrackets) return EndOfName(i + 1);
        }
        return null;
    }

    /// <param name="opening">The length of the quote at the start, which does not belong to the text.</param>
    private void Add(TokenKind kind, int end, int opening = 0, int closing = 0)
    {
        var start = _position + opening;
        var text = _code[start..Math.Clamp(end - closing, start, _code.Length)];
        _tokens.Add(new Token(kind, text, IsAfterSpace: _position > _end, IsOnNewLine: _code.IndexOf('\n', _end, _position - _end) >= 0));
        _position = _end = Math.Min(end, _code.Length);
    }

    private bool IsAt(string text) => string.CompareOrdinal(_code, _position, text, 0, text.Length) == 0;

    private void SkipLine() => _position = _code.IndexOf('\n', _position) is >= 0 and var end ? end : _code.Length;

    private void SkipComment() => _position = _code.IndexOf("*/", _position + 2, StringComparison.Ordinal) is >= 0 and var end ? end + 2 : _code.Length;

    private int EndOfName(int start)
    {
        while (start < _code.Length && IsNamePart(_code[start])) start++;
        return start;
    }

    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';
}
