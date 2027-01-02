using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace VoiceFlow.Recognition;

public sealed record WhisperModelDownloadProgress(long BytesReceived, long TotalBytes)
{
    public double Percentage => TotalBytes <= 0 ? 0 : Math.Clamp(BytesReceived * 100d / TotalBytes, 0, 100);
}

/// <summary>
/// Explicit, resumable model download with a pinned source revision and SHA-256 verification.
/// This class never starts a download unless DownloadSmallModelAsync is called.
/// </summary>
public sealed class WhisperModelManager
{
    /// <summary>Size in bytes of the model that <see cref="DownloadSmallModelAsync"/> installs.</summary>
    public const long SmallModelSize = 487601967;
    private const string SmallModelSha256 = "1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b";
    private const string SmallModelUrl =
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/0b364b566045a405be7225ee1e415a073e04da77/ggml-small.bin";

    private static readonly HttpClient SharedHttpClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly SemaphoreSlim DownloadGate = new(1, 1);
    private readonly HttpClient _httpClient;
    private readonly string _modelDirectory;

    public WhisperModelManager(HttpClient? httpClient = null, string? modelDirectory = null)
    {
        _httpClient = httpClient ?? SharedHttpClient;
        _modelDirectory = modelDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MaguroJP", "VoiceFlow", "models");
    }

    public string SmallModelPath => Path.Combine(_modelDirectory, "ggml-small.bin");

    public bool IsSmallModelInstalled()
    {
        if (!File.Exists(SmallModelPath))
            return false;

        using var stream = File.OpenRead(SmallModelPath);
        var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        return string.Equals(hash, SmallModelSha256, StringComparison.Ordinal);
    }

    public async Task<string> DownloadSmallModelAsync(
        IProgress<WhisperModelDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await DownloadGate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(_modelDirectory);
            var destination = SmallModelPath;
            var partial = destination + ".download";

            if (File.Exists(destination))
            {
                if (IsSmallModelInstalled())
                    return destination;

                File.Delete(destination);
            }

            var existingLength = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            if (existingLength > SmallModelSize)
            {
                File.Delete(partial);
                existingLength = 0;
            }

            if (existingLength == SmallModelSize)
            {
                string completedHash;
                await using (var completedPartial = File.OpenRead(partial))
                {
                    completedHash = Convert.ToHexString(
                        await SHA256.HashDataAsync(completedPartial, cancellationToken)).ToLowerInvariant();
                }

                if (string.Equals(completedHash, SmallModelSha256, StringComparison.Ordinal))
                {
                    File.Move(partial, destination, overwrite: true);
                    return destination;
                }

                File.Delete(partial);
                existingLength = 0;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, SmallModelUrl);
            if (existingLength > 0)
                request.Headers.Range = new RangeHeaderValue(existingLength, null);

            using var response = await _httpClient.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            var append = existingLength > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            if (append && response.Content.Headers.ContentRange?.From != existingLength)
                throw new InvalidDataException("The model server returned an unexpected partial-content range.");

            if (existingLength > 0 && !append)
                existingLength = 0;

            response.EnsureSuccessStatusCode();

            var totalBytes = SmallModelSize;
            var mode = append ? FileMode.Append : FileMode.Create;
            await using (var output = new FileStream(
                partial, mode, FileAccess.Write, FileShare.None, 128 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
            {
                var buffer = new byte[128 * 1024];
                var received = existingLength;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    received += read;
                    progress?.Report(new WhisperModelDownloadProgress(received, totalBytes));
                    if (received > totalBytes)
                        throw new InvalidDataException("The downloaded model is larger than the expected artifact.");
                }

                await output.FlushAsync(cancellationToken);
            }

            var downloadedLength = new FileInfo(partial).Length;
            if (downloadedLength != SmallModelSize)
                throw new InvalidDataException($"The model download is incomplete ({downloadedLength} of {SmallModelSize} bytes). The partial file has been kept so the download can resume.");

            await using (var verifyStream = File.OpenRead(partial))
            {
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(verifyStream, cancellationToken)).ToLowerInvariant();
                if (!string.Equals(hash, SmallModelSha256, StringComparison.Ordinal))
                {
                    File.Delete(partial);
                    throw new InvalidDataException("The downloaded model failed SHA-256 verification. The incomplete or invalid file was deleted.");
                }
            }

            File.Move(partial, destination, overwrite: true);
            progress?.Report(new WhisperModelDownloadProgress(SmallModelSize, SmallModelSize));
            return destination;
        }
        finally
        {
            DownloadGate.Release();
        }
    }
}
