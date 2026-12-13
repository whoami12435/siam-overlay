using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using ThaiWindowTranslator.Models;

namespace ThaiWindowTranslator.Services;

/// <summary>
/// High-speed Vision-Based Speech Bubble and Dialog Box Detector.
/// Detects manga speech balloons, narration boxes, and UI dialogue directly from screen pixels,
/// crops each detected bubble into memory streams, and prepares them for direct Gemini Vision translation.
/// Completely font-independent and immune to OCR misreadings.
/// </summary>
public static class BalloonDetectorService
{
    private static readonly ImageCodecInfo JpegCodec;
    private static readonly EncoderParameters JpegParams;
    private static string _lastDebug = string.Empty;

    public static List<DebugDetectionBox> LastDebugBoxes { get; } = new();
    private static readonly object _debugLock = new();

    public static string GetLastDebugInfo() => _lastDebug;

    public static void RecordDebugBox(RectangleF bounds, bool accepted, string reason)
    {
        lock ( _debugLock )
        {
            LastDebugBoxes.Add(new DebugDetectionBox
            {
                Bounds = bounds,
                Accepted = accepted,
                Reason = reason
            });
        }
    }

    static BalloonDetectorService()
    {
        JpegCodec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        JpegParams = new EncoderParameters(1)
        {
            Param = { [0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 88L) }
        };
    }

