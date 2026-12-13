using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;
using ThaiWindowTranslator.Models;

namespace ThaiWindowTranslator.Services;

public static class ParagraphMerger
{
    private static readonly Regex NoiseEdgeRegex = new(@"^[\|\[\]\{\}\(\)•·~_—\-]+|[\|\[\]\{\}~_]+$", RegexOptions.Compiled);
    private static readonly Regex HasLettersRegex = new(@"[A-Za-z\u3040-\u30FF\u4E00-\u9FAF]", RegexOptions.Compiled);
    private static readonly Regex PureNumberStatRegex = new(@"^[\d\s\.,:%/\+\-\$\(\)xX°]+(\s*(fps|ms|kb|mb|gb|lv|lvl|hp|mp|exp|gold|g|mhz|ghz|c))?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<MergedTextBlock> ProcessAndMergeLines(
        List<RawOcrLine> rawLines,
        Bitmap capturedFrame,
        bool smartMergeLines,
        bool ignoreNumbersAndSymbols,
        int safeTopMarginPx = 120,
        int safeBottomMarginPx = 45,
        bool isCustomSubRegion = false)
    {
        var cleanedLines = new List<RawOcrLine>();
        int frameW = capturedFrame.Width;
        int frameH = capturedFrame.Height;

        int effectiveTopCut = isCustomSubRegion ? 0 : Math.Min(safeTopMarginPx, frameH / 4);
        int effectiveBottomLimit = isCustomSubRegion ? frameH : Math.Max(frameH * 3 / 4, frameH - safeBottomMarginPx);

        foreach ( var line in rawLines )
        {
            // 1. Safe Margin Filtering (skip browser tabs, address bar, bookmark bar, and bottom taskbar)
            if ( !isCustomSubRegion )
            {
                if ( line.Bounds.Top < effectiveTopCut )
                    continue;
                if ( line.Bounds.Bottom > effectiveBottomLimit )
                    continue;

                // Also skip top-right FPS / GPU overlay corner
                if ( line.Bounds.Top < 95 && line.Bounds.Right > frameW - 380 && line.Text.Any(char.IsDigit) )
                    continue;
            }

            string cleaned = CleanOcrText(line.Text);
            if ( string.IsNullOrWhiteSpace(cleaned) )
                continue;

            // Allow short lines (e.g. single-letter English words "I" or "A")
            if ( cleaned.Length == 1 && !char.IsLetter(cleaned[0]) )
                continue;

            if ( TextSanitizer.IsSystemUiOrNoise(cleaned) )
                continue;

            if ( ignoreNumbersAndSymbols )
            {
                if ( !HasLettersRegex.IsMatch(cleaned) )
                    continue;
                if ( PureNumberStatRegex.IsMatch(cleaned) )
                    continue;
            }

            cleanedLines.Add(new RawOcrLine
            {
                Text = cleaned,
                Bounds = line.Bounds,
                Words = line.Words
            });
        }

        if ( cleanedLines.Count == 0 )
            return new List<MergedTextBlock>();

        // Sort top-to-bottom, then left-to-right
        cleanedLines = cleanedLines
            .OrderBy(l => l.Bounds.Top)
            .ThenBy(l => l.Bounds.Left)
            .ToList();

        List<List<RawOcrLine>> clusters;

        if ( !smartMergeLines )
        {
            clusters = cleanedLines.Select(l => new List<RawOcrLine> { l }).ToList();
        }
        else
        {
            clusters = ClusterLinesByProximityAndDilation(cleanedLines, frameW, frameH, isCustomSubRegion);
        }

        var mergedBlocks = new List<MergedTextBlock>(clusters.Count);

        foreach ( var cluster in clusters )
        {
            RectangleF unionBounds = GetClusterBounds(cluster);
            string rawCombined = CombineClusterTextInReadingOrder(cluster);
            if ( string.IsNullOrWhiteSpace(rawCombined) )
                continue;

            string sanitized = TextSanitizer.SanitizeAndNormalizeForTranslation(rawCombined);
            if ( string.IsNullOrWhiteSpace(sanitized) || TextSanitizer.IsSystemUiOrNoise(sanitized) )
                continue;

            float avgHeight = cluster.Average(g => g.AverageWordHeight);
            var (bgColor, fgColor) = ScreenCaptureService.SampleBlockColors(capturedFrame, unionBounds);

            // Balloon Expansion & Safe Vertical Margin (18-20% vertical padding + white contour expansion)
            var expandedBounds = DetectSpeechBalloonBounds(capturedFrame, unionBounds, frameW, frameH);

            mergedBlocks.Add(new MergedTextBlock
            {
                RawOcrText = rawCombined,
                OriginalText = sanitized,
                NormalizedKey = NormalizeKey(sanitized),
                Bounds = expandedBounds,
                SmoothedBounds = expandedBounds,
                LineCount = cluster.Count,
                AverageLineHeight = avgHeight,
                SampledBgColor = bgColor,
                SampledFgColor = fgColor
            });
        }

        return mergedBlocks;
    }

