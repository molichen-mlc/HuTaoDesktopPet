using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace HuTaoDesktopPet;

public partial class MainWindow : Window
{
    private const int CellWidth = 192;
    private const int CellHeight = 208;
    private const double ProximityEnterRadius = 300;
    private const double ProximityExitRadius = 720;
    private const string AutoStartRegistryName = "HuTaoDesktopPet";

    private readonly DispatcherTimer _frameTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _autoActionTimer = new() { Interval = TimeSpan.FromSeconds(13.2) };
    private readonly Stopwatch _stateClock = Stopwatch.StartNew();
    private readonly Random _random = new();
    private readonly PetSettings _settings;
    private readonly BitmapImage _atlas;
    private readonly BitmapSource?[,] _frameCache = new BitmapSource?[11, 8];
    private readonly WinForms.NotifyIcon _trayIcon;

    private PetAnimation _animation = PetAnimations.All["idle"];
    private int _frameIndex;
    private long _frameStartedAt;
    private bool _isTransient;
    private bool _isHeld;
    private long _transientEndsAt;
    private bool _isPointerInside;
    private long _hoverStartedAt;
    private bool _isPetting;
    private long _pettingEndsAt;
    private bool _isCursorNearby;
    private int _lookDirectionIndex = -1;
    private long _lastCursorPollAt;
    private int _renderedRow = -1;
    private int _renderedColumn = -1;
    private bool _mousePressed;
    private bool _isDragging;
    private System.Windows.Point _pressScreenPoint;
    private double _pressWindowLeft;
    private double _pressWindowTop;
    private double _lastDragDirectionX;
    private long _bubbleEndsAt;
    private bool _nextAmbientActionIsWave = true;

    public MainWindow()
    {
        InitializeComponent();

        _settings = PetSettings.Load();
        _atlas = LoadAtlas();
        _trayIcon = CreateTrayIcon();

        Loaded += OnLoaded;
        Closing += OnClosing;
        MouseEnter += OnMouseEnter;
        MouseLeave += OnMouseLeave;
        MouseLeftButtonDown += OnMouseLeftButtonDown;
        MouseLeftButtonUp += OnMouseLeftButtonUp;
        MouseMove += OnMouseMove;
        MouseRightButtonUp += (_, _) => BuildPetContextMenu().IsOpen = true;

        _frameTimer.Tick += OnFrameTick;
        _autoActionTimer.Tick += OnAutoActionTick;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplySettings();
        SetAnimation("idle");
        RenderFrame(0, 0);
        _frameTimer.Start();
        if (_settings.AutoActions)
        {
            _autoActionTimer.Start();
        }
    }

