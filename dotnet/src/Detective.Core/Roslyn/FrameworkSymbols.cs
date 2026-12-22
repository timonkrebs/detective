using System.Text.RegularExpressions;

namespace Detective.Core.Roslyn;

/// <summary>The preprocessor symbols the .NET SDK defines for a target framework, e.g. <c>NET8_0_OR_GREATER</c>.</summary>
internal static class FrameworkSymbols
{
    private static readonly string[] NetFramework = "20 30 35 40 45 451 452 46 461 462 47 471 472 48 481".Split(' ');
    private static readonly string[] NetCoreApp = "1_0 1_1 2_0 2_1 2_2 3_0 3_1".Split(' ');
    private static readonly string[] NetStandard = "1_0 1_1 1_2 1_3 1_4 1_5 1_6 2_0 2_1".Split(' ');

    public static IEnumerable<string> Of(string framework)
    {
        // E.g. net48, netstandard2.0 or net8.0-windows10.0.19041.0
        var parts = Regex.Match(framework.Trim().ToUpperInvariant(), @"^([A-Z]+)(\d+)(?:\.(\d+))?(?:-([A-Z]+))?").Groups;
        var (name, version, platform) = (parts[1].Value, parts[3].Success ? $"{parts[2]}_{parts[3]}" : parts[2].Value, parts[4]);

        var symbols = name switch
        {
            "NET" when !parts[3].Success => UpTo(version, "NET", NetFramework).Append("NETFRAMEWORK"),
            "NET" => UpTo(version, "NET", Enumerable.Range(5, 95).Select(major => $"{major}_0").ToArray())
                .Concat(UpTo("3_1", "NETCOREAPP", NetCoreApp)).Except(new[] { "NETCOREAPP3_1" }).Append("NET").Append("NETCOREAPP"),
            "NETCOREAPP" => UpTo(version, name, NetCoreApp).Append(name),
            "NETSTANDARD" => UpTo(version, name, NetStandard).Append(name),
            _ => Array.Empty<string>(),
        };
        return platform.Success ? symbols.Append(platform.Value) : symbols;
    }

    private static IEnumerable<string> UpTo(string version, string name, string[] versions) => versions
        .Take(Array.IndexOf(versions, version) + 1)
        .Select(v => $"{name}{v}_OR_GREATER")
        .Append(name + version);
}
