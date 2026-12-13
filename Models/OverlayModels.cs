using System.Drawing;
using System.Text.RegularExpressions;

namespace ThaiWindowTranslator.Models;

public enum TranslationEngineMode
{
    GeminiVisionDirect = 0,
    GeminiAiWithFallback = 1,
    GoogleFree = 2
}

public enum OverlayBackgroundStyle
{
    AutoChameleon = 0,
    DarkGlassHud = 1,
    OutlineSubtitleOnly = 2
}

public class WindowInfo
{
    public IntPtr Hwnd { get; set; }
    public string Title { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public Rectangle Bounds { get; set; }

    public string DisplayName => string.IsNullOrWhiteSpace(ProcessName)
        ? Title
        : $"[{ProcessName}] {Title}";

    public override string ToString() => DisplayName;
}

public class RawOcrWord
{
    public string Text { get; set; } = string.Empty;
    public RectangleF Bounds { get; set; }
}

public class RawOcrLine
{
    public string Text { get; set; } = string.Empty;
    public RectangleF Bounds { get; set; }
    public List<RawOcrWord> Words { get; set; } = new();
    public float AverageWordHeight => Words.Count > 0 ? Words.Average(w => w.Bounds.Height) : Bounds.Height;
}

public class MergedTextBlock
{
    private static readonly Regex ThaiCharRegex = new(@"[\u0E00-\u0E7F]", RegexOptions.Compiled);

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string RawOcrText { get; set; } = string.Empty;
    public string OriginalText { get; set; } = string.Empty;
    public string NormalizedKey { get; set; } = string.Empty;
    public string TranslatedText { get; set; } = string.Empty;
    public RectangleF Bounds { get; set; }
    public RectangleF SmoothedBounds { get; set; }
    public int LineCount { get; set; } = 1;
    public float AverageLineHeight { get; set; } = 16f;
    public Color SampledBgColor { get; set; } = Color.FromArgb(250, 248, 250, 252);
    public Color SampledFgColor { get; set; } = Color.FromArgb(255, 15, 23, 42);
    public byte[]? CropJpegBytes { get; set; }
    public string VisualHash { get; set; } = string.Empty;
    public int CropId { get; set; } = 0;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
    public int MissedFrames { get; set; } = 0;

    /// <summary>
    /// Only returns true if TranslatedText is non-empty AND actually contains Thai characters
    /// (prevents raw untranslated English OCR text from being rendered on the overlay).
    /// </summary>
    public bool IsTranslated =>
        !string.IsNullOrWhiteSpace(TranslatedText) &&
        ThaiCharRegex.IsMatch(TranslatedText);
}

public class DebugDetectionBox
{
    public RectangleF Bounds { get; set; }
    public bool Accepted { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public class TranslatorSettings
{
    public TranslationEngineMode EngineMode { get; set; } = TranslationEngineMode.GeminiVisionDirect;
    public string GeminiApiKey { get; set; } = string.Empty;
    public string GeminiModel { get; set; } = "gemini-2.5-flash";
    public string SourceLanguage { get; set; } = "en-US";
    public int ScanIntervalMs { get; set; } = 650;
    public OverlayBackgroundStyle BackgroundStyle { get; set; } = OverlayBackgroundStyle.AutoChameleon;
    public double BackgroundOpacity { get; set; } = 0.98;
    public double FontScale { get; set; } = 1.0;
    public bool SmartMergeLines { get; set; } = true;
    public bool IgnorePureNumbersAndSymbols { get; set; } = true;
    public bool UpscaleForOcr { get; set; } = true;
    public bool ShowStatusCornerBadge { get; set; } = true;
    public bool ShowDetectionDebugBoxes { get; set; } = false;
    public bool EnableSafeMargins { get; set; } = true;
    public int IgnoreTopMarginPx { get; set; } = 125;
    public int IgnoreBottomMarginPx { get; set; } = 48;
    public string CustomGlossaryText { get; set; } = "Quest=เควสต์\nInventory=กระเป๋าไอเทม\nSkill=สกิล\nDesire Sensor=เซนเซอร์ตรวจจับความเกลือ";
}
