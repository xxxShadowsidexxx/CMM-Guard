using System.IO;
using CMMGuard.Core;
using Microsoft.Win32;

namespace CMMGuard.Windows;

internal sealed record GameInstall(string Path, string Source)
{
    public override string ToString() => $"{Path}  ({Source})";
}

/// <summary>
/// Finds installed copies of GTA5.exe by reading launcher records only: the running process,
/// Rockstar/uninstall registry keys, Steam library manifests, Epic manifests and default folders.
/// Nothing is written and no network access is used.
/// </summary>
internal static class GameLocator
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static IReadOnlyList<GameInstall> Find(Action<string>? log = null)
    {
        var found = new List<GameInstall>();
        void Add(string? path, string source)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            try
            {
                var full = System.IO.Path.GetFullPath(path.Trim().Trim('"'));
                if (string.Equals(System.IO.Path.GetFileName(full), GameDiscovery.Executable, StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(full) && !found.Any(f => string.Equals(f.Path, full, StringComparison.OrdinalIgnoreCase)))
                    found.Add(new(full, source));
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
            {
            }
        }

        void Try(string source, Action action)
        {
            var before = found.Count;
            try { action(); }
            catch (Exception ex) { log?.Invoke($"{source}: lookup skipped ({ex.Message})"); return; }
            log?.Invoke(found.Count > before ? $"{source}: found {found.Count - before}." : $"{source}: nothing found.");
        }

        Try("Running GTA5.exe", () => Add(WindowsGame.RunningImagePath(), "running"));
        Try("Rockstar registry", () =>
        {
            foreach (var value in RegistryStrings(@"SOFTWARE\Rockstar Games\Grand Theft Auto V", name =>
                         name.StartsWith("InstallFolder", StringComparison.OrdinalIgnoreCase)))
                Add(Combine(value), "Rockstar");
        });
        Try("Installed programs", () =>
        {
            foreach (var (root, view) in Hives())
            {
                using var baseKey = RegistryKey.OpenBaseKey(root, view);
                using var uninstall = baseKey.OpenSubKey(UninstallKey);
                foreach (var name in uninstall?.GetSubKeyNames() ?? [])
                {
                    using var entry = uninstall!.OpenSubKey(name);
                    if (entry?.GetValue("DisplayName") is string display &&
                        display.StartsWith("Grand Theft Auto V", StringComparison.OrdinalIgnoreCase))
                        Add(Combine(entry.GetValue("InstallLocation") as string), "installed programs");
                }
            }
        });
        Try("Steam", () =>
        {
            foreach (var library in SteamLibraries())
            {
                var steamapps = System.IO.Path.Combine(library, "steamapps");
                var manifest = System.IO.Path.Combine(steamapps, $"appmanifest_{GameDiscovery.SteamAppId}.acf");
                var folder = File.Exists(manifest)
                    ? GameDiscovery.SteamInstallDir(File.ReadAllText(manifest)) ?? GameDiscovery.DefaultSteamFolder
                    : GameDiscovery.DefaultSteamFolder;
                Add(System.IO.Path.Combine(steamapps, "common", folder, GameDiscovery.Executable), "Steam");
            }
        });
        Try("Epic Games", () =>
        {
            var manifests = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic", "EpicGamesLauncher", "Data", "Manifests");
            if (!Directory.Exists(manifests))
                return;
            foreach (var item in Directory.EnumerateFiles(manifests, "*.item"))
                Add(GameDiscovery.EpicExecutable(File.ReadAllText(item)), "Epic Games");
        });
        Try("Default folders", () =>
        {
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                var root = drive.RootDirectory.FullName;
                foreach (var relative in new[]
                         {
                             @"Program Files\Rockstar Games\Grand Theft Auto V",
                             @"Program Files\Epic Games\GTAV",
                             @"Program Files (x86)\Steam\steamapps\common\Grand Theft Auto V",
                             @"SteamLibrary\steamapps\common\Grand Theft Auto V",
                             @"Games\Grand Theft Auto V"
                         })
                    Add(System.IO.Path.Combine(root, relative, GameDiscovery.Executable), "default folder");
            }
        });
        return found;
    }

    private static string? Combine(string? folder) =>
        string.IsNullOrWhiteSpace(folder) ? null : System.IO.Path.Combine(folder.Trim().Trim('"'), GameDiscovery.Executable);

    private static IEnumerable<string> SteamLibraries()
    {
        var roots = new List<string>();
        using (var user = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
            if (user?.GetValue("SteamPath") is string path)
                roots.Add(path.Replace('/', '\\'));
        roots.AddRange(RegistryStrings(@"SOFTWARE\Valve\Steam", name => name.Equals("InstallPath", StringComparison.OrdinalIgnoreCase)));

        var libraries = new List<string>();
        foreach (var root in roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            libraries.Add(root);
            var vdf = System.IO.Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                libraries.AddRange(GameDiscovery.SteamLibraries(File.ReadAllText(vdf)));
        }
        return libraries.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> RegistryStrings(string subKey, Func<string, bool> accept)
    {
        var values = new List<string>();
        foreach (var (root, view) in Hives())
        {
            using var baseKey = RegistryKey.OpenBaseKey(root, view);
            using var key = baseKey.OpenSubKey(subKey);
            if (key is null)
                continue;
            foreach (var name in key.GetValueNames().Where(accept))
                if (key.GetValue(name) is string value && !values.Contains(value, StringComparer.OrdinalIgnoreCase))
                    values.Add(value);
        }
        return values;
    }

    private static IEnumerable<(RegistryHive, RegistryView)> Hives() =>
    [
        (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32),
        (RegistryHive.CurrentUser, RegistryView.Registry64)
    ];
}