    /// <summary>
    /// Expands the text bounding box to capture the full speech balloon or narrative box.
    /// Uses white-background raycasting/flood scan on capturedFrame to find the natural balloon borders.
    /// Guarantees at least 18-20% vertical padding so top and bottom lines are never clipped.
    /// </summary>
    public static RectangleF DetectSpeechBalloonBounds(Bitmap? frame, RectangleF textBounds, int frameW, int frameH)
    {
        // 1. Minimum guaranteed padding: 18-20% of height in vertical, 8-10% in horizontal
        float minVertPad = Math.Max(12f, textBounds.Height * 0.20f);
        float minHorizPad = Math.Max(8f, textBounds.Width * 0.10f);

        float left = textBounds.Left - minHorizPad;
        float top = textBounds.Top - minVertPad;
        float right = textBounds.Right + minHorizPad;
        float bottom = textBounds.Bottom + minVertPad;

        if ( frame == null || frame.Width == 0 || frame.Height == 0 )
        {
            left = Math.Max(0, left);
            top = Math.Max(0, top);
            right = Math.Min(frameW > 0 ? frameW : right, right);
            bottom = Math.Min(frameH > 0 ? frameH : bottom, bottom);
            return new RectangleF(left, top, Math.Max(1f, right - left), Math.Max(1f, bottom - top));
        }

        try
        {
            // Sample center and text interior to check if background is a white/light comic balloon
            int cx = (int)Math.Clamp(textBounds.Left + textBounds.Width * 0.5f, 0, frame.Width - 1);
            int cy = (int)Math.Clamp(textBounds.Top + textBounds.Height * 0.5f, 0, frame.Height - 1);

            Color centerPixel = frame.GetPixel(cx, cy);
            int centerLuma = (centerPixel.R * 77 + centerPixel.G * 150 + centerPixel.B * 29) >> 8;

            // If text interior is white/light (manga balloon background >= 195 luminance)
            if ( centerLuma >= 195 )
            {
                int maxVertScan = (int)Math.Min(frame.Height * 0.35f, textBounds.Height * 0.40f);
                int maxHorizScan = (int)Math.Min(frame.Width * 0.20f, textBounds.Width * 0.20f);

                // Scan Upward for balloon top edge
                int scanTop = (int)Math.Clamp(textBounds.Top, 0, frame.Height - 1);
                int upLimit = Math.Max(0, scanTop - maxVertScan);
                for ( int y = scanTop; y >= upLimit; y-- )
                {
                    Color p = frame.GetPixel(cx, y);
                    int luma = (p.R * 77 + p.G * 150 + p.B * 29) >> 8;
                    if ( luma < 140 ) // Hit dark balloon outline or panel border
                    {
                        top = Math.Min(top, y + 2);
                        break;
                    }
                    top = Math.Min(top, y);
                }

                // Scan Downward for balloon bottom edge
                int scanBottom = (int)Math.Clamp(textBounds.Bottom, 0, frame.Height - 1);
                int downLimit = Math.Min(frame.Height - 1, scanBottom + maxVertScan);
                for ( int y = scanBottom; y <= downLimit; y++ )
                {
                    Color p = frame.GetPixel(cx, y);
                    int luma = (p.R * 77 + p.G * 150 + p.B * 29) >> 8;
                    if ( luma < 140 )
                    {
                        bottom = Math.Max(bottom, y - 2);
                        break;
                    }
                    bottom = Math.Max(bottom, y);
                }

                // Scan Leftward for balloon left edge
                int scanLeft = (int)Math.Clamp(textBounds.Left, 0, frame.Width - 1);
                int leftLimit = Math.Max(0, scanLeft - maxHorizScan);
                for ( int x = scanLeft; x >= leftLimit; x-- )
                {
                    Color p = frame.GetPixel(x, cy);
                    int luma = (p.R * 77 + p.G * 150 + p.B * 29) >> 8;
                    if ( luma < 140 )
                    {
                        left = Math.Min(left, x + 2);
                        break;
                    }
                    left = Math.Min(left, x);
                }

                // Scan Rightward for balloon right edge
                int scanRight = (int)Math.Clamp(textBounds.Right, 0, frame.Width - 1);
                int rightLimit = Math.Min(frame.Width - 1, scanRight + maxHorizScan);
                for ( int x = scanRight; x <= rightLimit; x++ )
                {
                    Color p = frame.GetPixel(x, cy);
                    int luma = (p.R * 77 + p.G * 150 + p.B * 29) >> 8;
                    if ( luma < 140 )
                    {
                        right = Math.Max(right, x - 2);
                        break;
                    }
                    right = Math.Max(right, x);
                }
            }
        }
        catch { }

        // Final safe clamp
        left = Math.Max(0, left);
        top = Math.Max(0, top);
        float w = Math.Min((frameW > 0 ? frameW : frame.Width) - left, right - left);
        float h = Math.Min((frameH > 0 ? frameH : frame.Height) - top, bottom - top);

        return new RectangleF(left, top, Math.Max(1f, w), Math.Max(1f, h));
    }

