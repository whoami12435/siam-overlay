using System.Text;
using Windows.Data.Text;

namespace ThaiWindowTranslator.Services;

/// <summary>
/// High-performance Thai Word Segmentation Engine powered by Windows.Data.Text.WordsSegmenter ("th-TH").
/// Inserts Zero-Width Space ('\u200B') at Thai word boundaries so that
/// WPF TextBlock wraps lines naturally without breaking vowels, consonants, or words mid-syllable across lines.
/// Includes dictionary + syllable cluster fallback when WinRT is unavailable.
/// </summary>
public static class ThaiWordSegmenter
{
    public const char ZeroWidthSpace = '\u200B';

    private static readonly WordsSegmenter? WinRtThaiSegmenter;
    private static readonly HashSet<string> ThaiDictionary = new(StringComparer.Ordinal);
    private static readonly int MaxWordLength;

    static ThaiWordSegmenter()
    {
        try
        {
            WinRtThaiSegmenter = new WordsSegmenter("th-TH");
        }
        catch
        {
            WinRtThaiSegmenter = null;
        }

        var words = new string[]
        {
            // Gaming / Manga / RPG / Action Terms
            "กิลด์", "เควสต์", "สกิล", "ไอเทม", "อุปกรณ์", "มังกร", "สายลับ", "ทัวร์นาเมนต์", "จัดอันดับ", "รอบ",
            "ทีม", "ธง", "การแข่งขัน", "แข่งขัน", "กฎ", "ควบคุม", "กำจัด", "ผู้เล่น", "ศัตรู", "ฝ่าย",
            "ชนะ", "แพ้", "บันทึก", "เริ่ม", "เริ่มเกม", "ต่อ", "เล่นต่อ", "เลเวล", "อัป", "ยอมรับ",
            "ยกเลิก", "ยืนยัน", "ออกจากเกม", "ออก", "ปิด", "ซื้อ", "ขาย", "สวมใส่", "ใช้งาน", "ทิ้ง",
            "กระเป๋า", "ตัวละคร", "เควสต์หลัก", "เควสต์รอง", "หลัก", "รอง", "เลือด", "พลัง", "โจมตี", "ป้องกัน",
            "เวทมนตร์", "คาถา", "คำสาป", "ดาบ", "โล่", "ปราสาท", "ดันเจี้ยน", "บอส", "สมบัติ", "หีบ",
            "ยา", "โครงการ", "ซอมบี้", "หุ่นยนต์", "ไซบอร์ก", "ทะเลทราย", "สิ่งมีชีวิต", "เซ็นเซอร์", "ความปรารถนา", "ปรารถนา",
            "ความหวัง", "หวัง", "รสนิยม", "น่าอาย", "น่าเกลียด", "เห่ย", "เชย", "ระเบิด", "ความรู้สึก", "รู้สึก",
            "เก็บกด", "มุกตลก", "ตลก", "พูดเล่น", "เสียงดัง", "เกิดอะไรขึ้น", "ขอโทษ", "ขอบคุณ", "ยินดี", "รู้จัก",
            "ยินดีที่ได้รู้จัก", "ร่วมมือ", "ไปด้วยกัน", "ช่วยเหลือ", "ช่วย", "รอก่อน", "เร็วเข้า", "รีบ", "ภารกิจ", "สำเร็จ",
            "กระตุ้น", "เปิดตัว", "ตกลงมา", "กลุ่ม", "กระต่าย", "กระต่ายดำ", "ดำ", "เห็นด้วย", "กลายเป็น", "เท่ากับ",
            "ต่อ", "ขนาดนั้น", "ชวน", "ตั้งแต่แรก", "คิดว่า", "ไม่มี", "จริงเหรอ", "เลิกใช้", "ฉลอง", "เทียบกับ",
            "ช่วงเวลา", "วันนี้", "คำขอ", "เป็นเพื่อน", "คำขอเป็นเพื่อน", "ทั้งหมด", "ส่งคำขอ", "ส่ง", "เพื่อน", "เล่นเป็น",
            "ส่วนฉัน", "น่ะเหรอ", "ฟังนี่สิ", "ฟังนะ", "ตึกงั้นเหรอ", "ใช่แล้ว", "ก็แบบว่า", "ตั้งค่า", "ตัวเลือก",
            "โอโดรุ", "โบเฮียว", "สกายรันเนอร์", "เจโนไซด์", "อะบิสส์", "เมอร์โรว์", "ไลโคจัง", "เฟรยา", "ฮินางิกุ",
            "คริมจัง", "ไลโคริส",

            // Common Pronouns, Particles, & Conversation Fillers
            "ฉัน", "เธอ", "คุณ", "เขา", "เรา", "พวกเรา", "พวกเธอ", "พวกเขา", "มัน", "ใคร",
            "อะไร", "ที่ไหน", "เมื่อไร", "ทำไม", "อย่างไร", "ยังไง", "ใช่", "ไม่ใช่", "จริง", "ไม่จริง",
            "แน่นอน", "เข้าใจ", "เข้าใจแล้ว", "หรือเปล่า", "ได้ยิน", "ได้ยินไหม", "ฟัง", "เหรอ", "หรือ", "ไหม",
            "มั้ย", "นะ", "ครับ", "ค่ะ", "จ้า", "จ๊ะ", "ล่ะ", "สิ", "เลย", "ด้วย",
            "กัน", "กว่า", "มาก", "น้อย", "ดี", "ใหม่", "เก่า", "ใหญ่", "เล็ก", "สูง",
            "ต่ำ", "กว้าง", "แคบ", "เร็ว", "ช้า", "ง่าย", "ยาก", "คน", "สิ่ง", "เรื่อง",
            "แห่ง", "อัน", "ตัว", "ชิ้น", "ใบ", "ข้อ", "ทาง", "จุด", "ด้าน", "ครั้ง",
            "เวลา", "วัน", "เดือน", "ปี", "ตอน", "ช่วง", "นี้", "นั้น", "โน้น", "ไหน",
            "นี่", "นั่น", "นู่น", "ที่นี่", "ที่นั่น", "ตรงนี้", "ตรงนั้น", "อย่างนี้", "อย่างนั้น", "เช่นนั้น",

            // Conjunctions & Prefixes
            "และ", "กับ", "หรือ", "แต่", "ทว่า", "เพราะ", "เพราะว่า", "เนื่องจาก", "ถ้า", "หาก",
            "แม้ว่า", "ถึงแม้", "เพื่อ", "เพื่อให้", "สำหรับ", "โดย", "ตาม", "เกี่ยวกับ", "จนกระทั่ง", "ตราบใด",
            "การ", "ความ", "ผู้", "นัก", "ที่", "ซึ่ง", "อัน", "ของ", "ใน", "บน",
            "ล่าง", "ใต้", "นอก", "ข้าง", "หน้า", "หลัง", "ใกล้", "ไกล", "ระหว่าง", "ท่ามกลาง",
            "ไม่", "น่า", "น่าจะ", "อาจ", "อาจจะ", "กำลัง", "เพิ่ง", "เพิ่งจะ", "เคย", "ยังคง",
            "ต้อง", "ควร", "ควรจะ", "สามารถ", "ได้", "จะ", "ก็", "อยู่", "คือ", "เป็น", "มี",

            // Common Verbs
            "ดู", "เห็น", "มอง", "ฟัง", "ได้ยิน", "พูด", "บอก", "คุย", "ถาม", "ตอบ",
            "รู้", "คิด", "จำ", "ลืม", "รอ", "คอย", "อยาก", "ชอบ", "รัก", "เกลียด",
            "กลัว", "ตกใจ", "ดีใจ", "เสียใจ", "โกรธ", "หัวเราะ", "ยิ้ม", "ร้องไห้", "กิน", "ดื่ม",
            "นอน", "ตื่น", "เดิน", "วิ่ง", "กระโดด", "บิน", "ตก", "หล่น", "ขึ้น", "ลง",
            "เข้า", "ออก", "เปิด", "ปิด", "หา", "พบ", "เจอ", "ให้", "รับ", "ถือ",
            "จับ", "วาง", "ทำ", "สร้าง", "ทำลาย", "สู้", "ฆ่า", "ตาย", "รอด", "เริ่ม",
            "หยุด", "จบ", "เสร็จ", "ไป", "มา", "กลับ", "ถึง", "ผ่าน", "ข้าม", "พบกัน",
            "เจอกัน", "ทักทาย", "เรียก", "ตามหา", "รวม", "แยก", "แบ่ง", "ช่วย", "ปกป้อง"
        };

        int maxLen = 0;
        foreach ( var w in words )
        {
            if ( !string.IsNullOrWhiteSpace(w) )
            {
                ThaiDictionary.Add(w);
                if ( w.Length > maxLen )
                    maxLen = w.Length;
            }
        }
        MaxWordLength = Math.Max(maxLen, 20);
    }

