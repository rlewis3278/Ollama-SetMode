using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OllamaToolkit.Core.Ollama;

public sealed partial class OllamaApiClient
{
    public async Task<BenchmarkGenerateResult> BenchmarkGenerateAsync(
        string model,
        string prompt,
        int numPredict = 32,
        int numCtx = 8192,
        bool warmup = true,
        IProgress<int>? tokenProgress = null,
        CancellationToken cancellationToken = default)
    {
        using var activity = BenchmarkInferenceActivity?.Begin();
        if (warmup)
        {
            tokenProgress?.Report(0);
            await GenerateRawAsync(model, "ok", 8, numCtx, cancellationToken).ConfigureAwait(false);
            tokenProgress?.Report(Math.Max(1, (int)(numPredict * 0.1)));
        }

        try
        {
            return await BenchmarkGenerateStreamingAsync(
                model, prompt, numPredict, numCtx, tokenProgress, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            var raw = await GenerateRawAsync(model, prompt, numPredict, numCtx, cancellationToken)
                .ConfigureAwait(false);
            tokenProgress?.Report(raw.EvalCount);
            return ToBenchmarkGenerateResult(raw);
        }
    }

    public async Task<BenchmarkGenerateResult> BenchmarkGenerateStreamingAsync(
        string model,
        string prompt,
        int numPredict,
        int numCtx,
        IProgress<int>? tokenProgress = null,
        CancellationToken cancellationToken = default)
    {
        var body = new
        {
            model,
            prompt,
            stream = true,
            options = new { num_predict = numPredict, num_ctx = numCtx, temperature = 0.2 }
        };

        var json = JsonSerializer.Serialize(body, JsonFileHelper.Options);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_host}/api/generate") { Content = content };
        using var response = await _httpClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);

        var responseText = new StringBuilder();
        GenerateRawResponse? final = null;
        var lastReported = -1;

        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            GenerateStreamChunk? chunk;
            try
            {
                chunk = JsonSerializer.Deserialize<GenerateStreamChunk>(line, JsonFileHelper.Options);
            }
            catch
            {
                continue;
            }

            if (!string.IsNullOrEmpty(chunk?.Response))
            {
                responseText.Append(chunk.Response);
            }

            if (chunk?.EvalCount is > 0 && chunk.EvalCount != lastReported)
            {
                lastReported = chunk.EvalCount;
                tokenProgress?.Report(chunk.EvalCount);
            }

            if (chunk?.Done == true)
            {
                final = new GenerateRawResponse
                {
                    Response = responseText.ToString(),
                    EvalCount = chunk.EvalCount,
                    EvalDurationNs = chunk.EvalDurationNs,
                    PromptEvalCount = chunk.PromptEvalCount,
                    PromptEvalDurationNs = chunk.PromptEvalDurationNs
                };
                break;
            }
        }

        final ??= new GenerateRawResponse { Response = responseText.ToString() };
        tokenProgress?.Report(final.EvalCount > 0 ? final.EvalCount : numPredict);
        return ToBenchmarkGenerateResult(final);
    }

    private static BenchmarkGenerateResult ToBenchmarkGenerateResult(GenerateRawResponse raw)
    {
        var evalSeconds = raw.EvalDurationNs / 1_000_000_000.0;
        var promptSeconds = raw.PromptEvalDurationNs / 1_000_000_000.0;
        var generationTps = evalSeconds > 0 ? raw.EvalCount / evalSeconds : 0;
        var promptTps = promptSeconds > 0 ? raw.PromptEvalCount / promptSeconds : 0;
        var ttftMs = raw.PromptEvalDurationNs / 1_000_000.0;

        return new BenchmarkGenerateResult
        {
            Response = raw.Response,
            GenerationTps = Math.Round(generationTps, 2),
            PromptEvalTps = Math.Round(promptTps, 2),
            TtftMs = Math.Round(ttftMs, 2),
            EvalCount = raw.EvalCount
        };
    }

    public async Task<string> GenerateAsync(
        string model,
        string prompt,
        int maxPredict = 96,
        int numCtx = 4096,
        CancellationToken cancellationToken = default)
    {
        var body = new
        {
            model,
            prompt,
            stream = false,
            options = new { num_predict = maxPredict, num_ctx = numCtx, temperature = 0.2 }
        };

        var raw = await GenerateRawAsync(model, prompt, maxPredict, numCtx, cancellationToken).ConfigureAwait(false);
        return raw.Response;
    }

    private async Task<GenerateRawResponse> GenerateRawAsync(
        string model,
        string prompt,
        int maxPredict,
        int numCtx,
        CancellationToken cancellationToken)
    {
        var body = new
        {
            model,
            prompt,
            stream = false,
            options = new { num_predict = maxPredict, num_ctx = numCtx, temperature = 0.2 }
        };

        using var response = await _httpClient.PostAsJsonAsync($"{_host}/api/generate", body, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<GenerateRawResponse>(JsonFileHelper.Options, cancellationToken)
            .ConfigureAwait(false);
        return payload ?? new GenerateRawResponse();
    }

}
