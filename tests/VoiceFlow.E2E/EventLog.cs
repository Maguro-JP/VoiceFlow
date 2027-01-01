using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace VoiceFlow.E2E;

/// <summary>
/// One line of the app's diagnostic event log (VOICEFLOW_DEV_EVENT_LOG):
/// UTC time, a tab, the event name, a tab, and key=value fields separated by semicolons.
/// </summary>
internal sealed record AppEvent(DateTimeOffset? Time, string Name, IReadOnlyDictionary<string, string> Fields)
{
    /// <summary>Name given to a line that does not have the expected shape, so that it still shows up in reports.</summary>
    public const string Unreadable = "unreadable-line";

    public string? this[string key] => Fields.TryGetValue(key, out var value) ? value : null;

    public static AppEvent Parse(string line)
    {
        var parts = line.Split('\t', 3);
        if (parts.Length < 2 || parts[1].Length == 0)
            return new AppEvent(null, Unreadable, new Dictionary<string, string> { ["text"] = line });

        DateTimeOffset? time = DateTimeOffset.TryParse(
            parts[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        if (parts.Length == 3)
        {
            foreach (var pair in parts[2].Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = pair.IndexOf('=');
                if (separator <= 0)
                    fields[pair] = "";
                else
                    fields[pair[..separator]] = pair[(separator + 1)..];
            }
        }

        return new AppEvent(time, parts[1], fields);
    }

    public override string ToString() =>
        Fields.Count == 0 ? Name : $"{Name} {string.Join(";", Fields.Select(field => $"{field.Key}={field.Value}"))}";
}

/// <summary>
/// Follows the app's event log while the app is writing it. The file is opened for shared reading each time,
/// so the app can keep appending, and a line is used only once it is complete.
/// </summary>
internal sealed class EventLogReader(string path)
{
    private const int PollMilliseconds = 40;
    private readonly List<AppEvent> _events = [];
    private readonly MemoryStream _incompleteLine = new();
    private long _position;
    private string? _readError;

    /// <summary>
    /// Asked while waiting. A non-null answer, such as "the app has exited", ends the wait early
    /// instead of letting it run into its timeout.
    /// </summary>
    public Func<string?>? AbortReason { get; set; }

    /// <summary>The number of events read so far. Events logged later have this index or a higher one.</summary>
    public int Mark()
    {
        Poll();
        return _events.Count;
    }

    public IReadOnlyList<AppEvent> Since(int mark)
    {
        Poll();
        return _events.Skip(mark).ToList();
    }

    /// <summary>
    /// Waits until every named event has appeared after the mark and returns all events since the mark.
    /// Fails at once when one of the <paramref name="failOn"/> events appears, and fails with the events
    /// seen so far when the time is up.
    /// </summary>
    public IReadOnlyList<AppEvent> WaitForAll(
        int mark,
        IReadOnlyCollection<string> names,
        TimeSpan timeout,
        string what,
        IReadOnlyCollection<string>? failOn = null)
    {
        var watch = Stopwatch.StartNew();
        string? abortReason = null;
        while (true)
        {
            Poll();
            var seen = _events.Skip(mark).ToList();

            var unwanted = failOn is null ? null : seen.FirstOrDefault(appEvent => failOn.Contains(appEvent.Name));
            if (unwanted is not null)
                throw new ScenarioFailure(
                    $"The app logged '{unwanted}' while the driver was waiting for {what}. Events so far: {Describe(seen)}");

            if (names.All(name => seen.Any(appEvent => appEvent.Name == name)))
                return seen;

            // The log was read once more after the reason to stop appeared, so nothing written last is missed.
            if (abortReason is not null)
                throw new ScenarioFailure(
                    $"{abortReason} The driver was waiting for {what}. Events so far: {Describe(seen)}");

            abortReason = AbortReason?.Invoke();
            if (abortReason is not null)
                continue;

            if (watch.Elapsed >= timeout)
                throw new ScenarioFailure(
                    $"Timed out after {timeout.TotalSeconds:0} s waiting for {what}. Events so far: {Describe(seen)}"
                    + (_readError is null ? "" : $" The event log could not be read: {_readError}"));

            Thread.Sleep(PollMilliseconds);
        }
    }

    public static string Describe(IReadOnlyCollection<AppEvent> events) =>
        events.Count == 0 ? "(none)" : string.Join(" | ", events);

    /// <summary>Reads whatever the app has appended since the last call.</summary>
    public void Poll()
    {
        try
        {
            if (!File.Exists(path))
                return;

            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            if (stream.Length < _position)
            {
                // The file was replaced by a shorter one; start over rather than read from the middle.
                _position = 0;
                _incompleteLine.SetLength(0);
            }

            stream.Seek(_position, SeekOrigin.Begin);
            var buffer = new byte[8192];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                _position += read;
                Append(buffer.AsSpan(0, read));
            }

            _readError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next poll tries again. A wait that runs out of time reports this message.
            _readError = ex.Message;
        }
    }

    private void Append(ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            if (value != (byte)'\n')
            {
                _incompleteLine.WriteByte(value);
                continue;
            }

            var line = Encoding.UTF8
                .GetString(_incompleteLine.GetBuffer(), 0, (int)_incompleteLine.Length)
                .TrimStart('\uFEFF')
                .TrimEnd('\r');
            _incompleteLine.SetLength(0);
            if (line.Length > 0)
                _events.Add(AppEvent.Parse(line));
        }
    }
}