    /// <summary>
    /// Checks whether a character is within the Thai Unicode range (0x0E00 - 0x0E7F).
    /// </summary>
    public static bool IsThaiChar(char c) => c >= 0x0E00 && c <= 0x0E7F;

    /// <summary>
    /// Checks whether a character is a Thai leading vowel (เ แ โ ใ ไ).
    /// A line or word CANNOT break between a leading vowel and its following consonant.
    /// </summary>
    public static bool IsThaiLeadingVowel(char c) => c >= 0x0E40 && c <= 0x0E44;

    /// <summary>
    /// Checks whether a character is a dependent mark (vowel above/below, tone mark, thanthakhat)
    /// which MUST NEVER be separated from its preceding consonant.
    /// </summary>
    public static bool IsThaiDependentMark(char c)
    {
        return (c >= 0x0E31 && c <= 0x0E39) // ั, ิ ี ึ ื ุ ู
            || (c >= 0x0E47 && c <= 0x0E4E) // ็, ่ ้ ๊ ๋ ์ ๎ ํ
            || c == 0x0E30                  // ะ
            || c == 0x0E33                  // ำ
            || c == 0x0E45                  // ๅ
            || c == 0x0E46                  // ๆ
            || c == 0x0E2F;                 // ฯ
    }

    /// <summary>
    /// Inserts Zero-Width Space ('\u200B') between Thai word/syllable boundaries.
    /// Preserves existing spaces, punctuation, and non-Thai text intact.
    /// </summary>
    public static string InsertZeroWidthSpaces(string? text)
    {
        if ( string.IsNullOrWhiteSpace(text) )
            return text ?? string.Empty;

        // If no Thai characters exist, return unchanged
        bool hasThai = false;
        foreach ( char c in text )
        {
            if ( IsThaiChar(c) )
            {
                hasThai = true;
                break;
            }
        }

        if ( !hasThai )
            return text;

        if ( WinRtThaiSegmenter != null )
        {
            try
            {
                string winRtResult = SegmentWithWinRt(text);
                if ( !string.IsNullOrWhiteSpace(winRtResult) )
                    return winRtResult;
            }
            catch
            {
                // Fallback to dictionary segmenter
            }
        }

        return SegmentWithDictionaryFallback(text);
    }

