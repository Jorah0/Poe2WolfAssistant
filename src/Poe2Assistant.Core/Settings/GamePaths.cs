using System.Text.RegularExpressions;

namespace Poe2Assistant.Core.Settings;

/// <summary>Where PoE2 is usually installed: every Steam library, then the standalone client.</summary>
public static partial class GamePaths
{
    [GeneratedRegex(@"""path""\s+""([^""]+)""")]
    private static partial Regex VdfPath();

    public static IEnumerable<string> Candidates(string? steamPath, string? libraryFoldersVdf)
    {
        var libs = new List<string>();
        if (!string.IsNullOrWhiteSpace(steamPath)) libs.Add(steamPath.Replace('/', '\\'));
        if (libraryFoldersVdf is not null)
            libs.AddRange(VdfPath().Matches(libraryFoldersVdf).Select(m => m.Groups[1].Value.Replace(@"\\", @"\")));
        return libs.Select(l => l.TrimEnd('\\') + @"\steamapps\common\Path of Exile 2")
            .Append(@"C:\Program Files (x86)\Grinding Gear Games\Path of Exile 2")
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }
}
