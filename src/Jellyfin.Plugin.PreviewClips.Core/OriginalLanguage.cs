namespace Jellyfin.Plugin.PreviewClips.Core;

/// <summary>
/// Works out a film's original spoken language (ISO 639-2) from the metadata Jellyfin keeps: the original title's
/// script first (Japanese kana, Hangul, Cyrillic, ...), then the first production country it knows. Null when unsure.
/// </summary>
public static class OriginalLanguage
{
    private static readonly Dictionary<string, string> Countries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["United States"] = "eng", ["United States of America"] = "eng", ["USA"] = "eng", ["United Kingdom"] = "eng", ["UK"] = "eng",
        ["Canada"] = "eng", ["Australia"] = "eng", ["Ireland"] = "eng", ["New Zealand"] = "eng",
        ["Japan"] = "jpn", ["South Korea"] = "kor", ["Korea"] = "kor", ["Korea, Republic of"] = "kor",
        ["China"] = "zho", ["Hong Kong"] = "zho", ["Taiwan"] = "zho",
        ["France"] = "fra", ["Germany"] = "deu", ["Austria"] = "deu", ["Italy"] = "ita", ["Spain"] = "spa", ["Mexico"] = "spa",
        ["Argentina"] = "spa", ["Colombia"] = "spa", ["Chile"] = "spa", ["Brazil"] = "por", ["Portugal"] = "por",
        ["India"] = "hin", ["Russia"] = "rus", ["Russian Federation"] = "rus", ["Sweden"] = "swe", ["Denmark"] = "dan",
        ["Norway"] = "nor", ["Finland"] = "fin", ["Netherlands"] = "nld", ["Poland"] = "pol", ["Turkey"] = "tur",
        ["Iran"] = "fas", ["Thailand"] = "tha", ["Israel"] = "heb", ["Greece"] = "ell",
    };

    private static readonly HashSet<string> EnglishLanguageCountries = Countries.Where(kv => kv.Value == "eng").Select(kv => kv.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <param name="originalTitle">The film's original title (Jellyfin: OriginalTitle).</param>
    /// <param name="countries">Production countries, in Jellyfin's order (often not the main one first).</param>
    /// <param name="title">The title shown in the library (usually English).</param>
    public static string? Guess(string? originalTitle, IEnumerable<string>? countries, string? title = null)
    {
        if (FromScript(originalTitle) is { } byScript)
        {
            return byScript;
        }

        var list = (countries ?? []).Select(c => c.Trim()).ToList();

        // Co-productions often list another country first. An original title identical to the English one, from a
        // production that includes an English-speaking country, is an English film.
        if (!string.IsNullOrWhiteSpace(originalTitle) && !string.IsNullOrWhiteSpace(title)
            && string.Equals(Normalize(originalTitle), Normalize(title), StringComparison.OrdinalIgnoreCase)
            && list.Any(EnglishLanguageCountries.Contains))
        {
            return "eng";
        }

        foreach (var c in list)
        {
            if (Countries.TryGetValue(c.Trim(), out var lang))
            {
                return lang;
            }
        }

        return null;
    }

    private static string Normalize(string t) => new string(t.Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Language given away by the title's writing system, or null for Latin/unknown.</summary>
    public static string? FromScript(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        foreach (char ch in title)
        {
            switch (ch)
            {
                case >= '぀' and <= 'ヿ': return "jpn";          // hiragana, katakana
                case >= '가' and <= '힯' or >= 'ᄀ' and <= 'ᇿ': return "kor";
                case >= 'Ѐ' and <= 'ӿ': return "rus";
                case >= '؀' and <= 'ۿ': return "ara";
                case >= 'ऀ' and <= 'ॿ': return "hin";
                case >= '฀' and <= '๿': return "tha";
                case >= '֐' and <= '׿': return "heb";
                case >= 'Ͱ' and <= 'Ͽ': return "ell";
            }
        }

        // Latin, or Han characters alone (Japanese or Chinese): let the production country decide.
        return null;
    }
}
