using System.Security.Cryptography;
using System.Text.Json;

namespace Zenith.Session;

/// <summary>
/// The one source of Franchise signing keys (ADR §198): one HTTP client, one cache, one refresh loop. The composition creates it once
/// and passes it to everything that verifies a Franchise token: the RakNet login and the NetherNet signaling verifier. Readers take
/// the cached set (<see cref="Fresh"/>) and never block on the network; the server runs <see cref="KeepFreshAsync"/> while it accepts
/// Xbox logins.
/// </summary>
internal sealed class FranchiseKeyService : IDisposable
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(6);
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

    private readonly Lazy<HttpClient> _http;
    private readonly FranchiseKeyCache _cache;

    /// <param name="fetch">Where keys come from; the default downloads the Franchise JWKS. Tests pass their own.</param>
    public FranchiseKeyService(Func<CancellationToken, Task<IReadOnlyList<RSAParameters>>>? fetch = null, TimeProvider? time = null)
    {
        // Created on first download: a runtime composed by a test never opens a client.
        _http = new Lazy<HttpClient>(() => new HttpClient { Timeout = TimeSpan.FromSeconds(5) });
        _cache = new FranchiseKeyCache(fetch ?? DownloadAsync, Lifetime, time);
    }

    /// <summary>The cached key set if it has not expired; null otherwise. Never does I/O.</summary>
    public IReadOnlyList<RSAParameters>? Fresh() => _cache.Fresh();

    /// <summary>The key set, downloading it if the cached one is missing or expired.</summary>
    public Task<IReadOnlyList<RSAParameters>> GetAsync(CancellationToken cancellationToken) => _cache.GetAsync(cancellationToken);

    /// <summary>Refreshes the keys every hour, retrying every 30 s after a failure, until cancelled.</summary>
    public async Task KeepFreshAsync(Action<string> onFailure, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var delay = RefreshInterval;
            try { await GetAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or FormatException or CryptographicException)
            {
                onFailure($"Franchise keys unavailable ({ex.GetType().Name}); FULL logins require valid cached keys.");
                delay = RetryInterval;
            }
            try { await Task.Delay(delay, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
        }
    }

    private async Task<IReadOnlyList<RSAParameters>> DownloadAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.Value.GetAsync(FranchiseTokenValidator.KeySetUrl, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var body = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return FranchiseTokenValidator.ReadKeys(body.RootElement);
    }

    public void Dispose()
    {
        if (_http.IsValueCreated) _http.Value.Dispose();
    }
}
