using HyperPet.Core.Notifications;
using HyperPet.Core.Pets;
using HyperPet.Core.Settings;

namespace HyperPet.Core.Tests.Settings;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly List<string> _tempDirectories = [];

    [Theory]
    [InlineData(30, 4, 2, 1)]   // old defaults move to the faster new defaults
    [InlineData(60, 3, 60, 3)]  // values the user picked are kept
    public async Task LoadAsync_OldSettingsFile_MovesOnlyOldDefaultIntervals(int windows, int inApp, int expectedWindows, int expectedInApp)
    {
        var directory = CreateTempDirectory();
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "settings.json"),
            $"{{\"WindowsNotificationPollIntervalSeconds\": {windows}, \"InAppNotificationPollIntervalSeconds\": {inApp}}}");

        var settings = await new SettingsStore(directory).LoadAsync();
        Assert.Equal(expectedWindows, settings.WindowsNotificationPollIntervalSeconds);
        Assert.Equal(expectedInApp, settings.InAppNotificationPollIntervalSeconds);

        // Migrated once: a later 30 chosen by the user is not changed again.
        settings.WindowsNotificationPollIntervalSeconds = 30;
        await new SettingsStore(directory).SaveAsync(settings);
        Assert.Equal(30, (await new SettingsStore(directory).LoadAsync()).WindowsNotificationPollIntervalSeconds);
    }

    [Fact]
    public async Task LoadAsync_WhenFileMissing_ReturnsDefaultsAndCreatesFile()
    {
        var directory = CreateTempDirectory();
        var store = new SettingsStore(directory);

        var settings = await store.LoadAsync();

        Assert.Equal("miku-kimono", settings.SelectedPet);
        Assert.Equal(PetBehaviorMode.Calm, settings.PetBehaviorMode);
        Assert.Equal(8, settings.AlertDurationSeconds);
        Assert.False(settings.AlertsPaused);
        Assert.True(settings.ShowFullNotificationContent);
        Assert.True(settings.StartWithWindows);
        Assert.True(settings.RememberPetPosition);
        Assert.Equal(string.Empty, settings.PreferredMonitorId);
        Assert.True(settings.ReactToWindowsNotifications);
        Assert.True(settings.ReactToInAppNotifications);
        Assert.Equal(2, settings.WindowsNotificationPollIntervalSeconds);
        Assert.Equal(1, settings.InAppNotificationPollIntervalSeconds);
        Assert.True(settings.OpenAppOnBubbleClick);
        Assert.False(settings.AutoUpdate);
        Assert.Equal(2, settings.RunningSpeed);
        Assert.False(settings.QuietHoursEnabled);
        Assert.Equal("22:00", settings.QuietHoursStart);
        Assert.Equal("07:00", settings.QuietHoursEnd);
        Assert.Equal(3, settings.MessagingApps.Count);
        Assert.Contains(settings.MessagingApps, app => app.DisplayName == "Discord");
        Assert.Contains(settings.MessagingApps, app => app.DisplayName == "Zalo");
        Assert.Contains(settings.MessagingApps, app => app.DisplayName == "Messenger");
        Assert.True(File.Exists(Path.Combine(directory, "settings.json")));
    }

    [Fact]
    public async Task SaveAsync_ThenLoadAsync_RoundTripsValues()
    {
        var directory = CreateTempDirectory();
        var store = new SettingsStore(directory);
        var expected = new HyperPetSettings
        {
            SelectedPet = "PixelCat",
            AlertDurationSeconds = 12,
            PetBehaviorMode = PetBehaviorMode.Desktop,
            AlertsPaused = true,
            ShowFullNotificationContent = false,
            StartWithWindows = false,
            RememberPetPosition = false,
            PreferredMonitorId = @"\\.\DISPLAY2",
            PetLeft = 140,
            PetTop = 220,
            ReactToWindowsNotifications = false,
            ReactToInAppNotifications = false,
            WindowsNotificationPollIntervalSeconds = 15,
            InAppNotificationPollIntervalSeconds = 5,
            OpenAppOnBubbleClick = true,
            AutoUpdate = true,
            RunningSpeed = 7,
            QuietHoursEnabled = true,
            QuietHoursStart = "23:30",
            QuietHoursEnd = "06:15",
            MessagingApps = new List<MessagingAppRule>
            {
                new("Telegram", new[] { "Telegram" }),
                new("Slack", new[] { "Slack" }, enabled: false)
            }
        };

        await store.SaveAsync(expected);
        var actual = await store.LoadAsync();

        Assert.Equal(expected.SelectedPet, actual.SelectedPet);
        Assert.Equal(expected.AlertDurationSeconds, actual.AlertDurationSeconds);
        Assert.Equal(expected.PetBehaviorMode, actual.PetBehaviorMode);
        Assert.Equal(expected.AlertsPaused, actual.AlertsPaused);
        Assert.Equal(expected.ShowFullNotificationContent, actual.ShowFullNotificationContent);
        Assert.Equal(expected.StartWithWindows, actual.StartWithWindows);
        Assert.False(actual.RememberPetPosition);
        Assert.Equal(@"\\.\DISPLAY2", actual.PreferredMonitorId);
        Assert.Equal(expected.PetLeft, actual.PetLeft);
        Assert.Equal(expected.PetTop, actual.PetTop);
        Assert.False(actual.ReactToWindowsNotifications);
        Assert.False(actual.ReactToInAppNotifications);
        Assert.Equal(15, actual.WindowsNotificationPollIntervalSeconds);
        Assert.Equal(5, actual.InAppNotificationPollIntervalSeconds);
        Assert.True(actual.OpenAppOnBubbleClick);
        Assert.True(actual.AutoUpdate);
        Assert.Equal(7, actual.RunningSpeed);
        Assert.True(actual.QuietHoursEnabled);
        Assert.Equal("23:30", actual.QuietHoursStart);
        Assert.Equal("06:15", actual.QuietHoursEnd);
        Assert.Equal(2, actual.MessagingApps.Count);
        Assert.Contains(actual.MessagingApps, app => app.DisplayName == "Telegram" && app.Enabled);
        Assert.Contains(actual.MessagingApps, app => app.DisplayName == "Slack" && !app.Enabled);
    }

    [Fact]
    public async Task LoadAsync_WhenStartupPreferencesMissing_EnablesBothByDefault()
    {
        var directory = CreateTempDirectory();
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "settings.json"), "{}");

        var settings = await new SettingsStore(directory).LoadAsync();

        Assert.True(settings.StartWithWindows);
        Assert.True(settings.RememberPetPosition);
    }

    [Fact]
    public async Task Save_ThenLoadAsync_PreservesDisabledStartupAndRememberPosition()
    {
        var store = new SettingsStore(CreateTempDirectory());
        store.Save(new HyperPetSettings
        {
            StartWithWindows = false,
            RememberPetPosition = false,
            PetLeft = -1200,
            PetTop = 250
        });

        var settings = await store.LoadAsync();

        Assert.False(settings.StartWithWindows);
        Assert.False(settings.RememberPetPosition);
        Assert.Equal(-1200, settings.PetLeft);
        Assert.Equal(250, settings.PetTop);
    }

    [Fact]
    public async Task SaveAsync_ThenLoadAsync_RoundTripsDesktopBehaviorMode()
    {
        var directory = CreateTempDirectory();
        var store = new SettingsStore(directory);
        var expected = new HyperPetSettings { PetBehaviorMode = PetBehaviorMode.Desktop };

        await store.SaveAsync(expected);
        var actual = await store.LoadAsync();

        Assert.Equal(PetBehaviorMode.Desktop, actual.PetBehaviorMode);
    }

    [Fact]
    public async Task LoadAsync_WhenJsonCorrupt_BacksUpFileAndReturnsDefaults()
    {
        var directory = CreateTempDirectory();
        Directory.CreateDirectory(directory);
        var settingsPath = Path.Combine(directory, "settings.json");
        await File.WriteAllTextAsync(settingsPath, "{ broken json");
        var store = new SettingsStore(directory);

        var settings = await store.LoadAsync();

        Assert.Equal("miku-kimono", settings.SelectedPet);
        Assert.Equal(PetBehaviorMode.Calm, settings.PetBehaviorMode);
        Assert.Equal(8, settings.AlertDurationSeconds);
        Assert.True(File.Exists(settingsPath));
        var savedSettings = await store.LoadAsync();
        Assert.Equal("miku-kimono", savedSettings.SelectedPet);
        Assert.Equal(PetBehaviorMode.Calm, savedSettings.PetBehaviorMode);
        Assert.Equal(8, savedSettings.AlertDurationSeconds);
        Assert.True(Directory.GetFiles(directory, "settings.json.corrupt-*").Length == 1);
    }

    [Fact]
    public async Task LoadAsync_WhenJsonCorruptRepeatedly_CreatesUniqueBackups()
    {
        var directory = CreateTempDirectory();
        Directory.CreateDirectory(directory);
        var settingsPath = Path.Combine(directory, "settings.json");
        var store = new SettingsStore(directory);

        await File.WriteAllTextAsync(settingsPath, "{ broken json");
        await store.LoadAsync();

        await File.WriteAllTextAsync(settingsPath, "{ broken json again");
        await store.LoadAsync();

        Assert.Equal(2, Directory.GetFiles(directory, "settings.json.corrupt-*").Length);
    }

    [Fact]
    public async Task LoadAsync_WhenPetBehaviorModeIsInvalidNumericValue_ReturnsCalm()
    {
        var directory = CreateTempDirectory();
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "settings.json"), """
        {
          "SelectedPet": "miku-kimono",
          "PetBehaviorMode": 999,
          "AlertDurationSeconds": 8
        }
        """);
        var store = new SettingsStore(directory);

        var settings = await store.LoadAsync();

        Assert.Equal(PetBehaviorMode.Calm, settings.PetBehaviorMode);
    }

    [Theory]
    [InlineData("", 0, "miku-kimono", 1)]
    [InlineData("  ", 601, "miku-kimono", 600)]
    public async Task SaveAsync_WhenSettingsNeedSanitizing_SavesSanitizedCopyWithoutMutatingOriginal(
        string selectedPet,
        int alertDurationSeconds,
        string expectedSelectedPet,
        int expectedAlertDurationSeconds)
    {
        var directory = CreateTempDirectory();
        var store = new SettingsStore(directory);
        var settings = new HyperPetSettings
        {
            SelectedPet = selectedPet,
            AlertDurationSeconds = alertDurationSeconds
        };

        await store.SaveAsync(settings);
        var actual = await store.LoadAsync();

        Assert.Equal(expectedSelectedPet, actual.SelectedPet);
        Assert.Equal(expectedAlertDurationSeconds, actual.AlertDurationSeconds);
        Assert.Equal(selectedPet, settings.SelectedPet);
        Assert.Equal(alertDurationSeconds, settings.AlertDurationSeconds);
    }

    public void Dispose()
    {
        foreach (var directory in _tempDirectories)
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "HyperPet.Tests", Guid.NewGuid().ToString("N"));
        _tempDirectories.Add(directory);
        return directory;
    }
}
