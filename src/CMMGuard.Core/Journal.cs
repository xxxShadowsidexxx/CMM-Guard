using System.Text.Json;

namespace CMMGuard.Core;

public enum Step { Planned, Attempting, Disabled, Restored }
public sealed record Entry(Guid Id, string Name, bool WasEnabled, Step Step);
public sealed record Journal(Guid Id, DateTimeOffset CreatedUtc, Entry[] Entries);

public interface IJournal
{
    Journal? Load();
    void Save(Journal value);
    void Delete();
}

public sealed class FileJournal(string path) : IJournal
{
    public Journal? Load()
    {
        try
        {
            using var stream = File.OpenRead(path);
            var value = JsonSerializer.Deserialize<Journal>(stream);
            if (value is null || value.Id == Guid.Empty || value.CreatedUtc == default ||
                value.Entries is not { Length: > 0 } ||
                value.Entries.Any(e => e is null || e.Id == Guid.Empty || !e.WasEnabled || !Enum.IsDefined(e.Step)) ||
                value.Entries.Select(e => e.Id).Distinct().Count() != value.Entries.Length)
                throw new InvalidDataException("Invalid recovery journal. Use Windows manual recovery.");
            return value;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Unreadable recovery journal. Use Windows manual recovery.", ex);
        }
    }

    public void Save(Journal value) => AtomicJson.Write(path, value);
    public void Delete() => File.Delete(path);
}

public static class AtomicJson
{
    public static void Write<T>(string path, T value)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
