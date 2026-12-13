using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ThaiWindowTranslator.Models;
using ThaiWindowTranslator.Services;
using Color = System.Windows.Media.Color;

namespace ThaiWindowTranslator;

public partial class MainWindow : Window
{
    private const int HOTKEY_ID_TOGGLE = 9101;
    private const int HOTKEY_ID_PEEK = 9102;
    private const int HOTKEY_ID_RESCAN = 9103;

    private readonly OcrEngineService _ocrService = new("en-US");
    private readonly TranslationService _translationService = new();
    private readonly BlockTracker _blockTracker = new();
    private readonly TranslatorSettings _settings = new();
    private readonly string _settingsFilePath;

    private OverlayWindow? _overlayWindow;
    private DemoGameWindow? _demoGameWindow;
    private DispatcherTimer? _scanTimer;
    private DispatcherTimer? _boundsTrackTimer;
    private DispatcherTimer? _windowPickerTimer;

    private IntPtr _mainHwnd = IntPtr.Zero;
    private IntPtr _selectedTargetHwnd = IntPtr.Zero;
    private Rectangle? _customRelativeSubRegion = null;

    private bool _isRunningOverlay = false;
    private bool _isScanBusy = false;
    private bool _isTranslating = false;
    private bool _isPeekOriginalActive = false;
    private bool _forceNextScan = true;
    private bool _isUiInitialized = false;

    private int[]? _lastFrameSignature = null;
    private Rectangle _lastCaptureBounds = Rectangle.Empty;
    private int _boundsTickCounter = 0;

    public MainWindow()
    {
        App.Log("MainWindow ctor start");
        InitializeComponent();
        _settingsFilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json");

        LoadSettingsFromDisk();
        ApplySettingsToUi();
        _isUiInitialized = true;

        Loaded += MainWindow_Loaded;
        App.Log("MainWindow ctor end");
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        App.Log("MainWindow_Loaded start");
        _mainHwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(_mainHwnd);
        source?.AddHook(WndProc);

        // Register Global Hotkeys: Alt+T, Alt+H, Alt+R
        NativeWin32.RegisterHotKey(_mainHwnd, HOTKEY_ID_TOGGLE, NativeWin32.MOD_ALT | NativeWin32.MOD_NOREPEAT, NativeWin32.VK_T);
        NativeWin32.RegisterHotKey(_mainHwnd, HOTKEY_ID_PEEK, NativeWin32.MOD_ALT | NativeWin32.MOD_NOREPEAT, NativeWin32.VK_H);
        NativeWin32.RegisterHotKey(_mainHwnd, HOTKEY_ID_RESCAN, NativeWin32.MOD_ALT | NativeWin32.MOD_NOREPEAT, NativeWin32.VK_R);

        EnsureOverlayWindowCreated();
        App.Log("OverlayWindow created, refreshing windows...");
        RefreshOpenWindowsList();
        App.Log($"Windows refreshed, selected={_selectedTargetHwnd}");

        // Fast 60ms timer to smoothly track target window movement/minimizing
        _boundsTrackTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(60)
        };
        _boundsTrackTimer.Tick += BoundsTrackTimer_Tick;
        _boundsTrackTimer.Start();

