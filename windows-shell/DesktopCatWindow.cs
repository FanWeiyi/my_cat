using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MyCat.CatAssets;
using MyCat.CatCore;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;

namespace MyCat.WindowsShell;

internal sealed class DesktopCatWindow : Window
{
    private const double SafeMargin = 18;
    private const double WalkStep = 5.6;
    private static readonly TimeSpan NormalTick = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan MovementTick = TimeSpan.FromMilliseconds(20);
    private long _lastTick;
    private double _movementScale = 1;
    private const double DragStartThreshold = 8;
    private const double DragHeadAnchorY = 28;
    private const double CatFootAnchorInset = 8;
    private const double EdgeSnapInset = 4;
    private const double WindowEdgeSnapDistance = 48;
    private const double TaskbarEdgeSnapDistance = 56;
    private const double TaskbarLeftGuard = 130;
    private const double TaskbarRightGuard = 210;
    private const double MouseTrackDeadZone = 18;
    private const double MouseTrackInitialDeadZone = 3;
    private const double WindowEdgeAwarenessDistance = 54;
    private const double TaskbarMouseExitDistance = 72;
    private const double PlayStep = 14.0;
    private const double CatchDistance = 58;
    private const double ToyWindowSize = 48;
    private const int VkRButton = 0x02;
    private static readonly TimeSpan DragPlacementMemory = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan PlayDuration = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan MouseNoticeCooldown = TimeSpan.FromSeconds(18);
    private static readonly TimeSpan WindowVisitCooldown = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan WindowVisitRetry = TimeSpan.FromSeconds(40);
    private static readonly TimeSpan WindowAvoidCooldown = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan TaskbarVisitMinimumCooldown = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TaskbarVisitRandomCooldown = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan IdleMouseGlanceMinimumDelay = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan IdleMouseGlanceRandomDelay = TimeSpan.FromSeconds(16);
    private static readonly TimeSpan IdleMouseGlanceDuration = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan CodexPollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan CodexCompletionReminderDuration = TimeSpan.FromSeconds(8);
    private readonly CatAnimationPlayer _animationPlayer;
    private readonly CatAnimationCatalog _animationCatalog;
    private readonly CatBehaviorController _behavior = new();
    private readonly AgentSessionMonitor _codexActivity = new();
    private AgentNotice? _agentNotice;
    private ReminderSettings _settings = ReminderSettings.Load();
    private bool _autoApproach => _settings.Approach;
    private readonly Queue<string> _reminders = new();
    private DateTime _checkedMinute;
    private string? _notice;
    private DateTimeOffset _approachUntil;
    private DateTimeOffset _holdUntil;
    private DateTimeOffset _stretchUntil;
    private ReminderWindow? _reminderWindow;
    private Window? _usageWindow;
    private readonly ContextMenu _catMenu;
    private readonly DesktopEnvironmentService _environment = new();
    private readonly JsonCatEventStore _eventStore = new(AppPaths.EventStorePath);
    private readonly JsonCatLearningStateStore _learningStateStore = new(AppPaths.LearningStateStorePath);
    private readonly JsonCatInteractionMetricsStore _metricsStore = new(AppPaths.MetricsStorePath);
    private readonly JsonCatBehaviorSettingsStore _behaviorSettingsStore = new(AppPaths.BehaviorSettingsStorePath);
    private readonly Border _feedbackBubble;
    private readonly TextBlock _feedbackText = new();
    private readonly Random _random = new();
    private readonly CatSprite _sprite = new();
    private readonly DispatcherTimer _feedbackTimer;
    private readonly DispatcherTimer _tickTimer;
    private readonly TrayIconHost _trayIcon;
    private CatLearningFeedbackTracker _learningFeedback = new();
    private CatBehaviorSettings _behaviorSettings = CatBehaviorSettings.Empty;
    private CatInteractionMetrics _metrics = CatInteractionMetrics.Empty;
    private BehaviorSettingsWindow? _behaviorSettingsWindow;
    private MenuItem? _quietModeMenuItem;
    private MenuItem? _playMenuItem;
    private Point _dragPointerOffset;
    private Point _dragStartScreen;
    private Point _walkTarget;
    private Point? _preferredPlacement;
    private DateTimeOffset _preferredPlacementUntil;
    private DateTimeOffset _nextMouseNoticeAt;
    private DateTimeOffset _nextWindowInterestAt;
    private DateTimeOffset _nextWindowAvoidAt;
    private DateTimeOffset _nextTaskbarInterestAt;
    private DateTimeOffset _nextIdleMouseGlanceAt = DateTimeOffset.MaxValue;
    private DateTimeOffset _dragHoldAt;
    private DateTimeOffset _playEndsAt;
    private DateTimeOffset? _idleMouseGlanceEndsAt;
    private DateTimeOffset _nextCodexPollAt;
    private DateTimeOffset _codexCompletionReminderEndsAt;
    private DesktopWindowSnapshot? _lastForegroundWindow;
    private CatActionId _mouseTrackActionId = CatActionId.MouseTrackRight;
    private ToyCursorWindow? _toyWindow;
    private Point _toyPosition;
    private bool _pointerDown;
    private bool _dragging;
    private bool _playModeActive;
    private bool _pendingMouseTrackAfterPet;
    private bool _idleMouseGlanceActive;
    private bool _walkEndMouseGlancePending;
    private bool _currentIdleMouseGlanceFromWalkEnd;
    private bool _persistentFeedback;
    private bool _codexOverrideActive;
    private bool _codexCompletionReminderActive;
    private CodexActivityState _codexState = CodexActivityState.Unavailable;
    private CodexUsageSnapshot? _codexUsage;
    private CatState? _lastAppliedState;
    private WalkPurpose _walkPurpose = WalkPurpose.Roam;

