using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace TunnelDesk.Core.SingBoxEngine;

public sealed class ClashApi : IDisposable
{
    private readonly HttpClient client;
    public ClashApi(int port, string secret)
    {
        client = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
    }
    public async Task<bool> ReadyAsync(CancellationToken ct)
    {
        try
        {
            using var response = await client.GetAsync("version", ct);
            if (response.StatusCode != System.Net.HttpStatusCode.OK) return false;
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("version", out var version)
                && version.ValueKind == JsonValueKind.String
                && version.GetString() is string value
                && value.StartsWith("sing-box ", StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(value["sing-box ".Length..]);
        }
        catch (HttpRequestException) { return false; }
        catch (JsonException) { return false; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }
    public async IAsyncEnumerable<TrafficSample> TrafficAsync([EnumeratorCancellation] CancellationToken ct)
    {
        using var response = await client.GetAsync("traffic", HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            using var json = JsonDocument.Parse(line);
            yield return new(json.RootElement.GetProperty("up").GetInt64(), json.RootElement.GetProperty("down").GetInt64());
        }
    }
    public async Task<int> DelayAsync(CancellationToken ct)
    {
        using var response = await client.GetAsync("proxies/proxy/delay?timeout=5000&url=" + Uri.EscapeDataString("https://www.gstatic.com/generate_204"), ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return json.RootElement.GetProperty("delay").GetInt32();
    }
    public void Dispose() => client.Dispose();
}
