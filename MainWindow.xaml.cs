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
    private const double LookDeadZoneRadius = 12;
    private const double HoverMotionThreshold = 3;
    private const int PettingHoverDelayMilliseconds = 520;
    private const int PettingDurationMilliseconds = 2200;
    private const int FinalPoseHoldMilliseconds = 180;
    private const int InputSampleIntervalMilliseconds = 80;
    private const int InputBurstWindowMilliseconds = 1400;
    private const int InputReactionCooldownMilliseconds = 9000;
    private const int KeyboardReactionSampleThreshold = 5;
    private const double MouseReactionTravelThreshold = 260;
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
    private long _transientEndsAt;
    private bool _isPointerInside;
    private long _hoverStartedAt;
    private long _lastPointerMotionAt;
    private System.Windows.Point _lastHoverPointerScreenPoint;
    private bool _hasHoverPointerSample;
    private bool _isPetting;
    private bool _pettingRequiresRearm;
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
    private long _lastInputSampleAt;
    private NativePoint _lastInputCursor;
    private bool _hasInputSample;
    private long _inputBurstStartedAt;
    private int _keyboardActivitySamples;
    private double _mouseActivityTravel;
    private long _lastInputReactionAt = -InputReactionCooldownMilliseconds;
    private long _keyboardVisualEndsAt;
    private long _mouseVisualEndsAt;
    private int _mouseButtonMask;
    private int _pendingMouseActionMask;
    private double _mouseVisualTargetX;
    private double _mouseVisualTargetY;
    private static readonly int[] TrackedVirtualKeys = BuildTrackedVirtualKeys();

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
        InitializeInputActivityTracking();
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
        WorkstationLayer.Visibility = _settings.WorkMode ? Visibility.Visible : Visibility.Collapsed;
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
        UpdateInputActivity(now);
        UpdateWorkstationEffects(now);

        if (_bubbleEndsAt > 0 && now >= _bubbleEndsAt)
        {
            SpeechBubble.Visibility = Visibility.Collapsed;
            _bubbleEndsAt = 0;
        }

        if (_isPointerInside
            && !_mousePressed
            && !_isDragging
            && !_isTransient
            && !_pettingRequiresRearm
            && now - _hoverStartedAt >= PettingHoverDelayMilliseconds
            && now - _lastPointerMotionAt >= PettingHoverDelayMilliseconds)
        {
            if (!_isPetting)
            {
                SetAnimation("idle");
                _isPetting = true;
                _pettingEndsAt = now + PettingDurationMilliseconds;
            }
        }

        if (_isPetting && _pettingEndsAt > 0 && now >= _pettingEndsAt)
        {
            _isPetting = false;
            _pettingEndsAt = 0;
            _pettingRequiresRearm = _isPointerInside;
            SetAnimation("idle");
        }

        if (_isTransient && now >= _transientEndsAt)
        {
            _isTransient = false;
            SetAnimation("idle");
        }

        var animationOwnsFrame = _isDragging || _isTransient;
        var isAmbientIdle = !animationOwnsFrame && !_isPetting && _animation.Id == "idle";
        if (animationOwnsFrame || _isPetting || isAmbientIdle)
        {
            AdvanceAnimation(now);
        }

        if (!_isDragging && !_isTransient && _isPetting)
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

        UpdateCursorPosition(cursor.X, cursor.Y);
    }

    private void UpdateCursorPosition(double cursorX, double cursorY)
    {
        var center = PointToScreen(new System.Windows.Point(Width / 2, Height / 2));
        var dx = cursorX - center.X;
        var dy = cursorY - center.Y;
        var distance = Math.Sqrt((double)dx * dx + (double)dy * dy);
        _isCursorNearby = _isPointerInside
            || (_isCursorNearby ? distance <= ProximityExitRadius : distance <= ProximityEnterRadius);

        if (!_isCursorNearby)
        {
            _lookDirectionIndex = -1;
            return;
        }

        // The direction is undefined at the exact center of the pet. Keeping the
        // previous frame here prevents a fast right-to-left pass from flashing
        // through an unrelated direction.
        if (distance <= LookDeadZoneRadius)
        {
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

    private void InitializeInputActivityTracking()
    {
        if (GetCursorPos(out var cursor))
        {
            _lastInputCursor = cursor;
            _mouseButtonMask = GetMouseButtonMask();
            _hasInputSample = true;
            _inputBurstStartedAt = _stateClock.ElapsedMilliseconds;
        }
    }

    private void UpdateInputActivity(long now)
    {
        if (!_settings.InputReactions || now - _lastInputSampleAt < InputSampleIntervalMilliseconds)
        {
            return;
        }
        _lastInputSampleAt = now;

        if (!GetCursorPos(out var cursor))
        {
            return;
        }

        if (!_hasInputSample)
        {
            _lastInputCursor = cursor;
            _hasInputSample = true;
            ResetInputBurst(now);
            return;
        }

        if (now - _inputBurstStartedAt > InputBurstWindowMilliseconds)
        {
            ResetInputBurst(now);
        }

        var dx = cursor.X - _lastInputCursor.X;
        var dy = cursor.Y - _lastInputCursor.Y;
        var travel = Math.Sqrt((double)dx * dx + (double)dy * dy);
        var activeKey = FindActiveVirtualKey();
        var mouseButtonMask = GetMouseButtonMask();
        var newlyPressedMouseButtons = mouseButtonMask & ~_mouseButtonMask;

        if (travel >= HoverMotionThreshold)
        {
            _mouseActivityTravel += travel;
            if (_settings.WorkMode)
            {
                _mouseVisualEndsAt = now + 180;
                _mouseVisualTargetX = Math.Clamp(dx * 0.10, -6, 6);
                _mouseVisualTargetY = Math.Clamp(dy * 0.08, -4, 4);
            }
        }

        if (activeKey >= 0)
        {
            _keyboardActivitySamples++;
            if (_settings.WorkMode)
            {
                _keyboardVisualEndsAt = now + 170;
                PositionKeyGlow(activeKey);
            }
        }

        if (newlyPressedMouseButtons != 0)
        {
            _mouseActivityTravel = Math.Max(_mouseActivityTravel, MouseReactionTravelThreshold);
            _pendingMouseActionMask = newlyPressedMouseButtons;
            if (_settings.WorkMode)
            {
                _mouseVisualEndsAt = now + 230;
            }
        }

        _lastInputCursor = cursor;
        _mouseButtonMask = mouseButtonMask;

        if (now - _lastInputReactionAt < InputReactionCooldownMilliseconds
            || _isDragging
            || _isTransient
            || _isPetting
            || _isPointerInside)
        {
            return;
        }

        if (_keyboardActivitySamples >= KeyboardReactionSampleThreshold)
        {
            _lastInputReactionAt = now;
            ResetInputBurst(now);
            PlayAction("running", _settings.WorkMode ? "纪念工作模式：输入中～" : "键盘敲得真快～");
        }
        else if (_isCursorNearby && _mouseActivityTravel >= MouseReactionTravelThreshold)
        {
            _lastInputReactionAt = now;
            var mouseActionMask = _pendingMouseActionMask;
            ResetInputBurst(now);
            _pendingMouseActionMask = 0;
            if ((mouseActionMask & 0x04) != 0)
            {
                PlayAction("jumping", "滚轮操作收到～");
            }
            else if ((mouseActionMask & 0x02) != 0)
            {
                PlayAction("waving", "右键操作收到～");
            }
            else
            {
                PlayAction("review", _settings.WorkMode ? "纪念工作模式：操作中～" : "鼠标在忙什么呢？");
            }
        }
    }

    private void UpdateWorkstationEffects(long now)
    {
        if (!_settings.WorkMode)
        {
            KeyboardActivityGlow.Opacity = 0;
            KeyPressGlow.Opacity = 0;
            MouseActivityGlow.Opacity = 0;
            KeyboardScale.ScaleX = 1;
            KeyboardScale.ScaleY = 1;
            KeyboardTranslate.X = 0;
            KeyboardTranslate.Y = 0;
            MouseScale.ScaleX = 1;
            MouseScale.ScaleY = 1;
            MouseRotate.Angle = 0;
            MouseTranslate.X = 0;
            MouseTranslate.Y = 0;
            return;
        }

        var keyboardActive = now < _keyboardVisualEndsAt;
        var mouseActive = now < _mouseVisualEndsAt;

        if (keyboardActive)
        {
            var pulse = (Math.Sin(now / 35.0) + 1) / 2;
            KeyboardActivityGlow.Opacity = 0.28 + pulse * 0.42;
            KeyPressGlow.Opacity = 0.62 + pulse * 0.38;
            KeyboardScale.ScaleY = 0.975 + pulse * 0.025;
            KeyboardTranslate.Y = 1.5 - pulse * 1.5;
        }
        else
        {
            KeyboardActivityGlow.Opacity = 0;
            KeyPressGlow.Opacity = 0;
            KeyboardScale.ScaleY = 1;
            KeyboardTranslate.Y = 0;
        }

        if (mouseActive)
        {
            var sway = Math.Sin(now / 42.0);
            MouseActivityGlow.Opacity = 0.34 + Math.Abs(sway) * 0.42;
            MouseTranslate.X += (_mouseVisualTargetX - MouseTranslate.X) * 0.34;
            MouseTranslate.Y += (_mouseVisualTargetY - MouseTranslate.Y) * 0.34;
            MouseScale.ScaleY = _mouseButtonMask != 0 ? 0.94 : 1;
            MouseRotate.Angle = (_mouseButtonMask & 0x02) != 0
                ? 1.8
                : (_mouseButtonMask & 0x01) != 0
                    ? -1.1
                    : sway * 0.45;
            Canvas.SetLeft(MouseActivityGlow, 5 + MouseTranslate.X);
            Canvas.SetTop(MouseActivityGlow, 28 + MouseTranslate.Y);
        }
        else
        {
            MouseActivityGlow.Opacity = 0;
            _mouseVisualTargetX = 0;
            _mouseVisualTargetY = 0;
            MouseTranslate.X *= 0.72;
            MouseTranslate.Y *= 0.72;
            MouseScale.ScaleY = 1;
            MouseRotate.Angle = 0;
            Canvas.SetLeft(MouseActivityGlow, 5 + MouseTranslate.X);
            Canvas.SetTop(MouseActivityGlow, 28 + MouseTranslate.Y);
        }
    }

    private void ResetInputBurst(long now)
    {
        _inputBurstStartedAt = now;
        _keyboardActivitySamples = 0;
        _mouseActivityTravel = 0;
    }

    private static int GetMouseButtonMask()
    {
        const int pressedMask = 0x8000;
        var mask = 0;
        if ((GetAsyncKeyState(0x01) & pressedMask) != 0) mask |= 0x01;
        if ((GetAsyncKeyState(0x02) & pressedMask) != 0) mask |= 0x02;
        if ((GetAsyncKeyState(0x04) & pressedMask) != 0) mask |= 0x04;
        return mask;
    }

    private static int FindActiveVirtualKey()
    {
        foreach (var virtualKey in TrackedVirtualKeys)
        {
            if ((GetAsyncKeyState(virtualKey) & 0x8001) != 0)
            {
                return virtualKey;
            }
        }
        return -1;
    }

    private void PositionKeyGlow(int virtualKey)
    {
        var (left, top, width, height) = GetKeyVisualBounds(virtualKey);
        Canvas.SetLeft(KeyPressGlow, left);
        Canvas.SetTop(KeyPressGlow, top);
        KeyPressGlow.Width = width;
        KeyPressGlow.Height = height;
    }

    private static (double Left, double Top, double Width, double Height) GetKeyVisualBounds(int virtualKey)
    {
        const double keyWidth = 10;
        const double keyHeight = 8;

        if (virtualKey is >= 0x30 and <= 0x39)
        {
            var digit = virtualKey == 0x30 ? 9 : virtualKey - 0x31;
            return (68 + digit * 10.7, 27, keyWidth, keyHeight);
        }

        var character = char.ToUpperInvariant((char)virtualKey);
        var row = "QWERTYUIOP".IndexOf(character);
        if (row >= 0) return (68 + row * 10.7, 39, keyWidth, keyHeight);
        row = "ASDFGHJKL".IndexOf(character);
        if (row >= 0) return (73 + row * 11.2, 51, keyWidth, keyHeight);
        row = "ZXCVBNM".IndexOf(character);
        if (row >= 0) return (78 + row * 11.5, 63, keyWidth, keyHeight);

        return virtualKey switch
        {
            0x20 => (105, 63, 45, 8),   // Space
            0x0D => (181, 45, 24, 18),  // Enter
            0x08 => (190, 27, 16, 8),   // Backspace
            0x09 => (61, 39, 18, 8),    // Tab
            0x10 => (61, 63, 22, 8),    // Shift
            0x11 => (61, 73, 13, 7),    // Control
            0x12 => (76, 73, 13, 7),    // Alt
            0x25 => (178, 63, 10, 8),   // Left
            0x26 => (190, 53, 10, 8),   // Up
            0x27 => (202, 63, 10, 8),   // Right
            0x28 => (190, 63, 10, 8),   // Down
            0x1B => (61, 27, 10, 8),    // Escape
            _ => (132, 45, keyWidth, keyHeight)
        };
    }

    private static int[] BuildTrackedVirtualKeys()
    {
        var keys = new List<int>();
        keys.AddRange(Enumerable.Range(0x41, 26));
        keys.AddRange(Enumerable.Range(0x30, 10));
        keys.AddRange(Enumerable.Range(0x70, 12));
        keys.AddRange([0x20, 0x0D, 0x08, 0x09, 0x10, 0x11, 0x12, 0x1B, 0x25, 0x26, 0x27, 0x28]);
        return [.. keys];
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

            if (_isDragging || (!_isTransient && _animation.Loop))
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
        if (_animation.Id == "idle" && !_isPetting)
        {
            return baseDuration * 6;
        }
        return baseDuration;
    }

    private void SetAnimation(
        string id,
        bool transient = false,
        int transientMilliseconds = 0)
    {
        if (!PetAnimations.All.TryGetValue(id, out var next))
        {
            return;
        }

        _animation = next;
        _frameIndex = 0;
        _frameStartedAt = _stateClock.ElapsedMilliseconds;
        _isTransient = transient;
        _transientEndsAt = transient
            ? _frameStartedAt + (transientMilliseconds > 0 ? transientMilliseconds : next.TotalDuration)
            : 0;
    }

    private void PlayAction(string id, string message, int finalPoseHoldMilliseconds = FinalPoseHoldMilliseconds)
    {
        _isPetting = false;
        _pettingEndsAt = 0;
        _pettingRequiresRearm = _isPointerInside;
        var animation = PetAnimations.All[id];
        var milliseconds = animation.TotalDuration + Math.Clamp(finalPoseHoldMilliseconds, 0, 800);
        SetAnimation(id, transient: true, transientMilliseconds: milliseconds);
        ShowSpeech(message);
    }

    private void ResumeIdle()
    {
        _isPetting = false;
        _pettingEndsAt = 0;
        _pettingRequiresRearm = false;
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
        var now = _stateClock.ElapsedMilliseconds;
        var screen = PointToScreen(e.GetPosition(this));
        _isPointerInside = true;
        _isCursorNearby = true;
        _pettingRequiresRearm = false;
        _hoverStartedAt = now;
        _lastPointerMotionAt = now;
        _lastHoverPointerScreenPoint = screen;
        _hasHoverPointerSample = true;
        UpdateCursorPosition(screen.X, screen.Y);
    }

    private void OnMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isPointerInside = false;
        _hasHoverPointerSample = false;
        _isPetting = false;
        _pettingEndsAt = 0;
        _pettingRequiresRearm = false;
        HidePettingEffects();
        ResetPetTransform();
        if (GetCursorPos(out var cursor))
        {
            UpdateCursorPosition(cursor.X, cursor.Y);
        }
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
            var hoverScreen = PointToScreen(e.GetPosition(this));
            TrackHoverPointerMotion(hoverScreen);
            UpdateCursorPosition(hoverScreen.X, hoverScreen.Y);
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

    private void TrackHoverPointerMotion(System.Windows.Point screen)
    {
        var now = _stateClock.ElapsedMilliseconds;
        if (!_hasHoverPointerSample)
        {
            _lastHoverPointerScreenPoint = screen;
            _hasHoverPointerSample = true;
            _hoverStartedAt = now;
            _lastPointerMotionAt = now;
            return;
        }

        var dx = screen.X - _lastHoverPointerScreenPoint.X;
        var dy = screen.Y - _lastHoverPointerScreenPoint.Y;
        if (Math.Sqrt(dx * dx + dy * dy) < HoverMotionThreshold)
        {
            return;
        }

        _lastHoverPointerScreenPoint = screen;
        _hoverStartedAt = now;
        _lastPointerMotionAt = now;
        _pettingRequiresRearm = false;
        if (_isPetting)
        {
            _isPetting = false;
            _pettingEndsAt = 0;
            HidePettingEffects();
            ResetPetTransform();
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
            || _isTransient)
        {
            return;
        }

        if (_nextAmbientActionIsWave)
        {
            PlayAction("waving", "路过也要打招呼～");
        }
        else
        {
            PlayAction("jumping", "今天也要开心！");
        }
        _nextAmbientActionIsWave = !_nextAmbientActionIsWave;
    }

    private ContextMenu BuildPetContextMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(ActionMenuItem("恢复静止待机", ResumeIdle));
        menu.Items.Add(ActionMenuItem("待机呼吸", ResumeIdle));
        menu.Items.Add(new Separator());
        menu.Items.Add(ActionMenuItem("摸摸头 / 害羞", () =>
        {
            SetAnimation("idle");
            _isPetting = true;
            _pettingEndsAt = _stateClock.ElapsedMilliseconds + PettingDurationMilliseconds;
            _pettingRequiresRearm = _isPointerInside;
            _hoverStartedAt = _stateClock.ElapsedMilliseconds - 1000;
            ShowSpeech("好舒服～");
        }));
        menu.Items.Add(ActionMenuItem("开心跳跃", () => PlayAction("jumping", "嘿嘿！")));
        menu.Items.Add(ActionMenuItem("挥手问好", () => PlayAction("waving", "嗨～")));
        menu.Items.Add(new Separator());
        menu.Items.Add(ActionMenuItem("向右跑一轮", () => PlayAction("running-right", "出发！")));
        menu.Items.Add(ActionMenuItem("向左跑一轮", () => PlayAction("running-left", "这边～")));
        menu.Items.Add(ActionMenuItem("工作一轮", () => PlayAction("running", "努力工作中！")));
        menu.Items.Add(ActionMenuItem("等待 / 期待一次", () => PlayAction("waiting", "在等你哦。")));
        menu.Items.Add(ActionMenuItem("认真检查一次", () => PlayAction("review", "让我认真看看。")));
        menu.Items.Add(ActionMenuItem("委屈 / 失败", () => PlayAction("failed", "呜……", 420)));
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

        var inputReactions = new MenuItem
        {
            Header = "键鼠互动",
            IsCheckable = true,
            IsChecked = _settings.InputReactions
        };
        inputReactions.Click += (_, _) =>
        {
            _settings.InputReactions = inputReactions.IsChecked;
            ResetInputBurst(_stateClock.ElapsedMilliseconds);
            SaveSettings();
        };
        menu.Items.Add(inputReactions);

        var workMode = new MenuItem
        {
            Header = "纪念工作模式",
            IsCheckable = true,
            IsChecked = _settings.WorkMode
        };
        workMode.Click += (_, _) =>
        {
            _settings.WorkMode = workMode.IsChecked;
            WorkstationLayer.Visibility = _settings.WorkMode ? Visibility.Visible : Visibility.Collapsed;
            _keyboardVisualEndsAt = 0;
            _mouseVisualEndsAt = 0;
            ResetInputBurst(_stateClock.ElapsedMilliseconds);
            ShowSpeech(_settings.WorkMode ? "纪念工作模式启动～" : "工作台收好啦～");
            SaveSettings();
        };
        menu.Items.Add(workMode);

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

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
