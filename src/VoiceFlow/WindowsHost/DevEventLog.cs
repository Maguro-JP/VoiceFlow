using System.Globalization;
using System.Text;

namespace VoiceFlow.WindowsHost;

/// <summary>
/// Diagnostic record of what the app does, one line per event, for automated checks on Windows. It is off
/// unless the environment variable VOICEFLOW_DEV_EVENT_LOG names a file.
/// Format: UTC time, tab, event name, tab, "key=value" pairs separated by semicolons.
/// <para>
/// Callers must never pass recognized text, window titles, or the content of fields or the clipboard.
/// Event and field names are an interface: tests/VoiceFlow.E2E reads them.
/// </para>
/// </summary>
internal static class DevEventLog
{
    private static readonly string? LogPath = Environment.GetEnvironmentVariable("VOICEFLOW_DEV_EVENT_LOG");
    private static readonly object Gate = new();

    /// <summary>Appends one event. Never throws: diagnostics must not disturb a dictation.</summary>
    internal static void Write(string eventName, params (string Key, object? Value)[] fields)
    {
        if (string.IsNullOrWhiteSpace(LogPath))
            return;

        var line = string.Concat(
            DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            "\t", eventName,
            "\t", string.Join(';', fields.Select(field => $"{field.Key}={Clean(field.Value)}")),
            "\n");
        try
        {
            lock (Gate)
            {
                // One write per line, so that a reader never sees two events run together.
                using var stream = new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                stream.Write(Encoding.UTF8.GetBytes(line));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // The path cannot be written. The app works the same without the log.
        }
    }

    // Separators inside a value would break the format. WPF window class names contain semicolons, for example.
    private static string Clean(object? value) =>
        string.Concat((Convert.ToString(value, CultureInfo.InvariantCulture) ?? "")
            .Select(character => character == ';' || char.IsControl(character) ? '_' : character));
}
