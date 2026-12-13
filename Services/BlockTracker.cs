using System.Drawing;
using ThaiWindowTranslator.Models;

namespace ThaiWindowTranslator.Services;

public class BlockTracker
{
    private readonly List<MergedTextBlock> _activeBlocks = new();
    private const int MaxGraceMissedFrames = 1;

    public void Clear()
    {
        _activeBlocks.Clear();
    }

    public List<MergedTextBlock> GetActiveBlocksSnapshot()
    {
        return _activeBlocks.ToList();
    }

    /// <summary>
    /// Stabilizes newly detected OCR blocks against previously active blocks.
    /// Reuses translations when OCR text is >= 84% similar at the same screen location,
    /// and smooths bounding box positions to prevent 1-2px jitter.
    /// </summary>
    public List<MergedTextBlock> UpdateTrackedBlocks(List<MergedTextBlock> detectedBlocks, out List<MergedTextBlock> blocksNeedingTranslation)
    {
        blocksNeedingTranslation = new List<MergedTextBlock>();
        var nextActive = new List<MergedTextBlock>();
        var matchedOldIndices = new HashSet<int>();

        foreach ( var incoming in detectedBlocks )
        {
            int bestMatchIdx = -1;
            double bestScore = 0;

            for ( int i = 0; i < _activeBlocks.Count; i++ )
            {
                if ( matchedOldIndices.Contains(i) )
                    continue;

                var existing = _activeBlocks[i];
                double iou = ComputeIoU(existing.SmoothedBounds, incoming.Bounds);
                float centerDist = ComputeCenterDistance(existing.SmoothedBounds, incoming.Bounds);

                if ( iou < 0.15 && centerDist > 65f )
                    continue;

                bool isVisualHash = !string.IsNullOrEmpty(existing.VisualHash) && !string.IsNullOrEmpty(incoming.VisualHash);
                if ( isVisualHash )
                {
                    // For visual balloon crops, require identical hash so new balloons never inherit stale translations/coords
                    if ( !string.Equals(existing.VisualHash, incoming.VisualHash, StringComparison.OrdinalIgnoreCase) )
                        continue;

                    double matchScore = (iou + 0.5) * 0.5;
                    if ( matchScore > bestScore )
                    {
                        bestScore = matchScore;
                        bestMatchIdx = i;
                    }
                }
                else
                {
                    double textSim = ComputeTextSimilarity(existing.NormalizedKey, incoming.NormalizedKey);
                    if ( textSim >= 0.84 )
                    {
                        double combinedScore = textSim * 0.75 + Math.Min(1.0, iou + 0.3) * 0.25;
                        if ( combinedScore > bestScore )
                        {
                            bestScore = combinedScore;
                            bestMatchIdx = i;
                        }
                    }
                }
            }

            if ( bestMatchIdx != -1 )
            {
                matchedOldIndices.Add(bestMatchIdx);
                var prev = _activeBlocks[bestMatchIdx];

                incoming.Id = prev.Id;
                incoming.SmoothedBounds = SmoothRect(prev.SmoothedBounds, incoming.Bounds, 0.38f);
                incoming.SampledBgColor = SmoothColor(prev.SampledBgColor, incoming.SampledBgColor, 0.35f);
                incoming.SampledFgColor = incoming.SampledFgColor;
                incoming.MissedFrames = 0;
                incoming.LastSeenUtc = DateTime.UtcNow;

                if ( prev.IsTranslated )
                {
                    incoming.TranslatedText = prev.TranslatedText;
                }
                else
                {
                    blocksNeedingTranslation.Add(incoming);
                }

                nextActive.Add(incoming);
            }
            else
            {
                incoming.SmoothedBounds = incoming.Bounds;
                incoming.MissedFrames = 0;
                incoming.LastSeenUtc = DateTime.UtcNow;
                blocksNeedingTranslation.Add(incoming);
                nextActive.Add(incoming);
            }
        }

        // Keep recently seen blocks for 1 grace frame only if they didn't get replaced by a new overlapping block
        for ( int i = 0; i < _activeBlocks.Count; i++ )
        {
            if ( matchedOldIndices.Contains(i) )
                continue;

            var oldBlock = _activeBlocks[i];
            if ( oldBlock.MissedFrames < MaxGraceMissedFrames && oldBlock.IsTranslated )
            {
                bool overlappedByNew = nextActive.Any(n => ComputeIoU(n.SmoothedBounds, oldBlock.SmoothedBounds) > 0.2f);
                if ( !overlappedByNew )
                {
                    oldBlock.MissedFrames++;
                    nextActive.Add(oldBlock);
                }
            }
        }

        _activeBlocks.Clear();
        _activeBlocks.AddRange(nextActive);
        return _activeBlocks.ToList();
    }

