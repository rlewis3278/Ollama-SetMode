using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OllamaToolkit.Core.Ollama;

public sealed partial class OllamaApiClient
{
    private async Task<HttpResponseMessage> SendPullRequestAsync(
        string model,
        CancellationToken cancellationToken)
    {
        try
        {
            var body = new { name = model, stream = true };
            var json = JsonSerializer.Serialize(body, JsonFileHelper.Options);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_host}/api/pull") { Content = content };
            return await _httpClient.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (OllamaConnectionHelper.IsConnectionError(ex))
        {
            InvalidateCaches();
            throw new InvalidOperationException(OllamaConnectionHelper.FormatUserMessage(ex), ex);
        }
    }

    public async Task<bool> IsModelInstalledAsync(string model, CancellationToken cancellationToken = default)
    {
        var tags = await GetTagsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        return tags.Any(t => t.Name.Equals(model, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<long?> ProbePullSizeAsync(string model, CancellationToken cancellationToken = default)
    {
        using var response = await SendPullRequestAsync(model, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        var tracker = new PullProgressTracker();
        long? lastAggregateTotal = null;
        var stableAggregateReads = 0;
        long? capturedTotal = null;

        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            PullChunk? chunk;
            try
            {
                chunk = JsonSerializer.Deserialize<PullChunk>(line, JsonFileHelper.Options);
            }
            catch
            {
                continue;
            }

            if (chunk is null)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(chunk.Error))
            {
                throw new InvalidOperationException(chunk.Error);
            }

            var progress = tracker.Update(chunk);
            if (progress.TotalBytes is > 0)
            {
                var total = progress.TotalBytes.Value;
                capturedTotal = total;
                if (lastAggregateTotal == total)
                {
                    stableAggregateReads++;
                }
                else
                {
                    lastAggregateTotal = total;
                    stableAggregateReads = 0;
                }

                if (progress.CompletedBytes is > 0 || stableAggregateReads >= 1)
                {
                    break;
                }
            }
        }

        if (capturedTotal is > 0)
        {
            try
            {
                await DeleteAsync(model, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Probe may not have created a local tag yet.
            }
        }

        return capturedTotal;
    }

    public async Task PullAsync(
        string model,
        IProgress<ModelPullProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        using var response = await SendPullRequestAsync(model, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        var tracker = new PullProgressTracker();

        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            PullChunk? chunk;
            try
            {
                chunk = JsonSerializer.Deserialize<PullChunk>(line, JsonFileHelper.Options);
            }
            catch
            {
                continue;
            }

            if (!string.IsNullOrEmpty(chunk?.Error))
            {
                throw new InvalidOperationException(chunk.Error);
            }

            if (!string.IsNullOrEmpty(chunk?.Status))
            {
                progress?.Report(tracker.Update(chunk));
            }

            if (chunk?.Status?.Equals("success", StringComparison.OrdinalIgnoreCase) == true)
            {
                _tagsCache = null;
                return;
            }
        }
    }

    public async Task DeleteAsync(string model, CancellationToken cancellationToken = default)
    {
        var body = new { name = model };
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"{_host}/api/delete")
        {
            Content = JsonContent.Create(body, options: JsonFileHelper.Options)
        };
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        _tagsCache = null;
    }

}
