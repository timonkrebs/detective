namespace Detective.Core.TypeScript;

/// <summary>Something of another module. The name is null for the module as a whole, as in <c>import * as x</c>.</summary>
internal readonly record struct Reference(string Module, string? Name);

/// <summary>The imports and exports of a file, and what it tells Angular about its classes.</summary>
internal sealed class TypeScriptModule
{
    private List<Token> _tokens;
    private readonly Dictionary<string, Reference> _imported = new(); // by the name it has in this file
    private readonly Dictionary<string, string> _exported = new(); // the name outside and the one in this file

    private TypeScriptModule(List<Token> tokens) => _tokens = tokens;

    /// <summary>What the file uses, including what it only passes on.</summary>
    public List<Reference> Uses { get; } = new();

    /// <summary>Exports that come from other modules: <c>export { a } from './a'</c>.</summary>
    public Dictionary<string, Reference> PassedOn { get; } = new();

    /// <summary>Modules of which this one exports everything: <c>export * from './a'</c>.</summary>
    public List<string> PassedOnAsAWhole { get; } = new();

    /// <summary>
    /// What <c>@Component</c>, <c>@Directive</c> and <c>@Pipe</c> say, as far as it is plain text: <c>selector</c>,
    /// <c>template</c>, <c>templateUrl</c>, and the <c>name</c> of a pipe.
    /// </summary>
    public List<(string Name, string Text)> Settings { get; } = new();

    public bool Declares(string name) => _exported.ContainsKey(name);

    public static TypeScriptModule Parse(string code)
    {
        var module = new TypeScriptModule(TypeScriptLexer.Tokenize(code));
        module.Read();
        module._tokens = new List<Token>(); // no longer needed, and by far the largest part
        return module;
    }

    private void Read()
    {
        var depth = 0;
        for (var i = 0; i < _tokens.Count; i++)
        {
            if (Is(i, "{")) depth++;
            else if (Is(i, "}")) depth--;
            else if (Is(i, "import") && !Is(i - 1, ".")) ReadImport(i + 1);
            else if (Is(i, "export") && depth == 0) ReadExport(i + 1);
            else if (Is(i, "@") && NameAt(i + 1) is "Component" or "Directive" or "Pipe" && Is(i + 2, "(") && Is(i + 3, "{")) ReadSettings(i + 4);
        }

        // import { a } from './a'; export { a };
        foreach (var (name, local) in _exported)
            if (_imported.TryGetValue(local, out var source)) PassedOn.TryAdd(name, source);
        foreach (var name in PassedOn.Keys) _exported.Remove(name);
    }

    private void ReadImport(int i)
    {
        if (Is(i, "(")) // import('./a').then(m => m.a), or the type import('./a').a
        {
            if (Is(i + 2, ")") && Text(i + 1) is { } lazy) Uses.Add(new Reference(lazy, NameAfterImport(i + 3)));
            return;
        }

        if (Text(i) is { } onlyRun)
        {
            Uses.Add(new Reference(onlyRun, null));
            return;
        }

        if (Is(i, "type") && !Is(i + 1, "from") && !Is(i + 1, ",") && !Is(i + 1, "=")) i++;
        var names = new List<(string? Name, string Local)>();
        if (IsName(i) && !Is(i, "from")) names.Add(("default", _tokens[i++].Text));
        if (Is(i, "=")) // import a = require('./a')
        {
            if (Is(i + 1, "require") && Text(i + 3) is { } required) Uses.Add(new Reference(required, null));
            return;
        }
        if (Is(i, ",")) i++;
        if (Is(i, "*"))
        {
            names.Add((null, NameAt(i + 2)));
            i += 3;
        }
        else if (Is(i, "{")) names.AddRange(ReadNames(ref i).Select(n => ((string?)n.Name, n.Alias)));

        if (!Is(i, "from") || Text(i + 1) is not { } from) return;
        if (names.Count == 0) names.Add((null, string.Empty));
        foreach (var (name, local) in names)
        {
            Uses.Add(new Reference(from, name));
            _imported[local] = new Reference(from, name);
        }
    }

