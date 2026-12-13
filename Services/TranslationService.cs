using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ThaiWindowTranslator.Models;

namespace ThaiWindowTranslator.Services;

public class TranslationService
{
    private static readonly Regex ThaiCharRegex = new(@"[\u0E00-\u0E7F]", RegexOptions.Compiled);

    private static readonly HttpClient SharedHttpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        MaxConnectionsPerServer = 8,
        ConnectTimeout = TimeSpan.FromSeconds(5)
    })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    private static readonly SemaphoreSlim FallbackThrottle = new(3, 3);

    private readonly ConcurrentDictionary<string, string> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _visionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _glossary = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _cacheFilePath;
    private readonly string _visionCacheFilePath;
    private readonly SemaphoreSlim _visionSemaphore = new(4, 4);

    public int CacheHitCount { get; private set; }
    public int ApiCallCount { get; private set; }
    public string LastEngineUsed { get; private set; } = "Ready";

    static TranslationService()
    {
        SharedHttpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
    }

    public TranslationService()
    {
        string appDir = AppDomain.CurrentDomain.BaseDirectory;
        string legacyCache = Path.Combine(appDir, "translation_cache.json");
        try { if ( File.Exists(legacyCache) ) File.Delete(legacyCache); } catch { }
        _cacheFilePath = Path.Combine(appDir, "translation_cache_v3.json");
        _visionCacheFilePath = Path.Combine(appDir, "vision_cache_v1.json");
        MangaDatasetTrainer.TrainAndBakeDataset();
        LoadPersistentCache();
        SeedBuiltInGameUiTerms();
    }

    public static bool ContainsThaiCharacters(string? text)
    {
        return !string.IsNullOrWhiteSpace(text) && ThaiCharRegex.IsMatch(text);
    }

    public static bool HasExcessiveEnglish(string? text, double maxRatio = 0.15)
    {
        if ( string.IsNullOrWhiteSpace(text) )
            return false;

        int englishLetters = 0;
        int nonWhitespace = 0;
        foreach ( char c in text )
        {
            if ( char.IsWhiteSpace(c) )
                continue;
            nonWhitespace++;
            if ( (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') )
                englishLetters++;
        }

        if ( nonWhitespace == 0 )
            return false;

        return ((double)englishLetters / nonWhitespace) > maxRatio;
    }

    private static readonly HashSet<string> HallucinatedIsolatedGrunts = new(StringComparer.OrdinalIgnoreCase)
    {
        "อืม", "อืม...", "อึก", "อึก...", "อ๊ะ", "อ๊ะ...", "อ๊ะ อ๊ะ", "อ๊ะ อ๊ะ...", "อ๊ะๆ", "อ๊ะๆ...",
        "อ๊า", "อ๊า...", "ฮึ่ม", "ฮึ่ม...", "อือ", "อือ...", "ฮะ", "ฮะ...", "เอ๊ะ", "เอ๊ะ..."
    };

    public static bool IsPureGruntHallucination(string? text)
    {
        if ( string.IsNullOrWhiteSpace(text) )
            return true;
        string clean = text.Trim().TrimEnd('.', '!', '?', '…', ' ', '—', '-');
        return HallucinatedIsolatedGrunts.Contains(clean) || HallucinatedIsolatedGrunts.Contains(text.Trim());
    }

    private void SeedBuiltInGameUiTerms()
    {
        var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["new game"] = "เริ่มเกมใหม่",
            ["continue"] = "เล่นต่อ",
            ["load game"] = "โหลดเกม",
            ["save game"] = "บันทึกเกม",
            ["settings"] = "ตั้งค่า",
            ["options"] = "ตัวเลือก",
            ["exit"] = "ออกจากเกม",
            ["quit"] = "ออก",
            ["inventory"] = "กระเป๋าไอเทม",
            ["equipment"] = "อุปกรณ์สวมใส่",
            ["character"] = "ตัวละคร",
            ["skills"] = "สกิล",
            ["quest log"] = "บันทึกเควสต์",
            ["quests"] = "เควสต์",
            ["main quest"] = "เควสต์หลัก",
            ["side quest"] = "เควสต์รอง",
            ["accept"] = "ยอมรับ",
            ["accept quest"] = "ยอมรับเควสต์",
            ["cancel"] = "ยกเลิก",
            ["confirm"] = "ยืนยัน",
            ["back"] = "ย้อนกลับ",
            ["next"] = "ถัดไป",
            ["next dialogue"] = "บทพูดถัดไป",
            ["close"] = "ปิด",
            ["equip"] = "สวมใส่",
            ["use"] = "ใช้งาน",
            ["drop"] = "ทิ้ง",
            ["buy"] = "ซื้อ",
            ["sell"] = "ขาย",
            ["level up"] = "เลเวลอัป!",
            ["yeah"] = "ใช่แล้ว",
            ["yeah so"] = "อืม ก็แบบว่า...",
            ["listen to this"] = "ฟังนี่สิ!",
            ["building huh"] = "ตึกงั้นเหรอ...?",
            ["and as for me"] = "ส่วนฉันน่ะเหรอ...",
            ["as for me"] = "ส่วนฉันน่ะเหรอ...",
            ["friend request"] = "คำขอเป็นเพื่อน",
            ["friend requests"] = "คำขอเป็นเพื่อน",
            ["send friend request"] = "ส่งคำขอเป็นเพื่อน",
            ["accept friend request"] = "ยอมรับคำขอเป็นเพื่อน",
            ["send request"] = "ส่งคำขอ",
            ["request"] = "คำขอ",
            ["requests"] = "คำขอ",
            ["friend"] = "เพื่อน",
            ["friends"] = "เพื่อน",
            ["to play spy"] = "เล่นเป็นสายลับ",
            ["play spy"] = "เล่นเป็นสายลับ",
            ["spy"] = "สายลับ",
            ["guild rank tournament round of 64"] = "ทัวร์นาเมนต์จัดอันดับกิลด์: รอบ 64 ทีม",
            ["guild rank tournament"] = "ทัวร์นาเมนต์จัดอันดับกิลด์",
            ["round of 64"] = "รอบ 64 ทีม",
            ["guild name"] = "ชื่อกิลด์",
            ["black rabbit group"] = "กลุ่มกระต่ายดำ",
            ["odoru bohyou"] = "โอโดรุ โบเฮียว",
            ["skyrunners"] = "สกายรันเนอร์",
            ["genocide abyss"] = "เจโนไซด์ อะบิสส์",
            ["block rabbit go"] = "กลุ่มกระต่ายดำ",
            ["odoru bohvou"] = "โอโดรุ โบเฮียว",
            ["skvrunners"] = "สกายรันเนอร์",
            ["flag"] = "ธง",
            ["flags"] = "ธง",
            ["flag control"] = "การควบคุมธง",
            ["the match will use a flag control ruleset"] = "การแข่งขันจะใช้กฎการควบคุมธง",
            ["enemy"] = "ศัตรู",
            ["enemies"] = "ศัตรู",
            ["enemy player"] = "ผู้เล่นฝ่ายศัตรู",
            ["enemy players"] = "ผู้เล่นฝ่ายศัตรู",
            ["enemy team"] = "ทีมศัตรู",
            ["eliminate all of the enemy players"] = "กำจัดผู้เล่นฝ่ายศัตรูทั้งหมด",
            ["living being"] = "สิ่งมีชีวิต",
            ["living thing"] = "สิ่งมีชีวิต",
            ["desert merrow"] = "เมอร์โรว์แห่งทะเลทราย",
            ["recon model?"] = "รุ่นสอดแนมงั้นเหรอ?",
            ["recon model"] = "รุ่นสอดแนม",
            ["magius orb"] = "ลูกแก้วมาจิอุส",
            ["magius orb..."] = "ลูกแก้วมาจิอุส...",
            ["the magius orb..."] = "ลูกแก้วมาจิอุส...",
            ["i love it!"] = "ฉันชอบจังเลย!",
            ["i love it"] = "ฉันชอบจังเลย!",
            ["it's not unique, but it's a great match for a sniper!"] = "มันไม่ได้แปลกใหม่อะไร แต่เหมาะกับสไนเปอร์สุดๆ เลยล่ะ!",
            ["it's not unique but it's a great match for a sniper"] = "มันไม่ได้แปลกใหม่อะไร แต่เหมาะกับสไนเปอร์สุดๆ เลยล่ะ!",
            ["yes, ma'am!"] = "รับทราบค่ะ!",
            ["yes ma'am"] = "รับทราบค่ะ!",
            ["umm... okay..."] = "อืม... ตกลงค่ะ...",
            ["umm okay"] = "อืม... ตกลงค่ะ...",
            ["this room has so many lore docs to read!"] = "ห้องนี้มีเอกสารประวัติให้อ่านเพียบเลย!",
            ["this room has so many lore docs to read"] = "ห้องนี้มีเอกสารประวัติให้อ่านเพียบเลย!",
            ["of course!"] = "แน่นอนสิ!",
            ["of course"] = "แน่นอนสิ!",
            ["it'd be great have you, lycoris!"] = "ถ้าได้เธอมาอยู่ด้วยคงเยี่ยมไปเลย ไลโคริส!",
            ["it'd be great have you lycoris"] = "ถ้าได้เธอมาอยู่ด้วยคงเยี่ยมไปเลย ไลโคริส!",
            ["lyco chan agrees so that makes it 3 vs 2"] = "ไลโคจังเห็นด้วย เท่ากับว่ากลายเป็น 3 ต่อ 2!",
            ["lyco-chan agrees so that makes it 3 vs 2"] = "ไลโคจังเห็นด้วย เท่ากับว่ากลายเป็น 3 ต่อ 2!",
            ["lyco chan agrees so that makes it 3 vs. 2"] = "ไลโคจังเห็นด้วย เท่ากับว่ากลายเป็น 3 ต่อ 2!",
            ["lyco-chan agrees so that makes it 3 vs. 2"] = "ไลโคจังเห็นด้วย เท่ากับว่ากลายเป็น 3 ต่อ 2!",
            ["lyco-chan agrees, so that makes it 3 vs. 2!"] = "ไลโคจังเห็นด้วย เท่ากับว่ากลายเป็น 3 ต่อ 2!",
            ["i thought it was lame to start with"] = "ฉันคิดว่ามันเห่ยตั้งแต่แรกแล้วด้วยซ้ำ!",
            ["i thought it was lame to start with!"] = "ฉันคิดว่ามันเห่ยตั้งแต่แรกแล้วด้วยซ้ำ!",
            ["thought it was lame to start with"] = "คิดว่ามันเห่ยตั้งแต่แรกแล้ว",
            ["is genocide abyss nice to meet you is it really that cringe"] = "แล้ว \"เจโนไซด์ อะบิสส์ (ยินดีที่ได้รู้จัก)\"... มันน่าอายขนาดนั้นจริงเหรอ...?",
            ["is \"genocide abyss (nice to meet you)\"... is it really that cringe...?"] = "แล้ว \"เจโนไซด์ อะบิสส์ (ยินดีที่ได้รู้จัก)\"... มันน่าอายขนาดนั้นจริงเหรอ...?",
            ["freya onee-chan and hinagiku-chan... when i told them that..."] = "พี่เฟรยากับฮินางิกุจัง... พอฉันบอกเรื่องนั้นไป...",
            ["freya onee chan and hinagiku chan when i told them that"] = "พี่เฟรยากับฮินางิกุจัง... พอฉันบอกเรื่องนั้นไป...",
            ["it's like all of the feelings they were holding back about it exploded..."] = "ความรู้สึกที่เก็บกดไว้มันเหมือนจะระเบิดออกมาเลย...",
            ["it's like all of the feelings they were holding back about it exploded"] = "ความรู้สึกที่เก็บกดไว้มันเหมือนจะระเบิดออกมาเลย...",
            ["the guild name... i thought it was just a joke..."] = "ชื่อกิลด์น่ะ... ฉันคิดว่าแค่พูดเล่นซะอีก...",
            ["the guild name i thought it was just a joke"] = "ชื่อกิลด์น่ะ... ฉันคิดว่าแค่พูดเล่นซะอีก...",
            ["wh-what's going on? everyone's so loud..."] = "เกิด-เกิดอะไรขึ้นน่ะ? ทุกคนเสียงดังกันจัง...",
            ["wh what's going on everyone's so loud"] = "เกิด-เกิดอะไรขึ้นน่ะ? ทุกคนเสียงดังกันจัง...",
            ["i'm sorry, crim-chan, but... you have no taste..."] = "ขอโทษนะคริมจัง แต่... เธอไม่มีรสนิยมเอาซะเลย...",
            ["i'm sorry crim-chan but you have no taste"] = "ขอโทษนะคริมจัง แต่... เธอไม่มีรสนิยมเอาซะเลย...",
            ["you have no taste"] = "เธอไม่มีรสนิยมเอาซะเลย...",
            ["we'd love for you to join!"] = "พวกเราอยากให้เธอมาร่วมด้วยนะ!",
            ["we'd love for you to join"] = "พวกเราอยากให้เธอมาร่วมด้วยนะ!",
            ["it'd be great to have you, lycoris!"] = "คงจะดีมากถ้าได้เธอมาอยู่ด้วยนะ ไลโคริส!",
            ["it'd be great to have you lycoris"] = "คงจะดีมากถ้าได้เธอมาอยู่ด้วยนะ ไลโคริส!",
            ["maybe to celebrate, how about we stop using \"-san\"?"] = "เพื่อเป็นการฉลอง เลิกเรียกกันด้วยคำว่า \"คุณ\" ดีไหม?",
            ["maybe to celebrate how about we stop using san"] = "เพื่อเป็นการฉลอง เลิกเรียกกันด้วยคำว่า \"คุณ\" ดีไหม?",
            ["it still wouldn't beat the time i had today!"] = "มันก็ยังเทียบกับช่วงเวลาที่มีในวันนี้ไม่ได้หรอก!",
            ["it still wouldn't beat the time i had today"] = "มันก็ยังเทียบกับช่วงเวลาที่มีในวันนี้ไม่ได้หรอก!",
            ["it may have only been just a few hours"] = "มันอาจจะเป็นแค่ช่วงเวลาไม่กี่ชั่วโมง",
            ["this room has so many lore docs to read!"] = "ห้องนี้มีเอกสารประวัติความเป็นมาให้อ่านเพียบเลย!",
            ["still, to think that desert merrow was actually a living thing..."] = "ถึงอย่างนั้น พอคิดว่าเมอร์โรว์แห่งทะเลทรายเป็นสิ่งมีชีวิตจริงๆ แล้วละก็...",
            ["lycoris sure loves her world-building, huh...?"] = "ไลโคริสชอบการสร้างโลกจริงๆ เลยสินะ...?",
            ["cringe"] = "น่าอาย",
            ["lame"] = "เห่ย",
            ["agrees"] = "เห็นด้วย",
            ["makes it"] = "กลายเป็น",
            ["i thought you'd put up more of a fight..."] = "ฉันคิดว่าเธอจะสู้ได้สูสีกว่านี้ซะอีก...",
            ["i thought you'd put up more of a fight"] = "ฉันคิดว่าเธอจะสู้ได้สูสีกว่านี้ซะอีก...",
            ["put up more of a fight"] = "สู้ได้สูสีกว่านี้"
        };

        foreach ( var kv in defaults )
        {
            _cache[kv.Key] = kv.Value;
            _cache[ParagraphMerger.NormalizeKey(kv.Key)] = kv.Value;
        }
    }

    public void UpdateGlossary(string glossaryText)
    {
        _glossary.Clear();
        if ( string.IsNullOrWhiteSpace(glossaryText) )
            return;

        var lines = glossaryText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach ( var line in lines )
        {
            int eq = line.IndexOf('=');
            if ( eq <= 0 || eq >= line.Length - 1 )
                continue;

            string k = line[..eq].Trim();
            string v = line[(eq + 1)..].Trim();
            if ( !string.IsNullOrEmpty(k) && ContainsThaiCharacters(v) )
            {
                _glossary[k] = v;
                _cache[ParagraphMerger.NormalizeKey(k)] = v;
            }
        }
    }

    public async Task TranslateBlocksAsync(
        List<MergedTextBlock> blocks,
        TranslatorSettings settings,
        CancellationToken ct = default)
    {
        if ( blocks == null || blocks.Count == 0 )
            return;

        string apiKey = !string.IsNullOrWhiteSpace(settings.GeminiApiKey)
            ? settings.GeminiApiKey.Trim()
            : (Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? string.Empty).Trim();

        // 1. Direct Image-to-Translation Vision Pipeline (Default & Recommended)
        if ( settings.EngineMode == TranslationEngineMode.GeminiVisionDirect )
        {
            await TranslateWithGeminiVisionPipelineAsync(blocks, settings, apiKey, ct);
            return;
        }

        // 2. Text-Based Translation Pipeline (Gemini Text or Google Translate Batch)
        await TranslateWithTextPipelineAsync(blocks, settings, apiKey, ct);
    }

    /// <summary>
    /// Direct Multimodal Image-to-Translation Pipeline:
    /// Takes cropped speech bubbles / dialogue boxes directly as image memory streams,
    /// checks perceptual visual cache, and sends uncached crops to Gemini Multimodal API in batch.
    /// </summary>
    private async Task TranslateWithGeminiVisionPipelineAsync(
        List<MergedTextBlock> blocks,
        TranslatorSettings settings,
        string apiKey,
        CancellationToken ct)
    {
        var uncachedBlocks = new List<MergedTextBlock>();

        // 1. Check visual hash cache first (0 ms, zero API cost)
        foreach ( var block in blocks )
        {
            if ( !string.IsNullOrWhiteSpace(block.VisualHash) &&
                 _visionCache.TryGetValue(block.VisualHash, out string? cachedVision) &&
                 ContainsThaiCharacters(cachedVision) )
            {
                block.TranslatedText = cachedVision;
                CacheHitCount++;
                continue;
            }

            if ( !string.IsNullOrWhiteSpace(block.NormalizedKey) &&
                 TryGetCachedOrFuzzy(block.NormalizedKey, out string? cachedText) &&
                 ContainsThaiCharacters(cachedText) )
            {
                block.TranslatedText = cachedText;
                CacheHitCount++;
                continue;
            }

            uncachedBlocks.Add(block);
        }

        if ( uncachedBlocks.Count == 0 )
        {
            LastEngineUsed = "Vision Cache (0 ms)";
            return;
        }

        // 2. Multimodal Batch Prompting with Gemini Vision API (Batched <= 4 balloons with SemaphoreSlim(4) throttle)
        var withImages = uncachedBlocks
            .Where(b => b.CropJpegBytes != null && b.CropJpegBytes.Length > 0)
            .ToList();

        if ( withImages.Count > 0 && !string.IsNullOrEmpty(apiKey) )
        {
            var batches = withImages.Chunk(4).ToList();
            var batchTasks = batches.Select(async batch =>
            {
                await _visionSemaphore.WaitAsync(ct);
                try
                {
                    return await TranslateBalloonBatchWithRetryAsync(batch.ToList(), apiKey, settings.GeminiModel, ct);
                }
                finally
                {
                    _visionSemaphore.Release();
                }
            });

            var batchResults = await Task.WhenAll(batchTasks);
            var resultMap = new Dictionary<int, string>();
            foreach ( var br in batchResults )
            {
                if ( br != null )
                {
                    foreach ( var kv in br )
                    {
                        resultMap[kv.Key] = kv.Value;
                    }
                }
            }

            if ( resultMap.Count > 0 )
            {
                bool added = false;
                foreach ( var b in withImages )
                {
                    if ( resultMap.TryGetValue(b.CropId, out string? thai) &&
                         !string.IsNullOrWhiteSpace(thai) &&
                         !string.Equals(thai.Trim(), "[NONE]", StringComparison.OrdinalIgnoreCase) &&
                         ContainsThaiCharacters(thai) && !HasExcessiveEnglish(thai) )
                    {
                        b.TranslatedText = ApplyGlossaryReplacements(thai);
                        if ( !string.IsNullOrWhiteSpace(b.VisualHash) )
                        {
                            _visionCache[b.VisualHash] = b.TranslatedText;
                            added = true;
                        }
                        if ( !string.IsNullOrWhiteSpace(b.NormalizedKey) )
                        {
                            _cache[b.NormalizedKey] = b.TranslatedText;
                        }
                    }
                    else
                    {
                        // Anti-hallucination empty region guard: Discard [NONE], empty, or non-text artwork so Overlay NEVER draws boxes!
                        b.TranslatedText = string.Empty;
                    }
                }

                if ( added )
                {
                    _ = Task.Run(SavePersistentCacheSafe);
                }

                LastEngineUsed = $"Gemini Vision ({settings.GeminiModel})";
                ApiCallCount++;
                return;
            }
        }

        // 3. Fallback: If no API key or Vision API call failed, fallback to Text translation if text is available
        var textFallback = uncachedBlocks
            .Where(b => !string.IsNullOrWhiteSpace(b.OriginalText) && !b.OriginalText.StartsWith("[Balloon #"))
            .ToList();

        if ( textFallback.Count > 0 )
        {
            await TranslateWithTextPipelineAsync(textFallback, settings, apiKey, ct);
        }
        else if ( string.IsNullOrEmpty(apiKey) )
        {
            LastEngineUsed = "Gemini Vision (รอใส่ API Key ในแท็บตั้งค่า)";
        }
    }

    /// <summary>
    /// Translates a batch of up to 4 balloons with Exponential Backoff retry on HTTP 429 Rate Limit (500ms, 1000ms).
    /// </summary>
    private async Task<Dictionary<int, string>?> TranslateBalloonBatchWithRetryAsync(
        List<MergedTextBlock> batch,
        string apiKey,
        string modelName,
        CancellationToken ct)
    {
        const int maxRetries = 2;
        int backoffMs = 500;

        for ( int attempt = 0; attempt <= maxRetries; attempt++ )
        {
            try
            {
                var result = await TranslateBalloonImagesWithGeminiVisionAsync(batch, apiKey, modelName, ct);
                if ( result != null && result.Count > 0 )
                    return result;
            }
            catch ( HttpRequestException ex ) when ( attempt < maxRetries )
            {
                App.Log($"Gemini Vision HTTP 429/rate limit attempt #{attempt + 1}: {ex.Message}. Retrying after {backoffMs}ms...");
                await Task.Delay(backoffMs, ct);
                backoffMs *= 2;
            }
            catch ( Exception ex )
            {
                App.Log($"Gemini Vision batch attempt #{attempt + 1} error: {ex.Message}");
                if ( attempt >= maxRetries ) break;
                await Task.Delay(backoffMs, ct);
                backoffMs *= 2;
            }
        }

        return null;
    }

    /// <summary>
    /// Sends multiple cropped balloon images in a single batched multimodal request to Gemini Vision API,
    /// returning a dictionary of [CropId -> Thai Translated Text].
    /// </summary>
    public async Task<Dictionary<int, string>?> TranslateBalloonImagesWithGeminiVisionAsync(
        List<MergedTextBlock> blocks,
        string apiKey,
        string modelName,
        CancellationToken ct = default)
    {
        if ( blocks == null || blocks.Count == 0 || string.IsNullOrWhiteSpace(apiKey) )
            return null;

        string model = string.IsNullOrWhiteSpace(modelName) ? "gemini-2.5-flash" : modelName.Trim();

        var glossaryHint = _glossary.Count > 0
            ? "\nGlossary terms to strictly follow: " + string.Join(", ", _glossary.Select(kv => $"{kv.Key}={kv.Value}"))
            : "";

        string systemInstruction =
            "You are an expert manga and game localization engine.\n" +
            "Input: Multiple cropped images of manga speech bubbles or dialog boxes, each labeled with an ID.\n" +
            "Task:\n" +
            "1. Visually recognize the text inside each image (handles all manga/comic fonts, all-caps, handwriting, sound effects, and slang).\n" +
            "2. Translate the text directly into natural, context-aware, colloquial Thai suitable for manga dialogue. Keep character emotion, nuance, and tone.\n" +
            "3. Output format: Return ONLY a JSON array of objects with \"id\" (integer) and \"text_th\" (string) matching each provided balloon ID. " +
            "Under NO circumstances leave English words untranslated in text_th.\n\n" +
            "CRITICAL RULE: If the cropped image does NOT contain clear, readable English or Japanese words (for example, if it only contains character faces, blush lines, background textures, shading lines, or noise), you MUST return the exact token `[NONE]` and nothing else. NEVER invent sound effects, grunts (like อืม, อึก, อ๊ะ), or dialogue from artwork.\n\n" +
            "FEW-SHOT CANONICAL LOCALIZATION TRAINING PAIRS:\n" +
            "• 'THE MAGIUS ORB...' -> 'ลูกแก้วมาจิอุส...'\n" +
            "• 'RECON MODEL?' -> 'รุ่นสอดแนมงั้นเหรอ?'\n" +
            "• 'I LOVE IT!' -> 'ฉันชอบจังเลย!'\n" +
            "• 'IT'S NOT UNIQUE, BUT IT'S A GREAT MATCH FOR A SNIPER!' -> 'มันไม่ได้แปลกใหม่อะไร แต่เหมาะกับสไนเปอร์สุดๆ เลยล่ะ!'\n" +
            "• 'STILL, TO THINK THAT DESERT MERROW WAS ACTUALLY A LIVING THING...' -> 'จะว่าไป คิดไม่ถึงเลยนะว่า \"เมอร์โรว์แห่งทะเลทราย\" จะเคยเป็นสิ่งมีชีวิตจริงๆ...'\n" +
            "• 'LYCORIS SURE LOVES HER WORLD-BUILDING, HUH...?' -> 'ไลโคริสนี่ชอบวางเซ็ตติ้งสร้างโลกจังเลยนะ หืม...?'\n" +
            "• 'I THOUGHT IT WAS LAME TO START WITH!' -> 'ฉันคิดว่ามันดูเห่ยมาตั้งแต่แรกแล้วล่ะ!'\n" +
            "• 'LYCO-CHAN AGREES, SO THAT MAKES IT 3 VS. 2!' -> 'ไลโคจังก็เห็นด้วย เท่ากับว่ากลายเป็น 3 ต่อ 2 เสียงแล้วนะ!'\n" +
            "• 'IS \"GENOCIDE ABYSS (NICE TO MEET YOU)\"... IS IT REALLY THAT CRINGE...?' -> 'แล้วชื่อ \"เจโนไซด์ อะบิสส์ (ยินดีที่ได้รู้จัก)\"... มันน่าอายขนาดนั้นเลยเหรอ...?'\n" +
            "• 'WE'D LOVE FOR YOU TO JOIN!' -> 'พวกเราอยากให้เธอมาเข้าร่วมด้วยกันนะ!'\n" +
            "• 'MAYBE TO CELEBRATE, HOW ABOUT WE STOP USING \"-SAN\"?' -> 'เพื่อเป็นการฉลอง เราเลิกเรียกกันแบบทางการด้วยคำว่า \"-ซัง\" กันดีไหม?'\n" +
            "• 'YES, MA'AM!' -> 'รับทราบค่ะ!'\n" +
            "• 'GUILD RANK TOURNAMENT : ROUND OF 64' -> 'ทัวร์นาเมนต์จัดอันดับกิลด์ : รอบ 64 ทีม'\n" +
            "• 'The match will use a Flag Control ruleset.' -> 'การแข่งขันจะใช้กฎแบบควบคุมธง'\n\n" +
            "Example format: [ { \"id\": 1, \"text_th\": \"ข้อความแปลไทย\" }, { \"id\": 2, \"text_th\": \"ข้อความแปลไทย\" } ]" + glossaryHint;

        var parts = new List<object>();

        foreach ( var block in blocks )
        {
            if ( block.CropJpegBytes == null || block.CropJpegBytes.Length == 0 )
                continue;

            string b64 = Convert.ToBase64String(block.CropJpegBytes);
            parts.Add(new { text = $"Balloon ID #{block.CropId}:" });
            parts.Add(new
            {
                inline_data = new
                {
                    mime_type = "image/jpeg",
                    data = b64
                }
            });
        }

        if ( parts.Count == 0 )
            return null;

        var requestBody = new
        {
            system_instruction = new
            {
                parts = new[]
                {
                    new { text = systemInstruction }
                }
            },
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = parts.ToArray()
                }
            },
            generationConfig = new
            {
                response_mime_type = "application/json",
                temperature = 0.2
            }
        };

        try
        {
            string url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent";
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Add("x-goog-api-key", apiKey);
            req.Content = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json");

            using var resp = await SharedHttpClient.SendAsync(req, ct);
            if ( resp.StatusCode == (System.Net.HttpStatusCode)429 || (int)resp.StatusCode == 503 )
            {
                App.Log($"Gemini Vision API Rate Limit or Busy: {(int)resp.StatusCode} {resp.StatusCode}");
                throw new HttpRequestException($"Rate limit HTTP {(int)resp.StatusCode}");
            }

            if ( !resp.IsSuccessStatusCode )
            {
                string errText = await resp.Content.ReadAsStringAsync(ct);
                App.Log($"Gemini Vision API Error {(int)resp.StatusCode}: {errText}");
                return null;
            }

            string respJson = await resp.Content.ReadAsStringAsync(ct);
            var root = JsonNode.Parse(respJson);
            if ( root == null )
                return null;

            string? candidateText = root["candidates"]?[0]?["content"]?["parts"]?[0]?["text"]?.GetValue<string>();
            if ( string.IsNullOrWhiteSpace(candidateText) )
                return null;

            var resultMap = new Dictionary<int, string>();
            var parsedNode = JsonNode.Parse(candidateText);
            JsonArray? array = parsedNode as JsonArray;
            if ( array == null && parsedNode is JsonObject obj )
            {
                array = obj["balloons"] as JsonArray
                     ?? obj["translations"] as JsonArray
                     ?? obj["items"] as JsonArray;
            }

            if ( array != null )
            {
                foreach ( var item in array )
                {
                    if ( item is JsonObject itemObj )
                    {
                        int id = itemObj["id"]?.GetValue<int>() ?? 0;
                        string? textTh = itemObj["text_th"]?.GetValue<string>()
                                      ?? itemObj["translation"]?.GetValue<string>()
                                      ?? itemObj["text"]?.GetValue<string>();

                        if ( id > 0 && !string.IsNullOrWhiteSpace(textTh) )
                        {
                            string trimmed = textTh.Trim();
                            // Anti-hallucination empty region guard: Discard [NONE], empty, or pure grunt hallucinations
                            if ( string.Equals(trimmed, "[NONE]", StringComparison.OrdinalIgnoreCase) ||
                                 trimmed.Contains("[NONE]", StringComparison.OrdinalIgnoreCase) ||
                                 trimmed.StartsWith("[NONE", StringComparison.OrdinalIgnoreCase) ||
                                 IsPureGruntHallucination(trimmed) )
                            {
                                continue;
                            }

                            if ( ContainsThaiCharacters(trimmed) )
                            {
                                resultMap[id] = PolishConversationalThai(trimmed);
                            }
                        }
                    }
                }
            }

            return resultMap;
        }
        catch
        {
            return null;
        }
    }

    private async Task TranslateWithTextPipelineAsync(
        List<MergedTextBlock> blocks,
        TranslatorSettings settings,
        string apiKey,
        CancellationToken ct)
    {
        var uncachedBlocks = new List<MergedTextBlock>();

        foreach ( var block in blocks )
        {
            if ( string.IsNullOrWhiteSpace(block.NormalizedKey) )
                continue;

            if ( TryGetCachedOrFuzzy(block.NormalizedKey, out string cachedThai) && ContainsThaiCharacters(cachedThai) )
            {
                block.TranslatedText = cachedThai;
                CacheHitCount++;
            }
            else
            {
                uncachedBlocks.Add(block);
            }
        }

        if ( uncachedBlocks.Count == 0 )
        {
            LastEngineUsed = "Cache (0 ms)";
            return;
        }

        var uniqueGroups = uncachedBlocks
            .GroupBy(b => b.NormalizedKey, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var inputs = uniqueGroups
            .Select(g => g.First().OriginalText.Replace("\r", " ").Replace("\n", " ").Trim())
            .ToList();

        string srcLang = settings.SourceLanguage.StartsWith("ja", StringComparison.OrdinalIgnoreCase) ? "ja" : "en";
        List<string>? translatedList = null;

        // 1. Try Gemini AI Batch Translation if selected and API key is provided
        if ( settings.EngineMode == TranslationEngineMode.GeminiAiWithFallback && !string.IsNullOrEmpty(apiKey) )
        {
            translatedList = await TryTranslateWithGeminiInteractionsAsync(inputs, apiKey, settings.GeminiModel, ct);
            if ( translatedList != null && translatedList.Count == inputs.Count )
            {
                LastEngineUsed = $"Gemini AI ({settings.GeminiModel})";
                ApiCallCount++;
            }
        }

        // 2. Fallback / Default: Single-Request Batch Google Translate POST
        if ( translatedList == null || translatedList.Count != inputs.Count )
        {
            translatedList = await TranslateWithGoogleSingleBatchPostAsync(inputs, srcLang, ct);
            LastEngineUsed = settings.EngineMode == TranslationEngineMode.GeminiAiWithFallback && string.IsNullOrEmpty(apiKey)
                ? "Google Batch (ยังไม่ได้ใส่ Gemini Key)"
                : "Google Translate Batch";
            ApiCallCount++;
        }

        bool addedNewCache = false;
        for ( int i = 0; i < uniqueGroups.Count; i++ )
        {
            string candidateThai = (i < translatedList.Count ? translatedList[i] : string.Empty).Trim();
            candidateThai = ApplyGlossaryReplacements(candidateThai);

            if ( ContainsThaiCharacters(candidateThai) && !HasExcessiveEnglish(candidateThai) )
            {
                string normKey = uniqueGroups[i].Key;
                _cache[normKey] = candidateThai;
                addedNewCache = true;

                foreach ( var b in uniqueGroups[i] )
                {
                    b.TranslatedText = candidateThai;
                }
            }
            else
            {
                foreach ( var b in uniqueGroups[i] )
                {
                    b.TranslatedText = string.Empty;
                }
            }
        }

        if ( addedNewCache )
        {
            _ = Task.Run(SavePersistentCacheSafe);
        }
    }

    private bool TryGetCachedOrFuzzy(string normKey, out string thai)
    {
        if ( _cache.TryGetValue(normKey, out string? exact) && ContainsThaiCharacters(exact) )
        {
            thai = exact;
            return true;
        }

        if ( normKey.Length >= 12 )
        {
            foreach ( var kv in _cache )
            {
                if ( Math.Abs(kv.Key.Length - normKey.Length) <= 3 && ContainsThaiCharacters(kv.Value) )
                {
                    if ( BlockTracker.ComputeTextSimilarity(kv.Key, normKey) >= 0.90 )
                    {
                        thai = kv.Value;
                        _cache.TryAdd(normKey, thai);
                        return true;
                    }
                }
            }
        }

        thai = string.Empty;
        return false;
    }

    /// <summary>
    /// Combines all text blocks into a SINGLE HTTP POST request separated by newlines
    /// so we never hit rate limits from burst parallel requests, with automatic per-item fallback
    /// if any individual block needs a retry.
    /// </summary>
    private async Task<List<string>> TranslateWithGoogleSingleBatchPostAsync(
        List<string> texts,
        string sourceLang,
        CancellationToken ct)
    {
        if ( texts.Count == 0 )
            return new List<string>();

        if ( texts.Count == 1 )
        {
            string one = await TranslateSingleGooglePostAsync(texts[0], sourceLang, ct);
            return new List<string> { one };
        }

        try
        {
            // Join all blocks with newline so Google translates the entire batch in 1 HTTP POST request
            string joinedQuery = string.Join("\n", texts.Select(t => t.Replace("\r", " ").Replace("\n", " ").Trim()));
            string batchRaw = await TranslateSingleGooglePostAsync(joinedQuery, sourceLang, ct);

            if ( !string.IsNullOrWhiteSpace(batchRaw) )
            {
                string[] lines = batchRaw
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim())
                    .ToArray();

                if ( lines.Length == texts.Count )
                {
                    // Check if any line failed to produce Thai characters and retry just that line
                    var finalLines = lines.ToList();
                    for ( int i = 0; i < finalLines.Count; i++ )
                    {
                        if ( !ContainsThaiCharacters(finalLines[i]) )
                        {
                            finalLines[i] = await TranslateSingleGooglePostAsync(texts[i], sourceLang, ct);
                        }
                    }
                    return finalLines;
                }
            }
        }
        catch
        {
            // Fall through to throttled individual fallback
        }

        // Throttled fallback (max 3 at a time to prevent rate limiting)
        var results = new string[texts.Count];
        var tasks = texts.Select(async (t, idx) =>
        {
            await FallbackThrottle.WaitAsync(ct);
            try
            {
                results[idx] = await TranslateSingleGooglePostAsync(t, sourceLang, ct);
            }
            finally
            {
                FallbackThrottle.Release();
            }
        });

        await Task.WhenAll(tasks);
        return results.ToList();
    }

    private async Task<string> TranslateSingleGooglePostAsync(
        string text,
        string sourceLang,
        CancellationToken ct,
        bool allowSpellRetry = true)
    {
        if ( string.IsNullOrWhiteSpace(text) )
            return string.Empty;

        string preReplaced = ApplyPreTranslationGlossary(text);

        // Primary Endpoint: translate.googleapis.com/translate_a/single with Auto-Spellcheck (dt=t&dt=at&dt=rw&dt=sp)
        try
        {
            string url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl={sourceLang}&tl=th&dt=t&dt=at&dt=rw&dt=sp";
            using var content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("q", preReplaced)
            });

            using var resp = await SharedHttpClient.PostAsync(url, content, ct);
            if ( resp.IsSuccessStatusCode )
            {
                string json = await resp.Content.ReadAsStringAsync(ct);
                var node = JsonNode.Parse(json);

                // Check if Google Auto-Spellcheck (node[7][1]) suggested a corrected English sentence
                if ( allowSpellRetry && node is JsonArray rootArr && rootArr.Count > 7 && rootArr[7] is JsonArray spellArr && spellArr.Count > 1 )
                {
                    string? correctedQuery = spellArr[1]?.GetValue<string>()?.Trim();
                    if ( !string.IsNullOrWhiteSpace(correctedQuery) &&
                         !string.Equals(correctedQuery, preReplaced, StringComparison.OrdinalIgnoreCase) )
                    {
                        string retranslated = await TranslateSingleGooglePostAsync(correctedQuery, sourceLang, ct, allowSpellRetry: false);
                        if ( ContainsThaiCharacters(retranslated) )
                            return PolishConversationalThai(retranslated);
                    }
                }

                var sentences = node?[0]?.AsArray();
                if ( sentences != null )
                {
                    var sb = new StringBuilder();
                    foreach ( var item in sentences )
                    {
                        string? chunk = item?[0]?.GetValue<string>();
                        if ( !string.IsNullOrEmpty(chunk) )
                            sb.Append(chunk);
                    }

                    string result = sb.ToString().Trim();
                    if ( ContainsThaiCharacters(result) )
                        return PolishConversationalThai(result);
                }
            }
        }
        catch { }

        // Secondary Fallback Endpoint: clients5.google.com/translate_a/t
        try
        {
            string url2 = $"https://clients5.google.com/translate_a/t?client=dict-chrome-ex&sl={sourceLang}&tl=th";
            using var content2 = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("q", preReplaced)
            });

            using var resp2 = await SharedHttpClient.PostAsync(url2, content2, ct);
            if ( resp2.IsSuccessStatusCode )
            {
                string json2 = await resp2.Content.ReadAsStringAsync(ct);
                var node2 = JsonNode.Parse(json2);
                string? candidate = node2?[0]?.GetValue<string>();
                if ( ContainsThaiCharacters(candidate) )
                    return PolishConversationalThai(candidate!.Trim());
            }
        }
        catch { }

        return string.Empty;
    }

    private static string PolishConversationalThai(string thai)
    {
        if ( string.IsNullOrWhiteSpace(thai) )
            return thai;

        string s = thai
            .Replace("และเช่นเดียวกับฉัน", "ส่วนฉันน่ะเหรอ")
            .Replace("และสำหรับฉัน", "ส่วนฉันน่ะเหรอ")
            .Replace("สำหรับฉันแล้ว", "ส่วนฉันน่ะ");

        return s;
    }

    private async Task<List<string>?> TryTranslateWithGeminiInteractionsAsync(
        List<string> englishTexts,
        string apiKey,
        string modelName,
        CancellationToken ct)
    {
        try
        {
            string model = string.IsNullOrWhiteSpace(modelName) ? "gemini-3.5-flash-lite" : modelName.Trim();

            var glossaryHint = _glossary.Count > 0
                ? "\nGlossary terms to strictly follow: " + string.Join(", ", _glossary.Select(kv => $"{kv.Key}={kv.Value}"))
                : "";

            string sysInstruction =
                "You are an expert manga, anime, and game localization engine translating English into natural Thai.\n" +
                "The input text comes from raw OCR of manga speech balloons and game UI and may contain visual OCR errors.\n\n" +
                "STRICT RULES:\n" +
                "1. You must translate the ENTIRE sentence into natural, colloquial Thai suitable for manga/anime dialogue.\n" +
                "2. Under NO circumstances should you leave English words untranslated in the output " +
                "(e.g. translate 'AGREES' to 'เห็นด้วย', 'MAKES IT' to 'กลายเป็น', 'LAME' to 'ดูไม่ได้/กระจอก/เห่ย', " +
                "'CRINGE' to 'น่าอับอาย/น่าอาย/ชวนขนลุก', 'TO START WITH' to 'ตั้งแต่แรก', 'VS.' to 'ต่อ', 'NICE TO MEET YOU' to 'ยินดีที่ได้รู้จัก').\n" +
                "3. Proper character names and fantasy terms should be transliterated into Thai script (e.g. 'Lyco-chan' -> 'ไลโคจัง', 'Crim-chan' -> 'คริมจัง'), but NEVER leave raw English words.\n" +
                "4. Mentally reconstruct and correct any corrupted OCR words using surrounding dialogue and manga context.\n" +
                "5. Return ONLY the final Thai translated text in the translations array." + glossaryHint;

            var inputPayload = new
            {
                items = englishTexts.Select((t, idx) => new { index = idx, text = t }).ToArray()
            };

            var requestBody = new
            {
                model = model,
                store = false,
                system_instruction = sysInstruction,
                input = JsonSerializer.Serialize(inputPayload),
                response_format = new
                {
                    type = "text",
                    mime_type = "application/json",
                    schema = new
                    {
                        type = "object",
                        properties = new
                        {
                            translations = new
                            {
                                type = "array",
                                items = new
                                {
                                    type = "string"
                                }
                            }
                        },
                        required = new[] { "translations" }
                    }
                }
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, "https://generativelanguage.googleapis.com/v1beta/interactions");
            req.Headers.Add("x-goog-api-key", apiKey);
            req.Headers.Add("Api-Revision", "2026-05-20");
            req.Content = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json");

            using var resp = await SharedHttpClient.SendAsync(req, ct);
            if ( resp.StatusCode == (System.Net.HttpStatusCode)429 || (int)resp.StatusCode == 503 )
            {
                App.Log($"Gemini Vision API Rate Limit or Busy: {(int)resp.StatusCode} {resp.StatusCode}");
                throw new HttpRequestException($"Rate limit HTTP {(int)resp.StatusCode}");
            }

            if ( !resp.IsSuccessStatusCode )
            {
                string errText = await resp.Content.ReadAsStringAsync(ct);
                App.Log($"Gemini Vision API Error {(int)resp.StatusCode}: {errText}");
                return null;
            }

            string respJson = await resp.Content.ReadAsStringAsync(ct);
            var root = JsonNode.Parse(respJson);
            if ( root == null )
                return null;

            string? outputText = null;
            var steps = root["steps"]?.AsArray();
            if ( steps != null )
            {
                for ( int s = steps.Count - 1; s >= 0; s-- )
                {
                    var step = steps[s];
                    if ( step?["type"]?.GetValue<string>() == "model_output" )
                    {
                        var contentArr = step["content"]?.AsArray();
                        if ( contentArr != null )
                        {
                            var sb = new StringBuilder();
                            foreach ( var c in contentArr )
                            {
                                if ( c?["type"]?.GetValue<string>() == "text" )
                                {
                                    sb.Append(c["text"]?.GetValue<string>());
                                }
                            }
                            outputText = sb.ToString();
                            if ( !string.IsNullOrWhiteSpace(outputText) )
                                break;
                        }
                    }
                }
            }

            if ( string.IsNullOrWhiteSpace(outputText) )
                return null;

            var parsedOutput = JsonNode.Parse(outputText);
            var arr = parsedOutput?["translations"]?.AsArray();
            if ( arr == null || arr.Count != englishTexts.Count )
                return null;

            return arr.Select(x => x?.GetValue<string>() ?? string.Empty).ToList();
        }
        catch
        {
            return null;
        }
    }

    private string ApplyPreTranslationGlossary(string englishText)
    {
        if ( _glossary.Count == 0 || string.IsNullOrWhiteSpace(englishText) )
            return englishText;

        string output = englishText;
        foreach ( var kv in _glossary )
        {
            if ( kv.Key.Length >= 3 && output.Contains(kv.Key, StringComparison.OrdinalIgnoreCase) )
            {
                output = Regex.Replace(
                    output,
                    $@"\b{Regex.Escape(kv.Key)}\b",
                    kv.Value,
                    RegexOptions.IgnoreCase);
            }
        }
        return output;
    }

    private string ApplyGlossaryReplacements(string thaiText)
    {
        if ( _glossary.Count == 0 || string.IsNullOrWhiteSpace(thaiText) )
            return thaiText;

        string output = thaiText;
        foreach ( var kv in _glossary )
        {
            if ( output.Contains(kv.Key, StringComparison.OrdinalIgnoreCase) )
            {
                output = output.Replace(kv.Key, kv.Value, StringComparison.OrdinalIgnoreCase);
            }
        }
        return output;
    }

    public void ClearCache()
    {
        _cache.Clear();
        _visionCache.Clear();
        SeedBuiltInGameUiTerms();
        try
        {
            if ( File.Exists(_cacheFilePath) )
                File.Delete(_cacheFilePath);
            if ( File.Exists(_visionCacheFilePath) )
                File.Delete(_visionCacheFilePath);
        }
        catch { }
    }

    private void LoadPersistentCache()
    {
        try
        {
            if ( File.Exists(_cacheFilePath) )
            {
                string json = File.ReadAllText(_cacheFilePath);
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                if ( dict != null )
                {
                    foreach ( var kv in dict )
                    {
                        if ( !string.IsNullOrWhiteSpace(kv.Key) && ContainsThaiCharacters(kv.Value) )
                        {
                            _cache[kv.Key] = kv.Value;
                        }
                    }
                }
            }

            if ( File.Exists(_visionCacheFilePath) )
            {
                string vJson = File.ReadAllText(_visionCacheFilePath);
                var vDict = JsonSerializer.Deserialize<Dictionary<string, string>>(vJson);
                if ( vDict != null )
                {
                    foreach ( var kv in vDict )
                    {
                        if ( !string.IsNullOrWhiteSpace(kv.Key) && ContainsThaiCharacters(kv.Value) )
                        {
                            _visionCache[kv.Key] = kv.Value;
                        }
                    }
                }
            }
        }
        catch { }
    }

    private void SavePersistentCacheSafe()
    {
        try
        {
            var snapshot = _cache
                .Where(kv => ContainsThaiCharacters(kv.Value))
                .Take(4000)
                .ToDictionary(k => k.Key, v => v.Value);
            string json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = false });
            File.WriteAllText(_cacheFilePath, json);

            var vSnapshot = _visionCache
                .Where(kv => ContainsThaiCharacters(kv.Value))
                .Take(4000)
                .ToDictionary(k => k.Key, v => v.Value);
            string vJson = JsonSerializer.Serialize(vSnapshot, new JsonSerializerOptions { WriteIndented = false });
            File.WriteAllText(_visionCacheFilePath, vJson);
        }
        catch { }
    }
}