    private static RectangleF SmoothRect(RectangleF prev, RectangleF curr, float alpha)
    {
        // If position jumped or scrolled (more than 3.5px), snap immediately without lagging/sliding
        if ( Math.Abs(prev.X - curr.X) > 3.5f || Math.Abs(prev.Y - curr.Y) > 3.5f ||
             Math.Abs(prev.Width - curr.Width) > 5.0f || Math.Abs(prev.Height - curr.Height) > 5.0f )
        {
            return curr;
        }

        // On static screens with <= 3.5px raster noise, keep stable previous position to eliminate 1px jitter
        return prev;
    }

    private static Color SmoothColor(Color prev, Color curr, float alpha)
    {
        int r = (int)Math.Round(prev.R + (curr.R - prev.R) * alpha);
        int g = (int)Math.Round(prev.G + (curr.G - prev.G) * alpha);
        int b = (int)Math.Round(prev.B + (curr.B - prev.B) * alpha);
        return Color.FromArgb(curr.A, Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(b, 0, 255));
    }

    private static double ComputeIoU(RectangleF a, RectangleF b)
    {
        RectangleF inter = RectangleF.Intersect(a, b);
        if ( inter.IsEmpty || inter.Width <= 0 || inter.Height <= 0 )
            return 0.0;

        double interArea = inter.Width * inter.Height;
        double unionArea = (a.Width * a.Height) + (b.Width * b.Height) - interArea;
        return unionArea > 0 ? interArea / unionArea : 0.0;
    }

    private static float ComputeCenterDistance(RectangleF a, RectangleF b)
    {
        float cx1 = a.Left + a.Width * 0.5f;
        float cy1 = a.Top + a.Height * 0.5f;
        float cx2 = b.Left + b.Width * 0.5f;
        float cy2 = b.Top + b.Height * 0.5f;
        float dx = cx1 - cx2;
        float dy = cy1 - cy2;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    public static double ComputeTextSimilarity(string s1, string s2)
    {
        if ( string.Equals(s1, s2, StringComparison.OrdinalIgnoreCase) )
            return 1.0;
        if ( string.IsNullOrEmpty(s1) || string.IsNullOrEmpty(s2) )
            return 0.0;

        int maxLen = Math.Max(s1.Length, s2.Length);
        if ( maxLen == 0 ) return 1.0;

        // Quick length ratio check
        int lenDiff = Math.Abs(s1.Length - s2.Length);
        if ( (double)lenDiff / maxLen > 0.35 )
            return 0.0;

        int dist = LevenshteinDistance(s1, s2);
        return 1.0 - ((double)dist / maxLen);
    }

    private static int LevenshteinDistance(string a, string b)
    {
        int n = a.Length;
        int m = b.Length;
        var prev = new int[m + 1];
        var curr = new int[m + 1];

        for ( int j = 0; j <= m; j++ )
            prev[j] = j;

        for ( int i = 1; i <= n; i++ )
        {
            curr[0] = i;
            char ca = a[i - 1];
            for ( int j = 1; j <= m; j++ )
            {
                int cost = (ca == b[j - 1]) ? 0 : 1;
                curr[j] = Math.Min(
                    Math.Min(curr[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }

        return prev[m];
    }
}
