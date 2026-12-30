using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace TunnelDesk.Core.KeyParser;

public sealed record SotaApiOptions
{
    public Uri BaseUri { get; init; } = new(SotaKeyResolver.Origin);
    public string ListPath { get; init; } = "connection/list";
    public string ConnectPath { get; init; } = "connection/connect";
    public string DisconnectPath { get; init; } = "connection/disconnect";
    public string KeyField { get; init; } = "X-Access-Key";
    public string DeviceField { get; init; } = "X-HWID";
    public string GateField { get; init; } = "gate_id";
    public string GatewayField { get; init; } = "gateway_name";
    public bool PostJson { get; init; }
}

public enum SotaOperation { List, Connect, Disconnect }
public sealed record SotaReply(int Status, string Body);
public interface ISotaApiClient
{
    Task<SotaReply> SendAsync(SotaOperation operation, string key, string deviceId, SotaLocation? location, CancellationToken ct);
}

public sealed class SotaRestClient : ISotaApiClient
{
    private readonly SotaApiOptions options;
    public SotaRestClient(SotaApiOptions? options = null) : this(Shared, options ?? new()) { }
    internal SotaRestClient(HttpClient client, SotaApiOptions options)
    {
        this.client = client;
        this.options = options;
    }
    private const int Limit = 4 * 1024 * 1024;
    private static readonly HttpClient Shared = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false
    });
    private readonly HttpClient client;

    public async Task<SotaReply> SendAsync(SotaOperation operation, string key, string deviceId, SotaLocation? location, CancellationToken ct)
    {
        var path = operation switch
        {
            SotaOperation.List => options.ListPath,
            SotaOperation.Connect => options.ConnectPath,
            SotaOperation.Disconnect => options.DisconnectPath,
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        var uri = new Uri(options.BaseUri, path);
        if (uri.Scheme != "https" || uri.Authority != options.BaseUri.Authority || uri.UserInfo.Length != 0)
            throw new InvalidOperationException("Ожидается HTTPS на сервере Sota.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(options.PostJson ? HttpMethod.Post : HttpMethod.Get, uri);
        var fields = new Dictionary<string, object>();
        if (location != null)
        {
            fields.Add(options.GateField, location.GateId);
            if (location.GatewayName != null) fields.Add(options.GatewayField, location.GatewayName);
        }
        if (options.PostJson)
        {
            fields.Add(options.KeyField, key);
            fields.Add(options.DeviceField, deviceId);
            request.Content = JsonContent.Create(fields);
        }
        else
        {
            request.Headers.Add(options.KeyField, key);
            request.Headers.Add(options.DeviceField, deviceId);
            if (fields.Count > 0)
            {
                var query = string.Join("&", fields.Select(f => Uri.EscapeDataString(f.Key) + "=" +
                    Uri.EscapeDataString(Convert.ToString(f.Value, System.Globalization.CultureInfo.InvariantCulture)!)));
                request.RequestUri = new UriBuilder(uri) { Query = query }.Uri;
            }
        }
        request.Headers.Add("X-Device-Name", "TunnelDesk Windows");
        request.Headers.UserAgent.ParseAdd("TunnelDesk-Client/1.0 (Windows)");
        request.Headers.Accept.ParseAdd("application/json, text/plain");
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400 || response.Content.Headers.ContentLength > Limit) throw InvalidResponse();
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var block = new byte[16384];
            int read;
            while ((read = await input.ReadAsync(block, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > Limit) throw InvalidResponse();
                buffer.Write(block, 0, read);
            }
            var body = new UTF8Encoding(false, true).GetString(buffer.GetBuffer(), 0, (int)buffer.Length)
                .TrimStart('\uFEFF').Trim();
            return new((int)response.StatusCode, body);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new SotaException(SotaError.Network); }
        catch (Exception e) when (e is HttpRequestException or IOException) { throw new SotaException(SotaError.Network); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException) { throw InvalidResponse(); }
    }

    private static SotaException InvalidResponse() => new(SotaError.InvalidResponse);
}
