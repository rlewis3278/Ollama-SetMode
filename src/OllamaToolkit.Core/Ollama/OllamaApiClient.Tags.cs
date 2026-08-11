using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OllamaToolkit.Core.Ollama;

public sealed partial class OllamaApiClient
{
    public async Task<bool> IsReadyAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _httpClient.GetAsync($"{_host}/api/tags", cancellationToken)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> IsReadyCachedAsync(int ttlSec = 10, CancellationToken cancellationToken = default)
    {
        if ((DateTime.UtcNow - _readyCheckedAt).TotalSeconds < ttlSec)
        {
            return _readyCached;
        }

        _readyCached = await IsReadyAsync(cancellationToken).ConfigureAwait(false);
        _readyCheckedAt = DateTime.UtcNow;
        return _readyCached;
    }

    public async Task<IReadOnlyList<OllamaModelTag>> GetTagsAsync(
        int timeoutSec = 10,
        int ttlSec = 15,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (!forceRefresh && _tagsCache is not null && (DateTime.UtcNow - _tagsCheckedAt).TotalSeconds < ttlSec)
        {
            return _tagsCache;
        }

        var attempts = forceRefresh ? 3 : 1;
        Exception? lastError = null;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

            try
            {
                var response = await _httpClient.GetFromJsonAsync<TagsResponse>(
                    $"{_host}/api/tags", JsonFileHelper.Options, cts.Token).ConfigureAwait(false);
                _tagsCache = response?.Models ?? new List<OllamaModelTag>();
                _tagsCheckedAt = DateTime.UtcNow;
                if (_tagsCache.Count > 0)
                {
                    _readyCached = true;
                    _readyCheckedAt = DateTime.UtcNow;
                }

                return _tagsCache;
            }
            catch (Exception ex) when (attempt < attempts)
            {
                lastError = ex;
                await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        if (lastError is not null)
        {
            System.Diagnostics.Debug.WriteLine($"GetTagsAsync failed after {attempts} attempt(s): {lastError.Message}");
        }

        if (_tagsCache is not null)
        {
            _tagsCheckedAt = DateTime.UtcNow;
            return _tagsCache;
        }

        return Array.Empty<OllamaModelTag>();
    }

    public async Task<OllamaTagsSnapshot> FetchTagsSnapshotAsync(
        int timeoutSec = 10,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (!forceRefresh && _tagsCache is not null && (DateTime.UtcNow - _tagsCheckedAt).TotalSeconds < 15)
        {
            return new OllamaTagsSnapshot
            {
                Reachable = _readyCached,
                Tags = _tagsCache
            };
        }

        var tags = await GetTagsAsync(timeoutSec, ttlSec: 0, forceRefresh, cancellationToken)
            .ConfigureAwait(false);
        return new OllamaTagsSnapshot
        {
            Reachable = _readyCached,
            Tags = tags
        };
    }

    public void InvalidateCaches()
    {
        _tagsCache = null;
        _tagsCheckedAt = DateTime.MinValue;
        _readyCached = false;
        _readyCheckedAt = DateTime.MinValue;
    }

}
