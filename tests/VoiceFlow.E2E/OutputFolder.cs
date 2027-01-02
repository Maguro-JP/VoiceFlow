using System.Text;

namespace VoiceFlow.E2E;

/// <summary>The folder given with --out: the files the driver keeps there and how they are written.</summary>
internal sealed class OutputFolder(string path)
{
    private static readonly string[] OwnFiles =
    [
        "results.md", "results.json", "events.log", "error-log-tail.txt",
        "main-window.png", "settings.png", "overlay-listening.png", "overlay-result.png",
        "stopped-at-time-limit.png"
    ];

    /// <summary>Where the app records failures. The path is fixed by the app.</summary>
    public static string ErrorLogPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MaguroJP", "VoiceFlow", "error.log");

    /// <summary>Where the app writes its event log during this run.</summary>
    public string EventLogPath => Path.Combine(path, "events.log");

    /// <summary>
    /// Creates the folder and removes what an earlier run left in it.
    /// Only files this program writes are removed; anything else in the folder is left alone.
    /// </summary>
    public void Prepare(Action<string> note)
    {
        Directory.CreateDirectory(path);
        var stale = OwnFiles.Select(name => Path.Combine(path, name))
            .Concat(Directory.EnumerateFiles(path, "failed-*.png"))
            .ToList();
        foreach (var file in stale)
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                note($"An output file of an earlier run could not be removed ({Path.GetFileName(file)}): {ex.Message}");
            }
        }
    }

    public void WriteResults(string markdown, string json)
    {
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        File.WriteAllText(Path.Combine(path, "results.md"), markdown, encoding);
        File.WriteAllText(Path.Combine(path, "results.json"), json, encoding);
    }

    /// <summary>
    /// Copies the last lines of the app's error.log, where the app records unexpected failures,
    /// next to the results. Does nothing when the app has no such file.
    /// </summary>
    public void CopyErrorLogTail(DateTime runStartedAtUtc, Action<string> note)
    {
        const int lineLimit = 200;
        var source = ErrorLogPath;
        try
        {
            if (!File.Exists(source))
                return;

            var writtenAtUtc = File.GetLastWriteTimeUtc(source);
            var duringThisRun = writtenAtUtc >= runStartedAtUtc;
            string[] lines;
            using (var stream = new FileStream(
                       source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                lines = reader.ReadToEnd().Split('\n');

            var header = $"# Last lines of {source}; last written {writtenAtUtc:u} " +
                         $"({(duringThisRun ? "during this run" : "before this run")}).";
            File.WriteAllLines(
                Path.Combine(path, "error-log-tail.txt"),
                lines.Skip(Math.Max(0, lines.Length - lineLimit)).Select(line => line.TrimEnd('\r')).Prepend(header));
            note(duringThisRun
                ? "The app wrote to its error.log during this run; see error-log-tail.txt."
                : "The app's error.log exists but was not written during this run.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            note($"The app's error.log could not be read: {ex.Message}");
        }
    }
}
