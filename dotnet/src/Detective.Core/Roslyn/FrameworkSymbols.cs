using System.Text.RegularExpressions;

namespace Detective.Core.Roslyn;

/// <summary>The preprocessor symbols the .NET SDK defines for a target framework, e.g. <c>NET8_0_OR_GREATER</c>.</summary>
internal static class FrameworkSymbols
{
    private static readonly string[] NetFramework = "20 30 35 40 45 451 452 46 461 462 47 471 472 48 481".Split(' ');
    private static readonly string[] NetCoreApp = "1_0 1_1 2_0 2_1 2_2 3_0 3_1".Split(' ');
    private static readonly string[] NetStandard = "1_0 1_1 1_2 1_3 1_4 1_5 1_6 2_0 2_1".Split(' ');
    private static readonly string[] Windows = "7_0 8_0 10_0_17763_0 10_0_18362_0 10_0_19041_0 10_0_20348_0 10_0_22000_0 10_0_22621_0 10_0_26100_0".Split(' ');
    private static readonly string[] OtherPlatforms = Enumerable.Range(100, 300).Select(v => $"{v / 10}_{v % 10}").ToArray();

    public static IEnumerable<string> Of(string framework)
    {
        // E.g. net48, netstandard2.0 or net8.0-windows10.0.19041.0
        var parts = Regex.Match(framework.Trim().ToUpperInvariant(), @"^([A-Z]+)(\d+)(?:\.(\d+))?(?:-([A-Z]+)([\d.]*))?").Groups;
        var (name, version) = (parts[1].Value, parts[3].Success ? $"{parts[2]}_{parts[3]}" : parts[2].Value);
        var (platform, platformVersion) = (parts[4].Value, parts[5].Value.Replace('.', '_'));

        var symbols = name switch
        {
            "NET" when !parts[3].Success => UpTo(version, "NET", NetFramework).Append("NETFRAMEWORK"),
            "NET" => UpTo(version, "NET", Enumerable.Range(5, 95).Select(major => $"{major}_0").ToArray())
                .Concat(UpTo("3_1", "NETCOREAPP", NetCoreApp)).Except(new[] { "NETCOREAPP3_1" }).Append("NET").Append("NETCOREAPP"),
            "NETCOREAPP" => UpTo(version, name, NetCoreApp).Append(name),
            "NETSTANDARD" => UpTo(version, name, NetStandard).Append(name),
            "" => Array.Empty<string>(),
            _ => new[] { name, name + version }, // E.g. uap10.0
        };
        if (platform.Length == 0) return symbols;

        // Without a version it is the oldest one of Windows, but the newest one of any other platform.
        var (versions, usual) = platform == "WINDOWS" ? (Windows, Windows[0]) : (OtherPlatforms, OtherPlatforms[^1]);
        return symbols.Append(platform).Concat(UpTo(platformVersion.Length > 0 ? platformVersion : usual, platform, versions));
    }

    /// <summary>
    /// How well a library that is built for one framework fits a project for another one. NuGet prefers the same
    /// kind of framework in the newest version the project supports, then the newest .NET Standard it supports.
    /// </summary>
    public static (int Kind, int Version) Fit(string project, string library)
    {
        var symbols = Of(project).ToHashSet();
        var isStandard = library.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase) && !symbols.Contains("NETSTANDARD");
        if (isStandard) symbols.UnionWith(Of(NewestStandard(symbols)));

        // All but the exact version, e.g. without NET8_0.
        var needed = Of(library).Where(symbol => symbol.EndsWith("_OR_GREATER") || symbol.All(char.IsLetter)).ToList();
        return (needed.Count == 0 || !symbols.IsSupersetOf(needed) ? 0 : isStandard ? 1 : 2, needed.Count);
    }

    private static string NewestStandard(HashSet<string> symbols) =>
        symbols.Contains("NETCOREAPP3_0_OR_GREATER") ? "netstandard2.1"
        : symbols.Contains("NETCOREAPP2_0_OR_GREATER") || symbols.Contains("NET461_OR_GREATER") ? "netstandard2.0"
        : symbols.Contains("NETCOREAPP") ? "netstandard1.6"
        : symbols.Contains("NET46_OR_GREATER") ? "netstandard1.3"
        : symbols.Contains("NET451_OR_GREATER") ? "netstandard1.2"
        : symbols.Contains("NET45_OR_GREATER") ? "netstandard1.1"
        : symbols.Contains("NETFRAMEWORK") ? string.Empty
        : "netstandard2.0"; // Others, like those of Xamarin

    private static IEnumerable<string> UpTo(string version, string name, string[] versions) => versions
        .Take(Array.IndexOf(versions, version) + 1)
        .Select(v => $"{name}{v}_OR_GREATER")
        .Append(name + version);
}
