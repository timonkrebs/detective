namespace Detective.Core.TypeScript;

/// <summary>A class with <c>@Component</c>, <c>@Directive</c>, <c>@Pipe</c> or <c>@NgModule</c>, and what the decorator says.</summary>
internal sealed class AngularClass
{
    public required string File { get; init; }

    /// <summary>Whatever follows <c>class</c>, which tells it from others even if it has no name: <c>export default class { }</c>.</summary>
    public required string Name { get; init; }

    public required bool IsModule { get; init; }

    public bool IsExported { get; set; }

    /// <summary>
    /// The settings as text: <c>selector</c>, <c>template</c>, <c>templateUrl</c>, and the <c>name</c> of a pipe.
    /// It is empty for all that are none.
    /// </summary>
    public Dictionary<string, string> Texts { get; } = new();

    /// <summary>
    /// The names in the other settings, such as <c>imports: [A, B]</c>. The ones without a setting can be in any,
    /// as in <c>@NgModule({ ...settings })</c>.
    /// </summary>
    public Dictionary<string, List<string>> Names { get; } = new();

    /// <summary>Such a component says itself what its template uses. All others leave that to their module.</summary>
    public bool IsStandalone => Names.ContainsKey("imports") || Names.TryGetValue("standalone", out var value) && value.Contains("true");

    public IEnumerable<string> NamesIn(string setting) =>
        new[] { setting, string.Empty }.SelectMany(key => Names.GetValueOrDefault(key) ?? new List<string>());
}