    /// <summary>
    /// Detects all individual speech balloons and dialogue boxes in the screen capture,
    /// enforcing strict area constraints (Min: 50x30px, Max: <= 25% screen area) to prevent full-page whiteouts.
    /// Returns a list of all qualified MergedTextBlocks with Cropped JPEGs and Visual Hashes.
    /// </summary>
    public static List<MergedTextBlock> DetectBalloons(
        Bitmap screenBmp,
        int topMarginPx = 0,
        int bottomMarginPx = 0,
        bool isSubRegion = false)
    {
        lock ( _debugLock )
        {
            LastDebugBoxes.Clear();
        }

        if ( screenBmp == null || screenBmp.Width < 60 || screenBmp.Height < 40 )
            return new List<MergedTextBlock>();

        int w = screenBmp.Width;
        int h = screenBmp.Height;

        double totalArea = (double)w * h;
        // In Full Window mode, keep strict 25% cap to prevent full-page whiteouts on manga pages.
        // In Custom Sub-Region mode, the user manually drew a zone around the dialogue box, so allow up to 96%.
        double maxAllowedArea = isSubRegion ? totalArea * 0.96 : totalArea * 0.25;
        int maxAllowedW = isSubRegion ? w : (int)(w * 0.70);
        int maxAllowedH = isSubRegion ? h : (int)(h * 0.55);

        int effectiveTop = Math.Clamp(topMarginPx, 0, h - 30);
        int effectiveBottom = Math.Clamp(h - bottomMarginPx, effectiveTop + 30, h);

        // Step 1: Downsampled edge and contrast scan (Scale factor S = 2 for high speed < 10ms)
        const int S = 2;
        int gw = w / S;
        int gh = h / S;

        int gTop = effectiveTop / S;
        int gBottom = effectiveBottom / S;

        // Extract grayscale luminance buffer
        byte[] luma = new byte[gw * gh];
        BitmapData data = screenBmp.LockBits(
            new Rectangle(0, 0, w, h),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb);

        unsafe
        {
            byte* scan0 = (byte*)data.Scan0.ToPointer();
            int stride = data.Stride;

            for ( int gy = 0; gy < gh; gy++ )
            {
                int y = gy * S;
                byte* row = scan0 + (y * stride);

                for ( int gx = 0; gx < gw; gx++ )
                {
                    int x = gx * S;
                    byte* p = row + (x * 4);
                    // Standard Rec. 601 luma: (R*77 + G*150 + B*29) >> 8
                    luma[gy * gw + gx] = (byte)((p[2] * 77 + p[1] * 150 + p[0] * 29) >> 8);
                }
            }
        }
        screenBmp.UnlockBits(data);

        // Step 1b: 3x3 Morphological Erosion on white mask (Luminance >= 195)
        // Eliminates thin 1-2px white bridges between speech bubbles, panel borders, and gutters
        bool[] whiteMask = new bool[gw * gh];
        for ( int i = 0; i < gw * gh; i++ )
        {
            whiteMask[i] = luma[i] >= 195;
        }

        bool[] erodedWhite = new bool[gw * gh];
        for ( int gy = 1; gy < gh - 1; gy++ )
        {
            int row = gy * gw;
            for ( int gx = 1; gx < gw - 1; gx++ )
            {
                int idx = row + gx;
                if ( whiteMask[idx] &&
                     whiteMask[idx - 1] && whiteMask[idx + 1] &&
                     whiteMask[idx - gw] && whiteMask[idx + gw] &&
                     whiteMask[idx - gw - 1] && whiteMask[idx - gw + 1] &&
                     whiteMask[idx + gw - 1] && whiteMask[idx + gw + 1] )
                {
                    erodedWhite[idx] = true;
                }
            }
        }

        // Step 2: Detect high-contrast text strokes within white/light speech bubbles or dialog boxes
        bool[] strokeMask = new bool[gw * gh];
        for ( int gy = Math.Max(1, gTop); gy < Math.Min(gh - 1, gBottom); gy++ )
        {
            int rowIdx = gy * gw;
            for ( int gx = 1; gx < gw - 1; gx++ )
            {
                int c = luma[rowIdx + gx];
                int left = luma[rowIdx + gx - 1];
                int right = luma[rowIdx + gx + 1];
                int up = luma[rowIdx - gw + gx];
                int down = luma[rowIdx + gw + gx];

                int gradH = Math.Abs(right - left);
                int gradV = Math.Abs(down - up);

                // High local contrast text stroke
                if ( gradH + gradV >= 55 )
                {
                    int maxLocal = Math.Max(c, Math.Max(Math.Max(left, right), Math.Max(up, down)));
                    int minLocal = Math.Min(c, Math.Min(Math.Min(left, right), Math.Min(up, down)));

                    if ( maxLocal >= 180 && minLocal <= 135 )
                    {
                        strokeMask[rowIdx + gx] = true;
                    }
                    else if ( maxLocal - minLocal >= 75 && (whiteMask[rowIdx + gx] || erodedWhite[rowIdx + gx]) )
                    {
                        strokeMask[rowIdx + gx] = true;
                    }
                }
            }
        }

        // Step 3: Morphological Dilation with tight radius to connect characters into words/lines
        // while STRICTLY PREVENTING dilation from bridging across separate speech balloons!
        bool[] dilatedMask = new bool[gw * gh];
        const int D_HORIZ = 4; // 8px horizontal
        const int D_VERT = 2;  // 4px vertical

        for ( int gy = gTop; gy < gBottom; gy++ )
        {
            for ( int gx = 0; gx < gw; gx++ )
            {
                if ( !strokeMask[gy * gw + gx] )
                    continue;

                int yMin = Math.Max(gTop, gy - D_VERT);
                int yMax = Math.Min(gBottom - 1, gy + D_VERT);
                int xMin = Math.Max(0, gx - D_HORIZ);
                int xMax = Math.Min(gw - 1, gx + D_HORIZ);

                for ( int dy = yMin; dy <= yMax; dy++ )
                {
                    int dRow = dy * gw;
                    for ( int dx = xMin; dx <= xMax; dx++ )
                    {
                        dilatedMask[dRow + dx] = true;
                    }
                }
            }
        }

        // Step 4: Connected Component Analysis on Dilated Mask
        bool[] visited = new bool[gw * gh];
        var candidateBoxes = new List<Rectangle>();
        var queue = new Queue<int>();

        for ( int gy = gTop; gy < gBottom; gy++ )
        {
            for ( int gx = 0; gx < gw; gx++ )
            {
                int startIdx = gy * gw + gx;
                if ( !dilatedMask[startIdx] || visited[startIdx] )
                    continue;

                visited[startIdx] = true;
                queue.Enqueue(startIdx);

                int minX = gx, maxX = gx;
                int minY = gy, maxY = gy;
                int strokeCount = 0;

                while ( queue.Count > 0 )
                {
                    int curr = queue.Dequeue();
                    int cy = curr / gw;
                    int cx = curr % gw;

                    if ( strokeMask[curr] )
                        strokeCount++;

                    if ( cx < minX ) minX = cx;
                    if ( cx > maxX ) maxX = cx;
                    if ( cy < minY ) minY = cy;
                    if ( cy > maxY ) maxY = cy;

                    // 4-way neighbors
                    int nLeft = curr - 1;
                    if ( cx > 0 && dilatedMask[nLeft] && !visited[nLeft] )
                    {
                        visited[nLeft] = true;
                        queue.Enqueue(nLeft);
                    }
                    int nRight = curr + 1;
                    if ( cx < gw - 1 && dilatedMask[nRight] && !visited[nRight] )
                    {
                        visited[nRight] = true;
                        queue.Enqueue(nRight);
                    }
                    int nUp = curr - gw;
                    if ( cy > gTop && dilatedMask[nUp] && !visited[nUp] )
                    {
                        visited[nUp] = true;
                        queue.Enqueue(nUp);
                    }
                    int nDown = curr + gw;
                    if ( cy < gBottom - 1 && dilatedMask[nDown] && !visited[nDown] )
                    {
                        visited[nDown] = true;
                        queue.Enqueue(nDown);
                    }
                }

                // Convert grid bounds to real screen coordinates
                int realX = minX * S;
                int realY = minY * S;
                int realW = (maxX - minX + 1) * S;
                int realH = (maxY - minY + 1) * S;

                // Anti-hallucination stroke density & white background check:
                // Requires at least 4 stroke pixels and verifies the box interior is white speech balloon
                // Discards low-stroke texture noise, wood grain, and cheek blush lines
                if ( strokeCount >= 4 && realW >= 22 && realH >= 12 )
                {
                    long lumaSum = 0;
                    int pixelCount = 0;
                    for ( int sy = minY; sy <= maxY; sy++ )
                    {
                        int r = sy * gw;
                        for ( int sx = minX; sx <= maxX; sx++ )
                        {
                            lumaSum += luma[r + sx];
                            pixelCount++;
                        }
                    }
                    double avgBoxLuma = pixelCount > 0 ? (double)lumaSum / pixelCount : 0;

                    // Speech balloons have white interior (avgBoxLuma >= 162) or dense inverted dialogue
                    bool isLikelySpeech = avgBoxLuma >= 162 || (strokeCount >= 10 && (double)strokeCount / (realW * realH) >= 0.0012);

                    if ( isLikelySpeech )
                    {
                        // User Rule 2a: Max Area <= 25% of window area
                        double boxArea = (double)realW * realH;
                        if ( boxArea <= maxAllowedArea && realW <= maxAllowedW && realH <= maxAllowedH )
                        {
                            candidateBoxes.Add(new Rectangle(realX, realY, realW, realH));
                            RecordDebugBox(new RectangleF(realX, realY, realW, realH), true, "Candidate");
                        }
                        else
                        {
                            RecordDebugBox(new RectangleF(realX, realY, realW, realH), false, "AreaTooLarge");
                        }
                    }
                    else
                    {
                        RecordDebugBox(new RectangleF(realX, realY, realW, realH), false, $"LowLuma({avgBoxLuma:F0})");
                    }
                }
                else if ( realW >= 22 && realH >= 12 )
                {
                    RecordDebugBox(new RectangleF(realX, realY, realW, realH), false, "FewStrokes");
                }
            }
        }

        // Step 5: Merge ONLY lines that belong to the SAME balloon, strictly enforcing max 25% area
        var mergedRects = ClusterAndMergeCandidateBoxes(candidateBoxes, w, h, maxAllowedArea, maxAllowedW, maxAllowedH);

        // Sort candidate balloon boxes in natural manga reading order (Top-to-bottom, right-to-left)
        // BEFORE assigning CropId so that CropId sequence #1, #2, #3 strictly corresponds to visual reading order!
        var sortedRects = mergedRects
            .OrderBy(r => r.Top)
            .ThenByDescending(r => r.Right)
            .ToList();

        // Step 6a: Expand each candidate seed to speech balloon contour
        var candidates = new List<BalloonCandidate>();

        foreach ( var box in sortedRects )
        {
            // User Rule 2a: Enforce minimum seed size Width >= 50px, Height >= 30px
            int clampedW = Math.Max(50, box.Width);
            int clampedH = Math.Max(30, box.Height);
            int adjustedX = Math.Max(0, box.X - (clampedW - box.Width) / 2);
            int adjustedY = Math.Max(0, box.Y - (clampedH - box.Height) / 2);
            Rectangle baseRect = new(adjustedX, adjustedY, Math.Min(w - adjustedX, clampedW), Math.Min(h - adjustedY, clampedH));

            RectangleF expanded = ExpandBoundsToBalloonContour(
                baseRect,
                luma,
                gw,
                gh,
                S,
                w,
                h,
                maxAllowedArea,
                maxAllowedW,
                maxAllowedH,
                isSubRegion);

            candidates.Add(new BalloonCandidate
            {
                TextBounds = new RectangleF(box.X, box.Y, box.Width, box.Height),
                ExpandedBounds = expanded
            });
        }

        // Step 6b: Post-Expansion Deduplication / NMS (User Rule 1)
        // If two expanded balloon boxes overlap (IoU >= 0.25 OR Intersection / MinArea >= 0.50),
        // merge them into a single candidate with union bounds so identical balloon regions are never sent twice!
        bool nmsMerged = true;
        while ( nmsMerged )
        {
            nmsMerged = false;
            for ( int i = 0; i < candidates.Count; i++ )
            {
                for ( int j = i + 1; j < candidates.Count; j++ )
                {
                    var a = candidates[i];
                    var b = candidates[j];

                    RectangleF inter = RectangleF.Intersect(a.ExpandedBounds, b.ExpandedBounds);
                    if ( !inter.IsEmpty && inter.Width > 0 && inter.Height > 0 )
                    {
                        float interArea = inter.Width * inter.Height;
                        float areaA = a.ExpandedBounds.Width * a.ExpandedBounds.Height;
                        float areaB = b.ExpandedBounds.Width * b.ExpandedBounds.Height;
                        float minArea = Math.Min(areaA, areaB);
                        float unionArea = areaA + areaB - interArea;
                        float iou = unionArea > 0 ? interArea / unionArea : 0f;
                        float containment = minArea > 0 ? interArea / minArea : 0f;

                        if ( iou >= 0.25f || containment >= 0.50f )
                        {
                            RectangleF unionExpanded = RectangleF.Union(a.ExpandedBounds, b.ExpandedBounds);
                            RectangleF unionText = RectangleF.Union(a.TextBounds, b.TextBounds);

                            double uTextArea = (double)unionText.Width * unionText.Height;
                            double uExpArea = (double)unionExpanded.Width * unionExpanded.Height;
                            bool isUnionLeak = (!isSubRegion && ((unionExpanded.Width > w * 0.35f) || (unionExpanded.Height > h * 0.35f))) ||
                                               (uTextArea > 0 && uExpArea > uTextArea * 3.0) ||
                                               (uExpArea > maxAllowedArea);

                            // Leak Guard: Do not merge if union expands beyond 35% screen or 3x text area!
                            if ( !isUnionLeak &&
                                 unionExpanded.Width <= maxAllowedW &&
                                 unionExpanded.Height <= maxAllowedH )
                            {
                                candidates[i] = new BalloonCandidate
                                {
                                    ExpandedBounds = unionExpanded,
                                    TextBounds = unionText
                                };
                                candidates.RemoveAt(j);
                                nmsMerged = true;
                                break;
                            }
                        }
                    }
                }
                if ( nmsMerged ) break;
            }
        }

        // Sort candidates in natural manga reading order (Top-to-bottom, right-to-left)
        candidates = candidates
            .OrderBy(c => c.ExpandedBounds.Top)
            .ThenByDescending(c => c.ExpandedBounds.Right)
            .ToList();

        // Step 6c: Construct final MergedTextBlocks with Union Text Bounds + 6px padding & Min Height >= 45px
        var resultBlocks = new List<MergedTextBlock>();
        int cropId = 1;

        foreach ( var candidate in candidates )
        {
            // User Rule 2: Ensure the WPF Overlay box covers the Union Bounding Box of all text lines in that balloon + 6px padding
            const float TEXT_PAD = 6f;
            float textPaddedX = Math.Max(0, candidate.TextBounds.X - TEXT_PAD);
            float textPaddedY = Math.Max(0, candidate.TextBounds.Y - TEXT_PAD);
            float textPaddedRight = Math.Min(w, candidate.TextBounds.Right + TEXT_PAD);
            float textPaddedBottom = Math.Min(h, candidate.TextBounds.Bottom + TEXT_PAD);
            RectangleF textPaddedRect = new(textPaddedX, textPaddedY, textPaddedRight - textPaddedX, textPaddedBottom - textPaddedY);

            // Overlay box is the union of the padded text bounds and expanded bubble contour
            RectangleF finalBox = RectangleF.Union(candidate.ExpandedBounds, textPaddedRect);

            // User Rule 2: Bubble Leak Guard on Final Box
            double candTextArea = (double)candidate.TextBounds.Width * candidate.TextBounds.Height;
            double finalArea = (double)finalBox.Width * finalBox.Height;
            bool isFinalLeak = (!isSubRegion && ((finalBox.Width > w * 0.35f) || (finalBox.Height > h * 0.35f))) ||
                               (candTextArea > 0 && finalArea > candTextArea * 3.0) ||
                               (finalArea > maxAllowedArea);

            if ( isFinalLeak )
            {
                const float LEAK_FALLBACK_PAD = 9f;
                float fbX = Math.Max(0, candidate.TextBounds.X - LEAK_FALLBACK_PAD);
                float fbY = Math.Max(0, candidate.TextBounds.Y - LEAK_FALLBACK_PAD);
                float fbW = Math.Min(w - fbX, candidate.TextBounds.Width + LEAK_FALLBACK_PAD * 2);
                float fbH = Math.Min(h - fbY, candidate.TextBounds.Height + LEAK_FALLBACK_PAD * 2);
                finalBox = new RectangleF(fbX, fbY, fbW, fbH);
            }

            int boxX = (int)Math.Max(0, Math.Floor(finalBox.X));
            int boxY = (int)Math.Max(0, Math.Floor(finalBox.Y));
            int boxW = (int)Math.Min(w - boxX, Math.Ceiling(finalBox.Width));
            int boxH = (int)Math.Min(h - boxY, Math.Ceiling(finalBox.Height));

            boxW = Math.Max(36, boxW);
            boxH = Math.Max(26, boxH);
            if ( boxX + boxW > w ) boxX = Math.Max(0, w - boxW);
            if ( boxY + boxH > h ) boxY = Math.Max(0, h - boxH);

            // Final Area check (Under NO circumstances allow > 25% area!)
            if ( ((double)boxW * boxH) > maxAllowedArea )
            {
                RecordDebugBox(new RectangleF(boxX, boxY, boxW, boxH), false, "MaxAreaExceeded");
                continue;
            }

            Rectangle cropRect = new(boxX, boxY, boxW, boxH);

            // Crop image and encode as JPEG
            using Bitmap cropBmp = new(boxW, boxH, PixelFormat.Format32bppArgb);
            using ( Graphics g = Graphics.FromImage(cropBmp) )
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(screenBmp, new Rectangle(0, 0, boxW, boxH), cropRect, GraphicsUnit.Pixel);
            }

            byte[] jpegBytes;
            using ( var ms = new MemoryStream() )
            {
                cropBmp.Save(ms, JpegCodec, JpegParams);
                jpegBytes = ms.ToArray();
            }

            string visualHash = ComputeVisualHash(cropBmp);
            (Color bg, Color fg) = SampleCropColors(cropBmp);

            RectangleF boundsRect = new(boxX, boxY, boxW, boxH);
            var block = new MergedTextBlock
            {
                Id = Guid.NewGuid().ToString("N"),
                CropId = cropId++,
                Bounds = boundsRect,
                SmoothedBounds = boundsRect,
                CropJpegBytes = jpegBytes,
                VisualHash = visualHash,
                SampledBgColor = bg,
                SampledFgColor = fg,
                RawOcrText = $"[Balloon #{cropId - 1}]",
                NormalizedKey = $"vhash_{visualHash}",
                LineCount = Math.Max(1, (int)Math.Round(boxH / 22.0)),
                AverageLineHeight = Math.Max(16f, boxH / 3.0f),
                LastSeenUtc = DateTime.UtcNow
            };

            resultBlocks.Add(block);
            RecordDebugBox(boundsRect, true, $"Accepted #{block.CropId}");
        }

