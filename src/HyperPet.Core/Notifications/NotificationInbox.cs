using HyperPet.Core.Pet;

namespace HyperPet.Core.Notifications;

public sealed class NotificationInbox
{
    /// <summary>History older than this is dropped, also across restarts.</summary>
    public static readonly TimeSpan HistoryRetention = TimeSpan.FromDays(1);

    private readonly int _pendingLimit;
    private readonly int _historyLimit;
    private readonly TimeProvider _time;
    // Newest-first display: the latest alert is always Current. Displaced
    // alerts wait here, oldest first, and are revisited newest first.
    private readonly List<PetAlert> _pending = new();
    private readonly List<NotificationHistoryEntry> _history = new();

    public NotificationInbox(int pendingLimit = 100, int historyLimit = 500, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pendingLimit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(historyLimit);
        _pendingLimit = pendingLimit;
        _historyLimit = historyLimit;
        _time = timeProvider ?? TimeProvider.System;
        History = _history.AsReadOnly();
    }

    public PetAlert? Current { get; private set; }
    public int PendingCount => _pending.Count;
    public IReadOnlyList<NotificationHistoryEntry> History { get; }
    public event EventHandler? Changed;
    /// <summary>Raised when <see cref="History"/> changes (for saving it).</summary>
    public event EventHandler? HistoryChanged;

    /// <summary>Makes <paramref name="alert"/> current. The alert it displaces
    /// waits behind it; when the wait list is full its oldest entry is dropped.</summary>
    public void Enqueue(PetAlert alert, bool recordHistory = true)
    {
        ArgumentNullException.ThrowIfNull(alert);

        if (recordHistory)
        {
            var now = _time.GetUtcNow();
            _history.Insert(0, new NotificationHistoryEntry(Guid.NewGuid(), alert, now));
            TrimHistory(now);
        }

        if (Current is { } displaced)
        {
            if (_pending.Count == _pendingLimit)
            {
                _pending.RemoveAt(0);
            }

            _pending.Add(displaced);
        }

        Current = alert;
        Changed?.Invoke(this, EventArgs.Empty);
        if (recordHistory) HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Replaces history with saved entries, newest first, skipping expired ones.</summary>
    public void RestoreHistory(IEnumerable<NotificationHistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _history.Clear();
        _history.AddRange(entries.Where(entry => entry?.Alert is not null).OrderByDescending(entry => entry.RecordedAt));
        TrimHistory(_time.GetUtcNow());
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Drops entries past <see cref="HistoryRetention"/>. Returns whether any were removed.</summary>
    public bool PruneExpiredHistory()
    {
        if (!TrimHistory(_time.GetUtcNow())) return false;
        Changed?.Invoke(this, EventArgs.Empty);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private bool TrimHistory(DateTimeOffset now)
    {
        var cutoff = now - HistoryRetention;
        int removed = _history.RemoveAll(entry => entry.RecordedAt < cutoff);
        if (_history.Count > _historyLimit)
        {
            removed += _history.Count - _historyLimit;
            _history.RemoveRange(_historyLimit, _history.Count - _historyLimit);
        }
        return removed > 0;
    }

    /// <summary>Drops the current alert and returns the newest waiting one, or null.</summary>
    public PetAlert? Advance()
    {
        if (Current is null && _pending.Count == 0)
        {
            return null;
        }

        Current = TakeNewestPending();
        Changed?.Invoke(this, EventArgs.Empty);
        return Current;
    }

    public void Clear()
    {
        if (Current is null && _pending.Count == 0)
        {
            return;
        }

        Current = null;
        _pending.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ClearHistory()
    {
        if (_history.Count == 0)
        {
            return;
        }

        _history.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RemoveSource(NotificationSource source)
    {
        bool changed = _pending.RemoveAll(alert => alert.Source == source) > 0 || Current?.Source == source;
        if (Current?.Source == source) Current = TakeNewestPending();
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    public void RedactContent()
    {
        var changed = false;
        var historyChanged = false;
        if (Current is { } current)
        {
            Current = Redact(current);
            changed |= !ReferenceEquals(Current, current);
        }

        for (var i = 0; i < _pending.Count; i++)
        {
            var redacted = Redact(_pending[i]);
            changed |= !ReferenceEquals(redacted, _pending[i]);
            _pending[i] = redacted;
        }

        for (var i = 0; i < _history.Count; i++)
        {
            var entry = _history[i];
            var redacted = Redact(entry.Alert);
            if (!ReferenceEquals(redacted, entry.Alert))
            {
                _history[i] = entry with { Alert = redacted };
                changed = true;
                historyChanged = true;
            }
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        if (historyChanged)
        {
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private PetAlert? TakeNewestPending()
    {
        if (_pending.Count == 0)
        {
            return null;
        }

        var next = _pending[^1];
        _pending.RemoveAt(_pending.Count - 1);
        return next;
    }

    private static PetAlert Redact(PetAlert alert) =>
        alert.Title == "Notification" && alert.Body == string.Empty
            ? alert
            : alert with { Title = "Notification", Body = string.Empty };
}
