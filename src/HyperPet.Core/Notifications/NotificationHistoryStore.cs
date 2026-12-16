using System.Text.Json;

namespace HyperPet.Core.Notifications;

/// <summary>
/// Keeps notification history on disk so it survives a restart. Entries older
/// than <see cref="NotificationInbox.HistoryRetention"/> are dropped on load.
/// Writes go to a temporary file first and then replace the saved file, so a
/// failed write leaves the previous history in place.
/// </summary>
public sealed class NotificationHistoryStore
{
    public const string FileName = "notification-history.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private readonly string _directory;
    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private IReadOnlyList<NotificationHistoryEntry>? _next;
    private bool _writing;
    private Task _writer = Task.CompletedTask;

    public NotificationHistoryStore(string directory, TimeProvider? timeProvider = null)
    {
        _directory = directory;
        _path = Path.Combine(directory, FileName);
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Raised on the writer thread when a save fails.</summary>
    public event Action<Exception>? SaveFailed;

    public IReadOnlyList<NotificationHistoryEntry> Load()
    {
        if (!File.Exists(_path)) return Array.Empty<NotificationHistoryEntry>();
        List<NotificationHistoryEntry>? entries;
        try
        {
            using var stream = File.OpenRead(_path);
            entries = JsonSerializer.Deserialize<List<NotificationHistoryEntry>>(stream, JsonOptions);
        }
        catch (JsonException)
        {
            // Keep the unreadable file for inspection instead of overwriting it.
            File.Move(_path, $"{_path}.corrupt-{_time.GetUtcNow():yyyyMMddHHmmssfffffff}-{Guid.NewGuid():N}");
            return Array.Empty<NotificationHistoryEntry>();
        }

        var cutoff = _time.GetUtcNow() - NotificationInbox.HistoryRetention;
        return (entries ?? new())
            .Where(entry => entry?.Alert is not null && entry.RecordedAt >= cutoff)
            .OrderByDescending(entry => entry.RecordedAt)
            .ToList();
    }

    /// <summary>Writes <paramref name="entries"/> now, on the calling thread.</summary>
    public void Save(IReadOnlyList<NotificationHistoryEntry> entries)
    {
        Flush();
        Write(entries);
    }

    /// <summary>Queues a background write. Only the latest queued snapshot is written.</summary>
    public void SaveLater(IReadOnlyList<NotificationHistoryEntry> entries)
    {
        lock (_gate)
        {
            _next = entries;
            if (_writing) return;
            _writing = true;
            _writer = Task.Run(Drain);
        }
    }

    /// <summary>Waits for queued writes to finish.</summary>
    public void Flush()
    {
        Task writer;
        lock (_gate) writer = _writer;
        writer.GetAwaiter().GetResult();
    }

    private void Drain()
    {
        while (true)
        {
            IReadOnlyList<NotificationHistoryEntry>? snapshot;
            lock (_gate)
            {
                snapshot = _next;
                _next = null;
                if (snapshot is null)
                {
                    _writing = false;
                    return;
                }
            }

            try { Write(snapshot); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                SaveFailed?.Invoke(exception);
            }
        }
    }

    private void Write(IReadOnlyList<NotificationHistoryEntry> entries)
    {
        Directory.CreateDirectory(_directory);
        string temporary = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, entries, JsonOptions);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(_path)) File.Replace(temporary, _path, null);
            else File.Move(temporary, _path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
