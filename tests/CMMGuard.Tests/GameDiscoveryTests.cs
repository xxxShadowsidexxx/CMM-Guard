using CMMGuard.Core;

namespace CMMGuard.Tests;

public sealed class GameDiscoveryTests
{
    [Fact]
    public void SteamLibrariesReadsNewAndOldFormatsAndIgnoresAppEntries()
    {
        const string modern = """
            "libraryfolders"
            {
                "0"
                {
                    "path"      "C:\\Program Files (x86)\\Steam"
                    "label"     ""
                    "contentid" "123456789"
                    "apps"
                    {
                        "228980"    "123456"
                    }
                }
                "1"
                {
                    "path"      "D:\\SteamLibrary"
                    "apps"
                    {
                        "271590"    "95000000000"
                    }
                }
            }
            """;
        Assert.Equal([@"C:\Program Files (x86)\Steam", @"D:\SteamLibrary"], GameDiscovery.SteamLibraries(modern));

        const string legacy = """
            "LibraryFolders"
            {
                "TimeNextStatsReport"   "1700000000"
                "ContentStatsID"        "-1"
                "1"     "E:\\Games\\Steam"
            }
            """;
        Assert.Equal([@"E:\Games\Steam"], GameDiscovery.SteamLibraries(legacy));
        Assert.Empty(GameDiscovery.SteamLibraries("not a vdf"));
    }

    [Fact]
    public void SteamInstallDirIsReadAndRejectsTraversal()
    {
        Assert.Equal("Grand Theft Auto V", GameDiscovery.SteamInstallDir("""
            "AppState"
            {
                "appid"      "271590"
                "installdir" "Grand Theft Auto V"
            }
            """));
        Assert.Null(GameDiscovery.SteamInstallDir("\"appid\" \"271590\""));
        Assert.Null(GameDiscovery.SteamInstallDir("\"installdir\" \"..\\\\..\\\\Windows\""));
    }

    [Fact]
    public void EpicManifestMatchesOnlyGta()
    {
        Assert.Equal(@"C:\Program Files\Epic Games\GTAV\GTA5.exe", GameDiscovery.EpicExecutable("""
            {"DisplayName":"Grand Theft Auto V","InstallLocation":"C:\\Program Files\\Epic Games\\GTAV","LaunchExecutable":"PlayGTAV.exe"}
            """));
        Assert.Equal(@"D:\Epic\GTAV\GTA5.exe", GameDiscovery.EpicExecutable("""
            {"DisplayName":"GTA","InstallLocation":"D:\\Epic\\GTAV","LaunchExecutable":"GTA5.exe"}
            """));
        Assert.Null(GameDiscovery.EpicExecutable("""
            {"DisplayName":"Fortnite","InstallLocation":"C:\\Epic\\Fortnite","LaunchExecutable":"FortniteLauncher.exe"}
            """));
        Assert.Null(GameDiscovery.EpicExecutable("""{"DisplayName":"Grand Theft Auto V","InstallLocation":"relative"}"""));
        Assert.Null(GameDiscovery.EpicExecutable("{broken"));
    }
}