    /// <summary>
    /// Uses Windows.Data.Text.WordsSegmenter ("th-TH") to break Thai phrases into natural words
    /// and injects Zero-Width Space ('\u200B') between contiguous Thai words to prevent syllable tearing.
    /// </summary>
    private static string SegmentWithWinRt(string text)
    {
        if ( WinRtThaiSegmenter == null )
            return text;

        var tokens = WinRtThaiSegmenter.GetTokens(text);
        if ( tokens == null || tokens.Count == 0 )
            return text;

        var sb = new StringBuilder(text.Length + tokens.Count * 2);
        int lastPos = 0;

        for ( int k = 0; k < tokens.Count; k++ )
        {
            var token = tokens[k];
            int start = (int)token.SourceTextSegment.StartPosition;
            int len = (int)token.SourceTextSegment.Length;

            // Append any unsegmented/intervening text (e.g. spaces, quotes, punctuation)
            if ( start > lastPos )
            {
                sb.Append(text, lastPos, start - lastPos);
            }

            // If contiguous with previous token, insert Zero-Width Space if appropriate
            if ( k > 0 && start == lastPos && start > 0 )
            {
                char prevLast = text[start - 1];
                char currFirst = text[start];

                if ( IsThaiChar(prevLast) && IsThaiChar(currFirst) &&
                     !IsThaiDependentMark(currFirst) && !IsThaiLeadingVowel(prevLast) )
                {
                    sb.Append(ZeroWidthSpace);
                }
            }

            sb.Append(text, start, len);
            lastPos = start + len;
        }

        if ( lastPos < text.Length )
        {
            sb.Append(text, lastPos, text.Length - lastPos);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Fallback dictionary & syllable cluster segmenter when WinRT is unavailable.
    /// </summary>
    private static string SegmentWithDictionaryFallback(string text)
    {
        var sb = new StringBuilder(text.Length * 2);
        int i = 0;
        int n = text.Length;

        while ( i < n )
        {
            char c = text[i];

            // If not Thai, append as-is and continue
            if ( !IsThaiChar(c) )
            {
                sb.Append(c);
                i++;
                continue;
            }

            // At Thai text segment: find maximal matching word in dictionary
            int matchedLen = 0;
            int checkLen = Math.Min(MaxWordLength, n - i);

            for ( int len = checkLen; len >= 2; len-- )
            {
                // Ensure word does not end right before a dependent mark (would break vowel/tone)
                if ( i + len < n && IsThaiDependentMark(text[i + len]) )
                    continue;

                string sub = text.Substring(i, len);
                if ( ThaiDictionary.Contains(sub) )
                {
                    matchedLen = len;
                    break;
                }
            }

            if ( matchedLen > 0 )
            {
                sb.Append(text.AsSpan(i, matchedLen));
                i += matchedLen;

                // Insert Zero-Width Space if next char is Thai and can be a break boundary
                if ( i < n && IsThaiChar(text[i]) && !IsThaiDependentMark(text[i]) && !IsThaiLeadingVowel(text[i - 1]) )
                {
                    sb.Append(ZeroWidthSpace);
                }
            }
            else
            {
                // Unmatched word: consume a single Thai syllable cluster
                int clusterLen = GetThaiClusterLength(text, i);
                sb.Append(text.AsSpan(i, clusterLen));
                i += clusterLen;

                // Insert soft break between clusters if next char is Thai
                if ( i < n && IsThaiChar(text[i]) && !IsThaiDependentMark(text[i]) && !IsThaiLeadingVowel(text[i - 1]) )
                {
                    sb.Append(ZeroWidthSpace);
                }
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Determines the length of a single unbroken Thai consonant-vowel cluster starting at startIndex.
    /// Ensures leading vowels, consonants, and following/above/below vowels and tone marks stay atomic.
    /// </summary>
    private static int GetThaiClusterLength(string text, int startIndex)
    {
        int n = text.Length;
        int idx = startIndex;

        if ( idx >= n ) return 0;

        // If leading vowel (เ แ โ ใ ไ), include leading vowel + consonant
        if ( IsThaiLeadingVowel(text[idx]) )
        {
            idx++;
            if ( idx < n && IsThaiChar(text[idx]) && !IsThaiDependentMark(text[idx]) )
            {
                idx++;
            }
        }
        else
        {
            idx++;
        }

        // Consume all attached dependent marks (vowels above/below, tone marks, thanthakhat)
        while ( idx < n && IsThaiDependentMark(text[idx]) )
        {
            idx++;
        }

        // Check if next is 'า' or 'ะ' attached to this cluster
        if ( idx < n && (text[idx] == 'า' || text[idx] == 'ะ' || text[idx] == 'ำ' || text[idx] == 'ๅ') )
        {
            idx++;
            while ( idx < n && IsThaiDependentMark(text[idx]) )
            {
                idx++;
            }
        }

        return Math.Max(1, idx - startIndex);
    }
}