        // Step 7: Resolve vertical overlaps with safe clamp guard (User Rule 3)
        ResolveVerticalOverlaps(resultBlocks);

        // User Rule 2b: Return ALL qualifying balloons in natural manga reading order (Top-to-bottom, right-to-left)
        return resultBlocks;
    }

    /// <summary>
    /// Merges closely stacked lines belonging to the same speech bubble.
    /// STRICTLY prevents merging across separate speech balloons by capping maximum area at 25% of window.
    /// </summary>
    private static List<Rectangle> ClusterAndMergeCandidateBoxes(
        List<Rectangle> boxes,
        int frameW,
        int frameH,
        double maxAllowedArea,
        int maxAllowedW,
        int maxAllowedH)
    {
        if ( boxes.Count <= 1 )
            return boxes;

        bool changed = true;
        var current = new List<Rectangle>(boxes);

        while ( changed )
        {
            changed = false;
            for ( int i = 0; i < current.Count; i++ )
            {
                for ( int j = i + 1; j < current.Count; j++ )
                {
                    Rectangle a = current[i];
                    Rectangle b = current[j];

                    Rectangle union = Rectangle.Union(a, b);
                    double unionArea = (double)union.Width * union.Height;

                    // User Rule 2a: NEVER merge if resulting union exceeds 25% of window area or max dimensions
                    if ( unionArea > maxAllowedArea || union.Width > maxAllowedW || union.Height > maxAllowedH )
                        continue;

                    // Check if two boxes are lines inside the SAME speech bubble:
                    // 1. Direct overlap
                    bool overlaps = a.IntersectsWith(b);

                    // 2. Vertically adjacent lines inside the same speech bubble
                    int vGap = Math.Max(0, Math.Max(a.Top - b.Bottom, b.Top - a.Bottom));
                    int hOverlap = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
                    int minW = Math.Min(a.Width, b.Width);
                    float cxA = a.Left + a.Width * 0.5f;
                    float cxB = b.Left + b.Width * 0.5f;
                    float centerDistanceX = Math.Abs(cxA - cxB);

                    // Merge if lines are stacked inside the same balloon (gap <= 32px) and horizontally overlapping
                    bool sameBubbleLines = vGap <= 32 && (hOverlap >= minW * 0.20 || centerDistanceX <= Math.Max(a.Width, b.Width) * 0.55);

                    if ( overlaps || sameBubbleLines )
                    {
                        current[i] = union;
                        current.RemoveAt(j);
                        changed = true;
                        break;
                    }
                }
                if ( changed ) break;
            }
        }

        return current;
    }

    /// <summary>
    /// Expands candidate text bounding box using Connected Component Flood-Fill on the white speech balloon
    /// background until it encounters the dark outline of the balloon or panel borders.
    /// Adds 12-15px padding to ensure top/bottom lines and large fonts (like "SPIES!?") are 100% captured.
    /// </summary>
    private static RectangleF ExpandBoundsToBalloonContour(
        Rectangle textRect,
        byte[] luma,
        int gw,
        int gh,
        int S,
        int frameW,
        int frameH,
        double maxAllowedArea,
        int maxAllowedW,
        int maxAllowedH,
        bool isSubRegion = false)
    {
        int seedMinX = Math.Clamp(textRect.Left / S, 0, gw - 1);
        int seedMaxX = Math.Clamp(textRect.Right / S, 0, gw - 1);
        int seedMinY = Math.Clamp(textRect.Top / S, 0, gh - 1);
        int seedMaxY = Math.Clamp(textRect.Bottom / S, 0, gh - 1);

        int minX = seedMinX, maxX = seedMaxX;
        int minY = seedMinY, maxY = seedMaxY;

        var queue = new Queue<int>();
        var visited = new HashSet<int>();

        // Find white interior seed points in and immediately surrounding the candidate text box
        for ( int gy = Math.Max(0, seedMinY - 2); gy <= Math.Min(gh - 1, seedMaxY + 2); gy++ )
        {
            int row = gy * gw;
            for ( int gx = Math.Max(0, seedMinX - 2); gx <= Math.Min(gw - 1, seedMaxX + 2); gx++ )
            {
                if ( luma[row + gx] >= 180 )
                {
                    int idx = row + gx;
                    if ( visited.Add(idx) )
                    {
                        queue.Enqueue(idx);
                    }
                }
            }
        }

        // Flood-fill white balloon region until hitting dark balloon contour lines (luma < 155)
        while ( queue.Count > 0 )
        {
            int curr = queue.Dequeue();
            int cy = curr / gw;
            int cx = curr % gw;

            if ( cx < minX ) minX = cx;
            if ( cx > maxX ) maxX = cx;
            if ( cy < minY ) minY = cy;
            if ( cy > maxY ) maxY = cy;

            // Safety limits against expanding past maximum allowed balloon size
            if ( (maxX - minX + 1) * S > maxAllowedW || (maxY - minY + 1) * S > maxAllowedH )
                break;

            if ( ((double)(maxX - minX + 1) * (maxY - minY + 1) * S * S) > maxAllowedArea )
                break;

            // 4-way neighbors
            int nLeft = curr - 1;
            if ( cx > 0 && luma[nLeft] >= 168 && visited.Add(nLeft) )
                queue.Enqueue(nLeft);

            int nRight = curr + 1;
            if ( cx < gw - 1 && luma[nRight] >= 168 && visited.Add(nRight) )
                queue.Enqueue(nRight);

            int nUp = curr - gw;
            if ( cy > 0 && luma[nUp] >= 168 && visited.Add(nUp) )
                queue.Enqueue(nUp);

            int nDown = curr + gw;
            if ( cy < gh - 1 && luma[nDown] >= 168 && visited.Add(nDown) )
                queue.Enqueue(nDown);
        }

        // Add 12-15px safe margin padding (14px) around full speech balloon contour
        const int PAD = 14;
        float left = Math.Max(0, minX * S - PAD);
        float top = Math.Max(0, minY * S - PAD);
        float right = Math.Min(frameW, (maxX + 1) * S + PAD);
        float bottom = Math.Min(frameH, (maxY + 1) * S + PAD);

        float w = right - left;
        float h = bottom - top;

        // User Step 2: Bubble Leak Guard
        // a) If Bounding Box after Flood-Fill has width or height > 35% of screen size,
        //    OR if area increased by > 3.0x the original text bounding box area,
        //    consider it a "Leak Detected"!
        // b) When a leak occurs, cancel flood-fill and revert immediately to Tight Text Bounds + 8-10px (9px) padding
        double origArea = (double)textRect.Width * textRect.Height;
        double expandedArea = (double)w * h;
        bool isLeak = (!isSubRegion && ((w > frameW * 0.35f) || (h > frameH * 0.35f))) ||
                      (origArea > 0 && expandedArea > origArea * 3.0) ||
                      (expandedArea > maxAllowedArea) ||
                      (w > maxAllowedW) ||
                      (h > maxAllowedH);

        if ( isLeak )
        {
            const int TIGHT_PAD = 9; // 8-10px tight safe padding
            left = Math.Max(0, textRect.Left - TIGHT_PAD);
            top = Math.Max(0, textRect.Top - TIGHT_PAD);
            w = Math.Min(frameW - left, textRect.Width + TIGHT_PAD * 2);
            h = Math.Min(frameH - top, textRect.Height + TIGHT_PAD * 2);
        }

        return new RectangleF(left, top, Math.Max(36f, w), Math.Max(26f, h));
    }

    private sealed class BalloonCandidate
    {
        public RectangleF TextBounds { get; set; }
        public RectangleF ExpandedBounds { get; set; }
    }

    /// <summary>
    /// Resolves vertical overlaps between stacked speech balloons (Double Bubbles).
    /// Enforces User Rule 3:
    /// - Cancels clamping if height is reduced below 60% of original height (never slices thin).
    /// - If vertical overlap >= 30%, retains full height instead of slicing.
    /// - Enforces Min Box Height >= 45px.
    /// </summary>
    private static void ResolveVerticalOverlaps(List<MergedTextBlock> blocks)
    {
        if ( blocks.Count <= 1 ) return;

        blocks.Sort((a, b) => a.Bounds.Top.CompareTo(b.Bounds.Top));

        for ( int i = 0; i < blocks.Count; i++ )
        {
            for ( int j = i + 1; j < blocks.Count; j++ )
            {
                var upper = blocks[i];
                var lower = blocks[j];

                float upperBottom = upper.Bounds.Bottom;
                float lowerTop = lower.Bounds.Top;

                // If upper balloon extends into lower balloon vertically
                if ( upperBottom > lowerTop + 1.0f )
                {
                    // Check if they also overlap horizontally
                    float hOverlap = Math.Min(upper.Bounds.Right, lower.Bounds.Right) -
                                     Math.Max(upper.Bounds.Left, lower.Bounds.Left);
                    float minW = Math.Min(upper.Bounds.Width, lower.Bounds.Width);

                    if ( hOverlap >= minW * 0.15f )
                    {
                        float vOverlap = upperBottom - lowerTop;
                        float minH = Math.Min(upper.Bounds.Height, lower.Bounds.Height);

                        // User Rule 3: If vertical overlap >= 30%, do not slice (retain full height)
                        if ( vOverlap >= minH * 0.30f )
                        {
                            continue;
                        }

                        // Midpoint between upper box bottom and lower box top
                        float midY = (upperBottom + lowerTop) * 0.5f;

                        float origUpperH = upper.Bounds.Height;
                        float origLowerH = lower.Bounds.Height;
                        float newUpperH = midY - upper.Bounds.Top;
                        float lowerBottom = lower.Bounds.Bottom;
                        float newLowerH = lowerBottom - midY;

                        // User Rule 3: Cancel clamping if height reduced below 60% of original (lost > 40%),
                        // or if resulting height is less than Min Height (45px)
                        if ( newUpperH < origUpperH * 0.60f || newLowerH < origLowerH * 0.60f ||
                             newUpperH < 45f || newLowerH < 45f )
                        {
                            continue; // Retain original full height!
                        }

                        upper.Bounds = new RectangleF(upper.Bounds.Left, upper.Bounds.Top, upper.Bounds.Width, Math.Max(45f, newUpperH));
                        upper.SmoothedBounds = upper.Bounds;

                        lower.Bounds = new RectangleF(lower.Bounds.Left, midY, lower.Bounds.Width, Math.Max(45f, newLowerH));
                        lower.SmoothedBounds = lower.Bounds;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Computes a fast 64-bit dHash (difference hash) for visual caching of cropped speech bubbles.
    /// Identical or nearly identical speech bubbles yield matching visual hashes, hitting cache instantly.
    /// </summary>
    public static string ComputeVisualHash(Bitmap cropBmp)
    {
        // Downsample to 9x8 grayscale to produce 64 bit difference hash
        using Bitmap small = new(9, 8, PixelFormat.Format32bppArgb);
        using ( Graphics g = Graphics.FromImage(small) )
        {
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(cropBmp, 0, 0, 9, 8);
        }

        ulong hash = 0;
        int bit = 0;
        for ( int y = 0; y < 8; y++ )
        {
            for ( int x = 0; x < 8; x++ )
            {
                Color pLeft = small.GetPixel(x, y);
                Color pRight = small.GetPixel(x + 1, y);

                int lumaL = (pLeft.R * 77 + pLeft.G * 150 + pLeft.B * 29) >> 8;
                int lumaR = (pRight.R * 77 + pRight.G * 150 + pRight.B * 29) >> 8;

                if ( lumaL > lumaR )
                {
                    hash |= (1UL << bit);
                }
                bit++;
            }
        }

        return hash.ToString("X16");
    }

    /// <summary>
    /// Samples dominant background color from edge pixels and foreground color from center text pixels.
    /// </summary>
    private static (Color bg, Color fg) SampleCropColors(Bitmap crop)
    {
        try
        {
            int w = crop.Width;
            int h = crop.Height;

            // Sample edge pixels for background
            long bgR = 0, bgG = 0, bgB = 0;
            int count = 0;

            for ( int x = 0; x < w; x += Math.Max(1, w / 8) )
            {
                Color topP = crop.GetPixel(x, 0);
                Color botP = crop.GetPixel(x, h - 1);
                bgR += topP.R + botP.R;
                bgG += topP.G + botP.G;
                bgB += topP.B + botP.B;
                count += 2;
            }

            for ( int y = 0; y < h; y += Math.Max(1, h / 6) )
            {
                Color lP = crop.GetPixel(0, y);
                Color rP = crop.GetPixel(w - 1, y);
                bgR += lP.R + rP.R;
                bgG += lP.G + rP.G;
                bgB += lP.B + rP.B;
                count += 2;
            }

            Color bg = count > 0
                ? Color.FromArgb(250, (int)(bgR / count), (int)(bgG / count), (int)(bgB / count))
                : Color.FromArgb(250, 255, 255, 255);

            int bgLuma = (bg.R * 77 + bg.G * 150 + bg.B * 29) >> 8;
            Color fg = bgLuma >= 140
                ? Color.FromArgb(255, 15, 23, 42) // Dark text for light balloon
                : Color.FromArgb(255, 250, 250, 250); // White text for dark dialogue box

            return (bg, fg);
        }
        catch
        {
            return (Color.FromArgb(250, 255, 255, 255), Color.FromArgb(255, 15, 23, 42));
        }
    }
}
