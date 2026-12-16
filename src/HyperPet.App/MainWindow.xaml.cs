using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HyperPet.App.Pets.Roaming;
using HyperPet.App.Pets;
using HyperPet.Core.Notifications;
using HyperPet.Core.Settings;
using HyperPet.App.ViewModels;
using HyperPet.Core.Pet;
using HyperPet.Core.Pets;
using HyperPet.App.Views;
using HyperPet.App.Notifications;
using HyperPet.App.Update;
using HyperPet.Windows.Notifications;
using HyperPet.Windows.Startup;
using Velopack;

namespace HyperPet.App;

public partial class MainWindow : Window
{
    private readonly HyperPetSettings _settings;
    private readonly Action<bool> _applyStartupSetting;
    private readonly bool _canManageStartup;
    private readonly Action _saveSettings;
    private readonly Action _requestShutdown;
    private readonly Action<TimeSpan>? _setPollInterval;
    private readonly Action<TimeSpan>? _pollSoon;
    private readonly DebugNotificationSimulator? _debugSimulator;
    private readonly Action? _applyMonitoringSettings;
    private readonly UpdateService? _updateService;
    private IReadOnlyList<PetCatalogEntry> _petCatalog;
    private readonly Func<string, Task<SpritePet?>>? _petLoader;
    private readonly string _userPetsRoot;
    private readonly Func<Task<IReadOnlyList<PetCatalogEntry>>>? _rediscoverPets;
    private readonly DispatcherTimer _quietHoursTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _alertTimer = new();
    private readonly DispatcherTimer _calmTimer = new();
    private readonly DispatcherTimer _movementTimer = new();
    private readonly DispatcherTimer _debugOverlayTimer = new();
    private readonly DispatcherTimer _tuckAwayTimer = new();
    private readonly Random _random = new();
    private PetAnimator? _petAnimator;
    private SpritePet? _spritePet;
    private DesktopRoamController? _roamController;
    private SummonController? _summonController;
    private bool _summoned;
    private bool _summonWalking;   // true while walking to center (movement ticking)
    private bool _tuckingAway;     // true after Tuck Away requested, awaiting "failed" end
    private bool _shutdownRequested;
    private string _lastRoamAnimation = string.Empty;
    private IReadOnlyDictionary<string, int>? _originalStateFps;
    private IReadOnlyDictionary<string, PlayMode>? _originalStatePlayMode;
    private bool _movingRight = true;
    private bool _calmPressed;
    private System.Windows.Point _calmPressScreen;
    private double _calmPressLeft;
    private double _calmPressTop;
    private double _calmLastX;
    private const double CalmDragThreshold = 4;
    private readonly DispatcherTimer _calmJumpTimer = new();
    // Click-vs-hold timing: a quick press+release on the pet is a click (jump);
    // holding past CalmHoldThreshold enters drag mode (window follows cursor).
    private static readonly TimeSpan CalmHoldThreshold = TimeSpan.FromMilliseconds(100);
    private readonly DispatcherTimer _calmHoldTimer = new();
    private bool _calmHolding;
    // Hover lifecycle: enforce a 2s minimum of "waiting", and after the
    // mouse leaves, finish the current waiting cycle before going back to
    // idle (so the animation reads as a complete pose, not a snap-cut).
    private DateTime _hoverEnterUtc;
    private bool _hoverActive;
    private readonly DispatcherTimer _hoverExitTimer = new();
    private static readonly TimeSpan HoverMinimum = TimeSpan.FromSeconds(2);
    private bool _alertActive;
    private TimeSpan _debugPollInterval = TimeSpan.FromSeconds(30);
    private DateTime _debugNextPollUtc = DateTime.UtcNow;
    private int _debugLastPollCount;
    private int _debugTotalAlerts;
    private string _debugStatus = "starting";
    private bool _debugOverlayHidden;
    private bool _debugModeWasEnabled;

