using System.Text.Json;
using System.Text.RegularExpressions;

namespace CMMGuard.Core;

/// <summary>Pure parsers for launcher files, kept here so they can be unit-tested without Windows.</summary>
public static partial class GameDiscovery
{
    public const string SteamAppId = "271590";
    public const string DefaultSteamFolder = "Grand Theft Auto V";
    public const string Executable = "GTA5.exe";

    /// <summary>Library roots listed in Steam's steamapps\libraryfolders.vdf (old and new formats).</summary>
    public static IReadOnlyList<string> SteamLibraries(string vdf)
    {
        var result = new List<string>();
        foreach (Match match in LibraryPath().Matches(vdf))
        {
            var path = Unescape(match.Groups["path"].Value);
            if (Path.IsPathFullyQualified(path) && !result.Contains(path, StringComparer.OrdinalIgnoreCase))
                result.Add(path);
        }
        return result;
    }

    /// <summary>The "installdir" of a Steam appmanifest_*.acf, or null if absent.</summary>
    public static string? SteamInstallDir(string acf)
    {
        var match = InstallDir().Match(acf);
        if (!match.Success)
            return null;
        var dir = Unescape(match.Groups["dir"].Value);
        return dir is "" or "." or ".." || dir.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? null : dir;
    }

    /// <summary>GTA5.exe path from an Epic Games Launcher manifest (*.item), or null if it is another game.</summary>
    public static string? EpicExecutable(string item)
    {
        try
        {
            using var document = JsonDocument.Parse(item);
            var root = document.RootElement;
            var location = Text(root, "InstallLocation");
            var launch = Text(root, "LaunchExecutable") ?? "";
            var name = Text(root, "DisplayName") ?? "";
            if (location is null || !Path.IsPathFullyQualified(location))
                return null;
            if (string.Equals(Path.GetFileName(launch), Executable, StringComparison.OrdinalIgnoreCase))
                return Path.Combine(location, launch);
            return name.StartsWith(DefaultSteamFolder, StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(location, Executable)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Unescape(string value) => value.Replace(@"\\", @"\");

    // "path" "D:\\SteamLibrary" (new format) or "1" "D:\\SteamLibrary" (old format).
    [GeneratedRegex("""^\s*"(?:path|\d+)"\s+"(?<path>(?:[^"\\]|\\.)+)"\s*$""", RegexOptions.Multiline)]
    private static partial Regex LibraryPath();

    [GeneratedRegex("""^\s*"installdir"\s+"(?<dir>(?:[^"\\]|\\.)*)"\s*$""", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex InstallDir();
}
