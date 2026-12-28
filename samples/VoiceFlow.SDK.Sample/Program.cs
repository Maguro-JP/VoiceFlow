using VoiceFlow.SDK;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

var client = new VoiceFlowClient();
var ping = await client.PingAsync(cancellation.Token);
if (!ping.Success)
{
    Console.Error.WriteLine(ping.ErrorMessage ?? "VoiceFlow host is unavailable.");
    return 1;
}

Console.WriteLine("VoiceFlow host connected.");
Console.WriteLine("Enter = stop and return transcript / Ctrl+C = cancel.");

var start = await client.StartTranscriptionAsync("ja-JP", cancellationToken: cancellation.Token);
if (!start.Success || string.IsNullOrWhiteSpace(start.SessionId))
{
    Console.Error.WriteLine(start.ErrorMessage ?? "Could not start transcription.");
    return 2;
}

var sessionId = start.SessionId;
var pollTask = Task.Run(async () =>
{
    string? lastText = null;
    while (!cancellation.IsCancellationRequested)
    {
        var result = await client.GetTranscriptionResultAsync(sessionId, cancellation.Token);
        if (!result.Success)
            throw new InvalidOperationException(result.ErrorMessage ?? "Transcript polling failed.");

        if (!string.Equals(lastText, result.Text, StringComparison.Ordinal))
        {
            lastText = result.Text;
            if (!string.IsNullOrWhiteSpace(lastText))
                Console.Write($"\r{lastText}   ");
        }

        await Task.Delay(300, cancellation.Token);
    }
}, cancellation.Token);

var stopRequested = false;
try
{
    await Task.Run(Console.ReadLine, cancellation.Token);
    stopRequested = !cancellation.IsCancellationRequested;
}
catch (OperationCanceledException)
{
    // Ctrl+C requests cancellation below.
}

if (stopRequested)
{
    var stopped = await client.StopTranscriptionAsync(sessionId, CancellationToken.None);
    if (!stopped.Success)
    {
        Console.Error.WriteLine(stopped.ErrorMessage ?? "Could not finalize transcription.");
        return 3;
    }

    Console.WriteLine();
    Console.WriteLine("Final transcript:");
    Console.WriteLine(stopped.Text);
}
else
{
    await client.CancelTranscriptionAsync(sessionId, CancellationToken.None);
    Console.WriteLine();
    Console.WriteLine("Transcription cancelled.");
}

try { await pollTask; }
catch (OperationCanceledException) { }
catch (InvalidOperationException ex) { Console.Error.WriteLine(ex.Message); }

return 0;
