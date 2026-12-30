using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TunnelDesk.Core.KeyParser;

public enum SotaError { InvalidKey, Expired, DeviceLimit, RateLimited, AccessDenied, Network, InvalidResponse, SessionCleanup }

public sealed class SotaException(SotaError reason) : Exception(reason switch
{
    SotaError.InvalidKey => "Sota отклонила ключ. Проверьте, что он скопирован целиком.",
    SotaError.Expired => "Срок подписки Sota истёк. Продлите подписку и обновите ключ.",
    SotaError.DeviceLimit => "Достигнут лимит устройств или сессий Sota. Отключите другое устройство и повторите попытку.",
    SotaError.RateLimited => "Слишком много запросов к Sota. Повторите попытку позже.",
    SotaError.AccessDenied => "Sota отклонила доступ. Проверьте ключ и состояние подписки.",
    SotaError.Network => "Сервис Sota недоступен. Проверьте соединение и повторите попытку.",
    SotaError.SessionCleanup => "Туннель остановлен, но Sota не подтвердила закрытие сессии. Повторите подключение после восстановления сети.",
    _ => "Sota вернула неподдерживаемый ответ. Прежний список серверов сохранён."
})
{
    public SotaError Reason { get; } = reason;
}

/// <summary>Community-documented Sota v1 protocol. One origin per account, no redirects or credential forwarding.</summary>
public sealed class SotaKeyResolver
{
    public const string Origin = "https://lteswag.com/api/v1/public/";
    private readonly ISotaApiClient api;
    public SotaKeyResolver() : this(new SotaRestClient()) { }
    public SotaKeyResolver(ISotaApiClient api) => this.api = api;
    internal SotaKeyResolver(HttpClient mock) : this(new SotaRestClient(mock, new())) { }

    public async Task<IReadOnlyList<ServerProfile>> ResolveAsync(string key, string deviceId, string source, CancellationToken ct = default)
    {
        var payload = await RequestAsync(SotaOperation.List, null, key, deviceId, ct);
        try
        {
            if (payload.StartsWith('[') && JsonNode.Parse(payload) is JsonArray rows &&
                rows.Count > 0 && rows[0] is JsonObject first && first.ContainsKey("id")
                && !first.ContainsKey("configuration") && !first.ContainsKey("outbounds") && !first.ContainsKey("server"))
            {
                var result = new List<ServerProfile>();
                var seen = new HashSet<string>();
                foreach (var item in rows)
                {
                    var row = item?.AsObject() ?? throw InvalidResponse();
                    if (!long.TryParse(row["id"]?.ToString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id))
                        throw InvalidResponse();
                    var name = Label(row["name"] ?? row["shortname"]);
                    void Add(string? gateway)
                    {
                        var identity = AccessKeyParser.ProfileId(FormattableString.Invariant($"{source}/{id}/{gateway}"));
                        if (!seen.Add(identity))
                        {
                            if (gateway is not null) return;
                            throw InvalidResponse();
                        }
                        if (result.Count == 2000) throw InvalidResponse();
                        result.Add(new(identity, gateway is null ? name : $"{name} · {gateway}", "sota", "", 0,
                            new(), source, Location: new(id, gateway)));
                    }
                    Add(null);
                    if (row["gateways"] is JsonArray gateways)
                    {
                        foreach (var gw in gateways.OfType<JsonObject>())
                            if (gw["name"] is not null && !string.IsNullOrWhiteSpace(gw["name"]!.ToString())) Add(Label(gw["name"]));
                    }
                }
                return result;
            }
            return Profiles(payload, source);
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or ArgumentException)
        { throw InvalidResponse(); }
    }

    internal async Task<IReadOnlyList<ServerProfile>> ConnectAsync(SotaLocation location, string key, string deviceId, string source, CancellationToken ct)
    {
        return Profiles(await RequestAsync(SotaOperation.Connect, location, key, deviceId, ct), source);
    }

