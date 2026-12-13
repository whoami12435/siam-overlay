using System.Text;
using System.Text.RegularExpressions;

namespace ThaiWindowTranslator.Services;

public static class TextSanitizer
{
    private static readonly Regex SplitYeahRegex = new(
        @"\bYEA\s+H\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SystemTelemetryOrUiRegex = new(
        @"\b(FPS|GPU|CPU|VRAM|MHz|GHz|Google\s+Meet|All\s+Bookmarks)\b|Meet\s*[-–—]\s*[a-z0-9\-]+|Met\s+[a-z0-9\-]+|https?://|www\.|\b[a-z0-9\-]+\.(com|net|org|io)\b|°C|\d+\s*%\s*\d+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ConsonantClusterGibberishRegex = new(
        @"\b[bcdfghjklmnpqrstvwxzBCDFGHJKLMNPQRSTVWXZ]{5,}\b|[bcdfghjklmnpqrstvwxz]{6,}",
        RegexOptions.Compiled);

    private static readonly Regex ScreentoneNoiseRegex = new(
        @"[äëïöüÿÄËÏÖÜáéíóúÁÉÍÓÚàèìòùÀÈÌÒÙâêîôûÂÊÎÔÛãñõÃÑÕçÇ]",
        RegexOptions.Compiled);

    private static readonly Regex MixedAlphanumericGlitchRegex = new(
        @"[a-z]+[A-Z]{2,}[a-z0-9]*\d+|\b[a-zA-Z]+\d+[a-zA-Z]+\b",
        RegexOptions.Compiled);

    private static readonly Regex ContainsThaiRegex = new(@"[\u0E00-\u0E7F]", RegexOptions.Compiled);

    private static readonly HashSet<char> AllowedPunctuation = new()
    {
        '.', ',', '!', '?', '\'', '"', '`', '´', '-', '—', '–', ';', ':',
        '“', '”', '‘', '’', '…', '(', ')', '[', ']', '{', '}', '<', '>', '/',
        '~', '♪', '♥', '♡', '★', '☆', '«', '»', '‹', '›'
    };