    /// <summary>
    /// Uses Union-Find Connected Components with Morphological Dilation & Proximity rules
    /// so all lines inside a speech balloon (even across bold middle lines or short centered words)
    /// are unified into a single solid MergedTextBlock.
    /// </summary>
    private static List<List<RawOcrLine>> ClusterLinesByProximityAndDilation(List<RawOcrLine> lines, int frameW, int frameH, bool isCustomSubRegion = false)
    {
        int n = lines.Count;
        int[] parent = new int[n];
        for ( int i = 0; i < n; i++ ) parent[i] = i;

        int Find(int x)
        {
            while ( parent[x] != x )
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        void Union(int a, int b)
        {
            int ra = Find(a);
            int rb = Find(b);
            if ( ra != rb ) parent[rb] = ra;
        }

        for ( int i = 0; i < n; i++ )
        {
            for ( int j = i + 1; j < n; j++ )
            {
                if ( AreLinesInSameBalloonOrParagraph(lines[i], lines[j], frameW, frameH, isCustomSubRegion) )
                {
                    Union(i, j);
                }
            }
        }

        var map = new Dictionary<int, List<RawOcrLine>>();
        for ( int i = 0; i < n; i++ )
        {
            int root = Find(i);
            if ( !map.TryGetValue(root, out var list) )
            {
                list = new List<RawOcrLine>();
                map[root] = list;
            }
            list.Add(lines[i]);
        }

        return map.Values.ToList();
    }

    private static bool AreLinesInSameBalloonOrParagraph(RawOcrLine a, RawOcrLine b, int frameW, int frameH, bool isCustomSubRegion = false)
    {
        // 1. Dynamic Area Guard:
        // In Full Window mode, merged candidate box must not exceed 35% of total frame area / 75% of width or height.
        // In Custom Sub-Region mode, the user specifically cropped a dialogue/subtitle box, so multi-line sentences
        // naturally span most of the sub-region width and area — relax the frame-ratio cap to 95%.
        float minX = Math.Min(a.Bounds.Left, b.Bounds.Left);
        float minY = Math.Min(a.Bounds.Top, b.Bounds.Top);
        float maxX = Math.Max(a.Bounds.Right, b.Bounds.Right);
        float maxY = Math.Max(a.Bounds.Bottom, b.Bounds.Bottom);
        float unionW = maxX - minX;
        float unionH = maxY - minY;
        float unionArea = unionW * unionH;

        if ( frameW > 0 && frameH > 0 )
        {
            if ( !isCustomSubRegion )
            {
                if ( unionArea > (frameW * frameH * 0.35f) )
                    return false;
                if ( unionW > (frameW * 0.75f) || unionH > (frameH * 0.75f) )
                    return false;
            }
            else
            {
                if ( unionArea > (frameW * frameH * 0.96f) )
                    return false;
            }
        }

        // Ensure 'top' is the higher line (smaller Y)
        RawOcrLine top = a.Bounds.Top <= b.Bounds.Top ? a : b;
        RawOcrLine bottom = a.Bounds.Top <= b.Bounds.Top ? b : a;

        float h1 = top.AverageWordHeight;
        float h2 = bottom.AverageWordHeight;
        float maxH = Math.Max(h1, h2);

        // Allow reasonable font size ratio (0.45 to 2.22) so bold emphasis words in comic balloons merge
        float ratio = h1 / Math.Max(1f, h2);
        if ( ratio < 0.45f || ratio > 2.22f )
            return false;

        // 2. Horizontal Merge: Check if on the same visual horizontal plane
        float centerY1 = top.Bounds.Top + top.Bounds.Height * 0.5f;
        float centerY2 = bottom.Bounds.Top + bottom.Bounds.Height * 0.5f;
        if ( Math.Abs(centerY1 - centerY2) <= maxH * 0.55f )
        {
            float horizGap = Math.Max(0f, Math.Max(top.Bounds.Left, bottom.Bounds.Left) - Math.Min(top.Bounds.Right, bottom.Bounds.Right));
            // Horizontal Gap <= 1.5 * singleCharWidth (approx maxH * 1.0f or 24f)
            if ( horizGap <= Math.Max(maxH * 1.0f, 24f) )
                return true;
            return false;
        }

        // 3. Vertical Merge: Vertical gap between bottom of top line and top of bottom line
        float gapY = bottom.Bounds.Top - top.Bounds.Bottom;

        string topText = top.Text.Trim();
        string bottomText = bottom.Text.Trim();

        bool hasEllipsisOrContinuation = topText.EndsWith("...") || topText.EndsWith("…") || topText.EndsWith(" -") || topText.EndsWith("—") || topText.EndsWith(",")
            || Regex.IsMatch(bottomText, @"^(when|and|so|that|but|then|to|because|while|or|which|where|if)\b", RegexOptions.IgnoreCase);

        // Allow up to 5.0 * lineHeight (or 125px) for adjacent speech balloons with ellipsis or clause continuations,
        // and 1.65 * lineHeight for standard multi-line speech balloons
        float maxAllowedGapY = hasEllipsisOrContinuation ? Math.Max(maxH * 5.0f, 125f) : maxH * 1.65f;

        if ( gapY < -maxH * 0.35f || gapY > maxAllowedGapY )
            return false;

        // Horizontal overlap check
        float overlapLeft = Math.Max(top.Bounds.Left, bottom.Bounds.Left);
        float overlapRight = Math.Min(top.Bounds.Right, bottom.Bounds.Right);
        float overlapW = Math.Max(0f, overlapRight - overlapLeft);
        float minW = Math.Min(top.Bounds.Width, bottom.Bounds.Width);
        float overlapRatio = minW > 0 ? overlapW / minW : 0f;

        // Merge if X-overlap >= 35%
        if ( overlapRatio >= 0.35f )
            return true;

        // For centered comic balloon shapes (diamond or oval, where top or bottom lines are shorter)
        float centerX1 = top.Bounds.Left + top.Bounds.Width * 0.5f;
        float centerX2 = bottom.Bounds.Left + bottom.Bounds.Width * 0.5f;
        float centerDiff = Math.Abs(centerX1 - centerX2);
        float maxAllowedCenterDiff = Math.Max(maxH * 2.5f, Math.Max(top.Bounds.Width, bottom.Bounds.Width) * 0.45f);

        if ( centerDiff <= maxAllowedCenterDiff && (overlapRatio >= 0.15f || overlapW >= 6f) )
            return true;

        // For ellipsis continuation balloons aligned vertically
        if ( hasEllipsisOrContinuation && (overlapRatio >= 0.10f || centerDiff <= Math.Max(top.Bounds.Width, bottom.Bounds.Width) * 0.75f) )
            return true;

        return false;
    }

    private static RectangleF GetClusterBounds(List<RawOcrLine> lines)
    {
        float minX = lines.Min(l => l.Bounds.Left);
        float minY = lines.Min(l => l.Bounds.Top);
        float maxX = lines.Max(l => l.Bounds.Right);
        float maxY = lines.Max(l => l.Bounds.Bottom);
        return new RectangleF(minX, minY, Math.Max(1f, maxX - minX), Math.Max(1f, maxY - minY));
    }

    /// <summary>
    /// Sorts lines in the cluster into visual horizontal rows (top-to-bottom),
    /// and within each visual row sorts segments left-to-right, then joins into a clean sentence.
    /// </summary>
    private static string CombineClusterTextInReadingOrder(List<RawOcrLine> lines)
    {
        if ( lines.Count == 1 )
            return lines[0].Text;

        var sortedByY = lines.OrderBy(l => l.Bounds.Top + l.Bounds.Height * 0.5f).ToList();
        var visualRows = new List<List<RawOcrLine>>();

        foreach ( var line in sortedByY )
        {
            float cy = line.Bounds.Top + line.Bounds.Height * 0.5f;
            bool placed = false;

            foreach ( var row in visualRows )
            {
                float rowCy = row.Average(r => r.Bounds.Top + r.Bounds.Height * 0.5f);
                float rowH = row.Max(r => r.Bounds.Height);
                if ( Math.Abs(cy - rowCy) <= rowH * 0.55f )
                {
                    row.Add(line);
                    placed = true;
                    break;
                }
            }

            if ( !placed )
            {
                visualRows.Add(new List<RawOcrLine> { line });
            }
        }

        var sb = new StringBuilder();
        foreach ( var row in visualRows )
        {
            var rowOrdered = row.OrderBy(r => r.Bounds.Left).ToList();
            string rowText = string.Join(" ", rowOrdered.Select(r => r.Text.Trim()).Where(t => !string.IsNullOrEmpty(t)));
            if ( string.IsNullOrEmpty(rowText) )
                continue;

            if ( sb.Length == 0 )
            {
                sb.Append(rowText);
            }
            else if ( sb[^1] == '-' && rowText.Length > 0 && char.IsLetter(rowText[0]) )
            {
                sb.Length -= 1;
                sb.Append(rowText);
            }
            else
            {
                sb.Append(' ').Append(rowText);
            }
        }

        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    public static string CleanOcrText(string raw)
    {
        if ( string.IsNullOrWhiteSpace(raw) )
            return string.Empty;

        string s = raw.Trim();
        s = NoiseEdgeRegex.Replace(s, "").Trim();
        s = Regex.Replace(s, @"\s+", " ");
        return s.Trim();
    }

    public static string NormalizeKey(string text)
    {
        if ( string.IsNullOrWhiteSpace(text) )
            return string.Empty;

        var chars = text.ToLowerInvariant()
            .Where(c => char.IsLetterOrDigit(c) || char.IsWhiteSpace(c))
            .ToArray();
        return Regex.Replace(new string(chars), @"\s+", " ").Trim();
    }
}
