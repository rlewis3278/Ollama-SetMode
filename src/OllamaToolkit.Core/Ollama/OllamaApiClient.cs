using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OllamaToolkit.Core.Ollama;

public sealed partial class OllamaApiClient : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly string _host;
    private DateTime _readyCheckedAt = DateTime.MinValue;
    private bool _readyCached;
    private DateTime _tagsCheckedAt = DateTime.MinValue;
    private IReadOnlyList<OllamaModelTag>? _tagsCache;

    public InferenceActivityCallbacks? BenchmarkInferenceActivity { get; set; }
    public InferenceActivityCallbacks? ChatInferenceActivity { get; set; }

    public OllamaApiClient(string? host = null, HttpClient? httpClient = null)
    {
        _host = (host ?? ConfigPaths.DefaultOllamaHost).TrimEnd('/');
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
    }


    public void Dispose() => _httpClient.Dispose();

    private sealed class TagsResponse
    {
        [JsonPropertyName("models")]
        public List<OllamaModelTag>? Models { get; set; }
    }

    private sealed class GenerateRawResponse
    {
        [JsonPropertyName("response")]
        public string Response { get; set; } = string.Empty;

        [JsonPropertyName("eval_count")]
        public int EvalCount { get; set; }

        [JsonPropertyName("eval_duration")]
        public long EvalDurationNs { get; set; }

        [JsonPropertyName("prompt_eval_count")]
        public int PromptEvalCount { get; set; }

        [JsonPropertyName("prompt_eval_duration")]
        public long PromptEvalDurationNs { get; set; }
    }

    private sealed class GenerateStreamChunk
    {
        [JsonPropertyName("response")]
        public string? Response { get; set; }

        [JsonPropertyName("done")]
        public bool Done { get; set; }

        [JsonPropertyName("eval_count")]
        public int EvalCount { get; set; }

        [JsonPropertyName("eval_duration")]
        public long EvalDurationNs { get; set; }

        [JsonPropertyName("prompt_eval_count")]
        public int PromptEvalCount { get; set; }

        [JsonPropertyName("prompt_eval_duration")]
        public long PromptEvalDurationNs { get; set; }
    }

    private sealed class ChatStreamChunk
    {
        [JsonPropertyName("message")]
        public ChatMessage? Message { get; set; }

        [JsonPropertyName("done")]
        public bool Done { get; set; }
    }

    private sealed class PullChunk
    {
        [JsonPropertyName("status")]
        public string? Status { get; set; }

        [JsonPropertyName("error")]
        public string? Error { get; set; }

        [JsonPropertyName("digest")]
        public string? Digest { get; set; }

        [JsonPropertyName("completed")]
        public long? Completed { get; set; }

        [JsonPropertyName("total")]
        public long? Total { get; set; }
    }

    private sealed class PullProgressTracker
    {
        private readonly Dictionary<string, LayerProgress> _layers = new(StringComparer.Ordinal);
        private long _lastCompletedBytes;
        private DateTime _lastSampleUtc = DateTime.MinValue;
        private double _smoothedBytesPerSecond;

        public ModelPullProgress Update(PullChunk chunk)
        {
            if (chunk.Total is > 0 || chunk.Completed is >= 0)
            {
                var key = ResolveLayerKey(chunk);
                if (!_layers.TryGetValue(key, out var layer))
                {
                    layer = new LayerProgress();
                    _layers[key] = layer;
                }

                if (chunk.Total is > 0)
                {
                    layer.Total = chunk.Total.Value;
                }

                if (chunk.Completed is >= 0)
                {
                    layer.Completed = chunk.Completed.Value;
                }
            }

            var (completedBytes, totalBytes, percent) = ComputeAggregateProgress(chunk);
            var (bytesPerSecond, eta) = ComputeSpeedAndEta(completedBytes, totalBytes);
            return new ModelPullProgress
            {
                Status = chunk.Status ?? string.Empty,
                Percent = percent,
                CompletedBytes = completedBytes,
                TotalBytes = totalBytes,
                BytesPerSecond = bytesPerSecond,
                EstimatedTimeRemaining = eta
            };
        }

        private (double? BytesPerSecond, TimeSpan? Eta) ComputeSpeedAndEta(long? completedBytes, long? totalBytes)
        {
            if (completedBytes is not >= 0)
            {
                return (null, null);
            }

            var now = DateTime.UtcNow;
            if (_lastSampleUtc != DateTime.MinValue)
            {
                var elapsed = (now - _lastSampleUtc).TotalSeconds;
                if (elapsed >= 0.25)
                {
                    var delta = completedBytes.Value - _lastCompletedBytes;
                    if (delta > 0)
                    {
                        var instant = delta / elapsed;
                        _smoothedBytesPerSecond = _smoothedBytesPerSecond <= 0
                            ? instant
                            : _smoothedBytesPerSecond * 0.7 + instant * 0.3;
                    }

                    _lastCompletedBytes = completedBytes.Value;
                    _lastSampleUtc = now;
                }
            }
            else
            {
                _lastCompletedBytes = completedBytes.Value;
                _lastSampleUtc = now;
            }

            if (_smoothedBytesPerSecond <= 0)
            {
                return (null, null);
            }

            TimeSpan? eta = null;
            if (totalBytes is > 0 && completedBytes.Value < totalBytes.Value)
            {
                var remaining = totalBytes.Value - completedBytes.Value;
                eta = TimeSpan.FromSeconds(remaining / _smoothedBytesPerSecond);
            }

            return (_smoothedBytesPerSecond, eta);
        }

        private (long? CompletedBytes, long? TotalBytes, int? Percent) ComputeAggregateProgress(PullChunk chunk)
        {
            long totalBytes = 0;
            long completedBytes = 0;
            foreach (var layer in _layers.Values)
            {
                if (layer.Total <= 0)
                {
                    continue;
                }

                totalBytes += layer.Total;
                completedBytes += Math.Min(layer.Completed, layer.Total);
            }

            if (totalBytes > 0)
            {
                var pct = (int)Math.Clamp(100.0 * completedBytes / totalBytes, 0, 100);
                return (completedBytes, totalBytes, pct);
            }

            if (chunk.Total is > 0 && chunk.Completed is >= 0)
            {
                var pct = (int)Math.Clamp(100.0 * chunk.Completed.Value / chunk.Total.Value, 0, 100);
                return (chunk.Completed.Value, chunk.Total.Value, pct);
            }

            return (null, null, null);
        }

        private static string ResolveLayerKey(PullChunk chunk)
        {
            if (!string.IsNullOrWhiteSpace(chunk.Digest))
            {
                return chunk.Digest;
            }

            if (!string.IsNullOrWhiteSpace(chunk.Status))
            {
                var shaIndex = chunk.Status.IndexOf("sha256:", StringComparison.OrdinalIgnoreCase);
                if (shaIndex >= 0)
                {
                    return chunk.Status[shaIndex..].Trim();
                }

                return chunk.Status;
            }

            return "layer";
        }

        private sealed class LayerProgress
        {
            public long Completed { get; set; }
            public long Total { get; set; }
        }
    }

}

