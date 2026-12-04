using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using CMMGuard.Core;

namespace CMMGuard.Windows;

internal sealed record Settings(bool Ctrl, bool Alt, bool Shift, string Key, string GamePath)
{
    public static Settings Default { get; } = new(true, true, false, "F10", "");
}

internal sealed class LocalStorage : IDisposable
{
    private readonly FileStream instance;
    private readonly string directory;

    public LocalStorage()
    {
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(administrators))
            throw new UnauthorizedAccessException("Start CMM Guard as administrator and approve the Windows UAC prompt.");

        directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CMMGuard");
        var info = new DirectoryInfo(directory);
        var desired = new DirectorySecurity();
        desired.SetAccessRuleProtection(true, false);
        desired.SetOwner(administrators);
        foreach (var sid in new[] { administrators, system })
        {
            desired.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                AccessControlType.Allow));
        }

        if (!info.Exists)
            info.Create(desired);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException("CMM Guard data directory is a reparse point.");
        var actual = info.GetAccessControl();
        var rules = actual.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
        if (!administrators.Equals(actual.GetOwner(typeof(SecurityIdentifier))) || !actual.AreAccessRulesProtected ||
            rules.Length != 2 || new[] { administrators, system }.Any(sid => !rules.Any(rule =>
                sid.Equals(rule.IdentityReference) && rule.AccessControlType == AccessControlType.Allow &&
                rule.FileSystemRights == FileSystemRights.FullControl &&
                rule.InheritanceFlags == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit) &&
                rule.PropagationFlags == PropagationFlags.None)))
            throw new UnauthorizedAccessException("CMM Guard data directory has unexpected Windows permissions.");

        if (info.EnumerateFileSystemInfos().Any(child => (child.Attributes & FileAttributes.ReparsePoint) != 0))
            throw new UnauthorizedAccessException("CMM Guard data directory contains a reparse point.");

        instance = new FileStream(PathFor("instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public string PathFor(string file) => Path.Combine(directory, file);
    public Settings ReadSettings()
    {
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(PathFor("settings.json"))) ?? Settings.Default;
        }
        catch (FileNotFoundException)
        {
            return Settings.Default;
        }
    }

    public void Save(Settings settings) => AtomicJson.Write(PathFor("settings.json"), settings);

    public void Log(Report report)
    {
        File.AppendAllText(PathFor("operations.jsonl"), JsonSerializer.Serialize(new
        {
            Utc = DateTimeOffset.UtcNow,
            State = report.Status.ToString(),
            report.Message
        }) + Environment.NewLine);
    }

    public void Dispose() => instance.Dispose();
}
