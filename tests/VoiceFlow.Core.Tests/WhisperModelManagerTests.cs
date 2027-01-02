using System.Net;
using VoiceFlow.Recognition;

namespace VoiceFlow.Core.Tests;

public class WhisperModelManagerTests
{
    [Fact]
    public async Task Interrupted_download_resumes_and_is_never_reported_as_installed()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var handler = new PartialContentHandler();
            var manager = new WhisperModelManager(new HttpClient(handler), directory.FullName);

            await Assert.ThrowsAsync<InvalidDataException>(() => manager.DownloadSmallModelAsync());
            await Assert.ThrowsAsync<InvalidDataException>(() => manager.DownloadSmallModelAsync());

            Assert.Equal([null, 100L], handler.RequestedOffsets);
            Assert.Equal(200, new FileInfo(manager.SmallModelPath + ".download").Length);
            Assert.False(manager.IsSmallModelInstalled());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Drops the connection after 100 bytes each time.</summary>
    private sealed class PartialContentHandler : HttpMessageHandler
    {
        public List<long?> RequestedOffsets { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var offset = request.Headers.Range?.Ranges.Single().From;
            RequestedOffsets.Add(offset);
            var response = new HttpResponseMessage(offset is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(new byte[100])
            };
            if (offset is { } from)
                response.Content.Headers.ContentRange = new(from, from + 99);
            return Task.FromResult(response);
        }
    }
}