    private void ReadExport(int i)
    {
        if (Is(i, "type") && (Is(i + 1, "{") || Is(i + 1, "*"))) i++;

        if (Is(i, "*")) // export * from './a', export * as a from './a'
        {
            var alias = Is(i + 1, "as") ? NameAt(i + 2) : null;
            i += alias == null ? 1 : 3;
            if (!Is(i, "from") || Text(i + 1) is not { } from) return;
            Uses.Add(new Reference(from, null));
            if (alias == null) PassedOnAsAWhole.Add(from);
            else PassedOn[alias] = new Reference(from, null);
        }
        else if (Is(i, "{"))
        {
            var names = ReadNames(ref i);
            var from = Is(i, "from") ? Text(i + 1) : null;
            foreach (var (name, alias) in names)
            {
                if (from == null)
                {
                    _exported[alias] = name;
                    continue;
                }
                Uses.Add(new Reference(from, name));
                PassedOn[alias] = new Reference(from, name);
            }
        }
        else if (Is(i, "default"))
        {
            _exported["default"] = IsName(i + 1) ? NameAt(i + 1) : string.Empty;
        }
        else
        {
            // export declare abstract class A, export const enum B, export function* c, export const { d, e } = ...
            while (NameAt(i) is "declare" or "abstract" or "async") i++;
            i += Is(i, "const") && Is(i + 1, "enum") || Is(i + 1, "*") ? 2 : 1;
            var end = Is(i, "{") ? "}" : Is(i, "[") ? "]" : null;
            do
            {
                if (IsName(i)) _exported[NameAt(i)] = NameAt(i);
            } while (end != null && ++i < _tokens.Count && !Is(i, end));
        }
    }

    private void ReadSettings(int i)
    {
        for (var depth = 0; i < _tokens.Count && depth >= 0; i++)
        {
            if (Is(i, "{") || Is(i, "[") || Is(i, "(")) depth++;
            else if (Is(i, "}") || Is(i, "]") || Is(i, ")")) depth--;
            else if (depth == 0 && Is(i + 1, ":") && Text(i + 2) is { } text) Settings.Add((NameAt(i), text));
        }
    }

    /// <summary>Reads <c>{ a, b as c, type D }</c> and moves behind it.</summary>
    private List<(string Name, string Alias)> ReadNames(ref int i)
    {
        var names = new List<(string, string)>();
        for (i++; i < _tokens.Count && !Is(i, "}"); i++)
        {
            if (Is(i, ",")) continue;
            if (Is(i, "type") && !Is(i + 1, ",") && !Is(i + 1, "}") && !Is(i + 1, "as")) i++;
            var name = NameAt(i);
            if (Is(i + 1, "as")) i += 2;
            names.Add((name, NameAt(i)));
        }
        i++;
        return names;
    }

    /// <summary>The a in <c>.then(m => m.a)</c>, <c>.then(({ a }) => a)</c> or <c>.a</c>.</summary>
    private string? NameAfterImport(int i)
    {
        if (!Is(i, ".")) return null;
        if (!Is(i + 1, "then")) return NameAt(i + 1);
        for (i += 2; Is(i, "("); i++) { }
        if (Is(i, "{")) return NameAt(i + 1);
        var module = NameAt(i);
        i += Is(i + 1, ")") ? 2 : 1;
        return Is(i, "=>") && Is(i + 1, module) && Is(i + 2, ".") ? NameAt(i + 3) : null;
    }

    private bool Is(int i, string text) => i >= 0 && i < _tokens.Count && _tokens[i].Is(text);

    private bool IsName(int i) => i < _tokens.Count && _tokens[i].Kind == TokenKind.Name;

    private string NameAt(int i) => i < _tokens.Count ? _tokens[i].Text : string.Empty;

    /// <summary>The content of a string; null for anything else.</summary>
    private string? Text(int i) =>
        i < _tokens.Count && _tokens[i].Kind is TokenKind.String or TokenKind.Template ? _tokens[i].Text : null;
}