    public MainWindow(
        HyperPetSettings settings,
        Action<bool> applyStartupSetting,
        Action saveSettings,
        SpritePet? spritePet,
        IReadOnlyDictionary<string, int>? originalStateFps = null,
        IReadOnlyDictionary<string, PlayMode>? originalStatePlayMode = null,
        Action<TimeSpan>? setPollInterval = null,
        Action<TimeSpan>? pollSoon = null,
        DebugNotificationSimulator? debugSimulator = null,
        Action? applyMonitoringSettings = null,
        UpdateService? updateService = null,
        IReadOnlyList<PetCatalogEntry>? petCatalog = null,
        Func<string, Task<SpritePet?>>? petLoader = null,
        string? userPetsRoot = null,
        Func<Task<IReadOnlyList<PetCatalogEntry>>>? rediscoverPets = null,
        Action? requestShutdown = null,
        Func<IReadOnlyList<DesktopMonitor>>? monitorProvider = null, bool canManageStartup = true,
        Func<CancellationToken, Task>? scanInAppNow = null,
        NotificationHistoryStore? historyStore = null)
    {
        _settings = settings;
        _applyStartupSetting = applyStartupSetting;
        _canManageStartup = canManageStartup;
        _saveSettings = saveSettings;
        _requestShutdown = requestShutdown ?? (() => Application.Current.Shutdown());
        _monitorProvider = monitorProvider ?? DesktopMonitors.Enumerate;
        _appliedMonitorId = settings.PreferredMonitorId;
        _spritePet = spritePet;
        _originalStateFps = originalStateFps;
        _originalStatePlayMode = originalStatePlayMode;
        _setPollInterval = setPollInterval;
        _pollSoon = pollSoon;
        _debugSimulator = debugSimulator;
        _applyMonitoringSettings = applyMonitoringSettings;
        _updateService = updateService;
        _petCatalog = petCatalog ?? Array.Empty<PetCatalogEntry>();
        _petLoader = petLoader;
        _userPetsRoot = userPetsRoot ?? string.Empty;
        _rediscoverPets = rediscoverPets;
        _scanInAppNow = scanInAppNow;
        _historyStore = historyStore;

        InitializeComponent();
        InitializeNotificationWindow();

        PauseAlertsMenuItem.IsChecked = settings.AlertsPaused;
        VersionMenuItem.Header = AppVersion.DisplayString;


        _alertTimer.Tick += (_, _) => DismissAlert();
        _quietHoursTimer.Tick += (_, _) => { if (!CanShowAlerts() && _alertActive) DismissAlert(); };
        _notificationInbox.Changed += OnInboxChanged;
        OnInboxChanged(this, EventArgs.Empty);
        RestoreNotificationHistory();
        _tuckAwayTimer.Tick += (_, _) => FinishTuckAway();
        Closed += (_, _) =>
        {
            _closed = true;
            _debugTestCancellation?.Cancel();
            _settingsWindow?.Close();
            ++_petReloadGeneration;
            CloseNotificationWindow();
            StopMonitorTracking();
            _historyWindow?.Close();
            _notificationInbox.Changed -= OnInboxChanged;
            // Keep the saved history: stop saving before the in-memory copy is cleared.
            StopSavingNotificationHistory();
            _notificationInbox.Clear();
            _notificationInbox.ClearHistory();
            StopBehaviorTimers();
            StopInteractionTimers();
            _quietHoursTimer.Stop();
            _alertTimer.Stop();
            _debugOverlayTimer.Stop();
            _tuckAwayTimer.Stop();
            _petAnimator?.Stop();
        };
        _calmTimer.Tick += OnCalmTimerTick;
        _calmJumpTimer.Tick += OnCalmJumpTimerTick;
        _calmHoldTimer.Tick += OnCalmHoldTimerTick;
        _hoverExitTimer.Tick += OnHoverExitTimerTick;
        _movementTimer.Tick += OnMovementTimerTick;
        _debugOverlayTimer.Interval = TimeSpan.FromSeconds(1);
        _debugOverlayTimer.Tick += OnDebugOverlayTimerTick;
        HelpOverlayText.Text = BuildHelpText();
        Loaded += (_, _) =>
        {
            _quietHoursTimer.Start();
            StartMonitorTracking();
            RestorePetPosition();
            UpdateNotificationPlacement();
            StartBehaviorMode();
            ApplyDebugOverlayVisibility();
            _ = MaybeAutoCheckForUpdateAsync();
        };

        if (spritePet is null)
        {
            PetImage.Visibility = Visibility.Collapsed;
            return;
        }

        _petAnimator = new PetAnimator(spritePet, PetImage);
        _petAnimator.Completed += OnPetAnimationCompleted;
        ApplyPetSize();
    }

    private void ApplyPetSize()
    {
        const double BaselineWidth = 192.0;
        const double BaselineHeight = 208.0;
        const int BaselineSize = 8;

        int size = Math.Clamp(_settings.PetSize, 1, 10);
        double scale = size / (double)BaselineSize;

        PetImage.Width = BaselineWidth * scale;
        PetImage.Height = BaselineHeight * scale;
    }

    private void StartBehaviorMode()
    {
        if (_petAnimator is null || _alertActive || _tuckingAway)
        {
            return;
        }

        StopBehaviorTimers();

        switch (_settings.PetBehaviorMode)
        {
            case PetBehaviorMode.Running:
                StartRunningMode();
                return;
            case PetBehaviorMode.Desktop:
                StartPerchMode();
                return;
            default:
                StartCalmMode();
                return;
        }
    }

    private void StartCalmMode()
    {
        _movementTimer.Stop();
        _petAnimator?.Play("idle");
        _calmTimer.Interval = TimeSpan.FromSeconds(6);
        _calmTimer.Start();
    }

    private void StartRunningMode()
    {
        _calmTimer.Stop();
        _petAnimator?.Play(_movingRight ? "runRight" : "runLeft");
        _movementTimer.Interval = TimeSpan.FromMilliseconds(33);
        _movementTimer.Start();
    }

    private void StartPerchMode()
    {
        _calmTimer.Stop();

        if (_spritePet is null)
        {
            return;
        }

        if (_roamController is null)
        {
            IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
            var provider = new WindowLedgeProvider(hwnd,
                () => GetWorkArea(Left, Top),
                () =>
                {
                    DpiScale dpi = VisualTreeHelper.GetDpi(this);
                    return (dpi.DpiScaleX, dpi.DpiScaleY);
                }) { PetHeight = GetSpriteBounds().Height };
            _roamController = new DesktopRoamController(provider, _random);
        }

        Rect spriteBounds = GetSpriteBounds();
        _roamController.PetWidth = spriteBounds.Width;
        _roamController.PetHeight = spriteBounds.Height;
        _roamController.WalkSpeed = Math.Clamp(_settings.RunningSpeed, 1, 20);
        _roamController.Start(Left + spriteBounds.Left, Top + spriteBounds.Top);
        _lastRoamAnimation = string.Empty;

        _movementTimer.Interval = TimeSpan.FromMilliseconds(33);
        _movementTimer.Start();
    }

    private void StopBehaviorTimers()
    {
        _calmTimer.Stop();
        _movementTimer.Stop();
    }