    internal async Task DisconnectAsync(string key, string deviceId, CancellationToken ct)
        => _ = await RequestAsync(SotaOperation.Disconnect, null, key, deviceId, ct);

    private static IReadOnlyList<ServerProfile> Profiles(string payload, string source)
    {
        try
        {
            return AccessKeyParser.ParseSubscription(payload, source)
                .Select(p => p with { Id = AccessKeyParser.ProfileId(source + "/" + p.Id) }).ToArray();
        }
        catch (FormatException) { throw InvalidResponse(); }
    }

    private static string Label(JsonNode? value)
    {
        var label = value?.GetValue<string>()?.Trim();
        if (string.IsNullOrEmpty(label) || label.Length > 150 || label.Any(char.IsControl)) throw InvalidResponse();
        return label;
    }

    private async Task<string> RequestAsync(SotaOperation operation, SotaLocation? location, string key, string deviceId, CancellationToken ct)
    {
        if (!AccessKeyParser.TryNormalizeSotaKey(key, out var token)) throw new SotaException(SotaError.InvalidKey);
        if (deviceId.Length != 64 || !deviceId.All(Uri.IsHexDigit)) throw new InvalidDataException("Повреждён идентификатор устройства Sota.");
        var reply = await api.SendAsync(operation, token, deviceId, location, ct);
        if (reply.Status is >= 300 and < 400) throw InvalidResponse();
        try { return Unwrap(reply.Status, reply.Body.Trim(), operation == SotaOperation.Disconnect); }
        catch (JsonException) { throw InvalidResponse(); }
    }

    private static string Unwrap(int status, string body, bool disconnect, int depth = 0)
    {
        if (depth > 4) throw InvalidResponse();
        JsonObject? envelope = null;
        if (body.StartsWith('{'))
        {
            try { envelope = JsonNode.Parse(body)?.AsObject(); }
            catch (JsonException) when (status >= 400) { }
        }
        var code = envelope?["code"]?.ToString() ?? "";
        if (status < 400 && int.TryParse(code, out var inner) && inner >= 400) status = inner;
        var error = envelope?["error"];
        var reason = (code + " " + error + " " + envelope?["message"] + " " + envelope?["detail"] +
            " " + (status >= 400 ? body : "")).ToLowerInvariant().Replace('_', ' ').Replace('-', ' ');
        if (status >= 400 || envelope?["success"]?.ToString() == "false" || (error is not null && error.ToString() is not ("" or "false" or "0"))
            || (code.Length > 0 && !int.TryParse(code, out _) && !code.Equals("ok", StringComparison.OrdinalIgnoreCase)
                && !code.Equals("success", StringComparison.OrdinalIgnoreCase)))
        {
            bool Has(params string[] terms) => terms.Any(term => reason.Contains(term, StringComparison.Ordinal));
            if (Has("expired", "истек", "истёк", "просроч", "subscription inactive", "inactive subscription") || status == 402)
                throw new SotaException(SotaError.Expired);
            if (Has("device", "session", "connection", "устройств", "сесси") &&
                Has("limit", "maximum", "too many", "exceed", "лимит", "превыш", "максим"))
                throw new SotaException(SotaError.DeviceLimit);
            if (status == 401 || Has("invalid key", "invalid access key", "key invalid", "key not found", "неверный ключ"))
                throw new SotaException(SotaError.InvalidKey);
            throw new SotaException(status switch
            {
                404 => SotaError.InvalidKey,
                403 => SotaError.Expired,
                409 or 429 => SotaError.DeviceLimit,
                >= 500 => SotaError.Network, _ => SotaError.InvalidResponse
            });
        }
        if (envelope?["response"] is { } response)
            return Unwrap(status, response.ToString().Trim(), disconnect, depth + 1);
        if (disconnect) return "";
        if (body.Length == 0) throw InvalidResponse();
        return body;
    }

    private static SotaException InvalidResponse() => new(SotaError.InvalidResponse);
}
