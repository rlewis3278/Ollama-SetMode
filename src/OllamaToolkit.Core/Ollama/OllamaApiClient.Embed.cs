using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OllamaToolkit.Core.Ollama;

public sealed partial class OllamaApiClient
{
    public async Task<BenchmarkEmbedResult> BenchmarkEmbedAsync(
        string model,
        string input,
        bool warmup = true,
        IProgress<string>? stageProgress = null,
        CancellationToken cancellationToken = default)
    {
        using var activity = BenchmarkInferenceActivity?.Begin();
        if (warmup)
        {
            stageProgress?.Report("warmup");
            await EmbedRawAsync(model, "warmup", cancellationToken).ConfigureAwait(false);
        }

        stageProgress?.Report("measure");
        var raw = await EmbedRawAsync(model, input, cancellationToken).ConfigureAwait(false);
        var totalSeconds = raw.TotalDurationNs / 1_000_000_000.0;
        var latencyMs = raw.TotalDurationNs / 1_000_000.0;
        var promptTps = totalSeconds > 0 && raw.PromptEvalCount > 0
            ? raw.PromptEvalCount / totalSeconds
            : 0;

        return new BenchmarkEmbedResult
        {
            LatencyMs = Math.Round(latencyMs, 2),
            PromptEvalTps = Math.Round(promptTps, 2),
            PromptEvalCount = raw.PromptEvalCount,
            Dimensions = raw.Embeddings?.FirstOrDefault()?.Count ?? 0
        };
    }

    private async Task<EmbedRawResponse> EmbedRawAsync(
        string model,
        string input,
        CancellationToken cancellationToken)
    {
        var body = new { model, input };
        using var response = await _httpClient.PostAsJsonAsync($"{_host}/api/embed", body, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<EmbedRawResponse>(JsonFileHelper.Options, cancellationToken)
            .ConfigureAwait(false);
        return payload ?? new EmbedRawResponse();
    }

}