    public DesktopCatWindow()
    {
        Title = ProductInfo.Name;
        Width = 184;
        Height = 168;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;

        _animationCatalog = CreateAnimationCatalog();
        _animationPlayer = new CatAnimationPlayer(_animationCatalog, _sprite);
        _catMenu = CreateCatMenu();
        _sprite.ContextMenu = _catMenu;
        _feedbackBubble = CreateFeedbackBubble();
        _feedbackBubble.MouseLeftButtonDown += (_, e) =>
        {
            if (_agentNotice is null) return;
            OpenCodex();
            e.Handled = true;
        };
        Content = CreateCatSurface();
        _trayIcon = new TrayIconHost(
            eventType => Dispatcher.BeginInvoke(() => Record(eventType, CatEventSource.TrayMenu)),
            enabled => Dispatcher.BeginInvoke(() => SetQuietMode(enabled)),
            () => Dispatcher.BeginInvoke(OpenBehaviorSettings),
            () => Dispatcher.BeginInvoke(OpenReminders),
            () => Dispatcher.BeginInvoke(StretchCat),
            () => Dispatcher.BeginInvoke(ShowChatGptConnection),
            () => Dispatcher.BeginInvoke(ShowAbout),
            () => Dispatcher.BeginInvoke(() => OpenDirectory(AppPaths.DataDirectory, "数据目录")),
            () => Dispatcher.BeginInvoke(() => OpenDirectory(AppPaths.LogDirectory, "日志目录")),
            () => Dispatcher.Invoke(Close));
        _feedbackTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1.6)
        };
        _tickTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = NormalTick
        };

        Loaded += HandleLoaded;
        Closed += HandleClosed;
        _feedbackTimer.Tick += HandleFeedbackElapsed;
        _tickTimer.Tick += HandleTick;
        _sprite.MouseLeftButtonDown += HandleCatPointerDown;
        _sprite.MouseLeftButtonUp += HandleCatPointerUp;
        _sprite.MouseMove += HandleCatPointerMove;
        _sprite.MouseEnter += HandleCatMouseEnter;
        _sprite.PreviewMouseRightButtonDown += HandleCatRightButtonDown;
    }

    private static CatAnimationCatalog CreateAnimationCatalog()
    {
        try
        {
            return new CatAnimationCatalog();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppLogger.LogException("AssetCatalogLoadFailed", ex);
            throw;
        }
    }

    private void HandleLoaded(object sender, RoutedEventArgs e)
    {
        AppLogger.Log("WindowLoaded");
        LoadBehaviorSettings();
        LoadLearningState();
        LoadMetrics();
        PositionNearWorkArea();
        var now = DateTimeOffset.Now;
        _walkTarget = new Point(Left, Top);
        _nextMouseNoticeAt = now + TimeSpan.FromSeconds(4);
        _nextWindowInterestAt = now + TimeSpan.FromSeconds(45);
        _nextTaskbarInterestAt = now + TimeSpan.FromMinutes(5);
        Apply(_behavior.Start(now));
        _tickTimer.Start();
    }

    private void HandleClosed(object? sender, EventArgs e)
    {
        AppLogger.Log("WindowClosed");
        _tickTimer.Stop();
        _feedbackTimer.Stop();
        CloseToyWindow();
        _animationPlayer.Dispose();
        _trayIcon.Dispose();
    }

    private void HandleCatPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (_playModeActive)
        {
            StopPlayWithMiss(DateTimeOffset.Now, "下次再玩");
            e.Handled = true;
            return;
        }

        _catMenu.IsOpen = false;
        _pendingMouseTrackAfterPet = false;
        _pointerDown = true;
        _dragging = false;
        _dragStartScreen = GetPointerScreenPosition(e);
        _dragPointerOffset = e.GetPosition(this);
        _sprite.CaptureMouse();
        e.Handled = true;
    }

    private void HandleCatPointerMove(object sender, MouseEventArgs e)
    {
        if (!_pointerDown || e.LeftButton is not MouseButtonState.Pressed)
        {
            return;
        }

        var pointer = GetPointerScreenPosition(e);
        if (!_dragging && !HasPassedDragThreshold(pointer))
        {
            return;
        }

        var now = DateTimeOffset.Now;
        if (!_dragging)
        {
            _dragging = true;
            _pendingMouseTrackAfterPet = false;
            _dragPointerOffset = new Point(Width / 2, DragHeadAnchorY);
            var lift = _behavior.DragLifted(now);
            _dragHoldAt = lift.EndsAt;
            Apply(lift);
            CountMetric(metrics => metrics.CountDragLift());
        }
        else if (_behavior.Current?.State is CatState.DragLift && now >= _dragHoldAt)
        {
            Apply(_behavior.DragHeld(now));
        }

        _sprite.Cursor = Cursors.SizeAll;
        var candidate = ClampToDragPosition(new Point(
            pointer.X - _dragPointerOffset.X,
            pointer.Y - _dragPointerOffset.Y));
        Left = candidate.X;
        Top = candidate.Y;
        e.Handled = true;
    }

    private void HandleCatPointerUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pointerDown)
        {
            return;
        }

        _sprite.ReleaseMouseCapture();
        _sprite.Cursor = Cursors.Hand;
        _pointerDown = false;

        if (_dragging)
        {
            _dragging = false;
            SnapPlacementToEdge();
            RememberPlacement();
            Apply(_behavior.DragDropped(DateTimeOffset.Now));
            CountMetric(metrics => metrics.CountDrag());
            CountMetric(metrics => metrics.CountDragDrop());
            ShowFeedback("就待这儿");
            e.Handled = true;
            return;
        }

        _pendingMouseTrackAfterPet = true;
        Apply(_behavior.Pet(DateTimeOffset.Now));
        CountMetric(metrics => metrics.CountClick());
        OpenCatMenu();
        e.Handled = true;
    }

    private void HandleCatMouseEnter(object sender, MouseEventArgs e)
    {
        var now = DateTimeOffset.Now;
        if (_pointerDown || _playModeActive || now < _nextMouseNoticeAt)
        {
            return;
        }

        var transition = _behavior.NoticeMouse(now);
        _nextMouseNoticeAt = now + MouseNoticeCooldown;
        if (transition is null)
        {
            return;
        }

        Apply(transition);
        CountMetric(metrics => metrics.CountMouseNotice());
    }

    private void HandleFeedbackElapsed(object? sender, EventArgs e)
    {
        _feedbackTimer.Stop();
        if (!_persistentFeedback)
        {
            _feedbackBubble.Visibility = Visibility.Collapsed;
        }
    }

    private void HandleCatRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_playModeActive)
        {
            return;
        }

        StopPlayWithMiss(DateTimeOffset.Now, "下次再玩");
        e.Handled = true;
    }

    private void OpenReminders()
    {
        if (_reminderWindow != null) { _reminderWindow.Activate(); return; }
        _reminderWindow = new ReminderWindow(_settings, () => _reminders.Enqueue("该起来活动一下啦")) { Owner = this };
        if (_reminderWindow.ShowDialog() == true)
        {
            _settings = _reminderWindow.Settings;
            ShowFeedback("提醒已保存");
        }
        _reminderWindow = null;
    }

    private void StretchCat()
    {
        EndPlayMode();
        HidePersistentFeedback();
        _stretchUntil = DateTimeOffset.Now.AddSeconds(2.4);
        _animationPlayer.Play(CatActionId.WakeStretch);
        _lastAppliedState = CatState.Wake;
    }

    private bool HandleSchedule(DateTimeOffset now)
    {
        var local = now.LocalDateTime;
        var minute = local.Date.AddHours(local.Hour).AddMinutes(local.Minute);
        if (_checkedMinute != minute)
        {
            _checkedMinute = minute;
            foreach (var item in _settings.Items.Where(item => item.IsDue(local)))
                _reminders.Enqueue(item.Text);
        }
        if (now < _stretchUntil) return true;
        if (_stretchUntil != default)
        {
            _stretchUntil = default;
            Apply(_behavior.Start(now));
        }
        if (_notice == null)
        {
            if (!_reminders.TryDequeue(out _notice)) return false;
            _approachUntil = now.AddSeconds(30);
            _holdUntil = default;
        }
        if (_holdUntil == default)
        {
            if (_autoApproach && now < _approachUntil && Distance(CatCenter, FromDevicePoint(_environment.MouseScreenPosition)) > 90)
            {
                WalkToPointerForCodex(_notice, 18);
                if (_lastAppliedState == CatState.Walk) return true;
            }
            _holdUntil = now.AddSeconds(8);
        }
        if (now < _holdUntil)
        {
            HoldForCodex(_notice);
            return true;
        }
        _notice = null;
        LeaveCodexOverride(now);
        return false;
    }

    private void HandleTick(object? sender, EventArgs e)
    {
        var timestamp = Stopwatch.GetTimestamp();
        _movementScale = Math.Min(1, Stopwatch.GetElapsedTime(_lastTick, timestamp).TotalMilliseconds
            / NormalTick.TotalMilliseconds);
        _lastTick = timestamp;
        UpdateBehavior(DateTimeOffset.Now);
        var moving = !_pointerDown && _lastAppliedState is (CatState.Walk or CatState.WindowAvoid or CatState.PlayChase);
        var interval = moving ? MovementTick : NormalTick;
        if (_tickTimer.Interval != interval) _tickTimer.Interval = interval;
    }

    private void UpdateBehavior(DateTimeOffset now)
    {
        if (!_pointerDown && HandleSchedule(now)) return;
        if (_pointerDown)
        {
            return;
        }

        var codexBusy = HandleCodexActivity(now);
        if (_playModeActive)
        {
            HandlePlayTick(now);
            return;
        }

        if (codexBusy)
        {
            return;
        }

        if (_behavior.Current?.State is CatState.TaskbarVisit && IsMouseNearTaskbar())
        {
            _nextTaskbarInterestAt = NextTaskbarInterestAt(now);
            Apply(_behavior.Start(now));
            return;
        }

        if (_pendingMouseTrackAfterPet
            && _behavior.Current?.State is CatState.PetReact
            && now >= _behavior.Current.EndsAt)
        {
            _pendingMouseTrackAfterPet = false;
            _mouseTrackActionId = PickMouseTrackActionId(_mouseTrackActionId, MouseTrackInitialDeadZone);
            Apply(_behavior.TrackMouse(now, _mouseTrackActionId));
            CountMetric(metrics => metrics.CountMouseTrack());
            return;
        }

        if (_behavior.Current?.State is CatState.MouseTrack)
        {
            UpdateMouseTrackDirection();
        }

        if (HandleIdleMouseGlance(now))
        {
            return;
        }

        if (_behavior.Current?.State is CatState.WindowAvoid && MoveTowardWalkTarget())
        {
            Apply(_behavior.Advance(_behavior.Current.EndsAt)!);
            return;
        }

        if (_behavior.Current?.State is CatState.Walk && MoveTowardWalkTarget())
        {
            SettleAfterWalk(now);
            return;
        }

        if (TryStartWindowAvoid(now))
        {
            return;
        }

        var transition = _behavior.Advance(now);
        if (transition is not null)
        {
            Apply(transition);
        }
    }

    private bool HandleCodexActivity(DateTimeOffset now)
    {
        if (now >= _nextCodexPollAt)
        {
            _nextCodexPollAt = now + CodexPollInterval;
            _codexActivity.Poll(now);
            var state = !_codexActivity.IsAvailable ? CodexActivityState.Unavailable
                : _codexActivity.NeedsApproval ? CodexActivityState.NeedsApproval
                : _codexActivity.Working ? CodexActivityState.Working : CodexActivityState.Idle;
            _codexUsage = _codexActivity.Usage is { PrimaryUsed: { } used } usage
                ? new CodexUsageSnapshot((int)Math.Round(100 - used), usage.PrimaryReset,
                    usage.SecondaryUsed is { } secondary ? (int)Math.Round(100 - secondary) : null, usage.SecondaryReset)
                : null;
            UpdateCodexState(state, now);
            if (_agentNotice is null && _codexActivity.TakeNotice() is { } notice)
            {
                _agentNotice = notice;
                _codexCompletionReminderActive = true;
                _codexCompletionReminderEndsAt = now + CodexCompletionReminderDuration;
                EnterCodexOverride();
            }
        }

        if (_codexCompletionReminderActive && _agentNotice is { } currentNotice)
        {
            if (now < _codexCompletionReminderEndsAt)
            {
                var message = currentNotice.Phase switch
                {
                    AgentPhase.Failed => "任务出错了",
                    AgentPhase.NeedsApproval => "需要你批准一下",
                    _ => CreateCodexCompletionMessage()
                };
                if (_autoApproach) WalkToPointerForCodex(message); else HoldForCodex(message);
                return true;
            }
            _agentNotice = null;
            _codexCompletionReminderActive = false;
            LeaveCodexOverride(now);
        }

        // Poll even while playing, but leave the cat's animation and movement to play.
        // Approval and completion notices above still take precedence.
        if (_playModeActive && _codexState is not CodexActivityState.NeedsApproval)
        {
            return false;
        }

        if (_codexState is CodexActivityState.Working)
        {
            HoldForCodex("正在陪你思考…");
            return true;
        }

        if (_codexState is CodexActivityState.NeedsApproval)
        {
            if (_autoApproach) WalkToPointerForCodex("需要你批准一下"); else HoldForCodex("需要你批准一下");
            return true;
        }

        if (_codexCompletionReminderActive)
        {
            if (now < _codexCompletionReminderEndsAt)
            {
                WalkToPointerForCodex(CreateCodexCompletionMessage());
                return true;
            }

            _codexCompletionReminderActive = false;
            LeaveCodexOverride(now);
        }

        return false;
    }

    private void UpdateCodexState(CodexActivityState state, DateTimeOffset now)
    {
        if (state == _codexState)
        {
            return;
        }

        var previous = _codexState;
        _codexState = state;
        AppLogger.Log("CodexActivityChanged", $"{previous}->{state}");

        if (state is CodexActivityState.Working)
        {
            if (_agentNotice is null) _codexCompletionReminderActive = false;
            EnterCodexOverride();
            HoldForCodex("正在陪你思考…");
            return;
        }

        if (state is CodexActivityState.NeedsApproval)
        {
            _codexCompletionReminderActive = false;
            EnterCodexOverride();
            WalkToPointerForCodex("需要你批准一下");
            return;
        }

        if (!_codexCompletionReminderActive)
        {
            LeaveCodexOverride(now);
        }
    }

    private void EnterCodexOverride()
    {
        if (_codexOverrideActive)
        {
            return;
        }

        _codexOverrideActive = true;
        if (_playModeActive)
        {
            EndPlayMode();
        }

        ClearIdleMouseGlance();
        _pendingMouseTrackAfterPet = false;
    }

    private void LeaveCodexOverride(DateTimeOffset now)
    {
        if (!_codexOverrideActive)
        {
            return;
        }

        _codexOverrideActive = false;
        HidePersistentFeedback();
        Apply(_behavior.Start(now));
    }

    private void HoldForCodex(string message)
    {
        EnterCodexOverride();
        if (_lastAppliedState is not CatState.Idle)
        {
            _animationPlayer.Play(CatActionId.IdleSit);
            _lastAppliedState = CatState.Idle;
        }

        ShowPersistentFeedback(message);
    }

    private void WalkToPointerForCodex(string message, double step = WalkStep)
    {
        EnterCodexOverride();
        var pointer = FromDevicePoint(_environment.MouseScreenPosition);
        var target = ClampToDragPosition(new Point(pointer.X - (Width / 2), pointer.Y - (Height / 2)));
        var current = new Point(Left, Top);
        var distance = Distance(current, target);
        if (distance > CatchDistance)
        {
            var facingLeft = target.X < current.X;
            if (_sprite.FacingLeft != facingLeft)
            {
                _sprite.FacingLeft = facingLeft;
                _animationPlayer.RefreshFacing();
            }

            if (_lastAppliedState is not CatState.Walk)
            {
                _animationPlayer.Play(CatActionId.WalkSlow);
                _lastAppliedState = CatState.Walk;
            }

            step *= _movementScale;
            MoveCat(new Point(
                current.X + (target.X - current.X) / distance * step,
                current.Y + (target.Y - current.Y) / distance * step));
        }
        else if (_lastAppliedState is not CatState.Idle)
        {
            _animationPlayer.Play(CatActionId.IdleSit);
            _lastAppliedState = CatState.Idle;
        }

        ShowPersistentFeedback(message);
    }

    private string CreateCodexCompletionMessage()
    {
        if (_codexUsage is not { } usage)
        {
            return "对话完成啦";
        }

        var secondary = usage.SecondaryRemainingPercent is { } weekly
            ? $" · 本周 {weekly}%"
            : string.Empty;
        return $"对话完成啦{Environment.NewLine}5小时剩余 {usage.PrimaryRemainingPercent}%{secondary}";
    }

    private void ShowUsageWindow()
    {
        if (_usageWindow is { IsVisible: true }) { _usageWindow.Activate(); return; }
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "Codex 用量", FontSize = 20, FontWeight = FontWeights.SemiBold });
        var usage = _codexActivity.Usage;
        void AddWindow(double? used, int? minutes, DateTimeOffset? reset)
        {
            if (used is null) return;
            var label = minutes is 300 ? "5 小时" : minutes is 10080 ? "每周" : minutes is { } m ? $"{m} 分钟" : "用量窗口";
            var remaining = Math.Clamp(100 - used.Value, 0, 100);
            panel.Children.Add(new TextBlock { Text = $"{label}剩余 {remaining:0}%", Margin = new Thickness(0, 12, 0, 4) });
            panel.Children.Add(new System.Windows.Controls.ProgressBar { Minimum = 0, Maximum = 100, Value = remaining, Height = 10 });
            if (reset is { } time) panel.Children.Add(new TextBlock { Text = $"重置 {time.ToLocalTime():MM-dd HH:mm}", Margin = new Thickness(0, 3, 0, 0) });
        }
        if (usage is null) panel.Children.Add(new TextBlock { Text = "暂无用量数据，请先运行 Codex 任务。", Margin = new Thickness(0, 12, 0, 0) });
        else
        {
            AddWindow(usage.PrimaryUsed, usage.PrimaryMinutes, usage.PrimaryReset);
            AddWindow(usage.SecondaryUsed, usage.SecondaryMinutes, usage.SecondaryReset);
            var stale = DateTimeOffset.Now - usage.ObservedAt > TimeSpan.FromMinutes(15);
            panel.Children.Add(new TextBlock { Text = $"{(stale ? "数据可能过期 · " : "更新于 ")}{usage.ObservedAt.ToLocalTime():MM-dd HH:mm}", Margin = new Thickness(0, 12, 0, 0) });
        }
        panel.Children.Add(new TextBlock { Text = $"状态 · {_codexState}", Margin = new Thickness(0, 8, 0, 0) });
        var open = new System.Windows.Controls.Button { Content = "打开 Codex", Margin = new Thickness(0, 12, 0, 0) };
        open.Click += (_, _) => OpenCodex();
        panel.Children.Add(open);
        _usageWindow = new Window { Title = "My Cat · Codex 用量", Width = 280, SizeToContent = SizeToContent.Height,
            Content = panel, WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = false };
        _usageWindow.Closed += (_, _) => _usageWindow = null;
        _usageWindow.Show();
    }

    private void OpenCodex()
    {
        try { Process.Start(new ProcessStartInfo("codex://launch") { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        { ShowFeedback("无法打开 Codex"); }
    }

    private void Apply(CatActionTransition transition)
    {
        var previousState = _lastAppliedState;
        var isWalkEndIdle = transition.State is CatState.Idle
            && previousState is CatState.Walk or CatState.EdgePause;

        if (transition.State is CatState.Walk)
        {
            _walkEndMouseGlancePending = false;
            _currentIdleMouseGlanceFromWalkEnd = false;
        }
        else if (isWalkEndIdle)
        {
            _walkEndMouseGlancePending = true;
            _currentIdleMouseGlanceFromWalkEnd = false;
        }
        else if (transition.State is not CatState.Idle)
        {
            _walkEndMouseGlancePending = false;
            _currentIdleMouseGlanceFromWalkEnd = false;
        }

        if (transition.State is CatState.Idle)
        {
            ScheduleIdleMouseGlance(transition.StartedAt);
        }
        else
        {
            ClearIdleMouseGlance();
        }

        if (transition.State is CatState.Walk)
        {
            PickWalkTarget(transition.StartedAt);
        }

        if (transition.State == CatState.PlayReady)
        {
            _sprite.FacingLeft = _toyPosition.X < CatCenter.X;
        }
        else if (transition.State is (CatState.Walk or CatState.WindowAvoid) && _walkTarget.X != Left)
        {
            _sprite.FacingLeft = _walkTarget.X < Left;
        }

        if (transition.State == CatState.PlayReady)
        {
            _animationPlayer.PrepareToPlay(previousState);
        }
        else
        {
            _animationPlayer.Play(transition.State == CatState.WindowAvoid ? CatActionId.WalkSlow : transition.ActionId);
        }
        _lastAppliedState = transition.State;
    }

    private bool HandleIdleMouseGlance(DateTimeOffset now)
    {
        if (_behavior.Current?.State is not CatState.Idle || _behavior.QuietMode)
        {
            ClearIdleMouseGlance();
            return false;
        }

        if (_idleMouseGlanceActive)
        {
            if (_idleMouseGlanceEndsAt is not null && now >= _idleMouseGlanceEndsAt)
            {
                EndIdleMouseGlance(now);
                return false;
            }

            UpdateIdleMouseGlanceDirection();
            return true;
        }

        if (now < _nextIdleMouseGlanceAt)
        {
            return false;
        }

        StartIdleMouseGlance(now);
        return true;
    }

    private void StartIdleMouseGlance(DateTimeOffset now)
    {
        _idleMouseGlanceActive = true;
        _idleMouseGlanceEndsAt = now + IdleMouseGlanceDuration;
        _currentIdleMouseGlanceFromWalkEnd = _walkEndMouseGlancePending;
        _walkEndMouseGlancePending = false;
        _mouseTrackActionId = PickMouseTrackActionId(_mouseTrackActionId, MouseTrackInitialDeadZone);
        _animationPlayer.Play(_mouseTrackActionId);
        CountMetric(metrics => metrics.CountMouseTrack());
    }

    private void EndIdleMouseGlance(DateTimeOffset now)
    {
        _idleMouseGlanceActive = false;
        _idleMouseGlanceEndsAt = null;
        _animationPlayer.Play(CatActionId.IdleSit);
        if (_currentIdleMouseGlanceFromWalkEnd)
        {
            _currentIdleMouseGlanceFromWalkEnd = false;
            _nextIdleMouseGlanceAt = DateTimeOffset.MaxValue;
            return;
        }

        ScheduleIdleMouseGlance(now);
    }

    private void UpdateIdleMouseGlanceDirection()
    {
        var next = PickMouseTrackActionId(_mouseTrackActionId, MouseTrackDeadZone);
        if (next == _mouseTrackActionId)
        {
            return;
        }

        _mouseTrackActionId = next;
        _animationPlayer.Play(next);
    }

    private void ScheduleIdleMouseGlance(DateTimeOffset now)
    {
        _idleMouseGlanceActive = false;
        _idleMouseGlanceEndsAt = null;
        _nextIdleMouseGlanceAt = _behavior.QuietMode
            ? DateTimeOffset.MaxValue
            : now + IdleMouseGlanceMinimumDelay + TimeSpan.FromTicks((long)(_random.NextDouble() * IdleMouseGlanceRandomDelay.Ticks));
    }

    private void ClearIdleMouseGlance()
    {
        _idleMouseGlanceActive = false;
        _idleMouseGlanceEndsAt = null;
        _nextIdleMouseGlanceAt = DateTimeOffset.MaxValue;
    }

    private void SettleAfterWalk(DateTimeOffset now)
    {
        if (_walkPurpose is WalkPurpose.Taskbar)
        {
            var taskbarVisit = _behavior.VisitTaskbar(now, lie: _random.NextDouble() < 0.45);
            _nextTaskbarInterestAt = NextTaskbarInterestAt(now);
            if (taskbarVisit is not null)
            {
                CountMetric(metrics => metrics.CountTaskbarVisit());
                Apply(taskbarVisit);
                return;
            }
        }

        if (_walkPurpose is WalkPurpose.Window)
        {
            var windowPause = _behavior.LingerByWindow(now);
            if (windowPause is not null)
            {
                CountMetric(metrics => metrics.CountWindowLinger());
                Apply(windowPause);
                return;
            }
        }

        Apply(_behavior.ReachWalkEdge(now));
    }

    private void TogglePlayMode()
    {
        if (_playModeActive)
        {
            StopPlayWithMiss(DateTimeOffset.Now, "下次再玩");
            return;
        }

        StartPlayMode(DateTimeOffset.Now);
    }

    private void StartPlayMode(DateTimeOffset now)
    {
        if (_dragging || _pointerDown)
        {
            return;
        }

        _catMenu.IsOpen = false;
        ClearIdleMouseGlance();
        _pendingMouseTrackAfterPet = false;
        var transition = _behavior.StartPlay(now);
        if (transition is null)
        {
            ShowFeedback(_behavior.QuietMode ? "现在安静陪着你" : "等放下再玩");
            return;
        }

        _playModeActive = true;
        // Allow a deliberate play request while the agent is working.
        _codexOverrideActive = false;
        EnsureToyWindow();
        UpdateToyPosition();
        Apply(transition);
        RefreshPlayMenu();
    }

    private void HandlePlayTick(DateTimeOffset now)
    {
        if ((_behavior.Current?.State is CatState.PlayReady or CatState.PlayChase) && IsRightButtonDown())
        {
            StopPlayWithMiss(now, "下次再玩");
            return;
        }

        if (_behavior.QuietMode)
        {
            EndPlayMode();
            Apply(_behavior.SetQuietMode(true, now));
            return;
        }

        UpdateToyPosition();

        if (_behavior.Current?.State is CatState.PlayReady)
        {
            UpdateToyFacing();
            if (_animationPlayer.Finished)
            {
                _playEndsAt = now + PlayDuration;
                Apply(_behavior.ChaseToy(now));
            }

            return;
        }

        if (_behavior.Current?.State is CatState.PlayChase)
        {
            MoveTowardToy();
            if (Distance(CatCenter, _toyPosition) <= CatchDistance)
            {
                EndPlayWithTransition(_behavior.CatchToy(now), "抓到了！");
                return;
            }

            if (now >= _playEndsAt)
            {
                StopPlayWithMiss(now, "下次再玩");
            }

            return;
        }

        if (_behavior.Current?.State is CatState.PlayCatch or CatState.PlayMiss)
        {
            var transition = _behavior.Advance(now);
            if (transition is not null)
            {
                _playModeActive = false;
                RefreshPlayMenu();
                Apply(transition);
            }

            return;
        }

        EndPlayMode();
    }

    private void StopPlayWithMiss(DateTimeOffset now, string feedback)
    {
        if (!_playModeActive)
        {
            return;
        }

        EndPlayWithTransition(_behavior.MissToy(now), feedback);
    }

    private void EndPlayWithTransition(CatActionTransition transition, string feedback)
    {
        CloseToyWindow();
        Apply(transition);
        ShowFeedback(feedback);
    }

    private void EndPlayMode()
    {
        _playModeActive = false;
        CloseToyWindow();
        RefreshPlayMenu();
    }

    private void EnsureToyWindow()
    {
        if (_toyWindow is not null)
        {
            return;
        }

        _toyWindow = new ToyCursorWindow(_animationCatalog.YarnBellToyPath, ToyWindowSize)
        {
            Owner = this
        };
        _toyWindow.Show();
    }

    private void CloseToyWindow()
    {
        if (_toyWindow is null)
        {
            return;
        }

        _toyWindow.Close();
        _toyWindow = null;
    }

    private void UpdateToyPosition()
    {
        _toyPosition = ClampToyCenter(FromDevicePoint(_environment.MouseScreenPosition));
        _toyWindow?.MoveCenterTo(_toyPosition, _environment.FullScreenBounds);
    }

    private Point ClampToyCenter(Point candidate)
    {
        var screen = _environment.FullScreenBounds;
        var half = ToyWindowSize / 2;
        return new Point(
            Math.Clamp(candidate.X, screen.Left + half, screen.Right - half),
            Math.Clamp(candidate.Y, screen.Top + half, screen.Bottom - half));
    }

    private void UpdateToyFacing()
    {
        var offset = _toyPosition.X - CatCenter.X;
        if (Math.Abs(offset) < ToyWindowSize / 4) return;
        var facingLeft = offset < 0;
        if (_sprite.FacingLeft == facingLeft) return;

        _sprite.FacingLeft = facingLeft;
        _animationPlayer.RefreshFacing();
    }

    private void MoveTowardToy()
    {
        var current = new Point(Left, Top);
        var target = ClampToDragPosition(new Point(
            _toyPosition.X - (Width / 2),
            _toyPosition.Y - (Height / 2)));
        var deltaX = target.X - current.X;
        var deltaY = target.Y - current.Y;
        var distance = Distance(current, target);
        UpdateToyFacing();

        var step = PlayStep * _movementScale;
        if (distance <= step)
        {
            MoveCat(target);
            return;
        }

        var candidate = ClampToDragPosition(new Point(
            current.X + ((deltaX / distance) * step),
            current.Y + ((deltaY / distance) * step)));
        MoveCat(candidate);
    }

    private void MoveCat(Point target)
    {
        var distance = Distance(new Point(Left, Top), target);
        Left = target.X;
        Top = target.Y;
        _animationPlayer.AdvanceWalk(distance);
    }

    private Point CatCenter => new(Left + (Width / 2), Top + (Height / 2));

    private Grid CreateCatSurface()
    {
        var surface = new Grid
        {
            Width = Width,
            Height = Height
        };

        surface.Children.Add(_sprite);
        surface.Children.Add(_feedbackBubble);
        return surface;
    }

    private ContextMenu CreateCatMenu()
    {
        var menu = new ContextMenu
        {
            Placement = PlacementMode.Top,
            PlacementTarget = _sprite,
            HasDropShadow = true,
            Background = new SolidColorBrush(Color.FromRgb(255, 248, 235)),
            Foreground = new SolidColorBrush(Color.FromRgb(69, 54, 46)),
            FontSize = 13
        };

        menu.Items.Add(MenuItem("摸摸它", () =>
        {
            Apply(_behavior.Pet(DateTimeOffset.Now));
            CountMetric(metrics => metrics.CountClick());
        }));

        _playMenuItem = MenuItem("和它玩一会儿", TogglePlayMode);
        menu.Items.Add(_playMenuItem);

        var tellMenu = new MenuItem { Header = "告诉它" };
        tellMenu.Items.Add(MenuItem("我家猫在睡觉", () => Record(CatEventType.Rest, CatEventSource.DesktopCatMenu)));
        tellMenu.Items.Add(MenuItem("我家猫在玩", () => Record(CatEventType.Activity, CatEventSource.DesktopCatMenu)));
        tellMenu.Items.Add(MenuItem("我家猫在陪我", () => Record(CatEventType.Accompany, CatEventSource.DesktopCatMenu)));
        menu.Items.Add(tellMenu);
        menu.Items.Add(MenuItem("调整作息", OpenBehaviorSettings));
        menu.Items.Add(MenuItem("伸懒腰", StretchCat));
        menu.Items.Add(MenuItem("提醒与启动", OpenReminders));
        menu.Items.Add(MenuItem("查看 Codex 用量", ShowUsageWindow));
        _quietModeMenuItem = MenuItem("安静一会儿", () => SetQuietMode(!_behavior.QuietMode));
        menu.Items.Add(_quietModeMenuItem);

        return menu;
    }

    private static MenuItem MenuItem(string header, Action action)
    {
        var item = new MenuItem
        {
            Header = header,
            Padding = new Thickness(10, 5, 10, 5)
        };
        item.Click += (_, _) => action();
        return item;
    }

    private Border CreateFeedbackBubble()
    {
        _feedbackText.Foreground = Brushes.White;
        _feedbackText.FontSize = 13;
        _feedbackText.FontWeight = FontWeights.SemiBold;
        _feedbackText.TextAlignment = TextAlignment.Center;
        _feedbackText.TextWrapping = TextWrapping.Wrap;
        _feedbackText.MaxWidth = 168;

        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(232, 87, 67, 55)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(118, 255, 242, 214)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 5, 0, 0),
            Padding = new Thickness(10, 4, 10, 4),
            Child = _feedbackText,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = true
        };
    }

    private void OpenCatMenu()
    {
        RefreshPlayMenu();
        _catMenu.PlacementTarget = _sprite;
        _catMenu.IsOpen = true;
    }

    private void OpenBehaviorSettings()
    {
        try
        {
            if (_behaviorSettingsWindow is { IsVisible: true })
            {
                _behaviorSettingsWindow.Activate();
                return;
            }

            RefreshHabitProfile();
            _behaviorSettingsWindow = new BehaviorSettingsWindow(
                _behavior.HabitProfile,
                _behaviorSettings,
                _behavior.QuietMode,
                SaveBehaviorSettings)
            {
                Owner = this
            };
            _behaviorSettingsWindow.Closed += (_, _) => _behaviorSettingsWindow = null;
            _behaviorSettingsWindow.Show();
        }
        catch (Exception ex)
        {
            AppLogger.LogException("BehaviorSettingsOpenFailed", ex);
            _behaviorSettingsWindow = null;
            System.Windows.MessageBox.Show(
                this,
                $"调整作息暂时没有打开成功：{ex.Message}",
                "My Cat",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void Record(CatEventType eventType, string source)
    {
        try
        {
            _eventStore.Append(CatObservationEvent.Create(eventType, DateTimeOffset.Now, source));
            var latest = _eventStore.ReadAll().Last();
            RefreshHabitProfile();
            CountMetric(metrics => metrics.CountTell());
            Apply(_behavior.ReactToObservation(eventType, DateTimeOffset.Now));
            var feedback = _learningFeedback.TryCreate(_behavior.HabitProfile, latest);
            if (feedback is not null)
            {
                SaveLearningState();
                ShowFeedback(feedback.Text);
                return;
            }

            ShowFeedback(eventType switch
            {
                CatEventType.Rest => "它记住困意了",
                CatEventType.Activity => "它听见玩心了",
                CatEventType.Accompany => "它靠近一点",
                _ => "已记下"
            });
        }
        catch (IOException ex)
        {
            AppLogger.LogException("RecordSaveFailed", ex);
            ShowFeedback("这次没记上");
        }
        catch (UnauthorizedAccessException ex)
        {
            AppLogger.LogException("RecordSaveFailed", ex);
            ShowFeedback("这次没记上");
        }
    }

    private void ShowFeedback(string text)
    {
        _persistentFeedback = false;
        _feedbackText.Text = text;
        _feedbackBubble.Visibility = Visibility.Visible;
        _feedbackTimer.Stop();
        _feedbackTimer.Start();
    }

    private void ShowPersistentFeedback(string text)
    {
        if (_feedbackText.Text == text && _feedbackBubble.Visibility is Visibility.Visible && _persistentFeedback)
        {
            return;
        }

        _persistentFeedback = true;
        _feedbackTimer.Stop();
        _feedbackText.Text = text;
        _feedbackBubble.Visibility = Visibility.Visible;
    }

    private void HidePersistentFeedback()
    {
        _persistentFeedback = false;
        _feedbackTimer.Stop();
        _feedbackBubble.Visibility = Visibility.Collapsed;
    }

    private void LoadLearningState()
    {
        try
        {
            RefreshHabitProfile();
            _learningFeedback = new CatLearningFeedbackTracker(_learningStateStore.Read().SeenFeedbackKeys);
        }
        catch (IOException ex)
        {
            AppLogger.LogException("LearningStateLoadFailed", ex);
            _learningFeedback = new CatLearningFeedbackTracker();
        }
        catch (UnauthorizedAccessException ex)
        {
            AppLogger.LogException("LearningStateLoadFailed", ex);
            _learningFeedback = new CatLearningFeedbackTracker();
        }
    }

    private void LoadBehaviorSettings()
    {
        try
        {
            _behaviorSettings = _behaviorSettingsStore.Read();
            _behavior.BehaviorSettings = _behaviorSettings;
        }
        catch (IOException ex)
        {
            AppLogger.LogException("BehaviorSettingsLoadFailed", ex);
            _behaviorSettings = CatBehaviorSettings.Empty;
            _behavior.BehaviorSettings = _behaviorSettings;
        }
        catch (UnauthorizedAccessException ex)
        {
            AppLogger.LogException("BehaviorSettingsLoadFailed", ex);
            _behaviorSettings = CatBehaviorSettings.Empty;
            _behavior.BehaviorSettings = _behaviorSettings;
        }
    }

    private void LoadMetrics()
    {
        try
        {
            _metrics = _metricsStore.Read();
        }
        catch (IOException ex)
        {
            AppLogger.LogException("MetricsLoadFailed", ex);
            _metrics = CatInteractionMetrics.Empty;
        }
        catch (UnauthorizedAccessException ex)
        {
            AppLogger.LogException("MetricsLoadFailed", ex);
            _metrics = CatInteractionMetrics.Empty;
        }
    }

    private void RefreshHabitProfile()
    {
        _behavior.HabitProfile = CatHabitProfile.FromEvents(_eventStore.ReadAll());
        _behavior.BehaviorSettings = _behaviorSettings;
    }

    private void SaveBehaviorSettings(CatBehaviorSettings settings)
    {
        try
        {
            _behaviorSettingsStore.Write(settings);
        }
        catch (IOException ex)
        {
            AppLogger.LogException("BehaviorSettingsSaveFailed", ex);
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            AppLogger.LogException("BehaviorSettingsSaveFailed", ex);
            throw;
        }

        _behaviorSettings = settings;
        _behavior.BehaviorSettings = settings;
        ShowFeedback("作息已更新");
    }

    private void SaveLearningState()
    {
        try
        {
            _learningStateStore.Write(new CatLearningState(_learningFeedback.SeenKeys.OrderBy(key => key).ToArray()));
        }
        catch (IOException ex)
        {
            AppLogger.LogException("LearningStateSaveFailed", ex);
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            AppLogger.LogException("LearningStateSaveFailed", ex);
            throw;
        }
    }

    private void CountMetric(Func<CatInteractionMetrics, CatInteractionMetrics> count)
    {
        try
        {
            _metrics = count(_metrics);
            _metricsStore.Write(_metrics);
        }
        catch (IOException ex)
        {
            AppLogger.LogException("MetricsSaveFailed", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            AppLogger.LogException("MetricsSaveFailed", ex);
        }
    }

    private void SetQuietMode(bool enabled)
    {
        var wasQuiet = _behavior.QuietMode;
        if (enabled && _playModeActive)
        {
            EndPlayMode();
        }

        Apply(_behavior.SetQuietMode(enabled, DateTimeOffset.Now));
        if (_quietModeMenuItem is not null)
        {
            _quietModeMenuItem.Header = enabled ? "恢复陪伴" : "安静一会儿";
        }

        if (enabled && !wasQuiet)
        {
            CountMetric(metrics => metrics.CountQuietModeEnable());
        }

        _trayIcon.SetQuietMode(enabled);
        ShowFeedback(enabled ? "安静陪着你" : "回来陪你");
    }

    private void RefreshPlayMenu()
    {
        if (_playMenuItem is not null)
        {
            _playMenuItem.Header = _playModeActive ? "停止玩耍" : "和它玩一会儿";
        }
    }

    private void ShowAbout()
    {
        System.Windows.MessageBox.Show(
            this,
            $"{ProductInfo.Name} {ProductInfo.Version}{Environment.NewLine}{Environment.NewLine}" +
            $"数据目录：{AppPaths.DataDirectory}{Environment.NewLine}" +
            $"日志目录：{AppPaths.LogDirectory}",
            $"关于 {ProductInfo.Name}",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void ShowChatGptConnection()
    {
        var available = _codexActivity.IsAvailable;
        var stateText = !available
            ? "未检测到 ChatGPT/Codex 本地任务目录"
            : _codexState switch
            {
                CodexActivityState.Working => "已连接 · 对话进行中",
                CodexActivityState.NeedsApproval => "已连接 · 正在等待权限批准",
                _ => "已连接 · 当前空闲"
            };
        var help = available
            ? "无需 API Key，小猫会自动读取本机任务状态。"
            : "请先安装并运行 ChatGPT 桌面应用的 Codex/Work 功能或 Codex CLI。若使用自定义目录，可设置 MYCAT_CODEX_HOME 后重启小猫。";

        System.Windows.MessageBox.Show(
            this,
            $"{stateText}{Environment.NewLine}{Environment.NewLine}" +
            $"检测目录：{_codexActivity.SessionsDirectory}{Environment.NewLine}{Environment.NewLine}" +
            help,
            "ChatGPT 联动状态",
            MessageBoxButton.OK,
            available ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void OpenDirectory(string path, string label)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLogger.LogException($"{label}OpenFailed", ex);
            ShowFeedback($"{label}没有打开");
        }
    }

    private void PositionNearWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        Left = Math.Max(workArea.Left + SafeMargin, workArea.Right - Width - 112);
        Top = Math.Max(workArea.Top + SafeMargin, workArea.Bottom - Height - SafeMargin);
    }

    private void RememberPlacement()
    {
        _preferredPlacement = new Point(Left, Top);
        _preferredPlacementUntil = DateTimeOffset.Now + DragPlacementMemory;
        _walkTarget = _preferredPlacement.Value;
        _walkPurpose = WalkPurpose.Placed;
    }

    private bool HasPassedDragThreshold(Point pointer)
    {
        return Math.Abs(pointer.X - _dragStartScreen.X) >= DragStartThreshold
            || Math.Abs(pointer.Y - _dragStartScreen.Y) >= DragStartThreshold;
    }

    private Point GetPointerScreenPosition(MouseEventArgs e)
    {
        return FromDevicePoint(PointToScreen(e.GetPosition(this)));
    }

    private Point FromDevicePoint(Point point)
    {
        var source = PresentationSource.FromVisual(this);
        return source?.CompositionTarget?.TransformFromDevice.Transform(point) ?? point;
    }

    private Point ClampToSafePosition(Point candidate)
    {
        var safe = GetSafePositionBounds();
        return new Point(
            Math.Clamp(candidate.X, safe.Left, safe.Right),
            Math.Clamp(candidate.Y, safe.Top, safe.Bottom));
    }

    private Point ClampToDragPosition(Point candidate)
    {
        var screen = GetFullScreenPositionBounds();
        return new Point(
            Math.Clamp(candidate.X, screen.Left, screen.Right),
            Math.Clamp(candidate.Y, screen.Top, screen.Bottom));
    }

    private Point ClampWalkPosition(Point candidate)
    {
        return _walkPurpose is WalkPurpose.Taskbar or WalkPurpose.WindowAvoid
            ? ClampToDragPosition(candidate)
            : ClampToSafePosition(candidate);
    }

    private Rect GetSafePositionBounds()
    {
        var workArea = SystemParameters.WorkArea;
        var maximumLeft = Math.Max(workArea.Left + SafeMargin, workArea.Right - Width - SafeMargin);
        var maximumTop = Math.Max(workArea.Top + SafeMargin, workArea.Bottom - Height - SafeMargin);
        return new Rect(
            workArea.Left + SafeMargin,
            workArea.Top + SafeMargin,
            maximumLeft - workArea.Left - SafeMargin,
            maximumTop - workArea.Top - SafeMargin);
    }

    private Rect GetFullScreenPositionBounds()
    {
        var screen = _environment.FullScreenBounds;
        var maximumLeft = Math.Max(screen.Left, screen.Right - Width);
        var maximumTop = Math.Max(screen.Top, screen.Bottom - Height);
        return new Rect(
            screen.Left,
            screen.Top,
            maximumLeft - screen.Left,
            maximumTop - screen.Top);
    }

    private void PickWalkTarget(DateTimeOffset now)
    {
        if (!_behavior.QuietMode && now >= _nextWindowInterestAt)
        {
            if (TryPickWindowTarget(out var windowTarget))
            {
                _walkTarget = windowTarget;
                _walkPurpose = WalkPurpose.Window;
                _nextWindowInterestAt = now + WindowVisitCooldown;
                return;
            }

            _nextWindowInterestAt = now + WindowVisitRetry;
        }

        if (_preferredPlacement is { } placement && now < _preferredPlacementUntil)
        {
            _walkTarget = PickNear(placement, 118);
            _walkPurpose = WalkPurpose.Placed;
            return;
        }

        if (!_behavior.QuietMode && now >= _nextTaskbarInterestAt && TryPickTaskbarTarget(out var taskbarTarget))
        {
            _walkTarget = taskbarTarget;
            _walkPurpose = WalkPurpose.Taskbar;
            return;
        }

        _walkTarget = PickWideRoamTarget();
        _walkPurpose = WalkPurpose.Roam;
    }

    private Point PickNear(Point anchor, double radius)
    {
        return ClampToSafePosition(new Point(
            anchor.X + NextOffset(radius),
            anchor.Y + NextOffset(radius * 0.55)));
    }

    private Point PickWideRoamTarget()
    {
        var safe = GetSafePositionBounds();
        var current = new Point(Left, Top);
        var minimumTravel = Math.Max(160, Math.Min(safe.Width, safe.Height) * 0.38);
        var fallback = current;

        for (var attempt = 0; attempt < 8; attempt++)
        {
            fallback = new Point(
                NextBetween(safe.Left, safe.Right),
                NextBetween(safe.Top, safe.Bottom));
            if (Distance(current, fallback) >= minimumTravel)
            {
                break;
            }
        }

        return ClampToSafePosition(fallback);
    }

    private bool MoveTowardWalkTarget()
    {
        var current = new Point(Left, Top);
        var deltaX = _walkTarget.X - current.X;
        var deltaY = _walkTarget.Y - current.Y;
        var distance = Distance(current, _walkTarget);

        var step = WalkStep * _movementScale;
        if (distance <= step)
        {
            MoveCat(_walkTarget);
            return true;
        }

        if (deltaX != 0 && _sprite.FacingLeft != (deltaX < 0))
        {
            _sprite.FacingLeft = deltaX < 0;
            _animationPlayer.RefreshFacing();
        }
        var candidate = ClampWalkPosition(new Point(
            current.X + ((deltaX / distance) * step),
            current.Y + ((deltaY / distance) * step)));
        if (candidate == current)
        {
            return true;
        }

        MoveCat(candidate);
        return false;
    }

    private bool TryPickWindowTarget(out Point target)
    {
        target = default;
        var foreground = _environment.GetForegroundWindowSnapshot(new WindowInteropHelper(this).Handle, FromDevicePoint);
        if (foreground is null)
        {
            return false;
        }

        var windowRect = foreground.Value.Rect;
        if (windowRect.Width < Width || windowRect.Height < Height / 2)
        {
            return false;
        }

        var safe = GetSafePositionBounds();
        var candidates = new[]
        {
            new Point(windowRect.Right + 10, windowRect.Bottom - Height),
            new Point(windowRect.Left - Width - 10, windowRect.Bottom - Height),
            new Point(windowRect.Right - Width - 28, windowRect.Bottom - Height + 22)
        };

        foreach (var candidate in candidates)
        {
            var clamped = ClampToSafePosition(candidate);
            if (safe.Contains(clamped) && Distance(new Point(Left, Top), clamped) > 24)
            {
                target = clamped;
                return true;
            }
        }

        return false;
    }

    private bool TryStartWindowAvoid(DateTimeOffset now)
    {
        var foreground = _environment.GetForegroundWindowSnapshot(new WindowInteropHelper(this).Handle, FromDevicePoint);
        if (foreground is null)
        {
            _lastForegroundWindow = null;
            return false;
        }

        var previous = _lastForegroundWindow;
        _lastForegroundWindow = foreground;
        if (now < _nextWindowAvoidAt
            || previous is null
            || previous.Value.Handle != foreground.Value.Handle
            || !HasWindowMoved(previous.Value.Rect, foreground.Value.Rect)
            || !IsCatNearWindowEdge(foreground.Value.Rect))
        {
            return false;
        }

        var startle = _behavior.StartleFromWindow(now);
        if (startle is null)
        {
            return false;
        }

        _walkTarget = PickWindowAvoidTarget(foreground.Value.Rect);
        _walkPurpose = WalkPurpose.WindowAvoid;
        _nextWindowAvoidAt = now + WindowAvoidCooldown;
        CountMetric(metrics => metrics.CountWindowAvoid());
        Apply(startle);
        return true;
    }

    private bool TryPickTaskbarTarget(out Point target)
    {
        target = default;
        var taskbar = _environment.BottomTaskbarBounds;
        if (taskbar is null)
        {
            return false;
        }

        var x = NextBetween(taskbar.Value.Left + TaskbarLeftGuard, taskbar.Value.Right - TaskbarRightGuard - Width);
        var y = taskbar.Value.Top - Height + 8;
        target = ClampToDragPosition(new Point(x, y));
        return true;
    }

    private void SnapPlacementToEdge()
    {
        var current = new Point(Left, Top);
        if (TrySnapToForegroundWindow(current, out var windowSnap)
            || TrySnapToBottomTaskbar(current, out windowSnap))
        {
            Left = windowSnap.X;
            Top = windowSnap.Y;
        }
    }

    private bool TrySnapToForegroundWindow(Point current, out Point snapped)
    {
        snapped = default;
        var foreground = _environment.GetForegroundWindowSnapshot(new WindowInteropHelper(this).Handle, FromDevicePoint);
        if (foreground is null)
        {
            return false;
        }

        var windowRect = foreground.Value.Rect;
        if (windowRect.Width < Width / 2 || windowRect.Height < Height / 3)
        {
            return false;
        }

        var foot = CatFootPoint(current);
        var candidates = new List<EdgeSnapCandidate>(4);
        AddHorizontalWindowSnap(candidates, foot, windowRect.Top, windowRect.Left, windowRect.Right);
        AddHorizontalWindowSnap(candidates, foot, windowRect.Bottom, windowRect.Left, windowRect.Right);
        AddVerticalWindowSnap(candidates, foot, windowRect.Left, windowRect.Top, windowRect.Bottom);
        AddVerticalWindowSnap(candidates, foot, windowRect.Right, windowRect.Top, windowRect.Bottom);

        if (candidates.Count == 0)
        {
            return false;
        }

        snapped = ClampToDragPosition(candidates.OrderBy(candidate => candidate.Distance).First().Position);
        return true;
    }

    private bool TrySnapToBottomTaskbar(Point current, out Point snapped)
    {
        snapped = default;
        var taskbar = _environment.BottomTaskbarBounds;
        if (taskbar is null)
        {
            return false;
        }

        var foot = CatFootPoint(current);
        if (Math.Abs(foot.Y - taskbar.Value.Top) > TaskbarEdgeSnapDistance
            || foot.X < taskbar.Value.Left
            || foot.X > taskbar.Value.Right)
        {
            return false;
        }

        var x = current.X;
        var protectedLeft = taskbar.Value.Left + TaskbarLeftGuard;
        var protectedRight = taskbar.Value.Right - TaskbarRightGuard;
        if (x >= protectedLeft && x + Width <= protectedRight)
        {
            x = Math.Clamp(x, protectedLeft, protectedRight - Width);
        }

        snapped = ClampToDragPosition(new Point(x, taskbar.Value.Top - EdgeSnapInset - CatFootAnchorYOffset));
        return true;
    }

    private void AddHorizontalWindowSnap(List<EdgeSnapCandidate> candidates, Point foot, double edgeY, double left, double right)
    {
        var distance = Math.Abs(foot.Y - edgeY);
        if (distance > WindowEdgeSnapDistance || foot.X < left - WindowEdgeSnapDistance || foot.X > right + WindowEdgeSnapDistance)
        {
            return;
        }

        var x = Math.Clamp(foot.X - (Width / 2), left - (Width / 2), right - (Width / 2));
        candidates.Add(new EdgeSnapCandidate(
            distance,
            new Point(x, edgeY - EdgeSnapInset - CatFootAnchorYOffset)));
    }

    private void AddVerticalWindowSnap(List<EdgeSnapCandidate> candidates, Point foot, double edgeX, double top, double bottom)
    {
        var distance = Math.Abs(foot.X - edgeX);
        if (distance > WindowEdgeSnapDistance || foot.Y < top - WindowEdgeSnapDistance || foot.Y > bottom + WindowEdgeSnapDistance)
        {
            return;
        }

        var y = Math.Clamp(foot.Y - CatFootAnchorYOffset, top - CatFootAnchorYOffset, bottom - CatFootAnchorYOffset);
        candidates.Add(new EdgeSnapCandidate(
            distance,
            new Point(edgeX - (Width / 2), y)));
    }

    private Point CatFootPoint(Point catTopLeft)
    {
        return new Point(catTopLeft.X + (Width / 2), catTopLeft.Y + CatFootAnchorYOffset);
    }

    private double CatFootAnchorYOffset => Height - CatFootAnchorInset;

    private bool IsMouseNearTaskbar()
    {
        var taskbar = _environment.BottomTaskbarBounds;
        if (taskbar is null)
        {
            return false;
        }

        var mouse = FromDevicePoint(_environment.MouseScreenPosition);
        var inflated = taskbar.Value;
        inflated.Inflate(TaskbarMouseExitDistance, TaskbarMouseExitDistance);
        return inflated.Contains(mouse);
    }

    private DateTimeOffset NextTaskbarInterestAt(DateTimeOffset now)
    {
        return now + TaskbarVisitMinimumCooldown + TimeSpan.FromTicks((long)(_random.NextDouble() * TaskbarVisitRandomCooldown.Ticks));
    }

    private void UpdateMouseTrackDirection()
    {
        var next = PickMouseTrackActionId(_mouseTrackActionId, MouseTrackDeadZone);
        if (next == _mouseTrackActionId)
        {
            return;
        }

        _mouseTrackActionId = next;
        Apply(_behavior.RetargetMouse(next));
    }

    private CatActionId PickMouseTrackActionId(CatActionId fallback, double deadZone)
    {
        var mouse = FromDevicePoint(_environment.MouseScreenPosition);
        var center = new Point(Left + (Width / 2), Top + (Height / 2));
        var dx = mouse.X - center.X;
        var dy = mouse.Y - center.Y;
        if (Math.Abs(dx) < deadZone && Math.Abs(dy) < deadZone)
        {
            return fallback;
        }

        var horizontal = Math.Abs(dx);
        var vertical = Math.Abs(dy);
        var wasHorizontal = fallback == CatActionId.MouseTrackLeft || fallback == CatActionId.MouseTrackRight;
        if (deadZone == MouseTrackDeadZone && Math.Abs(horizontal - vertical) < 12)
        {
            return fallback;
        }

        if (horizontal >= vertical)
        {
            if (wasHorizontal && horizontal < deadZone) return fallback;
            _sprite.FacingLeft = dx < 0;
            return dx < 0 ? CatActionId.MouseTrackLeft : CatActionId.MouseTrackRight;
        }

        return dy < 0 ? CatActionId.MouseTrackUp : CatActionId.MouseTrackDown;
    }

    private Point PickWindowAvoidTarget(Rect windowRect)
    {
        var cat = new Rect(Left, Top, Width, Height);
        var windowCenter = new Point(windowRect.Left + (windowRect.Width / 2), windowRect.Top + (windowRect.Height / 2));
        var catCenter = new Point(cat.Left + (cat.Width / 2), cat.Top + (cat.Height / 2));
        var direction = catCenter.X < windowCenter.X ? -1 : 1;
        return ClampToSafePosition(new Point(Left + (direction * 150), Top + NextOffset(26)));
    }

    private bool IsCatNearWindowEdge(Rect windowRect)
    {
        var cat = new Rect(Left, Top, Width, Height);
        var nearWindow = windowRect;
        nearWindow.Inflate(WindowEdgeAwarenessDistance, WindowEdgeAwarenessDistance);
        if (!nearWindow.IntersectsWith(cat))
        {
            return false;
        }

        var insideWindow = windowRect;
        insideWindow.Inflate(-WindowEdgeAwarenessDistance, -WindowEdgeAwarenessDistance);
        return !insideWindow.Contains(cat);
    }

    private static bool HasWindowMoved(Rect previous, Rect current)
    {
        return Math.Abs(previous.Left - current.Left) >= 4
            || Math.Abs(previous.Top - current.Top) >= 4
            || Math.Abs(previous.Width - current.Width) >= 4
            || Math.Abs(previous.Height - current.Height) >= 4;
    }

    private double NextOffset(double radius)
    {
        return (_random.NextDouble() * radius * 2) - radius;
    }

    private double NextBetween(double minimum, double maximum)
    {
        return maximum <= minimum
            ? minimum
            : minimum + (_random.NextDouble() * (maximum - minimum));
    }

    private static double Distance(Point first, Point second)
    {
        var x = second.X - first.X;
        var y = second.Y - first.Y;
        return Math.Sqrt((x * x) + (y * y));
    }

    private static bool IsRightButtonDown() => (GetAsyncKeyState(VkRButton) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    private enum WalkPurpose
    {
        Roam,
        Placed,
        Window,
        WindowAvoid,
        Taskbar
    }

    private readonly record struct EdgeSnapCandidate(double Distance, Point Position);
}
