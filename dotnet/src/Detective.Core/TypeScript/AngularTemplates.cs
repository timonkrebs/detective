using System.Text.RegularExpressions;

namespace Detective.Core.TypeScript;

/// <summary>
/// Finds the files a template uses. In a component that belongs to an <c>NgModule</c>, the template is the
/// only place that names the components, directives and pipes it needs; there is no import for them.
/// </summary>
internal sealed partial class AngularTemplates
{
    /// <summary>One alternative of a selector, such as <c>button[appItem]</c>. Without a name, it stands for any element.</summary>
    private sealed record Selector(string Text, string Name, List<(string Name, string? Value)> Attributes)
    {
        public string Key => Name.Length > 0 ? Name : Attributes[0].Name;

        public bool IsMatch(string element, Dictionary<string, string> attributes) => (Name.Length == 0 || Name == element)
            && Attributes.TrueForAll(a => attributes.TryGetValue(a.Name, out var value) && (a.Value == null || a.Value == value));
    }

    private readonly ILookup<string, (Selector Selector, string File)> _declared; // by the key
    private readonly ILookup<string, string> _pipes;

    /// <param name="selectors">The selectors of all components and directives.</param>
    /// <param name="pipes">The names of all pipes.</param>
    public AngularTemplates(IEnumerable<(string Selector, string File)> selectors, IEnumerable<(string Name, string File)> pipes)
    {
        _declared = selectors
            .SelectMany(declared => Parse(declared.Selector), (declared, selector) => (Selector: selector, declared.File))
            .ToLookup(declared => declared.Selector.Key);
        _pipes = pipes.ToLookup(pipe => pipe.Name, pipe => pipe.File);
    }

    /// <param name="html">The template of a component in the <paramref name="file"/>.</param>
    public IEnumerable<string> UsedFiles(string html, string file)
    {
        html = Comment().Replace(html, string.Empty);
        foreach (Match tag in Tag().Matches(html))
        {
            var name = tag.Groups["name"].Value;
            var attributes = tag.Groups["attribute"].Captures.Select(attribute => attribute.Value.Split('=', 2))
                .DistinctBy(attribute => AttributeName(attribute[0]))
                .ToDictionary(attribute => AttributeName(attribute[0]), attribute => attribute.ElementAtOrDefault(1)?.Trim().Trim('"', '\'') ?? string.Empty);
            var declared = attributes.Keys.Prepend(name).SelectMany(key => _declared[key])
                .Where(declared => declared.Selector.IsMatch(name, attributes))
                .GroupBy(declared => declared.Selector.Text, declared => declared.File);
            foreach (var used in declared.SelectMany(files => Closest(files, file))) yield return used;
        }

        // In plain text, any word can be behind a "|", but hardly one that is the name of a pipe.
        foreach (Match pipe in Pipe().Matches(html))
            foreach (var used in Closest(_pipes[pipe.Groups[1].Value], file)) yield return used;
    }

    /// <summary>Several applications in a repository can have an <c>app-header</c> each.</summary>
    private static IEnumerable<string> Closest(IEnumerable<string> files, string file) =>
        files.GroupBy(other => file.Split('/').Zip(other.Split('/')).TakeWhile(folders => folders.First == folders.Second).Count())
            .MaxBy(group => group.Key) ?? Enumerable.Empty<string>();

    /// <summary>The name without what binds it: <c>[value]</c>, <c>(click)</c>, <c>*ngIf</c>.</summary>
    private static string AttributeName(string text) => text.TrimEnd().Trim('[', ']', '(', ')', '*');

    private static IEnumerable<Selector> Parse(string selector) =>
        from option in Exclusion().Replace(selector, string.Empty).Split(',')
        let name = ElementName().Match(option.Trim()).Value
        let attributes = (from attribute in Attribute().Matches(option)
                          let value = attribute.Groups["value"]
                          select (attribute.Groups["name"].Value, value.Success ? value.Value : null)).ToList()
        where name.Length > 0 || attributes.Count > 0
        select new Selector(option.Trim(), name, attributes);

    // A "<" in it would be another tag, for example after "@if (a<b)".
    [GeneratedRegex("""<(?<name>[a-zA-Z][^\s/<>]*)(?>(?:\s+|/|(?<attribute>[^\s=/<>"']+(?:\s*=\s*(?:"[^"]*"|'[^']*'|[^\s"'<>]+))?))*)>""")]
    private static partial Regex Tag();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"(?<!\|)\|\s*([a-zA-Z]\w*)")]
    private static partial Regex Pipe();

    [GeneratedRegex(@":not\([^)]*\)")]
    private static partial Regex Exclusion();

    // Does not know what "button.primary" or "svg:rect" stand for.
    [GeneratedRegex(@"^[\w-]+(?=$|\[)")]
    private static partial Regex ElementName();

    [GeneratedRegex("""\[(?<name>[^\]=]+)(?:=["']?(?<value>[^\]"']*)["']?)?\]""")]
    private static partial Regex Attribute();
}
