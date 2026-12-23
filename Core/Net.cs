using System.Net.Sockets;

namespace JarvisMobile.Core;

/// <summary>
/// Shared HTTP helpers.
/// - Uses .NET's own SocketsHttpHandler (not the Java one) with short-lived pooled connections:
///   after the phone sleeps or switches network, Android kills idle sockets and the Java handler
///   then fails with "Socket closed" / "Software caused connection abort".
/// - Retries network failures automatically (fresh connection each time).
/// </summary>
public static class Net
{
    public static HttpClient CreateClient(TimeSpan timeout, Uri? baseAddress = null)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        };
        var client = new HttpClient(handler) { Timeout = timeout };
        if (baseAddress is not null) client.BaseAddress = baseAddress;
        return client;
    }

    /// <summary>Sends a request (built fresh for every attempt), retrying network errors up to 3 times.</summary>
    public static async Task<HttpResponseMessage> SendAsync(HttpClient client, Func<HttpRequestMessage> buildRequest, CancellationToken ct, int maxAttempts = 3)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await client.SendAsync(buildRequest(), ct);
            }
            catch (Exception ex) when (attempt < maxAttempts && IsNetworkError(ex, ct) && ex is not TaskCanceledException)
            {
                Log($"attempt {attempt} failed: {ex.GetType().Name}: {ex.Message} | inner: {ex.InnerException?.GetType().Name}: {ex.InnerException?.Message}");
                await Task.Delay(TimeSpan.FromMilliseconds(attempt == 1 ? 400 : 1500), ct);
            }
            catch (Exception ex)
            {
                Log($"attempt {attempt} gave up: {ex}");
                throw;
            }
        }
    }

    public static async Task<string> GetStringAsync(HttpClient client, string url, CancellationToken ct = default)
    {
        using var resp = await SendAsync(client, () => new HttpRequestMessage(HttpMethod.Get, url), ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    public static void Log(string message) => Android.Util.Log.Warn("JarvisNet", message);

    /// <summary>True for dropped connections, DNS hiccups and timeouts (not for user cancellation).</summary>
    public static bool IsNetworkError(Exception ex, CancellationToken ct = default) =>
        !ct.IsCancellationRequested && ex switch
        {
            HttpRequestException => true,
            IOException => true,
            SocketException => true,
            TaskCanceledException => true,     // HttpClient timeout
            Java.IO.IOException => true,       // Java "Socket closed", "connection abort", etc.
            _ when ex.InnerException is not null => IsNetworkError(ex.InnerException, ct),
            _ => false,
        };
}