    private static BitmapImage LoadAtlas()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "spritesheet.png");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("找不到小胡桃精灵图。", path);
        }

        var image = new BitmapImage();
        using var stream = File.OpenRead(path);
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void ApplySettings()
    {
        Topmost = _settings.AlwaysOnTop;
        SetPetScale(_settings.Scale, save: false);

        var workArea = SystemParameters.WorkArea;
        Left = _settings.Left is { } left
            ? Math.Clamp(left, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width))
            : workArea.Right - Width - 24;
        Top = _settings.Top is { } top
            ? Math.Clamp(top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - Height))
            : workArea.Bottom - Height - 24;
    }

    private void OnFrameTick(object? sender, EventArgs e)
    {
        var now = _stateClock.ElapsedMilliseconds;
        UpdateCursorState(now);

        if (_bubbleEndsAt > 0 && now >= _bubbleEndsAt)
        {
            SpeechBubble.Visibility = Visibility.Collapsed;
            _bubbleEndsAt = 0;
        }

        if (_isPointerInside
            && !_isDragging
            && !_isTransient
            && !_isHeld
            && now - _hoverStartedAt >= 320)
        {
            if (!_isPetting)
            {
                SetAnimation("idle");
            }
            _isPetting = true;
            _pettingEndsAt = long.MaxValue;
        }
        else if (!_isPointerInside && _pettingEndsAt > 0 && now >= _pettingEndsAt)
        {
            _isPetting = false;
            _pettingEndsAt = 0;
        }

        if (_isTransient && now >= _transientEndsAt)
        {
            _isTransient = false;
            SetAnimation("idle");
        }

        var animationOwnsFrame = _isDragging || _isTransient || _isHeld;
        var isAmbientIdle = !animationOwnsFrame && !_isPetting && _animation.Id == "idle";
        if (animationOwnsFrame || _isPetting || isAmbientIdle)
        {
            AdvanceAnimation(now);
        }

        if (!_isDragging && !_isTransient && !_isHeld && _isPetting)
        {
            UpdatePettingEffects(now);
        }
        else
        {
            HidePettingEffects();
            ResetPetTransform();
        }

        if (animationOwnsFrame)
        {
            RenderFrame(_animation.Row, _frameIndex);
        }
        else if (_isPetting)
        {
            RenderFrame(0, _frameIndex);
        }
        else if (_isCursorNearby && _lookDirectionIndex >= 0)
        {
            var row = _lookDirectionIndex < 8 ? 9 : 10;
            RenderFrame(row, _lookDirectionIndex % 8);
        }
        else
        {
            RenderFrame(_animation.Row, _frameIndex);
        }
    }

    private void UpdateCursorState(long now)
    {
        if (now - _lastCursorPollAt < 50 || !GetCursorPos(out var cursor))
        {
            return;
        }
        _lastCursorPollAt = now;

        var center = PointToScreen(new System.Windows.Point(Width / 2, Height / 2));
        var dx = cursor.X - center.X;
        var dy = cursor.Y - center.Y;
        var distance = Math.Sqrt((double)dx * dx + (double)dy * dy);
        _isCursorNearby = _isPointerInside
            || (_isCursorNearby ? distance <= ProximityExitRadius : distance <= ProximityEnterRadius);

        if (!_isCursorNearby)
        {
            _lookDirectionIndex = -1;
            return;
        }

        var degrees = Math.Atan2(dx, -dy) * 180 / Math.PI;
        if (degrees < 0)
        {
            degrees += 360;
        }
        var candidate = (int)Math.Round(degrees / 22.5) % 16;
        if (_lookDirectionIndex < 0
            || CircularAngleDistance(degrees, _lookDirectionIndex * 22.5) >= 15)
        {
            _lookDirectionIndex = candidate;
        }

    }

    private static double CircularAngleDistance(double first, double second)
    {
        var difference = Math.Abs(first - second) % 360;
        return difference > 180 ? 360 - difference : difference;
    }

    private void AdvanceAnimation(long now)
    {
        var safety = 0;
        var frameDuration = CurrentFrameDuration();
        while (now - _frameStartedAt >= frameDuration && safety++ < 12)
        {
            _frameStartedAt += frameDuration;
            if (_frameIndex < _animation.FrameCount - 1)
            {
                _frameIndex++;
                frameDuration = CurrentFrameDuration();
                continue;
            }

            if (_animation.Loop || _isHeld || _isDragging || _isTransient)
            {
                _frameIndex = 0;
                frameDuration = CurrentFrameDuration();
            }
            else
            {
                // One-shot expressions keep their final pose until their hold time ends.
                _frameStartedAt = now;
                break;
            }
        }
    }

    private int CurrentFrameDuration()
    {
        var baseDuration = _animation.Durations[_frameIndex];
        if (_animation.Id == "idle" && !_isHeld && !_isPetting)
        {
            return baseDuration * 6;
        }
        return baseDuration;
    }

    private void SetAnimation(
        string id,
        bool transient = false,
        int transientMilliseconds = 0,
        bool held = false)
    {
        if (!PetAnimations.All.TryGetValue(id, out var next))
        {
            return;
        }

        _animation = next;
        _frameIndex = 0;
        _frameStartedAt = _stateClock.ElapsedMilliseconds;
        _isTransient = transient;
        _isHeld = held;
        _transientEndsAt = transient
            ? _frameStartedAt + (transientMilliseconds > 0 ? transientMilliseconds : next.TotalDuration)
            : 0;
    }

    private void PlayAction(string id, string message, int? duration = null)
    {
        _isPetting = false;
        var animation = PetAnimations.All[id];
        var milliseconds = duration ?? (animation.Loop ? 2800 : animation.TotalDuration * 3);
        SetAnimation(id, transient: true, transientMilliseconds: milliseconds);
        ShowSpeech(message);
    }

    private void HoldAction(string id, string message)
    {
        _isPetting = false;
        _pettingEndsAt = 0;
        SetAnimation(id, held: true);
        ShowSpeech(message);
    }

    private void ResumeIdle()
    {
        _isPetting = false;
        _pettingEndsAt = 0;
        SetAnimation("idle");
        ShowSpeech("休息一下～");
    }

    private void RenderFrame(int row, int column)
    {
        column = Math.Clamp(column, 0, 7);
        row = Math.Clamp(row, 0, 10);
        if (_renderedRow == row && _renderedColumn == column)
        {
            return;
        }

        var frame = _frameCache[row, column];
        if (frame is null)
        {
            var cropped = new CroppedBitmap(
                _atlas,
                new Int32Rect(column * CellWidth, row * CellHeight, CellWidth, CellHeight));
            cropped.Freeze();
            frame = cropped;
            _frameCache[row, column] = frame;
        }

        PetImage.Source = frame;
        _renderedRow = row;
        _renderedColumn = column;
    }

    private void UpdatePettingEffects(long now)
    {
        var phase = now / 180.0;
        var sway = Math.Sin(phase) * 2.4;
        var squash = 1.0 + Math.Sin(phase * 1.6) * 0.018;

        PetRotate.Angle = sway;
        PetScale.ScaleX = 1.0 + (squash - 1.0) * 0.5;
        PetScale.ScaleY = squash;
        PetTranslate.Y = Math.Abs(Math.Sin(phase)) * 1.5;

        BlushLeft.Opacity = 0.82;
        BlushRight.Opacity = 0.82;
        AnimateHeart(HeartOne, now, 0, 50);
        AnimateHeart(HeartTwo, now, 650, 64);
        AnimateHeart(HeartThree, now, 1250, 88);
    }

    private static void AnimateHeart(TextBlock heart, long now, int offset, double baseTop)
    {
        const double cycle = 1800;
        var progress = ((now + offset) % cycle) / cycle;
        var opacity = progress < 0.18
            ? progress / 0.18
            : progress > 0.76
                ? (1 - progress) / 0.24
                : 1;
        heart.Opacity = Math.Clamp(opacity, 0, 0.9);
        Canvas.SetTop(heart, baseTop - progress * 30);
    }

    private void HidePettingEffects()
    {
        BlushLeft.Opacity = 0;
        BlushRight.Opacity = 0;
        HeartOne.Opacity = 0;
        HeartTwo.Opacity = 0;
        HeartThree.Opacity = 0;
    }

    private void ResetPetTransform()
    {
        PetScale.ScaleX = 1;
        PetScale.ScaleY = 1;
        PetRotate.Angle = 0;
        PetTranslate.X = 0;
        PetTranslate.Y = 0;
    }

    private void OnMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isPointerInside = true;
        _isCursorNearby = true;
        _hoverStartedAt = _stateClock.ElapsedMilliseconds;
    }

    private void OnMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isPointerInside = false;
        if (_pettingEndsAt == long.MaxValue)
        {
            _isPetting = false;
            _pettingEndsAt = 0;
        }
        HidePettingEffects();
        ResetPetTransform();
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _mousePressed = true;
        _isDragging = false;
        _pressScreenPoint = PointToScreen(e.GetPosition(this));
        _pressWindowLeft = Left;
        _pressWindowTop = Top;
        _lastDragDirectionX = _pressScreenPoint.X;
        CaptureMouse();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_mousePressed)
        {
            return;
        }

        var screen = PointToScreen(e.GetPosition(this));
        var dx = screen.X - _pressScreenPoint.X;
        var dy = screen.Y - _pressScreenPoint.Y;
        if (!_isDragging && Math.Sqrt(dx * dx + dy * dy) >= 5)
        {
            _isDragging = true;
            _isPetting = false;
        }

        if (!_isDragging)
        {
            return;
        }

        var physicalDelta = new System.Windows.Vector(dx, dy);
        var deviceToDip = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice;
        var dipDelta = deviceToDip?.Transform(physicalDelta) ?? physicalDelta;
        Left = _pressWindowLeft + dipDelta.X;
        Top = _pressWindowTop + dipDelta.Y;
        var directionDelta = screen.X - _lastDragDirectionX;
        if (Math.Abs(directionDelta) >= 5)
        {
            var dragAnimation = directionDelta > 0 ? "running-right" : "running-left";
            if (_animation.Id != dragAnimation)
            {
                SetAnimation(dragAnimation);
            }
            _lastDragDirectionX = screen.X;
        }
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_mousePressed)
        {
            return;
        }

        _mousePressed = false;
        ReleaseMouseCapture();

        if (_isDragging)
        {
            _isDragging = false;
            SetAnimation("idle");
            SaveSettings();
            return;
        }

        if (e.ClickCount >= 2)
        {
            PlayAction("jumping", "嘿嘿！");
        }
        else
        {
            PlayAction("waving", "嗨～");
        }
        e.Handled = true;
    }

    private void OnAutoActionTick(object? sender, EventArgs e)
    {
        if (_isPointerInside
            || _isDragging
            || _isTransient
            || _isHeld)
        {
            return;
        }

        if (_nextAmbientActionIsWave)
        {
            PlayAction("waving", "路过也要打招呼～", PetAnimations.All["waving"].TotalDuration * 2);
        }
        else
        {
            PlayAction("jumping", "今天也要开心！", PetAnimations.All["jumping"].TotalDuration * 2);
        }
        _nextAmbientActionIsWave = !_nextAmbientActionIsWave;
    }

    private ContextMenu BuildPetContextMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(ActionMenuItem("恢复静止待机", ResumeIdle));
        menu.Items.Add(ActionMenuItem("保持待机呼吸", () => HoldAction("idle", "陪你待一会儿～")));
        menu.Items.Add(new Separator());
        menu.Items.Add(ActionMenuItem("摸摸头 / 害羞", () =>
        {
            SetAnimation("idle");
            _isPetting = true;
            _pettingEndsAt = _stateClock.ElapsedMilliseconds + 3000;
            _hoverStartedAt = _stateClock.ElapsedMilliseconds - 1000;
            ShowSpeech("好舒服～");
        }));
        menu.Items.Add(ActionMenuItem("开心跳跃", () => PlayAction("jumping", "嘿嘿！")));
        menu.Items.Add(ActionMenuItem("挥手问好", () => PlayAction("waving", "嗨～")));
        menu.Items.Add(new Separator());
        menu.Items.Add(ActionMenuItem("保持向右跑", () => HoldAction("running-right", "出发！")));
        menu.Items.Add(ActionMenuItem("保持向左跑", () => HoldAction("running-left", "这边～")));
        menu.Items.Add(ActionMenuItem("保持工作中", () => HoldAction("running", "努力工作中！")));
        menu.Items.Add(ActionMenuItem("保持等待 / 期待", () => HoldAction("waiting", "在等你哦。")));
        menu.Items.Add(ActionMenuItem("保持认真检查", () => HoldAction("review", "让我认真看看。")));
        menu.Items.Add(ActionMenuItem("委屈 / 失败", () => PlayAction("failed", "呜……")));
        menu.Items.Add(new Separator());

        var autoActions = new MenuItem
        {
            Header = "随机互动",
            IsCheckable = true,
            IsChecked = _settings.AutoActions
        };
        autoActions.Click += (_, _) =>
        {
            _settings.AutoActions = autoActions.IsChecked;
            if (_settings.AutoActions) _autoActionTimer.Start();
            else _autoActionTimer.Stop();
            SaveSettings();
        };
        menu.Items.Add(autoActions);

        var alwaysOnTop = new MenuItem
        {
            Header = "始终置顶",
            IsCheckable = true,
            IsChecked = Topmost
        };
        alwaysOnTop.Click += (_, _) =>
        {
            Topmost = alwaysOnTop.IsChecked;
            _settings.AlwaysOnTop = Topmost;
            SaveSettings();
        };
        menu.Items.Add(alwaysOnTop);

        var autoStart = new MenuItem
        {
            Header = "开机启动",
            IsCheckable = true,
            IsChecked = IsAutoStartEnabled()
        };
        autoStart.Click += (_, _) => SetAutoStart(autoStart.IsChecked);
        menu.Items.Add(autoStart);

        var sizeMenu = new MenuItem { Header = "宠物大小" };
        sizeMenu.Items.Add(ActionMenuItem("小", () => SetPetScale(0.62)));
        sizeMenu.Items.Add(ActionMenuItem("中", () => SetPetScale(0.78)));
        sizeMenu.Items.Add(ActionMenuItem("大", () => SetPetScale(1.0)));
        menu.Items.Add(sizeMenu);

        menu.Items.Add(new Separator());
        menu.Items.Add(ActionMenuItem("查看使用说明", OpenReadme));
        menu.Items.Add(ActionMenuItem("退出小胡桃", Close));
        return menu;
    }

    private static MenuItem ActionMenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void ShowSpeech(string text)
    {
        SpeechText.Text = text;
        SpeechBubble.Visibility = Visibility.Visible;
        _bubbleEndsAt = _stateClock.ElapsedMilliseconds + 1700;
    }

    private void SetPetScale(double scale, bool save = true)
    {
        scale = Math.Clamp(scale, 0.62, 1.0);
        Width = 220 * scale;
        Height = 240 * scale;
        _settings.Scale = scale;
        if (save)
        {
            SaveSettings();
        }
    }

    private void OpenReadme()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "使用说明.txt");
        if (File.Exists(path))
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
    }

    private WinForms.NotifyIcon CreateTrayIcon()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "hu-tao.ico");
        var tray = new WinForms.NotifyIcon
        {
            Text = "小胡桃桌面宠物",
            Visible = true,
            Icon = File.Exists(iconPath)
                ? new System.Drawing.Icon(iconPath)
                : System.Drawing.SystemIcons.Application
        };

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("让小胡桃挥手", null, (_, _) => Dispatcher.Invoke(() => PlayAction("waving", "嗨～")));
        menu.Items.Add("随机互动", null, (_, _) => Dispatcher.Invoke(() => OnAutoActionTick(null, EventArgs.Empty)));
        menu.Items.Add("退出", null, (_, _) => Dispatcher.Invoke(Close));
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(() => PlayAction("waving", "我在这里～"));
        return tray;
    }

    private static bool IsAutoStartEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        return key?.GetValue(AutoStartRegistryName) is string;
    }

    private static void SetAutoStart(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (enabled)
        {
            var executable = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "小胡桃桌面宠物.exe");
            key.SetValue(AutoStartRegistryName, $"\"{executable}\"");
        }
        else
        {
            key.DeleteValue(AutoStartRegistryName, false);
        }
    }

    private void SaveSettings()
    {
        _settings.Left = Left;
        _settings.Top = Top;
        _settings.AlwaysOnTop = Topmost;
        _settings.Save();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SaveSettings();
        _frameTimer.Stop();
        _autoActionTimer.Stop();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);
}