    private void OnCalmTimerTick(object? sender, EventArgs e)
    {
        _petAnimator?.Play(_random.NextDouble() < 0.25 ? "review" : "idle");
    }

    private void OnMovementTimerTick(object? sender, EventArgs e)
    {
        if (_summonWalking)
        {
            SummonTick();
            return;
        }

        if (_settings.PetBehaviorMode == PetBehaviorMode.Desktop)
        {
            RoamTick();
            return;
        }

        WorkArea workArea = GetWorkArea(Left, Top);
        Rect sprite = GetSpriteBounds();
        double windowWidth = sprite.Width;
        int speed = Math.Clamp(_settings.RunningSpeed, 1, 20);
        double nextLeft = Left + (_movingRight ? speed : -speed);

        if (nextLeft + sprite.Left <= workArea.Left)
        {
            nextLeft = workArea.Left - sprite.Left;
            SetMovementDirection(true);
        }
        else if (nextLeft + sprite.Left + windowWidth >= workArea.Right)
        {
            nextLeft = workArea.Right - windowWidth - sprite.Left;
            SetMovementDirection(false);
        }

        Left = nextLeft;
    }

    private void RoamTick()
    {
        if (_roamController is null)
        {
            return;
        }

        _roamController.Tick();
        Point origin = PetGeometry.WindowOriginForSprite(new Point(_roamController.X, _roamController.Y), GetSpriteBounds());
        Left = origin.X;
        Top = origin.Y;
        ClampToWorkArea();

        if (_roamController.CurrentAnimation != _lastRoamAnimation)
        {
            _lastRoamAnimation = _roamController.CurrentAnimation;
            _petAnimator?.Play(_lastRoamAnimation);
        }
    }

    private void OnPetAnimationCompleted(string finishedState)
    {
        if (_tuckingAway && finishedState == "failed")
        {
            FinishTuckAway();
            return;
        }

        if (_summoned && finishedState == "jumping")
        {
            // Arrived + jumped: settle into a looping wave until the user hovers.
            _petAnimator?.Play("waving");
        }
    }

    private void SummonTick()
    {
        if (_summonController is null)
        {
            _summonWalking = false;
            return;
        }

        _summonController.Tick();
        Left = _summonController.X;
        Top = _summonController.Y;

        if (_summonController.CurrentAnimation != _lastRoamAnimation)
        {
            _lastRoamAnimation = _summonController.CurrentAnimation;
            _petAnimator?.Play(_lastRoamAnimation);
        }

        if (_summonController.Arrived)
        {
            _summonWalking = false;
            _movementTimer.Stop();
            _petAnimator?.Play("jumping"); // in place; OnPetAnimationCompleted -> waving
        }
    }

    private Rect GetSpriteBounds() => _spritePet is null
        ? new Rect(0, 0, GetWindowWidth(), GetWindowHeight())
        : PetGeometry.SpriteBounds(GetWindowWidth(), GetWindowHeight(), PetImage.Width, PetImage.Height,
            _spritePet.Definition.FrameWidth, _spritePet.Definition.FrameHeight);

    private double GetWindowWidth()
    {
        return ActualWidth > 0 ? ActualWidth : Width;
    }

    private double GetWindowHeight()
    {
        return ActualHeight > 0 ? ActualHeight : Height;
    }

    private void SetMovementDirection(bool movingRight)
    {
        if (_movingRight == movingRight)
        {
            return;
        }

        _movingRight = movingRight;
        _petAnimator?.Play(_movingRight ? "runRight" : "runLeft");
    }