        // Main OCR + Translation timer
        _scanTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(_settings.ScanIntervalMs)
        };
        _scanTimer.Tick += ScanTimer_Tick;

        string[] cmdArgs = Environment.GetCommandLineArgs();
        if ( cmdArgs.Any(a => string.Equals(a, "--auto-demo", StringComparison.OrdinalIgnoreCase)) )
        {
            Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(350);
                OpenDemoGameBtn_Click(this, new RoutedEventArgs());
            });
        }
    }

    private void EnsureOverlayWindowCreated()
    {
        if ( _overlayWindow == null )
        {
            _overlayWindow = new OverlayWindow();
            _overlayWindow.Show();
            _overlayWindow.Hide();
        }
    }

    private HashSet<IntPtr> GetIgnoredHwnds()
    {
        var set = new HashSet<IntPtr>();
        if ( _mainHwnd != IntPtr.Zero ) set.Add(_mainHwnd);
        if ( _overlayWindow?.OverlayHwnd is IntPtr oh && oh != IntPtr.Zero ) set.Add(oh);
        return set;
    }

    public void RefreshOpenWindowsList(IntPtr? preferSelectHwnd = null)
    {
        IntPtr previousHwnd = preferSelectHwnd ?? (WindowComboBox.SelectedItem as WindowInfo)?.Hwnd ?? _selectedTargetHwnd;
        var windows = NativeWin32.GetOpenWindows(GetIgnoredHwnds());

        WindowComboBox.ItemsSource = windows;

        if ( windows.Count > 0 )
        {
            var match = windows.FirstOrDefault(w => w.Hwnd == previousHwnd) ?? windows[0];
            WindowComboBox.SelectedItem = match;
            _selectedTargetHwnd = match.Hwnd;
        }
        else
        {
            _selectedTargetHwnd = IntPtr.Zero;
        }
    }

    private void WindowComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if ( WindowComboBox.SelectedItem is WindowInfo info )
        {
            bool changedTarget = _selectedTargetHwnd != info.Hwnd;
            _selectedTargetHwnd = info.Hwnd;
            if ( changedTarget )
            {
                _customRelativeSubRegion = null;
                UpdateCaptureAreaInfoLabel();
                ResetTrackingState();
            }
        }
    }

    private void RefreshWindowsBtn_Click(object sender, RoutedEventArgs e)
    {
        RefreshOpenWindowsList();
    }

    private void PickWindowByClickBtn_Click(object sender, RoutedEventArgs e)
    {
        PickWindowByClickBtn.IsEnabled = false;
        LiveStatusText.Text = "🎯 เลื่อนเมาส์ไปที่หน้าต่างเกม/แอปที่ต้องการ แล้วคลิกซ้าย 1 ครั้ง (กด ESC เพื่อยกเลิก)";
        LiveStatusPill.BorderBrush = new SolidColorBrush(Color.FromRgb(250, 204, 21));

        // Wait until current mouse button release before polling for next click
        _windowPickerTimer?.Stop();
        bool releasedOnce = false;

        _windowPickerTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(35)
        };
        _windowPickerTimer.Tick += (_, _) =>
        {
            if ( (NativeWin32.GetAsyncKeyState(NativeWin32.VK_ESCAPE) & 0x8000) != 0 )
            {
                StopWindowPickerMode("⚪ ยกเลิกการจิ้มเลือกหน้าต่าง");
                return;
            }

            bool lmbDown = (NativeWin32.GetAsyncKeyState(NativeWin32.VK_LBUTTON) & 0x8000) != 0;
            if ( !lmbDown )
            {
                releasedOnce = true;
                var hoverWin = NativeWin32.GetWindowUnderCursor(GetIgnoredHwnds());
                if ( hoverWin != null )
                {
                    LiveStatusText.Text = $"🎯 ชี้ที่: {hoverWin.DisplayName} (คลิกซ้ายเพื่อเลือก)";
                }
                return;
            }

            if ( releasedOnce && lmbDown )
            {
                var chosen = NativeWin32.GetWindowUnderCursor(GetIgnoredHwnds());
                StopWindowPickerMode(null);
                if ( chosen != null )
                {
                    RefreshOpenWindowsList(chosen.Hwnd);
                    LiveStatusText.Text = $"✅ เลือกหน้าต่าง: {chosen.DisplayName}";
                }
            }
        };
        _windowPickerTimer.Start();
    }

    private void StopWindowPickerMode(string? statusMsg)
    {
        _windowPickerTimer?.Stop();
        _windowPickerTimer = null;
        PickWindowByClickBtn.IsEnabled = true;
        if ( !string.IsNullOrEmpty(statusMsg) )
            LiveStatusText.Text = statusMsg;
    }

    private void SelectSubRegionBtn_Click(object sender, RoutedEventArgs e)
    {
        if ( _selectedTargetHwnd == IntPtr.Zero || !NativeWin32.IsWindow(_selectedTargetHwnd) )
        {
            System.Windows.MessageBox.Show("กรุณาเลือกหน้าต่างเป้าหมายก่อนครับ", "แจ้งเตือน", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        bool wasRunning = _isRunningOverlay;
        if ( wasRunning )
            _overlayWindow?.Hide();

        Rectangle winBounds = NativeWin32.GetVisibleWindowBounds(_selectedTargetHwnd);
        var selector = new RegionSelectorWindow(winBounds);
        if ( selector.ShowDialog() == true && selector.SelectedPhysicalScreenRect.Width > 25 )
        {
            Rectangle sel = Rectangle.Intersect(winBounds, selector.SelectedPhysicalScreenRect);
            if ( sel.Width > 25 && sel.Height > 20 )
            {
                // Convert to coordinates relative to target window top-left
                int relX = Math.Max(0, sel.Left - winBounds.Left);
                int relY = Math.Max(0, sel.Top - winBounds.Top);
                _customRelativeSubRegion = new Rectangle(relX, relY, sel.Width, sel.Height);
                UpdateCaptureAreaInfoLabel();
                ResetTrackingState();
                _lastCaptureBounds = Rectangle.Empty;
            }
        }

        if ( wasRunning && _overlayWindow != null )
        {
            Rectangle targetBounds = GetTargetCapturePhysicalBounds();
            if ( !targetBounds.IsEmpty )
            {
                _overlayWindow.SyncBoundsToTarget(targetBounds);
                _lastCaptureBounds = targetBounds;
            }
            _overlayWindow.Show();
            _ = RunScanCycleAsync();
        }
    }

    private void ResetFullWindowBtn_Click(object sender, RoutedEventArgs e)
    {
        _customRelativeSubRegion = null;
        _lastCaptureBounds = Rectangle.Empty;
        UpdateCaptureAreaInfoLabel();
        ResetTrackingState();
        if ( _isRunningOverlay )
            _ = RunScanCycleAsync();
    }

    private void UpdateCaptureAreaInfoLabel()
    {
        if ( _customRelativeSubRegion is Rectangle sub )
        {
            CaptureAreaInfoText.Text = $"📐 โหมดพื้นที่: แปลเฉพาะโซนที่เลือก ({sub.Width}x{sub.Height} px)";
            CaptureAreaInfoText.Foreground = new SolidColorBrush(Color.FromRgb(253, 224, 71));
        }
        else
        {
            CaptureAreaInfoText.Text = "🖥️ โหมดพื้นที่: แปลทับทั้งหน้าต่างอัตโนมัติ (Full Window In-Place)";
            CaptureAreaInfoText.Foreground = new SolidColorBrush(Color.FromRgb(167, 243, 208));
        }
    }

    private void OpenDemoGameBtn_Click(object sender, RoutedEventArgs e)
    {
        if ( _demoGameWindow == null || !_demoGameWindow.IsLoaded )
        {
            _demoGameWindow = new DemoGameWindow();
            _demoGameWindow.Closed += (_, _) => _demoGameWindow = null;
            _demoGameWindow.Show();
        }
        else
        {
            if ( _demoGameWindow.WindowState == WindowState.Minimized )
                _demoGameWindow.WindowState = WindowState.Normal;
            _demoGameWindow.Activate();
        }

        // Automatically select the Demo Game Window and start Live Overlay!
        Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(180);
            IntPtr demoHwnd = new WindowInteropHelper(_demoGameWindow).Handle;
            RefreshOpenWindowsList(demoHwnd);
            _customRelativeSubRegion = null;
            UpdateCaptureAreaInfoLabel();

            if ( !_isRunningOverlay )
            {
                StartOverlayTranslation();
            }
            else
            {
                ResetTrackingState();
            }
        });
    }

    private void StartStopOverlayBtn_Click(object sender, RoutedEventArgs e)
    {
        ToggleOverlayTranslation();
    }

    public void ToggleOverlayTranslation()
    {
        if ( _isRunningOverlay )
            StopOverlayTranslation();
        else
            StartOverlayTranslation();
    }

    public void StartOverlayTranslation()
    {
        if ( _selectedTargetHwnd == IntPtr.Zero || !NativeWin32.IsWindow(_selectedTargetHwnd) )
        {
            RefreshOpenWindowsList();
            if ( _selectedTargetHwnd == IntPtr.Zero )
            {
                System.Windows.MessageBox.Show("ไม่พบหน้าต่างที่เลือก กรุณาเลือกหน้าต่างเกมหรือโปรแกรมก่อนครับ", "แจ้งเตือน", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        EnsureOverlayWindowCreated();
        ResetTrackingState();

        _isRunningOverlay = true;
        _isPeekOriginalActive = false;
        UpdatePeekButtonUi();

        StartStopBtnText.Text = "⏹️ หยุดแปลทับหน้าจอ (Alt + T)";
        StartStopOverlayBtn.Background = new SolidColorBrush(Color.FromRgb(220, 38, 38));
        StartStopOverlayBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(248, 113, 113));

        LiveStatusText.Text = "🟢 กำลังแปลทับหน้าจออัตโนมัติ (ไร้กระพริบ • คลิกเมาส์ทะลุได้)";
        LiveStatusPill.BorderBrush = new SolidColorBrush(Color.FromRgb(34, 197, 94));

        _overlayWindow!.Show();
        _scanTimer!.Interval = TimeSpan.FromMilliseconds(_settings.ScanIntervalMs);
        _scanTimer.Start();

        _ = RunScanCycleAsync();
    }

    public void StopOverlayTranslation()
    {
        _isRunningOverlay = false;
        _scanTimer?.Stop();
        _blockTracker.Clear();
        _overlayWindow?.ClearAllOverlayBlocks();
        _overlayWindow?.Hide();
        _lastCaptureBounds = Rectangle.Empty;

        StartStopBtnText.Text = "▶️ เริ่มแปลทับหน้าจอ (Alt + T)";
        StartStopOverlayBtn.Background = new SolidColorBrush(Color.FromRgb(22, 163, 74));
        StartStopOverlayBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(74, 222, 128));

        LiveStatusText.Text = "⚪ หยุดการแปลชั่วคราว — กดเริ่มแปลหรือกด Alt+T เพื่อทำงานต่อ";
        LiveStatusPill.BorderBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105));
    }

    private void PeekOriginalBtn_Click(object sender, RoutedEventArgs e)
    {
        TogglePeekOriginal();
    }

    private void TogglePeekOriginal()
    {
        if ( !_isRunningOverlay ) return;
        _isPeekOriginalActive = !_isPeekOriginalActive;
        UpdatePeekButtonUi();

        if ( _overlayWindow != null )
        {
            _overlayWindow.SetBadgeState(
                _settings.ShowStatusCornerBadge,
                _isPeekOriginalActive
                    ? "⏸️ ซ่อนคำแปลชั่วคราวเพื่อดูต้นฉบับ (กด Alt+H เพื่อแสดงคำแปล)"
                    : "กำลังแปลทับหน้าจอ (Alt+H ซ่อนชั่วคราว | Alt+T หยุด)",
                _isPeekOriginalActive);

            _overlayWindow.RenderBlocksDifferential(
                _blockTracker.GetActiveBlocksSnapshot(),
                _settings,
                _isPeekOriginalActive,
                _customRelativeSubRegion != null);
        }
    }

    private void UpdatePeekButtonUi()
    {
        if ( _isPeekOriginalActive )
        {
            PeekBtnText.Text = "👁️ แสดงคำแปล (Alt + H)";
            PeekOriginalBtn.Background = new SolidColorBrush(Color.FromRgb(217, 119, 6));
        }
        else
        {
            PeekBtnText.Text = "👁️ ซ่อนดูต้นฉบับ (Alt + H)";
            PeekOriginalBtn.Background = new SolidColorBrush(Color.FromRgb(30, 41, 59));
        }
    }

    private void ForceRescanBtn_Click(object sender, RoutedEventArgs e)
    {
        ResetTrackingState();
        if ( _isRunningOverlay )
            _ = RunScanCycleAsync();
    }

    private void ResetTrackingState()
    {
        _lastFrameSignature = null;
        _forceNextScan = true;
        _blockTracker.Clear();
        _overlayWindow?.ClearAllOverlayBlocks();
    }

    private Rectangle GetTargetCapturePhysicalBounds()
    {
        if ( _selectedTargetHwnd == IntPtr.Zero || !NativeWin32.IsWindow(_selectedTargetHwnd) )
            return Rectangle.Empty;

        if ( NativeWin32.IsIconic(_selectedTargetHwnd) || !NativeWin32.IsWindowVisible(_selectedTargetHwnd) )
            return Rectangle.Empty;

        Rectangle winBounds = NativeWin32.GetVisibleWindowBounds(_selectedTargetHwnd);
        if ( winBounds.Width <= 20 || winBounds.Height <= 20 )
            return Rectangle.Empty;

        if ( _customRelativeSubRegion is Rectangle rel )
        {
            var subScreen = new Rectangle(
                winBounds.Left + rel.Left,
                winBounds.Top + rel.Top,
                rel.Width,
                rel.Height);
            return Rectangle.Intersect(winBounds, subScreen);
        }

        return winBounds;
    }

    private void BoundsTrackTimer_Tick(object? sender, EventArgs e)
    {
        if ( !_isRunningOverlay || _overlayWindow == null )
            return;

        Rectangle targetBounds = GetTargetCapturePhysicalBounds();
        if ( targetBounds.IsEmpty || targetBounds.Width < 30 || targetBounds.Height < 30 )
        {
            if ( _overlayWindow.IsVisible )
                _overlayWindow.Hide();
            return;
        }

        if ( !_overlayWindow.IsVisible )
        {
            _overlayWindow.SyncBoundsToTarget(targetBounds);
            _lastCaptureBounds = targetBounds;
            _overlayWindow.Show();
        }
        else if ( targetBounds != _lastCaptureBounds )
        {
            _overlayWindow.SyncBoundsToTarget(targetBounds);
            _lastCaptureBounds = targetBounds;
        }
        else if ( ++_boundsTickCounter >= 10 )
        {
            _boundsTickCounter = 0;
            _overlayWindow.EnsureTopmost();
        }
    }

    private async void ScanTimer_Tick(object? sender, EventArgs e)
    {
        await RunScanCycleAsync();
    }

    private async Task RunScanCycleAsync()
    {
        if ( !_isRunningOverlay || _isScanBusy || _isTranslating || _isPeekOriginalActive || _overlayWindow == null )
            return;

        Rectangle targetBounds = GetTargetCapturePhysicalBounds();
        if ( targetBounds.IsEmpty || targetBounds.Width < 30 || targetBounds.Height < 30 )
            return;

        _isScanBusy = true;
        var swOcr = Stopwatch.StartNew();
        long ocrElapsedMs = 0;
        long transElapsedMs = 0;

        try
        {
            _overlayWindow.SyncBoundsToTarget(targetBounds);
            _lastCaptureBounds = targetBounds;

            Rectangle winBounds = NativeWin32.GetVisibleWindowBounds(_selectedTargetHwnd);
            using Bitmap? capturedBmp = ScreenCaptureService.CaptureTargetWindow(
                _selectedTargetHwnd,
                winBounds,
                _customRelativeSubRegion,
                out Rectangle actualBounds);

            if ( capturedBmp == null )
            {
                App.Log("capturedBmp is null");
                return;
            }

            if ( !actualBounds.IsEmpty && actualBounds != _lastCaptureBounds )
            {
                _overlayWindow.SyncBoundsToTarget(actualBounds);
                _lastCaptureBounds = actualBounds;
            }

            bool isCustomSub = _customRelativeSubRegion != null;

            // 1. Check perceptual frame signature:
            int[] currentSig = ScreenCaptureService.ComputeFrameSignature(capturedBmp);
            int lumaThreshold = isCustomSub ? 4 : 6;
            double diffPercentage = ScreenCaptureService.CalculateFrameDifferencePercentage(_lastFrameSignature, currentSig, lumaThreshold);

            // a) If user scrolled or full scene changed significantly, clear stale overlay boxes immediately.
            //    Avoid pre-clearing on tiny changes (e.g., animated VN cursor or dialogue-only text advance)
            //    so the overlay swaps smoothly without blinking.
            double clearThreshold = isCustomSub ? 0.25 : 0.15;
            if ( _lastFrameSignature != null && diffPercentage >= clearThreshold )
            {
                _overlayWindow.ClearAllOverlayBlocks();
                _blockTracker.Clear();
            }

            // b) If static screen and already translated & rendered, skip redundant OCR work
            double minScanDiff = isCustomSub ? 0.015 : 0.025;
            if ( !_forceNextScan && diffPercentage < minScanDiff && _lastFrameSignature != null )
            {
                var snapshot = _blockTracker.GetActiveBlocksSnapshot();
                bool anyUntranslated = snapshot.Any(b => !b.IsTranslated);
                bool needsRender = snapshot.Any(b => b.IsTranslated) && _overlayWindow.LastRenderedBlockCount == 0;
                if ( (!anyUntranslated && !needsRender) || _isTranslating )
                {
                    return;
                }
            }

            _lastFrameSignature = currentSig;
            _forceNextScan = false;

            // 2. Run OCR + Preprocessing + Morphological Paragraph Merge on background thread
            bool upscale = _settings.UpscaleForOcr;
            bool smartMerge = _settings.SmartMergeLines;
            bool ignoreNums = _settings.IgnorePureNumbersAndSymbols;

            string targetTitle = NativeWin32.GetWindowTitle(_selectedTargetHwnd);
            bool isDemoWindow = targetTitle.Contains("Eldoria", StringComparison.OrdinalIgnoreCase);

            // For GeminiVisionDirect (manga speech bubbles), DO NOT apply artificial 125px top cut
            int topMargin = (_settings.EngineMode == TranslationEngineMode.GeminiVisionDirect)
                ? 0
                : (!_settings.EnableSafeMargins ? 28 : (isDemoWindow ? 32 : _settings.IgnoreTopMarginPx));

            int bottomMargin = (_settings.EngineMode == TranslationEngineMode.GeminiVisionDirect)
                ? 0
                : (!_settings.EnableSafeMargins ? 0 : (isDemoWindow ? 10 : _settings.IgnoreBottomMarginPx));

            var detectedBlocks = await Task.Run(async () =>
            {
                if ( _settings.EngineMode == TranslationEngineMode.GeminiVisionDirect )
                {
                    var balloons = BalloonDetectorService.DetectBalloons(
                        capturedBmp,
                        topMargin,
                        bottomMargin,
                        isCustomSub);

                    if ( balloons.Count > 0 )
                        return balloons;
                }

                var rawLines = await _ocrService.RecognizeLinesAsync(capturedBmp, upscale);
                return ParagraphMerger.ProcessAndMergeLines(
                    rawLines,
                    capturedBmp,
                    smartMerge,
                    ignoreNums,
                    topMargin,
                    bottomMargin,
                    isCustomSub);
            });

            swOcr.Stop();
            ocrElapsedMs = swOcr.ElapsedMilliseconds;
            App.Log($"OCR detected {detectedBlocks.Count} merged blocks in {ocrElapsedMs}ms");

            // 3. Stabilize blocks against active tracker (prevents flicker on minor 1-char OCR noise)
            var activeBlocks = _blockTracker.UpdateTrackedBlocks(detectedBlocks, out var blocksToTranslate);

            // 4. Translate only new/untranslated blocks with concurrency lock
            var swTrans = Stopwatch.StartNew();
            if ( blocksToTranslate.Count > 0 )
            {
                _isTranslating = true;
                try
                {
                    await _translationService.TranslateBlocksAsync(blocksToTranslate, _settings);
                }
                finally
                {
                    _isTranslating = false;
                }
            }
            swTrans.Stop();
            transElapsedMs = swTrans.ElapsedMilliseconds;
            App.Log($"Translated {blocksToTranslate.Count} blocks in {transElapsedMs}ms (Engine={_translationService.LastEngineUsed})");

            // 5. Render differentially on the In-Place Overlay Canvas
            _overlayWindow.SetBadgeState(
                _settings.ShowStatusCornerBadge,
                "กำลังแปลทับหน้าจอ (Alt+H ซ่อนชั่วคราว | Alt+T หยุด)",
                false);
            _overlayWindow.RenderBlocksDifferential(activeBlocks, _settings, _isPeekOriginalActive, isCustomSub);

            if ( _settings.ShowDetectionDebugBoxes )
            {
                _overlayWindow.RenderDebugBoxes(BalloonDetectorService.LastDebugBoxes);
            }
            else
            {
                _overlayWindow.ClearDebugBoxes();
            }

            // 6. Update Live Inspector UI
            string scanLabel = _settings.EngineMode == TranslationEngineMode.GeminiVisionDirect ? "ตรวจจับภาพ" : "OCR";
            PerfMetricsText.Text =
                $"{scanLabel}: {ocrElapsedMs} ms | แปล: {transElapsedMs} ms | กล่องข้อความ: {activeBlocks.Count} | Cache Hits: {_translationService.CacheHitCount} | เอนจิน: {_translationService.LastEngineUsed}";

            LiveFeedListBox.ItemsSource = activeBlocks
                .Where(b => b.IsTranslated)
                .OrderBy(b => b.SmoothedBounds.Top)
                .ToList();
        }
        catch ( Exception ex )
        {
            try
            {
                File.AppendAllText(
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scan_debug.log"),
                    $"[{DateTime.Now:HH:mm:ss}] Scan Error: {ex}\r\n");
            }
            catch { }
        }
        finally
        {
            _isScanBusy = false;
        }
    }

    private void AppearanceSetting_Changed(object sender, RoutedEventArgs e)
    {
        if ( !_isUiInitialized ) return;

        _settings.BackgroundStyle = (OverlayBackgroundStyle)Math.Clamp(BgStyleComboBox.SelectedIndex, 0, 2);
        _settings.BackgroundOpacity = OpacitySlider.Value;
        _settings.FontScale = FontScaleSlider.Value;
        _settings.ShowStatusCornerBadge = ShowCornerBadgeCheckBox.IsChecked == true;

        if ( OpacityValueText != null )
            OpacityValueText.Text = $"{(int)Math.Round(_settings.BackgroundOpacity * 100)}%";
        if ( FontScaleValueText != null )
            FontScaleValueText.Text = $"{(int)Math.Round(_settings.FontScale * 100)}%";

        if ( _isRunningOverlay && _overlayWindow != null )
        {
            _overlayWindow.SetBadgeState(
                _settings.ShowStatusCornerBadge,
                _isPeekOriginalActive
                    ? "⏸️ ซ่อนคำแปลชั่วคราวเพื่อดูต้นฉบับ (กด Alt+H เพื่อแสดงคำแปล)"
                    : "กำลังแปลทับหน้าจอ (Alt+H ซ่อนชั่วคราว | Alt+T หยุด)",
                _isPeekOriginalActive);
            _overlayWindow.RenderBlocksDifferential(
                _blockTracker.GetActiveBlocksSnapshot(),
                _settings,
                _isPeekOriginalActive,
                _customRelativeSubRegion != null);
        }

        SaveSettingsToDisk();
    }

    private void ScanIntervalSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if ( !_isUiInitialized ) return;

        _settings.ScanIntervalMs = (int)Math.Round(ScanIntervalSlider.Value);
        if ( ScanIntervalValueText != null )
            ScanIntervalValueText.Text = $"{_settings.ScanIntervalMs / 1000.0:F2}s";

        if ( _scanTimer != null )
            _scanTimer.Interval = TimeSpan.FromMilliseconds(_settings.ScanIntervalMs);

        SaveSettingsToDisk();
    }

    private void TopMarginSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if ( !_isUiInitialized ) return;

        _settings.IgnoreTopMarginPx = (int)Math.Round(TopMarginSlider.Value);
        if ( TopMarginValueText != null )
            TopMarginValueText.Text = $"{_settings.IgnoreTopMarginPx}px";

        _forceNextScan = true;
        SaveSettingsToDisk();
    }

    private void OcrOption_Changed(object sender, RoutedEventArgs e)
    {
        if ( !_isUiInitialized ) return;

        _settings.SmartMergeLines = SmartMergeCheckBox.IsChecked == true;
        _settings.EnableSafeMargins = SafeMarginsCheckBox.IsChecked == true;
        _settings.IgnorePureNumbersAndSymbols = IgnoreNumbersCheckBox.IsChecked == true;
        _settings.UpscaleForOcr = UpscaleOcrCheckBox.IsChecked == true;

        _forceNextScan = true;
        SaveSettingsToDisk();
    }

    private void DebugOption_Changed(object sender, RoutedEventArgs e)
    {
        if ( !_isUiInitialized ) return;

        _settings.ShowDetectionDebugBoxes = ShowDebugBoxesCheckBox.IsChecked == true;
        SaveSettingsToDisk();

        if ( !_settings.ShowDetectionDebugBoxes && _overlayWindow != null )
        {
            _overlayWindow.ClearDebugBoxes();
        }
        else if ( _isRunningOverlay && _overlayWindow != null )
        {
            _overlayWindow.RenderDebugBoxes(BalloonDetectorService.LastDebugBoxes);
        }
    }

    private void SourceLangComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if ( !_isUiInitialized ) return;

        if ( SourceLangComboBox.SelectedItem is ComboBoxItem item && item.Tag is string langTag )
        {
            _settings.SourceLanguage = langTag;
            _ocrService.EnsureEngine(langTag);
            ResetTrackingState();
            SaveSettingsToDisk();
        }
    }

    private void EngineSetting_Changed(object sender, EventArgs e)
    {
        if ( !_isUiInitialized ) return;

        _settings.EngineMode = EngineModeComboBox.SelectedIndex switch
        {
            0 => TranslationEngineMode.GeminiVisionDirect,
            1 => TranslationEngineMode.GeminiAiWithFallback,
            _ => TranslationEngineMode.GoogleFree
        };

        if ( GeminiModelComboBox.SelectedItem is ComboBoxItem modelItem && modelItem.Tag is string modelTag )
        {
            _settings.GeminiModel = modelTag;
        }

        _settings.GeminiApiKey = GeminiApiKeyTextBox.Text.Trim();
        SaveSettingsToDisk();
    }

    private void GlossaryTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if ( !_isUiInitialized ) return;
        _settings.CustomGlossaryText = GlossaryTextBox.Text;
        _translationService.UpdateGlossary(_settings.CustomGlossaryText);
        SaveSettingsToDisk();
    }

    private void ClearCacheBtn_Click(object sender, RoutedEventArgs e)
    {
        _translationService.ClearCache();
        _translationService.UpdateGlossary(_settings.CustomGlossaryText);
        ResetTrackingState();
        if ( _isRunningOverlay )
            _ = RunScanCycleAsync();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if ( msg == NativeWin32.WM_HOTKEY )
        {
            int id = wParam.ToInt32();
            if ( id == HOTKEY_ID_TOGGLE )
            {
                ToggleOverlayTranslation();
                handled = true;
            }
            else if ( id == HOTKEY_ID_PEEK )
            {
                TogglePeekOriginal();
                handled = true;
            }
            else if ( id == HOTKEY_ID_RESCAN )
            {
                ResetTrackingState();
                if ( _isRunningOverlay )
                    _ = RunScanCycleAsync();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void LoadSettingsFromDisk()
    {
        try
        {
            if ( File.Exists(_settingsFilePath) )
            {
                string json = File.ReadAllText(_settingsFilePath);
                var loaded = JsonSerializer.Deserialize<TranslatorSettings>(json);
                if ( loaded != null )
                {
                    _settings.EngineMode = loaded.EngineMode;
                    _settings.GeminiApiKey = loaded.GeminiApiKey ?? string.Empty;
                    _settings.GeminiModel = string.IsNullOrWhiteSpace(loaded.GeminiModel) ? "gemini-3.5-flash-lite" : loaded.GeminiModel;
                    _settings.SourceLanguage = string.IsNullOrWhiteSpace(loaded.SourceLanguage) ? "en-US" : loaded.SourceLanguage;
                    _settings.ScanIntervalMs = Math.Clamp(loaded.ScanIntervalMs, 300, 2000);
                    _settings.BackgroundStyle = loaded.BackgroundStyle;
                    // Upgrade legacy opacity (<0.95) to 0.98 so backgrounds are solid opaque
                    _settings.BackgroundOpacity = loaded.BackgroundOpacity < 0.95 ? 0.98 : Math.Clamp(loaded.BackgroundOpacity, 0.80, 1.0);
                    _settings.FontScale = Math.Clamp(loaded.FontScale, 0.7, 1.5);
                    _settings.SmartMergeLines = loaded.SmartMergeLines;
                    _settings.EnableSafeMargins = loaded.EnableSafeMargins;
                    _settings.IgnoreTopMarginPx = Math.Clamp(loaded.IgnoreTopMarginPx, 0, 250);
                    _settings.IgnoreBottomMarginPx = Math.Clamp(loaded.IgnoreBottomMarginPx, 0, 160);
                    _settings.IgnorePureNumbersAndSymbols = loaded.IgnorePureNumbersAndSymbols;
                    _settings.UpscaleForOcr = loaded.UpscaleForOcr;
                    _settings.ShowStatusCornerBadge = loaded.ShowStatusCornerBadge;
                    _settings.ShowDetectionDebugBoxes = loaded.ShowDetectionDebugBoxes;
                    if ( !string.IsNullOrWhiteSpace(loaded.CustomGlossaryText) )
                        _settings.CustomGlossaryText = loaded.CustomGlossaryText;
                }
            }
        }
        catch { }

        _translationService.UpdateGlossary(_settings.CustomGlossaryText);
        _ocrService.EnsureEngine(_settings.SourceLanguage);
    }

    private void ApplySettingsToUi()
    {
        EngineModeComboBox.SelectedIndex = _settings.EngineMode switch
        {
            TranslationEngineMode.GeminiVisionDirect => 0,
            TranslationEngineMode.GeminiAiWithFallback => 1,
            _ => 2
        };
        GeminiApiKeyTextBox.Text = _settings.GeminiApiKey;
        GeminiModelComboBox.SelectedIndex = _settings.GeminiModel switch
        {
            "gemini-2.0-flash" => 1,
            "gemini-3.5-flash-lite" => 2,
            _ => 0
        };
        SourceLangComboBox.SelectedIndex = _settings.SourceLanguage.StartsWith("ja", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        BgStyleComboBox.SelectedIndex = (int)_settings.BackgroundStyle;
        OpacitySlider.Value = _settings.BackgroundOpacity;
        OpacityValueText.Text = $"{(int)Math.Round(_settings.BackgroundOpacity * 100)}%";

        TopMarginSlider.Value = _settings.IgnoreTopMarginPx;
        TopMarginValueText.Text = $"{_settings.IgnoreTopMarginPx}px";

        FontScaleSlider.Value = _settings.FontScale;
        FontScaleValueText.Text = $"{(int)Math.Round(_settings.FontScale * 100)}%";

        ScanIntervalSlider.Value = _settings.ScanIntervalMs;
        ScanIntervalValueText.Text = $"{_settings.ScanIntervalMs / 1000.0:F2}s";

        SmartMergeCheckBox.IsChecked = _settings.SmartMergeLines;
        SafeMarginsCheckBox.IsChecked = _settings.EnableSafeMargins;
        IgnoreNumbersCheckBox.IsChecked = _settings.IgnorePureNumbersAndSymbols;
        UpscaleOcrCheckBox.IsChecked = _settings.UpscaleForOcr;
        ShowCornerBadgeCheckBox.IsChecked = _settings.ShowStatusCornerBadge;
        ShowDebugBoxesCheckBox.IsChecked = _settings.ShowDetectionDebugBoxes;
        GlossaryTextBox.Text = _settings.CustomGlossaryText;
    }

    private void SaveSettingsToDisk()
    {
        try
        {
            string json = JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_settingsFilePath, json);
        }
        catch { }
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        _scanTimer?.Stop();
        _boundsTrackTimer?.Stop();
        _windowPickerTimer?.Stop();

        if ( _mainHwnd != IntPtr.Zero )
        {
            NativeWin32.UnregisterHotKey(_mainHwnd, HOTKEY_ID_TOGGLE);
            NativeWin32.UnregisterHotKey(_mainHwnd, HOTKEY_ID_PEEK);
            NativeWin32.UnregisterHotKey(_mainHwnd, HOTKEY_ID_RESCAN);
        }

        _overlayWindow?.Close();
        _demoGameWindow?.Close();
        SaveSettingsToDisk();
    }
}
