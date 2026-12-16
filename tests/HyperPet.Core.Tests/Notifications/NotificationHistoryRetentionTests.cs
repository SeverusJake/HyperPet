using HyperPet.Core.Notifications;
using HyperPet.Core.Pet;

namespace HyperPet.Core.Tests.Notifications;

public sealed class NotificationHistoryRetentionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "HyperPet.HistoryStore", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Inbox_DropsHistoryOlderThanRetention()
    {
        var time = new Clock();
        var inbox = new NotificationInbox(timeProvider: time);
        inbox.Enqueue(Alert("old"));
        time.Now += TimeSpan.FromHours(23);
        inbox.Enqueue(Alert("recent"));

        time.Now += TimeSpan.FromHours(2);
        Assert.True(inbox.PruneExpiredHistory());

        Assert.Equal(new[] { "recent" }, inbox.History.Select(entry => entry.Alert.Title));
    }

    [Fact]
    public void Inbox_RaisesHistoryChanged_OnlyWhenHistoryChanges()
    {
        var inbox = new NotificationInbox(timeProvider: new Clock());
        int changes = 0;
        inbox.HistoryChanged += (_, _) => changes++;

        inbox.Enqueue(Alert("recorded"));
        inbox.Enqueue(Alert("replay"), recordHistory: false);
        inbox.Advance();
        Assert.Equal(1, changes);

        inbox.RedactContent();
        Assert.Equal(2, changes);
        inbox.ClearHistory();
        Assert.Equal(3, changes);
    }

    [Fact]
    public void Inbox_RestoreHistory_KeepsNewestFirstAndSkipsExpired()
    {
        var time = new Clock();
        var inbox = new NotificationInbox(timeProvider: time);
        inbox.RestoreHistory(new[]
        {
            Entry("older", time.Now.AddHours(-3)),
            Entry("expired", time.Now.AddDays(-2)),
            Entry("newer", time.Now.AddHours(-1)),
        });

        Assert.Equal(new[] { "newer", "older" }, inbox.History.Select(entry => entry.Alert.Title));
        Assert.Null(inbox.Current);
    }

    [Fact]
    public void Store_RoundTripsEntries_AndDropsExpiredOnLoad()
    {
        var time = new Clock();
        var store = new NotificationHistoryStore(_directory, time);
        var fresh = Entry("fresh", time.Now.AddHours(-2));
        store.Save(new[] { fresh, Entry("expired", time.Now.AddDays(-3)) });

        var loaded = new NotificationHistoryStore(_directory, time).Load();

        var entry = Assert.Single(loaded);
        Assert.Equal(fresh.Id, entry.Id);
        Assert.Equal(fresh.Alert, entry.Alert);
        Assert.Equal(fresh.RecordedAt, entry.RecordedAt);
    }

    [Fact]
    public void Store_SaveLater_WritesLatestSnapshot()
    {
        var time = new Clock();
        var store = new NotificationHistoryStore(_directory, time);
        store.SaveLater(new[] { Entry("first", time.Now) });
        store.SaveLater(new[] { Entry("second", time.Now), Entry("first", time.Now) });
        store.Flush();

        Assert.Equal(new[] { "second", "first" }, store.Load().Select(entry => entry.Alert.Title));
    }

    [Fact]
    public void Store_CorruptFile_LoadsEmptyAndKeepsCopy()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, NotificationHistoryStore.FileName), "{ not json");

        Assert.Empty(new NotificationHistoryStore(_directory, new Clock()).Load());
        Assert.Single(Directory.GetFiles(_directory, NotificationHistoryStore.FileName + ".corrupt-*"));
    }

    [Fact]
    public void Store_MissingFile_LoadsEmpty()
    {
        Assert.Empty(new NotificationHistoryStore(_directory, new Clock()).Load());
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private static NotificationHistoryEntry Entry(string title, DateTimeOffset recordedAt) =>
        new(Guid.NewGuid(), Alert(title), recordedAt);

    private static PetAlert Alert(string title) => new(
        "Zalo", title, $"Body for {title}",
        DateTimeOffset.Parse("2026-12-16T10:00:00+07:00"), "Zalo", NotificationSource.Windows);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.Parse("2026-12-16T09:00:00+07:00");
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