public sealed class OllamaTagsSnapshot
{
    public bool Reachable { get; init; }
    public IReadOnlyList<OllamaModelTag> Tags { get; init; } = Array.Empty<OllamaModelTag>();
}

public sealed class OllamaModelTag
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("modified_at")]
    public DateTimeOffset? ModifiedAt { get; set; }

    [JsonPropertyName("details")]
    public OllamaModelDetails? Details { get; set; }

    [JsonPropertyName("remote_host")]
    public string? RemoteHost { get; set; }
}

public sealed class OllamaModelDetails
{
    [JsonPropertyName("parameter_size")]
    public string? ParameterSize { get; set; }

    [JsonPropertyName("quantization_level")]
    public string? QuantizationLevel { get; set; }

    [JsonPropertyName("format")]
    public string? Format { get; set; }

    [JsonPropertyName("family")]
    public string? Family { get; set; }
}

public sealed class BenchmarkGenerateResult
{
    public string Response { get; init; } = string.Empty;
    public double GenerationTps { get; init; }
    public double PromptEvalTps { get; init; }
    public double TtftMs { get; init; }
    public int EvalCount { get; init; }
}

public sealed class BenchmarkEmbedResult
{
    public double LatencyMs { get; init; }
    public double PromptEvalTps { get; init; }
    public int PromptEvalCount { get; init; }
    public int Dimensions { get; init; }
}

public sealed class EmbedRawResponse
{
    [JsonPropertyName("model")]
    public string? Model { get; set; }

    [JsonPropertyName("embeddings")]
    public List<List<double>>? Embeddings { get; set; }

    [JsonPropertyName("total_duration")]
    public long TotalDurationNs { get; set; }

    [JsonPropertyName("load_duration")]
    public long LoadDurationNs { get; set; }

    [JsonPropertyName("prompt_eval_count")]
    public int PromptEvalCount { get; set; }
}

public sealed class ChatMessage
{
    [JsonPropertyName("role")]
    public string Role { get; set; } = "user";

    [JsonPropertyName("content")]
    public string Content { get; set; } = string.Empty;
}
