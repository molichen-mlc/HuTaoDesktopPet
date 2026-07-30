using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace HuTaoDesktopPet;

public partial class MainWindow : Window
{
    private const int CellWidth = 192;
    private const int CellHeight = 208;
    private const int WorkModeCellSize = 314;
    private const double ProximityEnterRadius = 300;
    private const double ProximityExitRadius = 720;
    private const double LookDeadZoneRadius = 12;
    private const double HoverMotionThreshold = 3;
    private const int FinalPoseHoldMilliseconds = 180;
    private const int InputSampleIntervalMilliseconds = 24;
    private const int WorkModeTransitionMilliseconds = 150;
    private const int WorkModeReturnTransitionMilliseconds = 210;
    private const int InputBurstWindowMilliseconds = 1400;
    private const int InputReactionCooldownMilliseconds = 9000;
    private const int KeyboardReactionSampleThreshold = 5;
    private const double MouseReactionTravelThreshold = 260;
    private const double KeyboardSurfaceCanvasLeft = 99;
    private const double KeyboardSurfaceCanvasTop = 128;
    private const double KeyboardSurfaceWidth = 115;
    private const double KeyboardMainSectionLeft = 20;
    private const double KeyboardMainSectionWidth = 93.5;
    private const double KeyboardShoulderCanvasX = 136.5;
    private const double KeyboardShoulderCanvasY = 116.7;
    private const double KeyboardArmWidth = 96;
    private const double KeyboardArmHeight = 104;
    private const double KeyboardArmOriginX = 0.19;
    private const double KeyboardArmOriginY = 0.15;
    private const double KeyboardArmFingerX = 0.975;
    private const double KeyboardArmFingerY = 0.968;
    private const double KeyboardArmResponseMilliseconds = 58;
    private const string AutoStartRegistryName = "HuTaoDesktopPet";

    private readonly DispatcherTimer _frameTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _autoActionTimer = new() { Interval = TimeSpan.FromSeconds(13.2) };
    private readonly Stopwatch _stateClock = Stopwatch.StartNew();
    private readonly Random _random = new();
    private readonly PetSettings _settings;
    private readonly BitmapImage _atlas;
    private readonly BitmapImage _workModeAtlas;
    private readonly BitmapImage _keyboardArm;
    private readonly BitmapSource?[,] _frameCache = new BitmapSource?[11, 8];
    private readonly BitmapSource?[,] _workModeFrameCache = new BitmapSource?[4, 4];
    private readonly Dictionary<int, KeyboardKeyDefinition> _keyboardKeyDefinitions = [];
    private readonly Dictionary<int, Border> _keyboardKeyVisuals = [];
    private readonly HashSet<int> _pressedVirtualKeys = [];
    private readonly HashSet<int> _sampledVirtualKeys = [];
    private readonly WinForms.NotifyIcon _trayIcon;

    private PetAnimation _animation = PetAnimations.All["idle"];
    private int _frameIndex;
    private long _frameStartedAt;
    private bool _isTransient;
    private long _transientEndsAt;
    private bool _persistentActionSelected;
    private ManualActionBehavior? _manualActionBehavior;
    private bool _isPointerInside;
    private bool _isPetting;
    private long _pettingEndsAt;
    private bool _isCursorNearby;
    private int _lookDirectionIndex = -1;
    private long _lastCursorPollAt;
    private int _renderedRow = -1;
    private int _renderedColumn = -1;
    private int _petBlendFromRow = -1;
    private int _petBlendFromColumn = -1;
    private int _petBlendToColumn = -1;
    private readonly BitmapSource?[] _petBlendFrames = new BitmapSource?[9];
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
    private int _mouseInputRow;
    private int _activeKeyboardVisualKey = -1;
    private int _highlightedKeyboardVisualKey = -1;
    private bool _keyboardArmPoseInitialized;
    private long _lastKeyboardArmUpdateAt;
    private double _keyboardArmCurrentScale = 0.5;
    private double _keyboardArmTargetScale = 0.5;
    private double _keyboardArmCurrentAngle;
    private double _keyboardArmTargetAngle;
    private int _workModeCurrentRow;
    private int _workModeCurrentColumn;
    private int _workModeTargetRow;
    private int _workModeTargetColumn;
    private long _workModeTransitionStartedAt;
    private int _workModeTransitionDuration = WorkModeTransitionMilliseconds;
    private bool _workModeTransitionActive;
    private bool _workModeHasQueuedTarget;
    private int _workModeQueuedRow;
    private int _workModeQueuedColumn;
    private int _workModeQueuedDuration;
    private BitmapSource? _workModeBlendFrom;
    private BitmapSource? _workModeBlendTo;
    private readonly BitmapSource?[] _workModeBlendFrames = new BitmapSource?[11];
    private static readonly int[] TrackedVirtualKeys = BuildTrackedVirtualKeys();
    private static readonly SolidColorBrush KeyboardKeyFill =
        new(System.Windows.Media.Color.FromArgb(0xFF, 0x28, 0x1A, 0x1F));
    private static readonly SolidColorBrush KeyboardKeyBorder =
        new(System.Windows.Media.Color.FromArgb(0xFF, 0x69, 0x3A, 0x42));
    private static readonly SolidColorBrush KeyboardKeyLabel =
        new(System.Windows.Media.Color.FromArgb(0xFF, 0xE0, 0xC6, 0xA9));
    private static readonly SolidColorBrush KeyboardPressedFill =
        new(System.Windows.Media.Color.FromArgb(0xFF, 0x8F, 0x1D, 0x25));
    private static readonly SolidColorBrush KeyboardPressedBorder =
        new(System.Windows.Media.Color.FromArgb(0xFF, 0xFF, 0xD3, 0x6A));

