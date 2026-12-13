using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using ThaiWindowTranslator.Models;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace ThaiWindowTranslator.Services;

public class OcrEngineService
{
    private const int WhitePaddingPx = 32;

    private OcrEngine? _ocrEngine;
    private string _currentLangTag = string.Empty;

    public OcrEngineService(string languageTag = "en-US")
    {
        EnsureEngine(languageTag);
    }

    public void EnsureEngine(string languageTag)
    {
        if ( _ocrEngine != null && string.Equals(_currentLangTag, languageTag, StringComparison.OrdinalIgnoreCase) )
            return;

        try
        {
            var lang = new Language(languageTag);
            if ( OcrEngine.IsLanguageSupported(lang) )
            {
                _ocrEngine = OcrEngine.TryCreateFromLanguage(lang);
                _currentLangTag = languageTag;
                return;
            }
        }
        catch { }

        try
        {
            var enLang = new Language("en-US");
            if ( OcrEngine.IsLanguageSupported(enLang) )
            {
                _ocrEngine = OcrEngine.TryCreateFromLanguage(enLang);
                _currentLangTag = "en-US";
                return;
            }
        }
        catch { }

        _ocrEngine = OcrEngine.TryCreateFromUserProfileLanguages();
        _currentLangTag = _ocrEngine?.RecognizerLanguage.LanguageTag ?? "en-US";
    }

    public async Task<List<RawOcrLine>> RecognizeLinesAsync(Bitmap sourceBitmap, bool upscaleAndPreprocess = true)
    {
        var results = new List<RawOcrLine>();
        if ( _ocrEngine == null )
            EnsureEngine("en-US");
        if ( _ocrEngine == null )
            return results;

        float scale = 1.0f;
        int pad = upscaleAndPreprocess ? WhitePaddingPx : 0;
        Bitmap? preprocessedBitmap = null;

        try
        {
            int maxDim = Math.Min(4000, (int)OcrEngine.MaxImageDimension) - (pad * 2);

            if ( upscaleAndPreprocess )
            {
                // a) Upscale by 3.0x using HighQualityBicubic for small whisper fonts and thin comic strokes
                float maxAllowedScale = Math.Min(
                    (float)maxDim / Math.Max(1, sourceBitmap.Width),
                    (float)maxDim / Math.Max(1, sourceBitmap.Height));

                scale = Math.Clamp(Math.Min(3.0f, maxAllowedScale), 1.0f, 3.0f);
            }

            int scaledW = (int)Math.Round(sourceBitmap.Width * scale);
            int scaledH = (int)Math.Round(sourceBitmap.Height * scale);
            int totalW = scaledW + (pad * 2);
            int totalH = scaledH + (pad * 2);

            preprocessedBitmap = new Bitmap(totalW, totalH, PixelFormat.Format32bppArgb);
            using ( var g = Graphics.FromImage(preprocessedBitmap) )
            {
                // b) Fill 32px White Padding around all 4 sides so edge characters are never clipped by Windows OCR
                g.Clear(Color.White);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.DrawImage(sourceBitmap, new Rectangle(pad, pad, scaledW, scaledH));
            }

            if ( upscaleAndPreprocess )
            {
                // c) Convert to smooth 8-bit Grayscale preserving anti-aliasing
                ConvertToSmooth8BitGrayscaleInPlace(preprocessedBitmap);

                // d) Apply Unsharp Mask (Laplacian Edge-Sharpening) to clarify small whisper text & punctuation curves
                ApplyUnsharpMaskGrayscaleInPlace(preprocessedBitmap, 0.65f);
            }

            using SoftwareBitmap softwareBitmap = ConvertGdiBitmapToSoftwareBitmap(preprocessedBitmap);
            OcrResult ocrResult = await _ocrEngine.RecognizeAsync(softwareBitmap);
            if ( ocrResult?.Lines == null )
                return results;

            float invScale = 1.0f / scale;
            int srcW = sourceBitmap.Width;
            int srcH = sourceBitmap.Height;

            foreach ( var line in ocrResult.Lines )
            {
                if ( line.Words == null || line.Words.Count == 0 )
                    continue;

                var rawWords = new List<RawOcrWord>(line.Words.Count);
                foreach ( var w in line.Words )
                {
                    string wordText = (w.Text ?? string.Empty).Trim();
                    if ( string.IsNullOrEmpty(wordText) )
                        continue;

                    // Subtract the 20px white padding offset first, then divide by the upscale factor
                    float realX = Math.Clamp(((float)w.BoundingRect.X - pad) * invScale, 0f, srcW);
                    float realY = Math.Clamp(((float)w.BoundingRect.Y - pad) * invScale, 0f, srcH);
                    float realW = Math.Clamp((float)w.BoundingRect.Width * invScale, 1f, srcW - realX);
                    float realH = Math.Clamp((float)w.BoundingRect.Height * invScale, 1f, srcH - realY);

                    rawWords.Add(new RawOcrWord
                    {
                        Text = wordText,
                        Bounds = new RectangleF(realX, realY, realW, realH)
                    });
                }

                if ( rawWords.Count == 0 )
                    continue;

                var splitSegments = SplitHorizontallyDistantWords(rawWords);
                results.AddRange(splitSegments);
            }
        }
        catch ( Exception ex )
        {
            App.Log($"OCR Error: {ex.Message}");
        }
        finally
        {
            preprocessedBitmap?.Dispose();
        }

        return results;
    }

