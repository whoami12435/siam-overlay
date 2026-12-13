using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace ThaiWindowTranslator.Services;

public static class ScreenCaptureService
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetWindowDC(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);

    private const int SRCCOPY = 0x00CC0020;

    /// <summary>
    /// Captures the target window directly using DWM PrintWindow(PW_RENDERFULLCONTENT) first
    /// (which inherently ignores any overlay window on top and never flickers!), with fallback
    /// to Window DC BitBlt and CopyFromScreen.
    /// </summary>
    public static Bitmap? CaptureTargetWindow(
        IntPtr targetHwnd,
        Rectangle windowScreenBounds,
        Rectangle? relativeSubRegion,
        out Rectangle actualCapturedScreenBounds)
    {
        actualCapturedScreenBounds = Rectangle.Empty;

        if ( windowScreenBounds.Width <= 10 || windowScreenBounds.Height <= 10 )
            return null;

        NativeWin32.GetWindowRect(targetHwnd, out NativeWin32.RECT rawWinRect);
        int fullW = Math.Max(windowScreenBounds.Width, rawWinRect.Width);
        int fullH = Math.Max(windowScreenBounds.Height, rawWinRect.Height);

        if ( fullW <= 10 || fullH <= 10 )
            return null;

        Bitmap? fullWindowBmp = null;
        try
        {
            fullWindowBmp = new Bitmap(fullW, fullH, PixelFormat.Format32bppArgb);
            bool capturedOk = false;

            // Method 1: CopyFromScreen (captures all DirectX / Vulkan / OpenGL / GPU-accelerated games cleanly
            // while our OverlayWindow is invisible to capture via WDA_EXCLUDEFROMCAPTURE!)
            try
            {
                using var g = Graphics.FromImage(fullWindowBmp);
                g.CopyFromScreen(rawWinRect.Left, rawWinRect.Top, 0, 0, new Size(fullW, fullH), CopyPixelOperation.SourceCopy);
                capturedOk = true;
            }
            catch
            {
                capturedOk = false;
            }

            // Method 2: PrintWindow with PW_RENDERFULLCONTENT (fallback when CopyFromScreen is restricted or fails)
            if ( !capturedOk )
            {
                using var g = Graphics.FromImage(fullWindowBmp);
                IntPtr hdc = g.GetHdc();
                try
                {
                    capturedOk = NativeWin32.PrintWindow(targetHwnd, hdc, NativeWin32.PW_RENDERFULLCONTENT);
                    if ( !capturedOk )
                    {
                        capturedOk = NativeWin32.PrintWindow(targetHwnd, hdc, 0);
                    }
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }

            // Method 3: Window DC BitBlt fallback
            if ( !capturedOk )
            {
                IntPtr srcDc = GetWindowDC(targetHwnd);
                if ( srcDc != IntPtr.Zero )
                {
                    try
                    {
                        using var g = Graphics.FromImage(fullWindowBmp);
                        IntPtr destDc = g.GetHdc();
                        try
                        {
                            capturedOk = BitBlt(destDc, 0, 0, fullW, fullH, srcDc, 0, 0, SRCCOPY);
                        }
                        finally
                        {
                            g.ReleaseHdc(destDc);
                        }
                    }
                    finally
                    {
                        ReleaseDC(targetHwnd, srcDc);
                    }
                }
            }

            // Calculate crop if DWM extended frame bounds differ from raw GetWindowRect invisible borders,
            // or if user selected a custom relative sub-region
            int offsetX = Math.Clamp(windowScreenBounds.Left - rawWinRect.Left, 0, Math.Max(0, fullW - 1));
            int offsetY = Math.Clamp(windowScreenBounds.Top - rawWinRect.Top, 0, Math.Max(0, fullH - 1));

            int visibleW = Math.Clamp(windowScreenBounds.Width, 0, fullW - offsetX);
            int visibleH = Math.Clamp(windowScreenBounds.Height, 0, fullH - offsetY);

            Rectangle cropInFull = new(offsetX, offsetY, visibleW, visibleH);

            if ( relativeSubRegion is Rectangle sub )
            {
                int cropX = Math.Clamp(offsetX + sub.Left, offsetX, Math.Max(offsetX, offsetX + visibleW - 1));
                int cropY = Math.Clamp(offsetY + sub.Top, offsetY, Math.Max(offsetY, offsetY + visibleH - 1));
                int maxW = Math.Max(0, (offsetX + visibleW) - cropX);
                int maxH = Math.Max(0, (offsetY + visibleH) - cropY);
                int cropW = Math.Clamp(sub.Width, 0, maxW);
                int cropH = Math.Clamp(sub.Height, 0, maxH);

                cropInFull = new Rectangle(cropX, cropY, cropW, cropH);
            }

            actualCapturedScreenBounds = new Rectangle(
                rawWinRect.Left + cropInFull.X,
                rawWinRect.Top + cropInFull.Y,
                cropInFull.Width,
                cropInFull.Height);

            if ( cropInFull.X == 0 && cropInFull.Y == 0 && cropInFull.Width == fullW && cropInFull.Height == fullH )
            {
                Bitmap ret = fullWindowBmp;
                fullWindowBmp = null; // transfer ownership
                return ret;
            }

            if ( cropInFull.Width > 10 && cropInFull.Height > 10 )
            {
                return fullWindowBmp.Clone(cropInFull, PixelFormat.Format32bppArgb);
            }

            Bitmap fallbackRet = fullWindowBmp;
            fullWindowBmp = null;
            return fallbackRet;
        }
        catch ( Exception ex )
        {
            App.Log($"CaptureTargetWindow error: {ex.Message}");
            return null;
        }
        finally
        {
            fullWindowBmp?.Dispose();
        }
    }

    public static unsafe int[] ComputeFrameSignature(Bitmap bmp, int gridX = 12, int gridY = 8)
    {
        int totalCells = gridX * gridY;
        var sig = new int[totalCells];
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte* scan0 = (byte*)data.Scan0;
            int stride = data.Stride;
            int cellW = Math.Max(1, bmp.Width / gridX);
            int cellH = Math.Max(1, bmp.Height / gridY);

            for ( int gy = 0; gy < gridY; gy++ )
            {
                int startY = gy * cellH;
                int endY = Math.Min(bmp.Height, startY + cellH);

                for ( int gx = 0; gx < gridX; gx++ )
                {
                    int startX = gx * cellW;
                    int endX = Math.Min(bmp.Width, startX + cellW);

                    long sumLuma = 0;
                    int count = 0;

                    for ( int y = startY; y < endY; y += 3 )
                    {
                        byte* row = scan0 + (y * stride);
                        for ( int x = startX; x < endX; x += 3 )
                        {
                            int idx = x * 4;
                            byte b = row[idx];
                            byte g = row[idx + 1];
                            byte r = row[idx + 2];
                            sumLuma += (r * 3 + g * 4 + b) >> 3;
                            count++;
                        }
                    }

                    sig[gy * gridX + gx] = count > 0 ? (int)(sumLuma / count) : 0;
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        return sig;
    }

    public static bool IsSignatureNearlyIdentical(int[]? prev, int[]? curr, int maxCellDelta = 3, int maxChangedCells = 2)
    {
        if ( prev == null || curr == null || prev.Length != curr.Length )
            return false;

        int changedCells = 0;
        for ( int i = 0; i < prev.Length; i++ )
        {
            if ( Math.Abs(prev[i] - curr[i]) > maxCellDelta )
            {
                changedCells++;
                if ( changedCells > maxChangedCells )
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Computes the percentage (0.0 to 1.0) of grid cells whose average luma changed
    /// by more than lumaDeltaThreshold between previous and current frames.
    /// Used to detect user scrolling, scene cuts, or page turns (>= 5% change).
    /// </summary>
    public static double CalculateFrameDifferencePercentage(int[]? prev, int[]? curr, int lumaDeltaThreshold = 8)
    {
        if ( prev == null || curr == null || prev.Length == 0 || curr.Length == 0 )
            return 1.0;

        int count = Math.Min(prev.Length, curr.Length);
        int changed = 0;
        for ( int i = 0; i < count; i++ )
        {
            if ( Math.Abs(prev[i] - curr[i]) > lumaDeltaThreshold )
            {
                changed++;
            }
        }

        return (double)changed / count;
    }

    public static unsafe (Color bgColor, Color fgColor) SampleBlockColors(Bitmap bmp, RectangleF bounds)
    {
        int x0 = Math.Clamp((int)bounds.Left - 5, 0, bmp.Width - 1);
        int y0 = Math.Clamp((int)bounds.Top - 5, 0, bmp.Height - 1);
        int x1 = Math.Clamp((int)bounds.Right + 5, 0, bmp.Width - 1);
        int y1 = Math.Clamp((int)bounds.Bottom + 5, 0, bmp.Height - 1);

        if ( x1 <= x0 || y1 <= y0 )
        {
            return (Color.FromArgb(255, 250, 250, 252), Color.FromArgb(255, 15, 23, 42));
        }

        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte* scan0 = (byte*)data.Scan0;
            int stride = data.Stride;

            var samples = new List<(int r, int g, int b, int luma)>(160);

            int stepX = Math.Max(1, (x1 - x0) / 28);
            int stepY = Math.Max(1, (y1 - y0) / 16);

            for ( int x = x0; x <= x1; x += stepX )
            {
                AddPixelSample(scan0, stride, x, y0, samples);
                AddPixelSample(scan0, stride, x, y1, samples);
            }

            for ( int y = y0; y <= y1; y += stepY )
            {
                AddPixelSample(scan0, stride, x0, y, samples);
                AddPixelSample(scan0, stride, x1, y, samples);
            }

            if ( samples.Count == 0 )
            {
                return (Color.FromArgb(255, 250, 250, 252), Color.FromArgb(255, 15, 23, 42));
            }

            samples.Sort((a, b) => a.luma.CompareTo(b.luma));

            int brightCount = samples.Count(s => s.luma >= 165);
            double brightRatio = (double)brightCount / samples.Count;

            if ( brightRatio >= 0.35 )
            {
                // Light background (e.g., white comic speech balloon, browser page, or parchment scroll):
                // Pick the 78th percentile bright background pixel so black comic border lines don't muddy the color!
                int idx = Math.Clamp((int)(samples.Count * 0.78), 0, samples.Count - 1);
                var chosen = samples[idx];

                if ( chosen.luma >= 205 )
                {
                    // Pure white speech balloon / page -> solid clean white mask
                    return (Color.FromArgb(255, 252, 253, 255), Color.FromArgb(255, 12, 16, 28));
                }

                return (
                    Color.FromArgb(255, Math.Clamp(chosen.r + 4, 0, 255), Math.Clamp(chosen.g + 4, 0, 255), Math.Clamp(chosen.b + 4, 0, 255)),
                    Color.FromArgb(255, 15, 23, 42)
                );
            }
            else
            {
                // Dark background (e.g., dark RPG dialogue box or dark UI):
                // Pick the 25th percentile dark background pixel so white letters don't lighten the background mask!
                int idx = Math.Clamp((int)(samples.Count * 0.25), 0, samples.Count - 1);
                var chosen = samples[idx];

                int bgR = (int)(chosen.r * 0.88);
                int bgG = (int)(chosen.g * 0.88);
                int bgB = (int)(chosen.b * 0.88);

                return (
                    Color.FromArgb(255, Math.Clamp(bgR, 12, 255), Math.Clamp(bgG, 14, 255), Math.Clamp(bgB, 20, 255)),
                    Color.FromArgb(255, 248, 250, 252)
                );
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private static unsafe void AddPixelSample(byte* scan0, int stride, int x, int y, List<(int r, int g, int b, int luma)> list)
    {
        byte* p = scan0 + (y * stride) + (x * 4);
        int b = p[0];
        int g = p[1];
        int r = p[2];
        int luma = (77 * r + 150 * g + 29 * b) >> 8;
        list.Add((r, g, b, luma));
    }
}
