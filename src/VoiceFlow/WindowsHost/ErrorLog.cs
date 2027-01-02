using System.Globalization;
using System.Text;

namespace VoiceFlow.WindowsHost;

/// <summary>
/// Keeps unexpected failures in %LOCALAPPDATA%\MaguroJP\VoiceFlow\error.log, so that a problem can be looked
/// into afterwards. Only the exception is written, never recognized text or clipboard content.
/// </summary>
internal static class ErrorLog
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();

    internal static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MaguroJP", "VoiceFlow", "error.log");

    /// <summary>Appends the failure and its causes. Never throws.</summary>
    internal static void Write(Exception exception)
    {
        var entry = new StringBuilder()
            .Append(DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)).AppendLine();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            entry.Append(current.GetType().FullName)
                .Append(" (0x").Append(current.HResult.ToString("X8", CultureInfo.InvariantCulture)).Append("): ")
                .AppendLine(current.Message)
                .AppendLine(current.StackTrace);
        }

        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                // One earlier file is kept, which bounds the space a repeating failure can use.
                if (new FileInfo(FilePath) is { Exists: true, Length: > MaxBytes })
                    File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, entry.AppendLine().ToString(), Encoding.UTF8);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nowhere left to report to.
        }
    }
}