    public static bool IsSystemUiOrNoise(string text)
    {
        if ( string.IsNullOrWhiteSpace(text) )
            return true;

        string trimmed = text.Trim();

        // Allow single-letter valid English words (e.g. "I" or "A")
        if ( trimmed.Equals("I", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("A", StringComparison.OrdinalIgnoreCase) )
            return false;

        // If text already contains Thai characters (e.g. browser bookmarks), skip OCR translation
        if ( ContainsThaiRegex.IsMatch(text) )
            return true;

        // Skip GPU/FPS telemetry & browser tabs/URLs
        if ( SystemTelemetryOrUiRegex.IsMatch(text) )
            return true;

        // Skip screentone or halftone moire artifacts with non-English foreign diacritics
        if ( ScreentoneNoiseRegex.IsMatch(text) )
            return true;

        // Skip consonant-only gibberish tokens (e.g. "xjpkrwmkxc" from Google Meet code)
        if ( ConsonantClusterGibberishRegex.IsMatch(text) )
            return true;

        // Skip random OCR glitch tokens mixing lower/uppercase and digits (e.g. "bothäuamnnstJMu5u")
        if ( MixedAlphanumericGlitchRegex.IsMatch(text) )
            return true;

        int letters = 0;
        int digits = 0;
        int weird = 0;
        foreach ( char c in text )
        {
            if ( (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= 0x3040 && c <= 0x9FAF) )
                letters++;
            else if ( char.IsDigit(c) )
                digits++;
            else if ( char.IsWhiteSpace(c) || AllowedPunctuation.Contains(c) )
                continue;
            else
                weird++;
        }

        if ( letters < 1 )
            return true;

        if ( letters == 1 && !trimmed.Equals("I", StringComparison.OrdinalIgnoreCase) && !trimmed.Equals("A", StringComparison.OrdinalIgnoreCase) )
            return true;

        if ( digits > letters )
            return true;

        // Only flag as weird noise if alien symbols outnumber valid letters
        if ( weird > letters )
            return true;

        return false;
    }

    /// <summary>
    /// Cleans OCR errors using OcrSpellCorrector (Dictionary + OCR Visual Confusion Matrix + Bigrams)
    /// and normalizes ALL-CAPS text into natural Sentence case so translation engines
    /// translate full sentences accurately in context.
    /// </summary>
    public static string SanitizeAndNormalizeForTranslation(string rawText)
    {
        if ( string.IsNullOrWhiteSpace(rawText) )
            return string.Empty;

        string s = rawText.Trim();

        // 1. Replace accented/ligature OCR hallucinations with standard ASCII
        s = s.Replace("’", "'").Replace("‘", "'").Replace("“", "\"").Replace("”", "\"")
             .Replace("Ê", "E").Replace("É", "E").Replace("È", "E").Replace("Ë", "E")
             .Replace("Â", "A").Replace("Á", "A").Replace("À", "A")
             .Replace("Î", "I").Replace("Í", "I").Replace("Ì", "I")
             .Replace("Ô", "O").Replace("Ó", "O").Replace("Ò", "O")
             .Replace("Û", "U").Replace("Ú", "U").Replace("Ù", "U")
             .Replace("—", " - ").Replace("–", " - ")
             .Replace("'''", "\"").Replace("``", "\"");

        // Normalize Euro hallucination for quotes or mid-word 'e'
        s = Regex.Replace(s, @"(?<=[A-Za-z])€(?=[A-Za-z])", "e");
        s = Regex.Replace(s, @"\b€(?=[A-Za-z]{2,})", "e");
        s = Regex.Replace(s, @"€(?=[A-Z0-9\s""\(])", "\"");
        s = Regex.Replace(s, @"(?<=[A-Za-z0-9\.\?!])€\b", "\"");
        s = s.Replace("€", "\"");

        // Normalize stray slashes and trailing bracket glitches adjacent to ellipsis
        s = Regex.Replace(s, @"\)\s*(//|/|\\)+", ")\"");
        s = Regex.Replace(s, @"(?<=[A-Za-z0-9])\s*(//|/|\\)+\s*(?=\.\.\.|…|\z)", "\"");
        s = Regex.Replace(s, @"\)\s*[""']*\s*(?=\.\.\.|…)", ")\"");

        // 2. Fix split words across narrow comic balloon lines (e.g. "YEA H," -> "YEAH,")
        s = SplitYeahRegex.Replace(s, "YEAH");

        // 3. Token-level Garbage Symbol Stripper (e.g. 'o?' -> 'of', stray '?' on single consonants)
        s = StripGarbageSymbolsFromTokens(s);

        s = Regex.Replace(s, @"\s+", " ").Trim();

        // 4. Convert ALL-CAPS comic text into natural Sentence case for contextual translation
        return ToNaturalSentenceCase(s);
    }

    /// <summary>
    /// Token-level garbage symbol stripper:
    /// Strips misplaced punctuation or broken symbols attached to single characters
    /// (e.g., converts 'o?' / 'O?' to 'of', strips '?' attached to stray single consonants,
    /// strips rogue special symbols between words).
    /// </summary>
    public static string StripGarbageSymbolsFromTokens(string text)
    {
        if ( string.IsNullOrWhiteSpace(text) )
            return string.Empty;

        // 1. Convert "o?" / "O?" / "0?" / "o ? " -> "of" / "Of"
        text = Regex.Replace(text, @"\b[0O]\s*\?+(?=\s|[,\.!]|\z)", "Of");
        text = Regex.Replace(text, @"\bo\s*\?+(?=\s|[,\.!]|\z)", "of");
        text = Regex.Replace(text, @"\b([0oO])\?+", m => m.Value.StartsWith('O') ? "Of" : "of");

        // 2. Fix split words and common font-glyph fusions
        text = Regex.Replace(text, @"\bofa\b", "of a", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"(?:^|(?<=\s))[/\\](?=\s+[A-Za-z])", "I");
        text = Regex.Replace(text, @"\bCLAG\b", "FLAG", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\bENERGY\s+PLAYERS\b", "ENEMY PLAYERS", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\bYOUILL\b", "YOU'LL", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\bWEILL\b", "WE'LL", RegexOptions.IgnoreCase);

        // 3. Strip stray '?' attached to single consonants that are not words (e.g. "t?", "s?", "d?", "b?")
        text = Regex.Replace(text, @"(?<=\b[bcdfghjklmnpqrstvwxyzBCDFGHJKLMNPQRSTVWXYZ])\?+", "");

        // 3. Strip '?' accidentally placed in the middle of a word (e.g. "ca?h" -> "cash")
        text = Regex.Replace(text, @"(?<=[A-Za-z0-9])\?+(?=[A-Za-z0-9])", "");

        // 4. Strip stray special symbols between words (e.g. "word ~ word", "word • word", "word ¤ word")
        text = Regex.Replace(text, @"(?<=\s)[|~•·¤§^\\/*+_=<>]+(?=\s)", " ");

        return text;
    }

    public static string ToNaturalSentenceCase(string text)
    {
        if ( string.IsNullOrWhiteSpace(text) )
            return string.Empty;

        int upperCount = 0;
        int lowerCount = 0;
        foreach ( char c in text )
        {
            if ( char.IsUpper(c) ) upperCount++;
            else if ( char.IsLower(c) ) lowerCount++;
        }

        // Convert predominantly uppercase or mixed-uppercase OCR text into clean Sentence case
        if ( upperCount >= 3 && upperCount >= lowerCount / 2 )
        {
            var sb = new StringBuilder(text.Length);
            bool capitalizeNext = true;

            for ( int i = 0; i < text.Length; i++ )
            {
                char c = text[i];
                if ( char.IsLetter(c) )
                {
                    if ( capitalizeNext )
                    {
                        sb.Append(char.ToUpperInvariant(c));
                        capitalizeNext = false;
                    }
                    else
                    {
                        sb.Append(char.ToLowerInvariant(c));
                    }
                }
                else
                {
                    sb.Append(c);
                    if ( c == '.' || c == '!' || c == '?' || c == ':' )
                    {
                        capitalizeNext = true;
                    }
                }
            }

            string sentence = sb.ToString();
            sentence = Regex.Replace(sentence, @"\bi\b", "I");
            return sentence;
        }

        return text;
    }
}