    private bool IsCalmInteractive()
        => _settings.PetBehaviorMode == PetBehaviorMode.Calm
           && _petAnimator is not null
           && !_alertActive
           && !_tuckingAway;

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            DismissAlert();
            e.Handled = true;
            return;
        }

        if (e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        // Calm mode: manual drag so we can sample direction and tell a click
        // (jump) from a drag (run). Other modes keep the simple DragMove path.
        if (IsCalmInteractive())
        {
            DebugInteraction("click down");
            // Calm: defer the decision. Down records state and starts a hold
            // timer. Quick release on the pet => click => jump. Holding past
            // the threshold => drag (manual move, with run L/R animation).
            _calmPressed = true;
            _calmHolding = false;
            _calmPressScreen = PointToScreen(e.GetPosition(this));
            _calmPressLeft = Left;
            _calmPressTop = Top;
            _calmLastX = _calmPressScreen.X;

            _calmJumpTimer.Stop();
            CancelHoverExit();
            StopBehaviorTimers();
            RootGrid.CaptureMouse();

            _calmHoldTimer.Stop();
            _calmHoldTimer.Interval = CalmHoldThreshold;
            _calmHoldTimer.Start();

            e.Handled = true;
            return;
        }

        StopBehaviorTimers();

        try
        {
            DragMove();
            ClampToWorkArea();
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            if (!_alertActive)
            {
                StartBehaviorMode();
            }
        }

        e.Handled = true;
    }

    private void OnGridMouseMove(object sender, MouseEventArgs e)
    {
        if (!_calmPressed || !_calmHolding)
        {
            // Not pressed at all, or still inside the click window: no drag.
            return;
        }

        System.Windows.Point cur = PointToScreen(e.GetPosition(this));
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        // PointToScreen returns physical pixels; Window.Left/Top are DIPs.
        // Convert the delta back to DIPs so the pet matches cursor speed on
        // high-DPI displays.
        double dxTotal = (cur.X - _calmPressScreen.X) / dpi.DpiScaleX;
        double dyTotal = (cur.Y - _calmPressScreen.Y) / dpi.DpiScaleY;

        Left = _calmPressLeft + dxTotal;
        Top = _calmPressTop + dyTotal;

        if (cur.X > _calmLastX + 0.5)
        {
            PlayIfChanged("runRight");
        }
        else if (cur.X < _calmLastX - 0.5)
        {
            PlayIfChanged("runLeft");
        }

        _calmLastX = cur.X;
    }

    private void OnGridMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_calmPressed)
        {
            return;
        }

        _calmHoldTimer.Stop();
        RootGrid.ReleaseMouseCapture();

        bool wasHolding = _calmHolding;
        _calmPressed = false;
        _calmHolding = false;

        DebugInteraction(wasHolding ? "release (drag end)" : "release (click)");

        if (wasHolding)
        {
            ClampToWorkArea();
            // End of hold/drag: back to calm idle.
            StartBehaviorMode();
            return;
        }

        // Click path (released before hold threshold). Only fire jump when the
        // mouse is still over the sprite at release.
        if (IsOverPet(e.GetPosition(PetImage)))
        {
            PlayJumpThenIdle();
        }
        else
        {
            StartBehaviorMode();
        }
    }

    private void OnGridLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_calmPressed)
        {
            return;
        }

        DebugInteraction("capture lost");
        _calmHoldTimer.Stop();
        _calmPressed = false;
        _calmHolding = false;
        StartBehaviorMode();
    }

    private void OnCalmHoldTimerTick(object? sender, EventArgs e)
    {
        _calmHoldTimer.Stop();

        // Press has been held past the click window — enter drag mode. The
        // window will follow the cursor from the next MouseMove.
        if (_calmPressed)
        {
            _calmHolding = true;
            DebugInteraction("hold (drag start)");
        }
    }

    private void DebugInteraction(string tag)
    {
        Debug.WriteLine($"[hyperpet] {tag}");
        ReportPollStatus(tag);
    }

    private bool IsOverPet(System.Windows.Point ptInPetImage)
    {
        if (PetImage is null || PetImage.ActualWidth <= 0 || PetImage.ActualHeight <= 0)
        {
            return false;
        }

        return ptInPetImage.X >= 0
            && ptInPetImage.Y >= 0
            && ptInPetImage.X < PetImage.ActualWidth
            && ptInPetImage.Y < PetImage.ActualHeight;
    }

    private void OnGridMouseEnter(object sender, MouseEventArgs e)
    {
        DebugInteraction("hover enter");
        if (_summoned)
        {
            // End the summon: return to the configured behavior on hover,
            // regardless of mode, skipping the normal 2s waiting lifecycle.
            _summoned = false;
            _summonWalking = false;
            _movementTimer.Stop();
            StartBehaviorMode();
            return;
        }

        if (!IsCalmInteractive() || _calmPressed)
        {
            return;
        }

        // Cancel any pending "finish waiting then go idle" — we're hovering
        // again, so keep playing waiting.
        _hoverExitTimer.Stop();

        if (!_hoverActive)
        {
            _hoverActive = true;
            _hoverEnterUtc = DateTime.UtcNow;
            StopBehaviorTimers();
            _petAnimator?.Play("waiting");
        }
    }

    private void OnGridMouseLeave(object sender, MouseEventArgs e)
    {
        DebugInteraction("hover leave");
        if (!IsCalmInteractive() || _calmPressed || !_hoverActive)
        {
            return;
        }

        // Honor the 2s minimum: if we've waited at least 2s already, schedule
        // the finish-current-cycle-then-idle transition immediately; otherwise
        // delay until the 2s mark.
        TimeSpan elapsed = DateTime.UtcNow - _hoverEnterUtc;
        TimeSpan untilMin = HoverMinimum - elapsed;
        TimeSpan delay = untilMin > TimeSpan.Zero ? untilMin : TimeSpan.FromMilliseconds(1);
        _hoverExitTimer.Stop();
        _hoverExitTimer.Interval = delay;
        _hoverExitTimer.Tag = "wait-min";
        _hoverExitTimer.Start();
    }

    private void OnHoverExitTimerTick(object? sender, EventArgs e)
    {
        _hoverExitTimer.Stop();

        if (!IsCalmInteractive() || !_hoverActive)
        {
            _hoverActive = false;
            return;
        }

        // First phase ("wait-min"): now schedule the second phase — let the
        // current waiting cycle play to its last frame, then go idle.
        if ((string?)_hoverExitTimer.Tag == "wait-min")
        {
            TimeSpan untilEnd = TimeUntilCycleEnd();
            _hoverExitTimer.Interval = untilEnd > TimeSpan.Zero ? untilEnd : TimeSpan.FromMilliseconds(1);
            _hoverExitTimer.Tag = "cycle-end";
            _hoverExitTimer.Start();
            return;
        }

        // Second phase: the cycle has reached its last frame → idle + resume calm.
        _hoverActive = false;
        _hoverExitTimer.Tag = null;
        StartBehaviorMode();
    }

    private TimeSpan TimeUntilCycleEnd()
    {
        if (_petAnimator is not { } a || a.FrameCount <= 1 || a.CurrentFps <= 0)
        {
            return TimeSpan.Zero;
        }

        return TimeSpan.FromSeconds(a.RemainingTicksInPass / (double)a.CurrentFps);
    }

    private void CancelHoverExit()
    {
        _hoverExitTimer.Stop();
        _hoverExitTimer.Tag = null;
        _hoverActive = false;
    }

    private void PlayIfChanged(string state)
    {
        if (_petAnimator is { } a && a.StateName != state)
        {
            a.Play(state);
        }
    }

    private void PlayJumpThenIdle()
    {
        CancelHoverExit();
        _petAnimator?.Play("jumping");
        _calmJumpTimer.Stop();
        _calmJumpTimer.Interval = JumpDuration();
        _calmJumpTimer.Start();
    }

    private void OnCalmJumpTimerTick(object? sender, EventArgs e)
    {
        _calmJumpTimer.Stop();
        if (IsCalmInteractive())
        {
            StartBehaviorMode();
        }
    }

    private TimeSpan JumpDuration()
    {
        var state = _spritePet?.Definition.GetState("jumping");
        if (state is not null && state.Fps > 0 && state.Frames > 0)
        {
            int ticks = state.PlayMode == PlayMode.PingPong ? 2 * state.Frames - 1 : state.Frames;
            return TimeSpan.FromSeconds(ticks / (double)state.Fps);
        }

        return TimeSpan.FromMilliseconds(800);
    }

    private void OnBubbleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        for (var source = e.OriginalSource as DependencyObject; source is not null && source != Bubble;
             source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source))
        {
            if (source is System.Windows.Controls.Primitives.ButtonBase
                or System.Windows.Controls.Primitives.ScrollBar) { return; }
        }
        // The second press of a double-click must not skip another alert.
        if (e.ClickCount < 2)
        {
            DismissAlert();
        }
        e.Handled = true;
    }

    private void OnPauseAlertsClick(object sender, RoutedEventArgs e)
    {
        _settings.AlertsPaused = PauseAlertsMenuItem.IsChecked;
        if (_settings.AlertsPaused)
        {
            DismissAlert();
        }

        _saveSettings();
    }

    /// <summary>Tray "Come": run to the center of the cursor's monitor, jump on
    /// arrival, then wave (looping) until the user hovers the pet.</summary>
    public void Summon()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(Summon);
            return;
        }

        if (_petAnimator is null || _alertActive || _tuckingAway)
        {
            return;
        }

        StopBehaviorTimers();
        _hoverActive = false;

        double petW = GetWindowWidth();
        double petH = GetWindowHeight();

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        var cursor = System.Windows.Forms.Cursor.Position; // physical px
        double cursorDipX = cursor.X / dpi.DpiScaleX;
        double cursorDipY = cursor.Y / dpi.DpiScaleY;

        WorkArea wa = GetWorkAreaForPoint(cursorDipX, cursorDipY);

        double targetX = wa.Left + ((wa.Right - wa.Left) - petW) / 2.0;
        double targetY = wa.Top + ((wa.Bottom - wa.Top) - petH) / 2.0;

        _summonController ??= new SummonController();
        _summonController.WalkSpeed = Math.Clamp(_settings.RunningSpeed, 1, 20);
        _summonController.Start(Left, Top, targetX, targetY);

        _summoned = true;
        _summonWalking = true;
        _lastRoamAnimation = string.Empty;

        _movementTimer.Interval = TimeSpan.FromMilliseconds(33);
        _movementTimer.Start();
    }

    /// <summary>Tray "Tuck Away": play the failed animation, then quit.</summary>
    public void TuckAway()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(TuckAway);
            return;
        }

        if (_tuckingAway)
        {
            return;
        }

        _tuckingAway = true;
        StopBehaviorTimers();
        StopInteractionTimers();
        DismissAlert();
        RootGrid.IsHitTestVisible = false;
        RootGrid.ReleaseMouseCapture();
        _summoned = false;
        _summonWalking = false;

        if (_petAnimator is null || _spritePet is null
            || !_spritePet.Definition.States.TryGetValue("failed", out var exitState))
        {
            FinishTuckAway();
            return;
        }

        // A paused, single-frame, looping, or interrupted animation may never
        // raise Completed. Always bound the wait for shutdown.
        int exitTicks = exitState.PlayMode == PlayMode.PingPong ? 2 * exitState.Frames - 1 : exitState.Frames;
        double seconds = exitTicks / (double)Math.Max(1, exitState.Fps);
        _tuckAwayTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(seconds + 0.25, 0.25, 5));
        _tuckAwayTimer.Start();
        _petAnimator.Play("failed"); // OnPetAnimationCompleted -> Shutdown
    }

    private void StopInteractionTimers()
    {
        _calmJumpTimer.Stop();
        _calmHoldTimer.Stop();
        CancelHoverExit();
        _calmPressed = false;
        _calmHolding = false;
    }

    private void FinishTuckAway()
    {
        _tuckAwayTimer.Stop();
        if (_shutdownRequested)
        {
            return;
        }
        _shutdownRequested = true;
        _petAnimator?.Stop();
        _requestShutdown();
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => OpenSettings();

    /// <summary>Opens the Settings dialog on the pet's monitor. Used by the pet
    /// context menu and the tray menu.</summary>
    private bool _openingSettings;
    private bool _closed;
    private SettingsWindow? _settingsWindow;
    internal Action<SettingsWindow>? SettingsDialogPresenter { get; set; }

    public async void OpenSettings() => await OpenSettingsAsync();

    internal async Task OpenSettingsAsync()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(OpenSettings);
            return;
        }

        if (_closed || _tuckingAway) return;
        if (_settingsWindow is not null) { _settingsWindow.Activate(); return; }
        if (_openingSettings) return;
        _openingSettings = true;
        try
        {
            if (_rediscoverPets is not null)
            {
                try { _petCatalog = await _rediscoverPets(); }
                catch (Exception exception) { MessageBox.Show(this, exception.Message, "Could not refresh pets"); return; }
            }
            if (_closed || _tuckingAway) return;
            var settingsWindow = new SettingsWindow(
                _settings,
                _applyStartupSetting,
                RefreshFromSettings,
                _spritePet,
                _originalStateFps,
                _originalStatePlayMode,
                _updateService,
                PromptAndApplyUpdateAsync,
                _petCatalog,
                _userPetsRoot,
                _rediscoverPets, canManageStartup: _canManageStartup,
                preparePet: PreparePetReloadAsync, canCommitPet: CanCommitPreparedPet, commitPet: CommitPreparedPet,
                toggleDebugMode: ToggleDebugMode, runDebugTest: RunDebugNotificationTestAsync)
            {
                Owner = this
            };

            settingsWindow.WindowStartupLocation = WindowStartupLocation.Manual;

            WorkArea wa = GetWorkArea(Left, Top);

            settingsWindow.MaxHeight = Math.Max(1, wa.Bottom - wa.Top);
            settingsWindow.MaxWidth = Math.Max(1, wa.Right - wa.Left);
            settingsWindow.MinHeight = Math.Min(settingsWindow.MinHeight, settingsWindow.MaxHeight);
            settingsWindow.MinWidth = Math.Min(settingsWindow.MinWidth, settingsWindow.MaxWidth);
            settingsWindow.Height = Math.Min(settingsWindow.Height, settingsWindow.MaxHeight);
            settingsWindow.Width = Math.Min(settingsWindow.Width, settingsWindow.MaxWidth);
            Placement placement = SettingsPlacement.Compute(
                Left, Top, GetWindowWidth(), GetWindowHeight(),
                settingsWindow.Width, settingsWindow.Height,
                wa.Left, wa.Top, wa.Right, wa.Bottom);
            settingsWindow.Left = placement.Left;
            settingsWindow.Top = placement.Top;
            _settingsWindow = settingsWindow;
            if (SettingsDialogPresenter is not null) SettingsDialogPresenter(settingsWindow);
            else settingsWindow.ShowDialog();
        }
        finally { _openingSettings = false; _settingsWindow = null; }
    }

    private void RefreshFromSettings()
    {
        if (_tuckingAway) { return; }
        if (!_settings.DebugMode) _debugTestCancellation?.Cancel();
        RefreshNotificationPreferences();
        // Called by SettingsWindow on Save or Apply. Persists the new values
        // and pushes them into the running app (pet size, behavior, debug
        // overlay, monitor intervals, state-animation fps).
        ApplyPetSize();
        ApplyMonitorPreference();
        // Restart the current animator state so any state-speed overrides
        // applied to the SpritePet definition take effect on the live pet
        // instead of waiting for the next state transition.
        if (_petAnimator is { } animator && !string.IsNullOrEmpty(animator.StateName))
        {
            animator.Play(animator.StateName);
        }
        StartBehaviorMode();
        ApplyDebugOverlayVisibility();
        _applyMonitoringSettings?.Invoke();
        _saveSettings();
    }

    /// <summary>
    /// Swaps the live pet to the given id without restarting. Keeps the
    /// current pet on any failure. Called from the Settings dialog when the
    /// user changes the pet selection.
    /// </summary>
    private int _petReloadGeneration;
    public async Task<PetReloadResult> ReloadPetAsync(string petId, CancellationToken cancellationToken = default)
    {
        try
        {
            var prepared = await PreparePetReloadAsync(petId, cancellationToken);
            if (prepared is null || !CanCommitPreparedPet(prepared, cancellationToken))
                return new(null, null, null, "Pet load failed or was superseded.");
            CommitPreparedPet(prepared);
            return new(prepared.Pet, prepared.OriginalFps, prepared.OriginalModes, null);
        }
        catch (Exception exception) { return new(null, null, null, exception.Message); }
    }

    internal async Task<PreparedPetReload?> PreparePetReloadAsync(string petId, CancellationToken cancellationToken)
    {
        int generation = ++_petReloadGeneration;
        if (_petLoader is null || _closed || _tuckingAway || cancellationToken.IsCancellationRequested) return null;
        var pet = await _petLoader(petId);
        if (pet is null || !string.Equals(pet.Definition.Id, petId, StringComparison.OrdinalIgnoreCase) ||
            _closed || _tuckingAway || cancellationToken.IsCancellationRequested || generation != _petReloadGeneration) return null;
        if (pet.Definition.States.Count == 0 || pet.Frames.Count == 0 || pet.Frames.Any(pair => pair.Value.Count == 0))
            throw new InvalidOperationException("Pet has no playable frames.");
        return new(pet, PetOverrides.SnapshotFps(pet), PetOverrides.SnapshotPlayMode(pet), generation);
    }

    internal bool CanCommitPreparedPet(PreparedPetReload prepared, CancellationToken cancellationToken) =>
        !_closed && !_tuckingAway && !cancellationToken.IsCancellationRequested && prepared.Generation == _petReloadGeneration;

    internal void CommitPreparedPet(PreparedPetReload prepared)
    {
        if (!CanCommitPreparedPet(prepared, CancellationToken.None)) throw new InvalidOperationException("Pet load was superseded.");
        var previous = _spritePet;
        var previousFps = _originalStateFps; var previousModes = _originalStatePlayMode;
        try { SwapPet(prepared.Pet, prepared.OriginalFps, prepared.OriginalModes); }
        catch
        {
            if (previous is not null) SwapPet(previous, previousFps, previousModes);
            throw;
        }
    }

    private void SwapPet(SpritePet pet, IReadOnlyDictionary<string, int>? originalFps, IReadOnlyDictionary<string, PlayMode>? originalModes)
    {
        PetOverrides.Apply(pet, _settings);
        var animator = new PetAnimator(pet, PetImage);
        StopBehaviorTimers(); StopInteractionTimers();
        _summoned = false; _summonWalking = false;
        _petAnimator?.Stop();
        _originalStateFps = originalFps; _originalStatePlayMode = originalModes;
        _spritePet = pet; _petAnimator = animator;
        animator.Completed += OnPetAnimationCompleted;
        PetImage.Visibility = Visibility.Visible;
        ApplyPetSize(); _roamController = null; _lastRoamAnimation = string.Empty;
        if (_alertActive) animator.Play("waving"); else StartBehaviorMode();
    }

    /// <summary>
    /// Sets the notification poll interval used to render the debug countdown.
    /// </summary>
    public void ConfigureDebugPolling(TimeSpan pollInterval)
    {
        _debugPollInterval = pollInterval;
        _debugNextPollUtc = DateTime.UtcNow + pollInterval;
    }

    /// <summary>
    /// Called by the notification monitor after each poll completes. Resets the
    /// countdown to the next poll and records the count seen.
    /// </summary>
    public void ReportPollComplete(int notificationCount)
    {
        _debugLastPollCount = notificationCount;
        _debugNextPollUtc = DateTime.UtcNow + _debugPollInterval;
        _debugStatus = "polled";
        UpdateDebugOverlay();
    }

    /// <summary>
    /// Called by the notification monitor when a poll fails or is skipped.
    /// </summary>
    public void ReportPollStatus(string status)
    {
        _debugStatus = status;
        UpdateDebugOverlay();
    }

    private void ApplyDebugOverlayVisibility()
    {
        if (_settings.DebugMode && !_debugModeWasEnabled) _debugOverlayHidden = false;
        _debugModeWasEnabled = _settings.DebugMode;
        bool showOverlay = _settings.DebugMode && !_debugOverlayHidden;

        if (showOverlay)
        {
            DebugOverlay.Visibility = Visibility.Visible;
            _debugOverlayTimer.Start();
            UpdateDebugOverlay();
        }
        else
        {
            _debugOverlayTimer.Stop();
            DebugOverlay.Visibility = Visibility.Collapsed;
        }

        // Help overlay only meaningful while DebugMode is on. Hide it when the
        // user disables Debug from settings.
        if (!_settings.DebugMode && HelpOverlay.Visibility == Visibility.Visible)
        {
            HelpOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void ToggleDebugOverlayPill()
    {
        _debugOverlayHidden = !_debugOverlayHidden;
        ApplyDebugOverlayVisibility();
    }

    private void ToggleHelpOverlay()
    {
        HelpOverlay.Visibility = HelpOverlay.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private static string BuildHelpText()
    {
        return string.Join(
            Environment.NewLine,
            "Debug keys (focus pet, Debug on):",
            $"  {DebugModeShortcut.GestureText}  toggle Debug mode",
            "  1   poll-soon 5s (one-shot)",
            "  2   set interval 2s",
            "  3   set interval 30s",
            "  4   toggle this help",
            "  5   toggle overlay pill",
            "  6   long in-app test",
            "  7   Vietnamese/emoji test",
            "  8   burst of 3 in-app tests",
            "  9   simulate messenger toast",
            "  0   simulate generic toast",
            "  F1  sprite frame prev",
            "  F2  sprite frame next",
            "  F3  sprite pause/resume");
    }

    private void OnDebugOverlayTimerTick(object? sender, EventArgs e)
    {
        UpdateDebugOverlay();
    }

    private void UpdateDebugOverlay()
    {
        if (!_settings.DebugMode)
        {
            return;
        }

        TimeSpan remaining = _debugNextPollUtc - DateTime.UtcNow;

        // When the countdown reaches zero but no poll arrives (monitor paused,
        // disabled, or stalled), wrap to the next interval so the overlay
        // visibly recounts instead of being stuck at 0s forever.
        if (remaining <= TimeSpan.Zero)
        {
            _debugNextPollUtc = DateTime.UtcNow + _debugPollInterval;
            remaining = _debugPollInterval;
        }

        int seconds = Math.Max(0, (int)Math.Ceiling(remaining.TotalSeconds));

        DebugOverlayText.Text =
            $"next poll: {seconds}s  |  last: {_debugLastPollCount}  |  alerts: {_debugTotalAlerts}  |  {_debugStatus}";
    }

    private async void TrySimulateNotification(bool messaging)
    {
        ReportPollStatus(await RunDebugNotificationTestAsync(
            messaging ? DebugNotificationRoute.InAppPopup : DebugNotificationRoute.WindowsToast,
            DebugNotificationScenario.Short));
    }

    private async Task MaybeAutoCheckForUpdateAsync()
    {
        // Decision: auto-update default OFF; when ON, check once at launch.
        // Startup failures are silent — only manual checks show errors.
        if (!_settings.AutoUpdate || _updateService is null || !_updateService.IsSupported)
        {
            return;
        }

        try
        {
            UpdateInfo? info = await _updateService.CheckAsync();
            if (info is not null)
            {
                await PromptAndApplyUpdateAsync(info);
            }
        }
        catch (Exception)
        {
            // Silent on launch (offline, GitHub hiccup, etc.).
        }
    }

    /// <summary>
    /// Shared confirm → download → apply → restart flow used by both the
    /// launch auto-check and the About tab's manual check. Returns only if
    /// the user declines or the update fails (success restarts the process).
    /// </summary>
    /// <param name="onProgress">Receives download percent (0-100) on the UI
    /// thread. When null, a small progress window shows it instead.</param>
    public async Task PromptAndApplyUpdateAsync(UpdateInfo info, Action<int>? onProgress = null)
    {
        if (_updateService is null)
        {
            return;
        }

        string newVersion = info.TargetFullRelease.Version.ToString();
        MessageBoxResult choice = MessageBox.Show(
            this,
            $"HyperPet v{newVersion} is available. Download and update now?\n\nThe app will restart to finish.",
            "HyperPet Update",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (choice != MessageBoxResult.Yes)
        {
            return;
        }

        UpdateProgressWindow? progressWindow = null;
        if (onProgress is null)
        {
            progressWindow = new UpdateProgressWindow(newVersion) { Topmost = true };
            progressWindow.Show();
            onProgress = progressWindow.Report;
        }

        // Velopack reports from a background thread; Progress<T> posts back
        // to this (UI) thread.
        var progress = new Progress<int>(onProgress);
        try
        {
            onProgress(0);
            await _updateService.DownloadAndApplyAsync(info, percent => ((IProgress<int>)progress).Report(percent),
                beforeApply: () => onProgress(100));
            // ApplyUpdatesAndRestart replaces the process; code below won't run.
        }
        catch (Exception exception)
        {
            progressWindow?.Close();
            MessageBox.Show(
                this,
                $"The update could not be installed.\n\n{exception.Message}",
                "HyperPet Update",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    /// <summary>Manual update check from the tray. Reports outcome via the
    /// supplied notify callback (tray balloon). Manual checks surface errors,
    /// unlike the silent launch check.</summary>
    public async Task CheckForUpdateFromTray(Action<string> notify)
    {
        if (!Dispatcher.CheckAccess())
        {
            await Dispatcher.InvokeAsync(() => CheckForUpdateFromTray(notify)).Task.Unwrap();
            return;
        }

        if (_updateService is null || !_updateService.IsSupported)
        {
            notify("Updates are not available in this build.");
            return;
        }

        try
        {
            UpdateInfo? info = await _updateService.CheckAsync();
            if (info is null)
            {
                notify("HyperPet is up to date.");
                return;
            }

            await PromptAndApplyUpdateAsync(info);
        }
        catch (Exception)
        {
            notify("Could not check for updates. Check your connection and try again.");
        }
    }

    private void OnQuitClick(object sender, RoutedEventArgs e)
    {
        Application.Current.Shutdown();
    }

    internal void ToggleDebugMode()
    {
        if (_closed || _tuckingAway) return;
        _settings.DebugMode = !_settings.DebugMode;
        if (!_settings.DebugMode) _debugTestCancellation?.Cancel();
        _settingsWindow?.SynchronizeDebugMode();
        RefreshFromSettings();
    }

    private void OnDebugShortcutKeyDown(object sender, KeyEventArgs e)
    {
        if (_closed || _tuckingAway) return;
        DebugModeShortcut.TryHandle(e, ToggleDebugMode);
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (_tuckingAway) { e.Handled = true; return; }
        if (!_settings.DebugMode)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.D1:
            case Key.NumPad1:
                // Trigger next poll in 5s without changing the steady-state
                // interval. Useful for testing without committing to a faster
                // poll rate.
                _pollSoon?.Invoke(TimeSpan.FromSeconds(5));
                _debugNextPollUtc = DateTime.UtcNow + TimeSpan.FromSeconds(5);
                ReportPollStatus("poll-soon=5s");
                e.Handled = true;
                return;
            case Key.D2:
            case Key.NumPad2:
                _setPollInterval?.Invoke(TimeSpan.FromSeconds(2));
                ConfigureDebugPolling(TimeSpan.FromSeconds(2));
                ReportPollStatus("interval=2s");
                e.Handled = true;
                return;
            case Key.D3:
            case Key.NumPad3:
                _setPollInterval?.Invoke(TimeSpan.FromSeconds(30));
                ConfigureDebugPolling(TimeSpan.FromSeconds(30));
                ReportPollStatus("interval=30s");
                e.Handled = true;
                return;
            case Key.D4:
            case Key.NumPad4:
                ToggleHelpOverlay();
                e.Handled = true;
                return;
            case Key.D5:
            case Key.NumPad5:
                ToggleDebugOverlayPill();
                e.Handled = true;
                return;
            case Key.D6:
            case Key.NumPad6:
                _ = RunDebugNotificationTestAsync(DebugNotificationRoute.InAppPopup, DebugNotificationScenario.Long);
                e.Handled = true; return;
            case Key.D7:
            case Key.NumPad7:
                _ = RunDebugNotificationTestAsync(DebugNotificationRoute.InAppPopup, DebugNotificationScenario.Unicode);
                e.Handled = true; return;
            case Key.D8:
            case Key.NumPad8:
                _ = RunDebugNotificationTestAsync(DebugNotificationRoute.InAppPopup, DebugNotificationScenario.Burst);
                e.Handled = true; return;
            case Key.D9:
            case Key.NumPad9:
                TrySimulateNotification(messaging: true);
                e.Handled = true;
                return;
            case Key.D0:
            case Key.NumPad0:
                TrySimulateNotification(messaging: false);
                e.Handled = true;
                return;
        }

        if (_petAnimator is null)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.F3:
                _petAnimator.TogglePause();
                e.Handled = true;
                break;
            case Key.F2:
                _petAnimator.StepNext();
                e.Handled = true;
                break;
            case Key.F1:
                _petAnimator.StepPrevious();
                e.Handled = true;
                break;
        }
    }
}
