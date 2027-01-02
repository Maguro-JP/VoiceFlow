namespace VoiceFlow.Recognition;

public static class TranscriptText
{
    /// <summary>
    /// Joins recognized segments. Japanese and Chinese are written without spaces between words;
    /// other languages, including Korean, need one.
    /// </summary>
    public static string Join(string language, IEnumerable<string> segments)
    {
        var primary = language.Split('-')[0].ToLowerInvariant();
        var separator = primary is "ja" or "zh" ? "" : " ";
        return string.Join(separator, segments.Select(s => s.Trim()).Where(s => s.Length > 0));
    }

    /// <summary>
    /// True when the text holds nothing but annotations in round or square brackets or between asterisks,
    /// such as (音楽), [音楽], （拍手） or *laughs*. Recognizers write these for sounds that are not speech,
    /// so such a transcript contains no dictated words. Anything that does not fit this shape exactly is
    /// treated as ordinary text.
    /// </summary>
    public static bool IsAnnotationOnly(string text)
    {
        var rest = text.AsSpan().Trim();
        if (rest.IsEmpty)
            return false;

        while (!rest.IsEmpty)
        {
            var end = rest[0] switch
            {
                '(' or '（' => rest[1..].IndexOfAny(')', '）'),
                '[' or '［' => rest[1..].IndexOfAny(']', '］'),
                '*' => rest[1..].IndexOf('*'),
                _ => -1,
            };
            if (end < 0)
                return false;

            // Skip the opening mark, the annotation and the closing mark.
            rest = rest[(end + 2)..].TrimStart();
        }

        return true;
    }
}