    /// <summary>
    /// Converts the bitmap to standard 8-bit grayscale in-place while preserving 100% of smooth
    /// anti-aliasing gradients that Windows.Media.Ocr uses to distinguish character strokes (e.g. 'f' vs 'q').
    /// </summary>
    private static unsafe void ConvertToSmooth8BitGrayscaleInPlace(Bitmap bmp)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            byte* scan0 = (byte*)data.Scan0;
            int stride = data.Stride;
            int w = bmp.Width;
            int h = bmp.Height;

            for ( int y = 0; y < h; y++ )
            {
                byte* row = scan0 + (y * stride);
                for ( int x = 0; x < w; x++ )
                {
                    int idx = x * 4;
                    int b = row[idx];
                    int g = row[idx + 1];
                    int r = row[idx + 2];

                    byte luma = (byte)((77 * r + 150 * g + 29 * b) >> 8);

                    row[idx] = luma;
                    row[idx + 1] = luma;
                    row[idx + 2] = luma;
                    row[idx + 3] = 255;
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    /// <summary>
    /// Applies an Unsharp Mask / Laplacian Edge-Sharpening filter on 32bpp grayscale bitmap in-place.
    /// Boosts micro-contrast on small whisper text (8-14px) and faint italic strokes
    /// so Windows.Media.Ocr recognizes small dialogue characters with razor-sharp fidelity.
    /// </summary>
    private static unsafe void ApplyUnsharpMaskGrayscaleInPlace(Bitmap bmp, float amount = 0.65f)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        if ( w < 3 || h < 3 ) return;

        var rect = new Rectangle(0, 0, w, h);
        BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            byte* scan0 = (byte*)data.Scan0;
            int stride = data.Stride;

            // Copy original luma channel to temporary buffer for 3x3 convolution
            byte[] orig = new byte[w * h];
            for ( int y = 0; y < h; y++ )
            {
                byte* row = scan0 + (y * stride);
                int yOffset = y * w;
                for ( int x = 0; x < w; x++ )
                {
                    orig[yOffset + x] = row[x * 4];
                }
            }

            int intAmount = (int)(amount * 256);

            for ( int y = 1; y < h - 1; y++ )
            {
                byte* row = scan0 + (y * stride);
                int yOffset = y * w;

                for ( int x = 1; x < w - 1; x++ )
                {
                    int center = orig[yOffset + x];
                    int up = orig[yOffset - w + x];
                    int down = orig[yOffset + w + x];
                    int left = orig[yOffset + x - 1];
                    int right = orig[yOffset + x + 1];

                    int laplacian = (center * 4) - (up + down + left + right);
                    int sharp = center + ((laplacian * intAmount) >> 8);
                    byte result = (byte)Math.Clamp(sharp, 0, 255);

                    int idx = x * 4;
                    row[idx] = result;
                    row[idx + 1] = result;
                    row[idx + 2] = result;
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private static SoftwareBitmap ConvertGdiBitmapToSoftwareBitmap(Bitmap bmp)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        var rect = new Rectangle(0, 0, w, h);
        BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int byteCount = w * h * 4;
            byte[] rawBytes = new byte[byteCount];

            if ( data.Stride == w * 4 )
            {
                Marshal.Copy(data.Scan0, rawBytes, 0, byteCount);
            }
            else
            {
                for ( int y = 0; y < h; y++ )
                {
                    IntPtr rowPtr = IntPtr.Add(data.Scan0, y * data.Stride);
                    Marshal.Copy(rowPtr, rawBytes, y * w * 4, w * 4);
                }
            }

            var ibuffer = rawBytes.AsBuffer();
            return SoftwareBitmap.CreateCopyFromBuffer(ibuffer, BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Ignore);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private static List<RawOcrLine> SplitHorizontallyDistantWords(List<RawOcrWord> words)
    {
        var lines = new List<RawOcrLine>();
        if ( words.Count == 0 ) return lines;

        var currentGroup = new List<RawOcrWord> { words[0] };

        for ( int i = 1; i < words.Count; i++ )
        {
            var prev = words[i - 1];
            var curr = words[i];
            float avgH = (prev.Bounds.Height + curr.Bounds.Height) * 0.5f;
            float gapX = curr.Bounds.Left - prev.Bounds.Right;

            if ( gapX > Math.Max(avgH * 2.5f, 38f) )
            {
                lines.Add(BuildLineFromWords(currentGroup));
                currentGroup = new List<RawOcrWord> { curr };
            }
            else
            {
                currentGroup.Add(curr);
            }
        }

        if ( currentGroup.Count > 0 )
        {
            lines.Add(BuildLineFromWords(currentGroup));
        }

        return lines;
    }

    private static RawOcrLine BuildLineFromWords(List<RawOcrWord> words)
    {
        float minX = words.Min(w => w.Bounds.Left);
        float minY = words.Min(w => w.Bounds.Top);
        float maxX = words.Max(w => w.Bounds.Right);
        float maxY = words.Max(w => w.Bounds.Bottom);

        string joined = string.Join(" ", words.Select(w => w.Text));
        return new RawOcrLine
        {
            Text = joined,
            Bounds = new RectangleF(minX, minY, Math.Max(1f, maxX - minX), Math.Max(1f, maxY - minY)),
            Words = words
        };
    }
}