    private sealed record KeyboardKeyDefinition(
        int VirtualKey,
        string Label,
        double Left,
        double Top,
        double Width,
        double Height);

    private readonly record struct KeyboardRowKey(
        int VirtualKey,
        string Label,
        double WidthUnits = 1);

    public MainWindow()
    {
        InitializeComponent();

        _settings = PetSettings.Load();
        _atlas = LoadAtlas();
        _workModeAtlas = LoadWorkModeAtlas();
        _keyboardArm = LoadKeyboardArm();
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
        RenderStaticFrame(0, 0);
        SetInitialWorkModeFrame(0, 0);
        InitializeKeyboardSurface();
        KeyboardArmImage.Source = _keyboardArm;
        ResetKeyboardArmPose(_stateClock.ElapsedMilliseconds, immediate: true);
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

    private static BitmapImage LoadWorkModeAtlas()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "work-mode-input-grid.png");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("找不到纪念工作模式动作图。", path);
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

    private static BitmapImage LoadKeyboardArm()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "work-mode-keyboard-arm.png");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("找不到工作模式键盘手臂图。", path);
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
        PetLayer.Visibility = _settings.WorkMode ? Visibility.Collapsed : Visibility.Visible;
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

        if (_isPetting && _pettingEndsAt > 0 && now >= _pettingEndsAt)
        {
            _isPetting = false;
            _pettingEndsAt = 0;
            SetAnimation("idle");
        }

        if (_isTransient && now >= _transientEndsAt)
        {
            _isTransient = false;
            SetAnimation("idle");
        }

        var animationOwnsFrame = _isDragging || _isTransient || _persistentActionSelected;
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
            RenderCurrentAnimation(now);
        }
        else if (_isPetting)
        {
            RenderCurrentAnimation(now);
        }
        else if (!_persistentActionSelected && _isCursorNearby && _lookDirectionIndex >= 0)
        {
            var row = _lookDirectionIndex < 8 ? 9 : 10;
            RenderStaticFrame(row, _lookDirectionIndex % 8);
        }
        else
        {
            RenderCurrentAnimation(now);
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
                _mouseVisualEndsAt = now + 320;
                _mouseInputRow = GetMouseInputRow(dx, dy);
            }
        }

        if (activeKey >= 0)
        {
            _keyboardActivitySamples++;
            if (_settings.WorkMode)
            {
                _keyboardVisualEndsAt = now + 340;
                _activeKeyboardVisualKey = activeKey;
            }
        }

        if (newlyPressedMouseButtons != 0)
        {
            _mouseActivityTravel = Math.Max(_mouseActivityTravel, MouseReactionTravelThreshold);
            _pendingMouseActionMask = newlyPressedMouseButtons;
            if (_settings.WorkMode)
            {
                _mouseVisualEndsAt = now + 300;
                _mouseInputRow = 0;
            }
        }

        _lastInputCursor = cursor;
        _mouseButtonMask = mouseButtonMask;

        if (now - _lastInputReactionAt < InputReactionCooldownMilliseconds
            || _isDragging
            || _isTransient
            || _persistentActionSelected
            || _isPetting
            || _isPointerInside)
        {
            return;
        }

        if (_keyboardActivitySamples >= KeyboardReactionSampleThreshold)
        {
            _lastInputReactionAt = now;
            ResetInputBurst(now);
            PlayTransientAction("running", _settings.WorkMode ? "纪念工作模式：输入中～" : "键盘敲得真快～");
        }
        else if (_isCursorNearby && _mouseActivityTravel >= MouseReactionTravelThreshold)
        {
            _lastInputReactionAt = now;
            var mouseActionMask = _pendingMouseActionMask;
            ResetInputBurst(now);
            _pendingMouseActionMask = 0;
            if ((mouseActionMask & 0x04) != 0)
            {
                PlayTransientAction("jumping", "滚轮操作收到～");
            }
            else if ((mouseActionMask & 0x02) != 0)
            {
                PlayTransientAction("waving", "右键操作收到～");
            }
            else
            {
                PlayTransientAction("review", _settings.WorkMode ? "纪念工作模式：操作中～" : "鼠标在忙什么呢？");
            }
        }
    }

    private void UpdateWorkstationEffects(long now)
    {
        if (!_settings.WorkMode)
        {
            SetInitialWorkModeFrame(0, 0);
            SetHighlightedKeyboardKey(-1);
            return;
        }

        var keyboardActive = now < _keyboardVisualEndsAt;
        var mouseActive = now < _mouseVisualEndsAt;
        var targetRow = mouseActive ? _mouseInputRow : 0;
        var returningToRest = targetRow == 0;
        BeginWorkModeTransition(
            targetRow,
            0,
            now,
            returningToRest ? WorkModeReturnTransitionMilliseconds : WorkModeTransitionMilliseconds);
        UpdateWorkModeTransition(now);
        UpdateKeyboardArmPose(now, keyboardActive);
    }

    private int GetMouseInputRow(double dx, double dy)
    {
        // Device artwork is physically rotated toward Hu Tao, but interaction
        // still follows natural screen coordinates: left input selects the
        // screen-left pose and right input selects the screen-right pose.
        var horizontal = Math.Abs(dx);
        var vertical = Math.Abs(dy);
        var largest = Math.Max(horizontal, vertical);
        if (_mouseInputRow != 0
            && largest > 0
            && Math.Abs(horizontal - vertical) / largest < 0.18)
        {
            // Preserve the previous direction near diagonal boundaries so tiny
            // hand jitter cannot restart the crossfade every input sample.
            return _mouseInputRow;
        }

        if (horizontal >= vertical)
        {
            return dx < 0 ? 1 : 2;
        }

        return 3;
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

    private int FindActiveVirtualKey()
    {
        _sampledVirtualKeys.Clear();
        var newlyPressedKey = -1;
        var firstPressedKey = -1;

        foreach (var virtualKey in TrackedVirtualKeys)
        {
            // Only the high bit describes the key's current physical state.
            // The low "pressed since last query" bit can be consumed by other
            // applications and can also make a released key appear current.
            if ((GetAsyncKeyState(virtualKey) & 0x8000) == 0)
            {
                continue;
            }

            _sampledVirtualKeys.Add(virtualKey);
            if (firstPressedKey < 0)
            {
                firstPressedKey = virtualKey;
            }
            if (newlyPressedKey < 0 && !_pressedVirtualKeys.Contains(virtualKey))
            {
                newlyPressedKey = virtualKey;
            }
        }

        var activeKeyStillPressed =
            _activeKeyboardVisualKey >= 0
            && _sampledVirtualKeys.Contains(_activeKeyboardVisualKey);

        _pressedVirtualKeys.Clear();
        _pressedVirtualKeys.UnionWith(_sampledVirtualKeys);

        if (newlyPressedKey >= 0)
        {
            return newlyPressedKey;
        }
        if (activeKeyStillPressed)
        {
            return _activeKeyboardVisualKey;
        }
        return firstPressedKey;
    }

    private void InitializeKeyboardSurface()
    {
        KeyboardSurface.Width = KeyboardSurfaceWidth;
        KeyboardSurface.Children.Clear();
        _keyboardKeyDefinitions.Clear();
        _keyboardKeyVisuals.Clear();

        var definitions = CreateKeyboardKeyDefinitions();
        foreach (var definition in definitions)
        {
            _keyboardKeyDefinitions[definition.VirtualKey] = definition;

            var label = new TextBlock
            {
                Text = definition.Label,
                Foreground = KeyboardKeyLabel,
                FontSize = definition.Label.Length > 2 ? 1.75 : 2.25,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
                RenderTransform = new RotateTransform(180)
            };
            var key = new Border
            {
                Width = definition.Width,
                Height = definition.Height,
                Background = KeyboardKeyFill,
                BorderBrush = KeyboardKeyBorder,
                BorderThickness = new Thickness(0.45),
                CornerRadius = new CornerRadius(0.7),
                Child = label,
                ToolTip = definition.Label,
                SnapsToDevicePixels = true
            };
            Canvas.SetLeft(key, definition.Left);
            Canvas.SetTop(key, definition.Top);
            KeyboardSurface.Children.Add(key);
            _keyboardKeyVisuals[definition.VirtualKey] = key;
        }
    }

    private static List<KeyboardKeyDefinition> CreateKeyboardKeyDefinitions()
    {
        var definitions = new List<KeyboardKeyDefinition>();

        // All rows are placed from conventional left-to-right data and then
        // mirrored on screen. Together with the reversed row order this is a
        // true 180° keyboard orientation toward Hu Tao.
        AddMirroredKeyboardRow(definitions, 41.5, 0.46,
        [
            new(0x1B, "Esc", 1.25),
            new(0x70, "F1"), new(0x71, "F2"), new(0x72, "F3"),
            new(0x73, "F4"), new(0x74, "F5"), new(0x75, "F6"),
            new(0x76, "F7"), new(0x77, "F8"), new(0x78, "F9"),
            new(0x79, "F10"), new(0x7A, "F11"), new(0x7B, "F12")
        ]);
        AddMirroredKeyboardRow(definitions, 33.4, 0.43,
        [
            new(0xC0, "`"), new(0x31, "1"), new(0x32, "2"),
            new(0x33, "3"), new(0x34, "4"), new(0x35, "5"),
            new(0x36, "6"), new(0x37, "7"), new(0x38, "8"),
            new(0x39, "9"), new(0x30, "0"), new(0xBD, "-"),
            new(0xBB, "="), new(0x08, "Bk", 2)
        ]);
        AddMirroredKeyboardRow(definitions, 25.3, 0.43,
        [
            new(0x09, "Tab", 1.55),
            new(0x51, "Q"), new(0x57, "W"), new(0x45, "E"),
            new(0x52, "R"), new(0x54, "T"), new(0x59, "Y"),
            new(0x55, "U"), new(0x49, "I"), new(0x4F, "O"),
            new(0x50, "P"), new(0xDB, "["), new(0xDD, "]"),
            new(0xDC, "\\", 1.55)
        ]);
        AddMirroredKeyboardRow(definitions, 17.2, 0.43,
        [
            new(0x14, "Caps", 1.8),
            new(0x41, "A"), new(0x53, "S"), new(0x44, "D"),
            new(0x46, "F"), new(0x47, "G"), new(0x48, "H"),
            new(0x4A, "J"), new(0x4B, "K"), new(0x4C, "L"),
            new(0xBA, ";"), new(0xDE, "'"), new(0x0D, "Ent", 2.1)
        ]);
        AddMirroredKeyboardRow(definitions, 9.1, 0.43,
        [
            new(0xA0, "Sh", 2.3),
            new(0x5A, "Z"), new(0x58, "X"), new(0x43, "C"),
            new(0x56, "V"), new(0x42, "B"), new(0x4E, "N"),
            new(0x4D, "M"), new(0xBC, ","), new(0xBE, "."),
            new(0xBF, "/"), new(0xA1, "Sh", 2.7)
        ]);
        AddMirroredKeyboardRow(definitions, 1, 0.43,
        [
            new(0xA2, "Ct", 1.4), new(0x5B, "Win", 1.2),
            new(0xA4, "Alt", 1.4), new(0x20, "Space", 5.2),
            new(0xA5, "Alt", 1.4), new(0x5C, "Win", 1.2),
            new(0x5D, "Fn", 1.15), new(0xA3, "Ct", 1.4)
        ]);

        // Dedicated navigation and arrow clusters occupy the screen-left end.
        AddKeyboardKey(definitions, 0x26, "↑", 7, 1, 5.2, 3.2);
        AddKeyboardKey(definitions, 0x25, "←", 1, 5.1, 5.2, 3.2);
        AddKeyboardKey(definitions, 0x28, "↓", 7, 5.1, 5.2, 3.2);
        AddKeyboardKey(definitions, 0x27, "→", 13, 5.1, 5.2, 3.2);

        AddKeyboardKey(definitions, 0x2D, "Ins", 1, 17.2, 5.2, 5.8);
        AddKeyboardKey(definitions, 0x24, "Hm", 7, 17.2, 5.2, 5.8);
        AddKeyboardKey(definitions, 0x21, "P↑", 13, 17.2, 5.2, 5.8);
        AddKeyboardKey(definitions, 0x2E, "Del", 1, 25.3, 5.2, 5.8);
        AddKeyboardKey(definitions, 0x23, "End", 7, 25.3, 5.2, 5.8);
        AddKeyboardKey(definitions, 0x22, "P↓", 13, 25.3, 5.2, 5.8);
        AddKeyboardKey(definitions, 0x2C, "Prt", 1, 41.5, 5.2, 5.8);
        AddKeyboardKey(definitions, 0x91, "Scr", 7, 41.5, 5.2, 5.8);
        AddKeyboardKey(definitions, 0x13, "Pau", 13, 41.5, 5.2, 5.8);

        return definitions;
    }

    private static void AddMirroredKeyboardRow(
        ICollection<KeyboardKeyDefinition> definitions,
        double top,
        double gap,
        IReadOnlyList<KeyboardRowKey> keys)
    {
        const double height = 5.8;
        const double margin = 0.8;
        var availableWidth = KeyboardMainSectionWidth - margin * 2;
        var totalUnits = keys.Sum(key => key.WidthUnits);
        var unitWidth = (availableWidth - gap * (keys.Count - 1)) / totalUnits;
        var conventionalX = margin;

        foreach (var key in keys)
        {
            var width = key.WidthUnits * unitWidth;
            var mirroredLeft =
                KeyboardMainSectionLeft
                + KeyboardMainSectionWidth
                - conventionalX
                - width;
            AddKeyboardKey(
                definitions,
                key.VirtualKey,
                key.Label,
                mirroredLeft,
                top,
                width,
                height);
            conventionalX += width + gap;
        }
    }

    private static void AddKeyboardKey(
        ICollection<KeyboardKeyDefinition> definitions,
        int virtualKey,
        string label,
        double left,
        double top,
        double width,
        double height)
    {
        definitions.Add(new KeyboardKeyDefinition(
            virtualKey,
            label,
            left,
            top,
            width,
            height));
    }

    private (double Left, double Top, double Width, double Height)
        GetKeyCanvasBounds(int virtualKey)
    {
        if (!_keyboardKeyDefinitions.TryGetValue(virtualKey, out var definition))
        {
            return GetRestingKeyBounds();
        }

        return (
            KeyboardSurfaceCanvasLeft + definition.Left,
            KeyboardSurfaceCanvasTop + definition.Top,
            definition.Width,
            definition.Height);
    }

    private void SetHighlightedKeyboardKey(int virtualKey)
    {
        if (_highlightedKeyboardVisualKey == virtualKey)
        {
            return;
        }

        if (_keyboardKeyVisuals.TryGetValue(
                _highlightedKeyboardVisualKey,
                out var previous))
        {
            previous.Background = KeyboardKeyFill;
            previous.BorderBrush = KeyboardKeyBorder;
            previous.BorderThickness = new Thickness(0.45);
        }

        _highlightedKeyboardVisualKey = -1;
        if (_keyboardKeyVisuals.TryGetValue(virtualKey, out var current))
        {
            current.Background = KeyboardPressedFill;
            current.BorderBrush = KeyboardPressedBorder;
            current.BorderThickness = new Thickness(0.85);
            _highlightedKeyboardVisualKey = virtualKey;
        }
    }

    private static int[] BuildTrackedVirtualKeys()
    {
        var keys = new List<int>();
        keys.AddRange(Enumerable.Range(0x41, 26));
        keys.AddRange(Enumerable.Range(0x30, 10));
        keys.AddRange(Enumerable.Range(0x70, 12));
        keys.AddRange([
            0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5,
            0x20, 0x0D, 0x08, 0x09, 0x1B,
            0x25, 0x26, 0x27, 0x28,
            0x14, 0x5B, 0x5C, 0x5D,
            0x21, 0x22, 0x23, 0x24, 0x2C, 0x2D, 0x2E,
            0x13, 0x91,
            0xBA, 0xBB, 0xBC, 0xBD, 0xBE, 0xBF, 0xC0,
            0xDB, 0xDC, 0xDD, 0xDE
        ]);
        return [.. keys];
    }

    private void ResetKeyboardArmPose(long now, bool immediate)
    {
        _activeKeyboardVisualKey = -1;
        _keyboardVisualEndsAt = 0;
        SetKeyboardArmTarget(GetRestingKeyBounds(), keyActive: false);
        SetHighlightedKeyboardKey(-1);
        if (immediate)
        {
            _keyboardArmCurrentScale = _keyboardArmTargetScale;
            _keyboardArmCurrentAngle = _keyboardArmTargetAngle;
            ApplyKeyboardArmTransform();
            _keyboardArmPoseInitialized = true;
        }
        _lastKeyboardArmUpdateAt = now;
    }

    private void UpdateKeyboardArmPose(long now, bool keyboardActive)
    {
        var bounds = keyboardActive && _activeKeyboardVisualKey >= 0
            ? GetKeyCanvasBounds(_activeKeyboardVisualKey)
            : GetRestingKeyBounds();
        SetHighlightedKeyboardKey(
            keyboardActive ? _activeKeyboardVisualKey : -1);
        SetKeyboardArmTarget(bounds, keyboardActive);

        if (!_keyboardArmPoseInitialized)
        {
            _keyboardArmCurrentScale = _keyboardArmTargetScale;
            _keyboardArmCurrentAngle = _keyboardArmTargetAngle;
            _keyboardArmPoseInitialized = true;
        }
        else
        {
            var elapsed = Math.Clamp(now - _lastKeyboardArmUpdateAt, 0, 80);
            var blend = 1 - Math.Exp(-elapsed / KeyboardArmResponseMilliseconds);
            _keyboardArmCurrentScale +=
                (_keyboardArmTargetScale - _keyboardArmCurrentScale) * blend;
            _keyboardArmCurrentAngle = LerpAngle(
                _keyboardArmCurrentAngle,
                _keyboardArmTargetAngle,
                blend);
        }

        _lastKeyboardArmUpdateAt = now;
        ApplyKeyboardArmTransform();
    }

    private void SetKeyboardArmTarget(
        (double Left, double Top, double Width, double Height) bounds,
        bool keyActive)
    {
        var shoulderX = KeyboardShoulderCanvasX;
        var shoulderY = KeyboardShoulderCanvasY;
        var keyCenterX = bounds.Left + bounds.Width / 2;
        var keyCenterY = bounds.Top + bounds.Height / 2;
        var targetX = keyCenterX - shoulderX;
        var targetY = keyCenterY - shoulderY;

        var referenceX =
            KeyboardArmWidth * (KeyboardArmFingerX - KeyboardArmOriginX);
        var referenceY =
            KeyboardArmHeight * (KeyboardArmFingerY - KeyboardArmOriginY);
        var referenceLength = Math.Sqrt(referenceX * referenceX + referenceY * referenceY);
        var targetLength = Math.Sqrt(targetX * targetX + targetY * targetY);
        _keyboardArmTargetScale = Math.Clamp(targetLength / referenceLength, 0.34, 0.68);
        _keyboardArmTargetAngle =
            Math.Atan2(targetY, targetX) * 180 / Math.PI
            - Math.Atan2(referenceY, referenceX) * 180 / Math.PI;

        Canvas.SetLeft(
            KeyboardArmImage,
            shoulderX - KeyboardArmWidth * KeyboardArmOriginX);
        Canvas.SetTop(
            KeyboardArmImage,
            shoulderY - KeyboardArmHeight * KeyboardArmOriginY);
    }

    private void ApplyKeyboardArmTransform()
    {
        KeyboardArmScale.ScaleX = _keyboardArmCurrentScale;
        KeyboardArmScale.ScaleY = _keyboardArmCurrentScale;
        KeyboardArmRotate.Angle = _keyboardArmCurrentAngle;
    }

    private static double LerpAngle(double current, double target, double amount)
    {
        var difference = (target - current + 540) % 360 - 180;
        return current + difference * amount;
    }

    private (double Left, double Top, double Width, double Height) GetRestingKeyBounds()
    {
        return _keyboardKeyDefinitions.TryGetValue(0x20, out var space)
            ? (
                KeyboardSurfaceCanvasLeft + space.Left,
                KeyboardSurfaceCanvasTop + space.Top,
                space.Width,
                space.Height)
            : (160, 130, 30, 6);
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

            if (ShouldLoopCurrentAnimation())
            {
                _frameIndex = 0;
                frameDuration = CurrentFrameDuration();
            }
            else if (_persistentActionSelected
                     && _manualActionBehavior == ManualActionBehavior.ReturnToIdle)
            {
                _persistentActionSelected = false;
                _manualActionBehavior = null;
                SetAnimation("idle");
                break;
            }
            else
            {
                // One-shot expressions keep their final pose until their hold time ends.
                _frameStartedAt = now;
                break;
            }
        }
    }

    private bool ShouldLoopCurrentAnimation()
    {
        if (!_animation.Loop)
        {
            return false;
        }

        if (_isDragging)
        {
            return true;
        }

        if (_isTransient)
        {
            return false;
        }

        if (_persistentActionSelected)
        {
            return _manualActionBehavior == ManualActionBehavior.Loop;
        }

        return true;
    }

    private int CurrentFrameDuration()
    {
        var baseDuration = _animation.Durations[_frameIndex];
        if (_animation.Id == "idle" && !_isPetting)
        {
            return baseDuration * 3;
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

    private void PlayTransientAction(
        string id,
        string message,
        int finalPoseHoldMilliseconds = FinalPoseHoldMilliseconds)
    {
        _persistentActionSelected = false;
        _manualActionBehavior = null;
        _isPetting = false;
        _pettingEndsAt = 0;
        var animation = PetAnimations.All[id];
        var milliseconds = animation.TotalDuration + Math.Clamp(finalPoseHoldMilliseconds, 0, 800);
        SetAnimation(id, transient: true, transientMilliseconds: milliseconds);
        ShowSpeech(message);
    }

    private void SelectPersistentAction(string id, string message)
    {
        if (_settings.WorkMode)
        {
            SetWorkModeEnabled(false, showMessage: false);
        }
        _persistentActionSelected = true;
        _manualActionBehavior = PetAnimations.All[id].ManualBehavior;
        _isPetting = false;
        _pettingEndsAt = 0;
        SetAnimation(id);
        InteractionPanel.Visibility = Visibility.Collapsed;
        ShowSpeech(message);
    }

    private void StartPersistentPetting()
    {
        if (_settings.WorkMode)
        {
            SetWorkModeEnabled(false, showMessage: false);
        }
        _persistentActionSelected = true;
        _manualActionBehavior = ManualActionBehavior.Loop;
        _isTransient = false;
        _transientEndsAt = 0;
        SetAnimation("idle");
        _isPetting = true;
        _pettingEndsAt = 0;
        InteractionPanel.Visibility = Visibility.Collapsed;
        ShowSpeech("好舒服～");
    }

    private void ResumeIdle()
    {
        if (_settings.WorkMode)
        {
            SetWorkModeEnabled(false, showMessage: false);
        }
        _persistentActionSelected = false;
        _manualActionBehavior = null;
        _isPetting = false;
        _pettingEndsAt = 0;
        SetAnimation("idle");
        InteractionPanel.Visibility = Visibility.Collapsed;
        ShowSpeech("休息一下～");
    }

    private void OnInteractionToggleClick(object sender, RoutedEventArgs e)
    {
        InteractionPanel.Visibility = InteractionPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        e.Handled = true;
    }

    private void OnInteractionCloseClick(object sender, RoutedEventArgs e)
    {
        InteractionPanel.Visibility = Visibility.Collapsed;
        e.Handled = true;
    }

    private void OnPersistentActionButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string action })
        {
            return;
        }

        switch (action)
        {
            case "idle":
                ResumeIdle();
                break;
            case "petting":
                StartPersistentPetting();
                break;
            case "waving":
                SelectPersistentAction("waving", "挥手一次后回到待机～");
                break;
            case "jumping":
                SelectPersistentAction("jumping", "跳跃一次后回到待机～");
                break;
            case "running":
                SelectPersistentAction("running", "持续工作中～");
                break;
            case "waiting":
                SelectPersistentAction("waiting", "一直在等你哦。");
                break;
            case "review":
                SelectPersistentAction("review", "认真检查中～");
                break;
            case "failed":
                SelectPersistentAction("failed", "呜……");
                break;
            case "work-mode":
                SetWorkModeEnabled(!_settings.WorkMode);
                InteractionPanel.Visibility = Visibility.Collapsed;
                break;
        }

        e.Handled = true;
    }

    private void SetWorkModeEnabled(bool enabled, bool showMessage = true)
    {
        _settings.WorkMode = enabled;
        _persistentActionSelected = false;
        _manualActionBehavior = null;
        _isTransient = false;
        _transientEndsAt = 0;
        _isPetting = false;
        _pettingEndsAt = 0;
        HidePettingEffects();
        ResetPetTransform();
        PetLayer.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        WorkstationLayer.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        SetInitialWorkModeFrame(0, 0);
        _keyboardVisualEndsAt = 0;
        _mouseVisualEndsAt = 0;
        ResetKeyboardArmPose(_stateClock.ElapsedMilliseconds, immediate: true);
        _mouseInputRow = 0;
        ResetInputBurst(_stateClock.ElapsedMilliseconds);
        SetAnimation("idle");
        if (showMessage)
        {
            ShowSpeech(enabled ? "纪念工作模式启动～" : "工作台收好啦～");
        }
        SaveSettings();
    }

    private BitmapSource GetPetFrame(int row, int column)
    {
        column = Math.Clamp(column, 0, 7);
        row = Math.Clamp(row, 0, 10);
        var frame = _frameCache[row, column];
        if (frame is not null)
        {
            return frame;
        }

        var cropped = new CroppedBitmap(
            _atlas,
            new Int32Rect(column * CellWidth, row * CellHeight, CellWidth, CellHeight));
        cropped.Freeze();
        _frameCache[row, column] = cropped;
        return cropped;
    }

    private void RenderStaticFrame(int row, int column)
    {
        row = Math.Clamp(row, 0, 10);
        column = Math.Clamp(column, 0, 7);
        PetImageA.Source = GetPetFrame(row, column);
        PetImageA.Opacity = 1;
        PetImageB.Source = null;
        PetImageB.Opacity = 0;
        _renderedRow = row;
        _renderedColumn = column;
        ResetPetBlendCache();
    }

    private void RenderCurrentAnimation(long now)
    {
        var duration = Math.Max(1, CurrentFrameDuration());
        var nextFrame = _frameIndex < _animation.FrameCount - 1
            ? _frameIndex + 1
            : ShouldLoopCurrentAnimation()
                ? 0
                : _frameIndex;
        var transitionWindow = Math.Clamp(duration * 0.58, 56, 130);
        var transitionStart = duration - transitionWindow;
        var progress = Math.Clamp(
            (now - _frameStartedAt - transitionStart) / transitionWindow,
            0,
            1);
        var eased = progress * progress * (3 - 2 * progress);
        RenderBlendedFrame(
            _animation.Row,
            _frameIndex,
            nextFrame,
            eased);
    }

    private void RenderBlendedFrame(
        int row,
        int column,
        int nextColumn,
        double blend)
    {
        row = Math.Clamp(row, 0, 10);
        column = Math.Clamp(column, 0, 7);
        nextColumn = Math.Clamp(nextColumn, 0, 7);
        var step = Math.Clamp((int)Math.Round(blend * 8), 0, 8);
        if (nextColumn == column || step == 0)
        {
            PetImageA.Source = GetPetFrame(row, column);
            _renderedRow = row;
            _renderedColumn = column;
            PetImageB.Source = null;
            PetImageB.Opacity = 0;
            return;
        }

        if (step == 8)
        {
            PetImageA.Source = GetPetFrame(row, nextColumn);
            _renderedRow = row;
            _renderedColumn = nextColumn;
            PetImageB.Source = null;
            PetImageB.Opacity = 0;
            return;
        }

        if (_petBlendFromRow != row
            || _petBlendFromColumn != column
            || _petBlendToColumn != nextColumn)
        {
            _petBlendFromRow = row;
            _petBlendFromColumn = column;
            _petBlendToColumn = nextColumn;
            Array.Clear(_petBlendFrames);
        }

        var blended = _petBlendFrames[step];
        if (blended is null)
        {
            blended = BlendBitmapSources(
                GetPetFrame(row, column),
                GetPetFrame(row, nextColumn),
                step / 8.0);
            _petBlendFrames[step] = blended;
        }

        PetImageA.Source = blended;
        PetImageA.Opacity = 1;
        PetImageB.Source = null;
        PetImageB.Opacity = 0;
        _renderedRow = row;
        _renderedColumn = column;
    }

    private void ResetPetBlendCache()
    {
        _petBlendFromRow = -1;
        _petBlendFromColumn = -1;
        _petBlendToColumn = -1;
        Array.Clear(_petBlendFrames);
    }

    private BitmapSource GetWorkModeFrame(int row, int column)
    {
        row = Math.Clamp(row, 0, 3);
        column = Math.Clamp(column, 0, 3);
        var frame = _workModeFrameCache[row, column];
        if (frame is not null)
        {
            return frame;
        }

        var cropped = new CroppedBitmap(
            _workModeAtlas,
            new Int32Rect(
                column * WorkModeCellSize,
                row * WorkModeCellSize,
                WorkModeCellSize,
                WorkModeCellSize));
        cropped.Freeze();
        _workModeFrameCache[row, column] = cropped;
        return cropped;
    }

    private void SetInitialWorkModeFrame(int row, int column)
    {
        row = Math.Clamp(row, 0, 3);
        column = Math.Clamp(column, 0, 3);
        if (!_workModeTransitionActive
            && _workModeCurrentRow == row
            && _workModeCurrentColumn == column
            && WorkModePoseA.Source is not null)
        {
            return;
        }

        WorkModePoseA.Source = GetWorkModeFrame(row, column);
        WorkModePoseA.Opacity = 1;
        WorkModePoseB.Source = null;
        WorkModePoseB.Opacity = 0;
        _workModeCurrentRow = row;
        _workModeCurrentColumn = column;
        _workModeTargetRow = row;
        _workModeTargetColumn = column;
        _workModeTransitionActive = false;
        _workModeHasQueuedTarget = false;
        _workModeBlendFrom = null;
        _workModeBlendTo = null;
        Array.Clear(_workModeBlendFrames);
    }

    private void BeginWorkModeTransition(
        int row,
        int column,
        long now,
        int durationMilliseconds)
    {
        row = Math.Clamp(row, 0, 3);
        column = Math.Clamp(column, 0, 3);
        if ((_workModeTransitionActive
                && _workModeTargetRow == row
                && _workModeTargetColumn == column)
            || (!_workModeTransitionActive
                && _workModeCurrentRow == row
                && _workModeCurrentColumn == column))
        {
            return;
        }

        if (_workModeTransitionActive)
        {
            // Do not restart a half-finished fade on every 24 ms input sample.
            // Keep only the latest desired state and play it after the current
            // transition finishes; this removes rapid brightness flicker.
            _workModeHasQueuedTarget = true;
            _workModeQueuedRow = row;
            _workModeQueuedColumn = column;
            _workModeQueuedDuration = durationMilliseconds;
            return;
        }

        _workModeBlendFrom = GetWorkModeFrame(
            _workModeCurrentRow,
            _workModeCurrentColumn);
        _workModeBlendTo = GetWorkModeFrame(row, column);
        Array.Clear(_workModeBlendFrames);
        WorkModePoseA.Source = _workModeBlendFrom;
        WorkModePoseA.Opacity = 1;
        WorkModePoseB.Source = null;
        WorkModePoseB.Opacity = 0;
        _workModeTargetRow = row;
        _workModeTargetColumn = column;
        _workModeTransitionStartedAt = now;
        _workModeTransitionDuration = Math.Max(1, durationMilliseconds);
        _workModeTransitionActive = true;
    }

    private void UpdateWorkModeTransition(long now)
    {
        if (!_workModeTransitionActive)
        {
            return;
        }

        var progress = Math.Clamp(
            (now - _workModeTransitionStartedAt) / (double)_workModeTransitionDuration,
            0,
            1);
        var eased = progress * progress * (3 - 2 * progress);
        var step = Math.Clamp((int)Math.Round(eased * 10), 0, 10);
        if (step == 0)
        {
            WorkModePoseA.Source = _workModeBlendFrom;
        }
        else if (step == 10)
        {
            WorkModePoseA.Source = _workModeBlendTo;
        }
        else
        {
            var blended = _workModeBlendFrames[step];
            if (blended is null)
            {
                blended = BlendBitmapSources(
                    _workModeBlendFrom!,
                    _workModeBlendTo!,
                    step / 10.0);
                _workModeBlendFrames[step] = blended;
            }
            WorkModePoseA.Source = blended;
        }

        WorkModePoseA.Opacity = 1;
        WorkModePoseB.Source = null;
        WorkModePoseB.Opacity = 0;

        if (progress < 1)
        {
            return;
        }

        _workModeCurrentRow = _workModeTargetRow;
        _workModeCurrentColumn = _workModeTargetColumn;
        WorkModePoseA.Source = GetWorkModeFrame(
            _workModeTargetRow,
            _workModeTargetColumn);
        WorkModePoseA.Opacity = 1;
        WorkModePoseB.Source = null;
        WorkModePoseB.Opacity = 0;
        _workModeTransitionActive = false;
        _workModeBlendFrom = null;
        _workModeBlendTo = null;
        Array.Clear(_workModeBlendFrames);

        if (_workModeHasQueuedTarget)
        {
            var queuedRow = _workModeQueuedRow;
            var queuedColumn = _workModeQueuedColumn;
            var queuedDuration = _workModeQueuedDuration;
            _workModeHasQueuedTarget = false;
            BeginWorkModeTransition(
                queuedRow,
                queuedColumn,
                now,
                queuedDuration);
        }
    }

    private static BitmapSource BlendBitmapSources(
        BitmapSource from,
        BitmapSource to,
        double progress)
    {
        var fromPbgra = ConvertToPbgra32(from);
        var toPbgra = ConvertToPbgra32(to);
        if (fromPbgra.PixelWidth != toPbgra.PixelWidth
            || fromPbgra.PixelHeight != toPbgra.PixelHeight)
        {
            throw new InvalidOperationException("补间帧尺寸不一致。");
        }

        progress = Math.Clamp(progress, 0, 1);
        var width = fromPbgra.PixelWidth;
        var height = fromPbgra.PixelHeight;
        var stride = width * 4;
        var fromPixels = new byte[stride * height];
        var toPixels = new byte[stride * height];
        var blendedPixels = new byte[stride * height];
        fromPbgra.CopyPixels(fromPixels, stride, 0);
        toPbgra.CopyPixels(toPixels, stride, 0);

        for (var index = 0; index < blendedPixels.Length; index++)
        {
            blendedPixels[index] = (byte)Math.Clamp(
                (int)Math.Round(
                    fromPixels[index]
                    + (toPixels[index] - fromPixels[index]) * progress),
                byte.MinValue,
                byte.MaxValue);
        }

        var blended = BitmapSource.Create(
            width,
            height,
            fromPbgra.DpiX,
            fromPbgra.DpiY,
            PixelFormats.Pbgra32,
            null,
            blendedPixels,
            stride);
        blended.Freeze();
        return blended;
    }

    private static BitmapSource ConvertToPbgra32(BitmapSource source)
    {
        if (source.Format == PixelFormats.Pbgra32)
        {
            return source;
        }

        var converted = new FormatConvertedBitmap(
            source,
            PixelFormats.Pbgra32,
            null,
            0);
        converted.Freeze();
        return converted;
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
        var screen = PointToScreen(e.GetPosition(this));
        _isPointerInside = true;
        _isCursorNearby = true;
        UpdateCursorPosition(screen.X, screen.Y);
    }

    private void OnMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isPointerInside = false;
        if (!_persistentActionSelected)
        {
            _isPetting = false;
            _pettingEndsAt = 0;
        }
        if (!_isPetting)
        {
            HidePettingEffects();
            ResetPetTransform();
        }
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
            UpdateCursorPosition(hoverScreen.X, hoverScreen.Y);
            return;
        }

        var screen = PointToScreen(e.GetPosition(this));
        var dx = screen.X - _pressScreenPoint.X;
        var dy = screen.Y - _pressScreenPoint.Y;
        if (!_isDragging && Math.Sqrt(dx * dx + dy * dy) >= 5)
        {
            _isDragging = true;
            _persistentActionSelected = false;
            _manualActionBehavior = null;
            _isPetting = false;
            _pettingEndsAt = 0;
            InteractionPanel.Visibility = Visibility.Collapsed;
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
            _persistentActionSelected = false;
            _manualActionBehavior = null;
            SetAnimation("idle");
            SaveSettings();
            return;
        }

        InteractionPanel.Visibility = Visibility.Visible;
        e.Handled = true;
    }

    private void OnAutoActionTick(object? sender, EventArgs e)
    {
        if (_isPointerInside
            || _isDragging
            || _isTransient
            || _persistentActionSelected)
        {
            return;
        }

        if (_nextAmbientActionIsWave)
        {
            PlayTransientAction("waving", "路过也要打招呼～");
        }
        else
        {
            PlayTransientAction("jumping", "今天也要开心！");
        }
        _nextAmbientActionIsWave = !_nextAmbientActionIsWave;
    }

    private ContextMenu BuildPetContextMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(ActionMenuItem("恢复静止待机", ResumeIdle));
        menu.Items.Add(ActionMenuItem("待机呼吸", ResumeIdle));
        menu.Items.Add(new Separator());
        menu.Items.Add(ActionMenuItem("摸摸头 / 害羞（持续）", StartPersistentPetting));
        menu.Items.Add(ActionMenuItem("开心跳跃（一次后待机）", () => SelectPersistentAction("jumping", "跳跃一次后回到待机～")));
        menu.Items.Add(ActionMenuItem("挥手问好（一次后待机）", () => SelectPersistentAction("waving", "挥手一次后回到待机～")));
        menu.Items.Add(new Separator());
        menu.Items.Add(ActionMenuItem("向右跑（一次后待机）", () => SelectPersistentAction("running-right", "向右跑一次后回到待机～")));
        menu.Items.Add(ActionMenuItem("向左跑（一次后待机）", () => SelectPersistentAction("running-left", "向左跑一次后回到待机～")));
        menu.Items.Add(ActionMenuItem("工作（持续循环）", () => SelectPersistentAction("running", "持续工作中～")));
        menu.Items.Add(ActionMenuItem("等待 / 期待（保持姿态）", () => SelectPersistentAction("waiting", "一直在等你哦。")));
        menu.Items.Add(ActionMenuItem("认真检查（持续翻阅）", () => SelectPersistentAction("review", "认真检查中～")));
        menu.Items.Add(ActionMenuItem("委屈 / 失败（保持姿态）", () => SelectPersistentAction("failed", "呜……")));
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
            SetWorkModeEnabled(workMode.IsChecked);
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
        menu.Items.Add("挥手并保持", null, (_, _) => Dispatcher.Invoke(() => SelectPersistentAction("waving", "挥手后保持姿势～")));
        menu.Items.Add("随机互动", null, (_, _) => Dispatcher.Invoke(() => OnAutoActionTick(null, EventArgs.Empty)));
        menu.Items.Add("退出", null, (_, _) => Dispatcher.Invoke(Close));
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(() => SelectPersistentAction("waving", "我在这里～"));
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
