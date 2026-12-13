using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using ThaiWindowTranslator.Models;
using ThaiWindowTranslator.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;

namespace ThaiWindowTranslator;

public partial class OverlayWindow : Window
{
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    private static readonly FontFamily ThaiOverlayFont = new("Leelawadee UI, Sarabun, Tahoma, Segoe UI");
    private static readonly Typeface ThaiOverlayTypeface = new(ThaiOverlayFont, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private readonly Dictionary<string, Border> _renderedElements = new();
    private readonly List<UIElement> _debugElements = new();
    private IntPtr _hwnd = IntPtr.Zero;
    private System.Drawing.Rectangle _lastPhysicalBounds = System.Drawing.Rectangle.Empty;

    public bool IsExcludedFromCapture { get; private set; }
    public IntPtr OverlayHwnd => _hwnd;
    public int LastRenderedBlockCount { get; private set; }

    public OverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeWin32.ConfigureOverlayWindow(_hwnd, out bool excluded);
        IsExcludedFromCapture = excluded;
    }

    public void EnsureTopmost()
    {
        if ( _hwnd == IntPtr.Zero )
            _hwnd = new WindowInteropHelper(this).Handle;

        if ( _hwnd != IntPtr.Zero )
        {
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    public void SyncBoundsToTarget(System.Drawing.Rectangle physicalBounds)
    {
        if ( _hwnd == IntPtr.Zero )
            _hwnd = new WindowInteropHelper(this).Handle;

        if ( _hwnd != IntPtr.Zero && physicalBounds.Width > 0 && physicalBounds.Height > 0 )
        {
            _lastPhysicalBounds = physicalBounds;
            SetWindowPos(
                _hwnd,
                HWND_TOPMOST,
                physicalBounds.Left,
                physicalBounds.Top,
                physicalBounds.Width,
                physicalBounds.Height,
                SWP_NOACTIVATE);
        }
    }

    public void SetBadgeState(bool visible, string statusText, bool isPaused = false)
    {
        bool tooSmallForBadge = _lastPhysicalBounds.Width > 0 && _lastPhysicalBounds.Height > 0 &&
                                (_lastPhysicalBounds.Width < 460 || _lastPhysicalBounds.Height < 95);
        StatusBadge.Visibility = (visible && !tooSmallForBadge) ? Visibility.Visible : Visibility.Collapsed;
        StatusBadgeText.Text = statusText;
        StatusDot.Fill = isPaused
            ? new SolidColorBrush(Color.FromRgb(250, 204, 21))
            : new SolidColorBrush(Color.FromRgb(34, 197, 94));
    }

    public void ClearAllOverlayBlocks()
    {
        OverlayCanvas.Children.Clear();
        _renderedElements.Clear();
        _debugElements.Clear();
        LastRenderedBlockCount = 0;
    }

    public void ClearDebugBoxes()
    {
        Dispatcher.Invoke(() =>
        {
            foreach ( var elem in _debugElements )
            {
                OverlayCanvas.Children.Remove(elem);
            }
            _debugElements.Clear();
        });
    }

    /// <summary>
    /// Visual Debug Mode: Renders semi-transparent debug boxes on OverlayCanvas
    /// - Green (#22C55E) = Accepted speech balloons
    /// - Red (#EF4444) = Rejected candidate regions with failure reason text
    /// </summary>
    public void RenderDebugBoxes(List<DebugDetectionBox> debugBoxes)
    {
        Dispatcher.Invoke(() =>
        {
            foreach ( var elem in _debugElements )
            {
                OverlayCanvas.Children.Remove(elem);
            }
            _debugElements.Clear();

            if ( debugBoxes == null || debugBoxes.Count == 0 )
                return;

            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            if ( PresentationSource.FromVisual(this) is HwndSource src && src.CompositionTarget != null )
            {
                var m = src.CompositionTarget.TransformToDevice;
                if ( m.M11 > 0 ) scaleX = m.M11;
                if ( m.M22 > 0 ) scaleY = m.M22;
            }

            double invDpiX = 1.0 / scaleX;
            double invDpiY = 1.0 / scaleY;

            foreach ( var db in debugBoxes )
            {
                double left = db.Bounds.Left * invDpiX;
                double top = db.Bounds.Top * invDpiY;
                double w = db.Bounds.Width * invDpiX;
                double h = db.Bounds.Height * invDpiY;

                var stroke = db.Accepted
                    ? new SolidColorBrush(Color.FromArgb(220, 34, 197, 94))
                    : new SolidColorBrush(Color.FromArgb(220, 239, 68, 68));

                var fill = db.Accepted
                    ? new SolidColorBrush(Color.FromArgb(32, 34, 197, 94))
                    : new SolidColorBrush(Color.FromArgb(32, 239, 68, 68));

                var border = new Border
                {
                    Width = w,
                    Height = h,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(2),
                    Background = fill,
                    IsHitTestVisible = false
                };

                if ( !db.Accepted && !string.IsNullOrEmpty(db.Reason) )
                {
                    var tag = new TextBlock
                    {
                        Text = db.Reason,
                        FontSize = 9.5,
                        Foreground = Brushes.White,
                        Background = new SolidColorBrush(Color.FromArgb(200, 239, 68, 68)),
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top,
                        Padding = new Thickness(2, 1, 2, 1)
                    };
                    border.Child = tag;
                }

                Canvas.SetLeft(border, left);
                Canvas.SetTop(border, top);
                OverlayCanvas.Children.Add(border);
                _debugElements.Add(border);
            }
        }, System.Windows.Threading.DispatcherPriority.Render);
    }

    private sealed class PreparedBlockLayout
    {
        public string Id = "";
        public double X;
        public double Y;
        public double Width;
        public double Height;
        public double FontSize;
        public double LineHeight;
        public string Text = "";
        public Brush BgBrush = Brushes.Transparent;
        public Brush BorderBrush = Brushes.Transparent;
        public Brush FgBrush = Brushes.White;
        public bool CenterAlign;
    }

    public int RenderBlocksDifferential(
        List<MergedTextBlock> blocks,
        TranslatorSettings settings,
        bool peekOriginalHold,
        bool isCustomSubRegion = false)
    {
        if ( peekOriginalHold )
        {
            OverlayCanvas.Visibility = Visibility.Hidden;
            return 0;
        }

        if ( OverlayCanvas.Visibility != Visibility.Visible )
            OverlayCanvas.Visibility = Visibility.Visible;

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        if ( PresentationSource.FromVisual(this) is HwndSource src && src.CompositionTarget != null )
        {
            var m = src.CompositionTarget.TransformToDevice;
            if ( m.M11 > 0 ) scaleX = m.M11;
            if ( m.M22 > 0 ) scaleY = m.M22;
        }
        else if ( _hwnd != IntPtr.Zero )
        {
            uint winDpi = NativeWin32.GetDpiForWindow(_hwnd);
            if ( winDpi >= 72 )
            {
                scaleX = winDpi / 96.0;
                scaleY = winDpi / 96.0;
            }
        }

        double invDpiX = 1.0 / scaleX;
        double invDpiY = 1.0 / scaleY;
        double pixelsPerDip = scaleX;

        // Compute overlay dimensions in DIPs (prefer exact synced physical bounds to avoid stale layout dimensions)
        double maxWinW = _lastPhysicalBounds.Width > 50
            ? _lastPhysicalBounds.Width * invDpiX
            : (ActualWidth > 50 ? ActualWidth : SystemParameters.PrimaryScreenWidth);
        double maxWinH = _lastPhysicalBounds.Height > 50
            ? _lastPhysicalBounds.Height * invDpiY
            : (ActualHeight > 50 ? ActualHeight : SystemParameters.PrimaryScreenHeight);

        // Anti-whiteout area cap:
        // - In Custom Sub-Region mode, the user explicitly drew the region around the dialogue/subtitle box,
        //   so the text block legitimately occupies 30%-100% of the sub-region — never drop it for exceeding 25%!
        // - In Full Window Vision mode (manga flood-fill), keep strict 25% area cap to prevent full-page whiteouts.
        // - In Full Window OCR mode (Visual Novels / RPGs / apps), allow up to 50% so wide dialogue boxes render cleanly.
        double areaLimitFraction = isCustomSubRegion
            ? 1.05
            : (settings.EngineMode == TranslationEngineMode.GeminiVisionDirect ? 0.25 : 0.50);
        double maxBubbleAreaDip = (maxWinW * maxWinH) * areaLimitFraction;

        // Step 1: Pre-calculate all layouts, font auto-fit, and styles in memory BEFORE touching UI visual tree
        var prepared = new List<PreparedBlockLayout>(blocks.Count);
        foreach ( var block in blocks )
        {
            if ( !block.IsTranslated || string.IsNullOrWhiteSpace(block.TranslatedText) ||
                 string.Equals(block.TranslatedText.Trim(), "[NONE]", StringComparison.OrdinalIgnoreCase) ||
                 block.TranslatedText.Contains("[NONE]", StringComparison.OrdinalIgnoreCase) )
                continue;

            double x = Math.Max(0.0, block.SmoothedBounds.X * invDpiX);
            double y = Math.Max(0.0, block.SmoothedBounds.Y * invDpiY);
            double w = Math.Min(maxWinW - x, block.SmoothedBounds.Width * invDpiX);
            double h = Math.Min(maxWinH - y, block.SmoothedBounds.Height * invDpiY);

            if ( w <= 4.0 || h <= 4.0 )
                continue;

            // Discard anomalous oversized boxes in Full Window mode (disabled in Custom Sub-Region mode)
            if ( !isCustomSubRegion && (w * h > maxBubbleAreaDip) )
                continue;

            string segmentedText = ThaiWordSegmenter.InsertZeroWidthSpaces(block.TranslatedText);

            double idealFontSize = ComputeAutoFitThaiFontSize(
                segmentedText,
                w,
                h,
                block.AverageLineHeight * invDpiY,
                settings.FontScale,
                pixelsPerDip);

            var (bgBrush, borderBrush, fgBrush) = BuildBrushesForBlock(block, settings);

            prepared.Add(new PreparedBlockLayout
            {
                Id = block.Id,
                X = x,
                Y = y,
                Width = w,
                Height = h,
                FontSize = idealFontSize,
                LineHeight = Math.Max(idealFontSize * 1.22, 12.0),
                Text = segmentedText,
                BgBrush = bgBrush,
                BorderBrush = borderBrush,
                FgBrush = fgBrush,
                CenterAlign = true // Requirement 3: Always center in speech balloon
            });
        }

        // Step 1.5: Resolve vertical overlaps between adjacent stacked speech bubbles (Double Bubbles)
        // by clamping their touching boundary to their shared midpoint so neither box blocks the other.
        ResolveVerticalOverlaps(prepared);

        // Step 2: Atomic UI Update pass (renders all layout boxes simultaneously in a single frame)
        void ApplyVisualUpdate()
        {
            var activeIds = new HashSet<string>(prepared.Count);
            const double padH = 6.0;
            const double padV = 4.0;

            foreach ( var item in prepared )
            {
                activeIds.Add(item.Id);
                double cornerRadius = Math.Min(18.0, item.Height * 0.5);
                double tbWidth = Math.Max(10.0, item.Width - (padH * 2.0));

                if ( _renderedElements.TryGetValue(item.Id, out Border? existingBorder) )
                {
                    Canvas.SetLeft(existingBorder, item.X);
                    Canvas.SetTop(existingBorder, item.Y);
                    existingBorder.Width = item.Width;
                    existingBorder.Height = item.Height;
                    existingBorder.MaxWidth = item.Width;
                    existingBorder.MaxHeight = item.Height;
                    existingBorder.CornerRadius = new CornerRadius(cornerRadius);
                    existingBorder.Padding = new Thickness(padH, padV, padH, padV);
                    existingBorder.Background = item.BgBrush;
                    existingBorder.BorderBrush = item.BorderBrush;

                    TextBlock? tb = null;
                    if ( existingBorder.Child is TextBlock directTb )
                    {
                        tb = directTb;
                    }
                    else if ( existingBorder.Child is Viewbox vb && vb.Child is TextBlock vbTb )
                    {
                        tb = vbTb;
                        existingBorder.Child = tb; // Requirement 1a: Strip Viewbox completely!
                    }
                    else
                    {
                        tb = new TextBlock
                        {
                            FontFamily = ThaiOverlayFont,
                            FontWeight = FontWeights.SemiBold,
                            LineStackingStrategy = LineStackingStrategy.BlockLineHeight
                        };
                        existingBorder.Child = tb;
                    }

                    // Requirement 1b & 3: Strict Multiline Wrapping and Center Alignment
                    tb.Text = item.Text;
                    tb.FontSize = item.FontSize;
                    tb.LineHeight = item.LineHeight;
                    tb.Foreground = item.FgBrush;
                    tb.Width = tbWidth;
                    tb.MaxWidth = tbWidth;
                    tb.TextWrapping = TextWrapping.Wrap;
                    tb.TextAlignment = TextAlignment.Center;
                    tb.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
                    tb.VerticalAlignment = VerticalAlignment.Center;
                }
                else
                {
                    // Requirement 1b & 3: Direct TextBlock with locked Width, wrapping, and center alignment (NO Viewbox)
                    var tb = new TextBlock
                    {
                        Text = item.Text,
                        FontFamily = ThaiOverlayFont,
                        FontSize = item.FontSize,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = item.FgBrush,
                        Width = tbWidth,
                        MaxWidth = tbWidth,
                        TextWrapping = TextWrapping.Wrap,
                        TextAlignment = TextAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                        LineHeight = item.LineHeight,
                        Effect = settings.BackgroundStyle == OverlayBackgroundStyle.OutlineSubtitleOnly
                            ? new DropShadowEffect
                            {
                                Color = Colors.Black,
                                BlurRadius = 6,
                                ShadowDepth = 1.5,
                                Opacity = 0.95
                            }
                            : null
                    };

                    var border = new Border
                    {
                        Width = item.Width,
                        Height = item.Height,
                        MaxWidth = item.Width,
                        MaxHeight = item.Height,
                        Background = item.BgBrush,
                        BorderBrush = item.BorderBrush,
                        BorderThickness = settings.BackgroundStyle == OverlayBackgroundStyle.OutlineSubtitleOnly
                            ? new Thickness(0)
                            : new Thickness(1),
                        CornerRadius = new CornerRadius(cornerRadius),
                        Padding = new Thickness(padH, padV, padH, padV),
                        Child = tb, // Requirement 1a: Direct TextBlock child (NO Viewbox!)
                        IsHitTestVisible = false,
                        ClipToBounds = true
                    };

                    Canvas.SetLeft(border, item.X);
                    Canvas.SetTop(border, item.Y);

                    OverlayCanvas.Children.Add(border);
                    _renderedElements[item.Id] = border;
                }
            }

            var toRemove = _renderedElements.Keys.Where(k => !activeIds.Contains(k)).ToList();
            foreach ( var staleKey in toRemove )
            {
                if ( _renderedElements.TryGetValue(staleKey, out Border? b) )
                {
                    OverlayCanvas.Children.Remove(b);
                    _renderedElements.Remove(staleKey);
                }
            }

            LastRenderedBlockCount = prepared.Count;
            if ( prepared.Count > 0 )
            {
                EnsureTopmost();
            }
        }

        if ( Dispatcher.CheckAccess() )
        {
            ApplyVisualUpdate();
        }
        else
        {
            Dispatcher.Invoke(ApplyVisualUpdate, System.Windows.Threading.DispatcherPriority.Render);
        }

        return prepared.Count;
    }

    /// <summary>
    /// Binary Search Optimal Font-Fitting Calculator (User Requirement 2):
    /// Calculates the largest readable font size that fits inside the balloon (Maximize Fill):
    /// - Bounds: MinFontSize = 10pt (strictly never below 10pt) and MaxFontSize = 26pt
    /// - Uses Binary Search to test FormattedText with MaxTextWidth = BubbleWidth - Padding
    /// - Pushes short dialogue (1-2 lines) up to 18-24pt to maximize readability and fill the balloon
    /// - For longer dialogue, scales down smoothly but never drops below 10pt!
    /// </summary>
    public static double ComputeAutoFitThaiFontSize(
        string thaiText,
        double boxWidthDip,
        double boxHeightDip,
        double avgLineHeightDip,
        double userFontScale,
        double pixelsPerDip)
    {
        if ( string.IsNullOrWhiteSpace(thaiText) )
            return 16.0;

        // Ensure Thai word boundaries (Zero-Width Space) exist so WPF wraps lines properly
        if ( !thaiText.Contains('\u200B') )
        {
            thaiText = ThaiWordSegmenter.InsertZeroWidthSpaces(thaiText);
        }

        // Horizontal padding: 6px * 2 = 12px; Vertical padding: 4px * 2 = 8px
        const double padH = 12.0;
        const double padV = 8.0;
        double usableW = Math.Max(10.0, boxWidthDip - padH);
        double usableH = Math.Max(10.0, boxHeightDip - padV);

        const double minFontSize = 10.0; // Strictly never below 10pt per user rule
        const double maxFontSize = 26.0; // Maximum font size for short text / big balloons

        double low = minFontSize;
        double high = maxFontSize;
        double bestFit = minFontSize;

        // Binary Search for largest FontSize where formattedText.Height <= usableH
        // 0.5pt precision gives ~5-6 iterations maximum (< 0.1ms latency)
        while ( high - low >= 0.5 )
        {
            double mid = Math.Round((low + high) * 0.5 * 2.0) / 2.0;

            var ft = new FormattedText(
                thaiText,
                CultureInfo.CurrentCulture,
                System.Windows.FlowDirection.LeftToRight,
                ThaiOverlayTypeface,
                mid,
                Brushes.White,
                pixelsPerDip)
            {
                MaxTextWidth = usableW,
                LineHeight = Math.Max(mid * 1.22, 12.0)
            };

            if ( ft.Height <= usableH )
            {
                bestFit = mid;
                low = mid + 0.5; // Try larger font to maximize balloon fill!
            }
            else
            {
                high = mid - 0.5; // Height overflowed, step down
            }
        }

        double scaled = bestFit * Math.Clamp(userFontScale, 0.70, 1.50);
        return Math.Clamp(scaled, minFontSize, maxFontSize);
    }

    /// <summary>
    /// User Requirement 2: Measures and reduces TextBlock FontSize in a loop until it fits inside the container without overflowing,
    /// never dropping below 10pt.
    /// </summary>
    public static double ShrinkFontSizeToFit(TextBlock tb, double maxW, double maxH, double startFontSize = 26.0, double minFontSize = 10.0)
    {
        double current = startFontSize;
        while ( current >= minFontSize )
        {
            tb.FontSize = current;
            tb.Measure(new System.Windows.Size(maxW, double.PositiveInfinity));
            if ( tb.DesiredSize.Width <= maxW && tb.DesiredSize.Height <= maxH )
            {
                return current;
            }
            current -= 0.5;
        }
        return minFontSize;
    }

    private static (Brush bg, Brush border, Brush fg) BuildBrushesForBlock(MergedTextBlock block, TranslatorSettings settings)
    {
        // High opacity (0.95 - 1.0) so original English letters never bleed through!
        byte alpha = (byte)Math.Clamp((int)Math.Round(settings.BackgroundOpacity * 255), 220, 255);

        switch ( settings.BackgroundStyle )
        {
            case OverlayBackgroundStyle.OutlineSubtitleOnly:
            {
                var fg = new SolidColorBrush(Color.FromRgb(255, 251, 235));
                fg.Freeze();
                return (Brushes.Transparent, Brushes.Transparent, fg);
            }

            case OverlayBackgroundStyle.DarkGlassHud:
            {
                var bg = new SolidColorBrush(Color.FromArgb(alpha, 15, 23, 42));
                var border = new SolidColorBrush(Color.FromArgb(140, 56, 189, 248));
                var fg = new SolidColorBrush(Color.FromRgb(248, 250, 252));
                bg.Freeze();
                border.Freeze();
                fg.Freeze();
                return (bg, border, fg);
            }

            case OverlayBackgroundStyle.AutoChameleon:
            default:
            {
                var sBg = block.SampledBgColor;
                var sFg = block.SampledFgColor;

                // For light backgrounds (like white comic speech balloons), use 252-255 alpha so ink underneath is 100% covered!
                bool isLightBg = (0.299 * sBg.R + 0.587 * sBg.G + 0.114 * sBg.B) >= 165;
                byte effectiveAlpha = isLightBg ? (byte)Math.Max((int)alpha, 252) : alpha;

                var bgColor = Color.FromArgb(effectiveAlpha, sBg.R, sBg.G, sBg.B);

                byte borderR = (byte)Math.Clamp(sBg.R + (isLightBg ? -22 : 28), 0, 255);
                byte borderG = (byte)Math.Clamp(sBg.G + (isLightBg ? -22 : 28), 0, 255);
                byte borderB = (byte)Math.Clamp(sBg.B + (isLightBg ? -22 : 35), 0, 255);

                var bg = new SolidColorBrush(bgColor);
                var border = new SolidColorBrush(Color.FromArgb(110, borderR, borderG, borderB));
                var fg = new SolidColorBrush(Color.FromRgb(sFg.R, sFg.G, sFg.B));
                bg.Freeze();
                border.Freeze();
                fg.Freeze();
                return (bg, border, fg);
            }
        }
    }

    /// <summary>
    /// Resolves vertical overlaps between stacked speech balloons (Double Bubbles).
    /// Enforces User Rule 3:
    /// - Cancels clamping if height is reduced below 60% of original height (never slices thin).
    /// - If vertical overlap >= 30%, retains full height instead of slicing.
    /// - Enforces Min Box Height >= 45px.
    /// </summary>
    private static void ResolveVerticalOverlaps(List<PreparedBlockLayout> items)
    {
        if ( items.Count <= 1 ) return;

        items.Sort((a, b) => a.Y.CompareTo(b.Y));

        for ( int i = 0; i < items.Count; i++ )
        {
            for ( int j = i + 1; j < items.Count; j++ )
            {
                var upper = items[i];
                var lower = items[j];

                double upperBottom = upper.Y + upper.Height;
                double lowerTop = lower.Y;

                // If upper box extends into lower box vertically
                if ( upperBottom > lowerTop + 1.0 )
                {
                    // Check if they also overlap horizontally
                    double hOverlap = Math.Min(upper.X + upper.Width, lower.X + lower.Width) -
                                      Math.Max(upper.X, lower.X);
                    double minW = Math.Min(upper.Width, lower.Width);

                    if ( hOverlap >= minW * 0.15 )
                    {
                        double vOverlap = upperBottom - lowerTop;
                        double minH = Math.Min(upper.Height, lower.Height);

                        // User Rule 3: If vertical overlap >= 30%, do not slice (retain full height)
                        if ( vOverlap >= minH * 0.30 )
                        {
                            continue;
                        }

                        // Midpoint between upper box bottom and lower box top
                        double midY = (upperBottom + lowerTop) * 0.5;
                        double origUpperH = upper.Height;
                        double origLowerH = lower.Height;
                        double newUpperH = midY - upper.Y;
                        double lowerBottom = lower.Y + lower.Height;
                        double newLowerH = lowerBottom - midY;

                        // User Rule 3: Cancel clamping if height reduced below 60% of original,
                        // or if resulting height is less than Min Height (45px)
                        if ( newUpperH < origUpperH * 0.60 || newLowerH < origLowerH * 0.60 ||
                             newUpperH < 45.0 || newLowerH < 45.0 )
                        {
                            continue; // Retain original full height!
                        }

                        upper.Height = Math.Max(45.0, newUpperH);
                        lower.Y = midY;
                        lower.Height = Math.Max(45.0, newLowerH);
                    }
                }
            }
        }
    }
}
