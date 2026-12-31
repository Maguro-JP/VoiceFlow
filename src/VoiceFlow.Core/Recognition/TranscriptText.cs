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
}
