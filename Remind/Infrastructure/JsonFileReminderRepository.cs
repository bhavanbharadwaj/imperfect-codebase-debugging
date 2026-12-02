using System.Text.Json;
using System.Text.Json.Serialization;
using Remind.Domain;

namespace Remind.Infrastructure;

public sealed class StorageOptions
{
    // JSON file that holds the reminders. Empty means memory only, and data is lost on restart.
    public string? Path { get; set; }
}

// In-memory repository that saves every change to one JSON file and loads it on start.
// One process only: two instances on the same file would overwrite each other.
public sealed class JsonFileReminderRepository : InMemoryReminderRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _path;

    public JsonFileReminderRepository(string path)
    {
        _path = path;
        Seed(Load());
    }

    private List<Reminder> Load()
    {
        if (!File.Exists(_path))
        {
            return new List<Reminder>();
        }

        List<Reminder>? saved;
        try
        {
            using var stream = File.OpenRead(_path);
            saved = JsonSerializer.Deserialize<List<Reminder>>(stream, JsonOptions);
        }
        catch (JsonException ex)
        {
            // Stop instead of starting empty. The next save would overwrite the file and lose the data.
            throw new InvalidOperationException(
                $"Reminder file '{_path}' cannot be read. Fix or remove it. The file was not changed.", ex);
        }

        saved ??= new List<Reminder>();

        foreach (var reminder in saved.Where(r => r.Status == ReminderStatus.Sending))
        {
            // The app stopped while this was being sent, so we don't know if it arrived.
            // We send it again (at-least-once): a missed reminder is worse than a duplicate.
            reminder.Status = ReminderStatus.Pending;
        }

        return saved;
    }

    protected override void OnChanged(IReadOnlyCollection<Reminder> all)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Write a temp file, then replace the real file in one step.
        // A crash while writing leaves the old file intact, not a half-written one.
        var temp = _path + ".tmp";
        using (var stream = File.Create(temp))
        {
            JsonSerializer.Serialize(stream, all, JsonOptions);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, _path, overwrite: true);
    }
}
