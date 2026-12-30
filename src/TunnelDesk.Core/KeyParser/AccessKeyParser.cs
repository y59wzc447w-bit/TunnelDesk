using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace TunnelDesk.Core.KeyParser;

public static class AccessKeyParser
{
    public static bool TryNormalizeSotaKey(string input, out string key)
    {
        key = "";
        if (input.Length > 32768 || input.Contains("://", StringComparison.Ordinal)) return false;
        var compact = string.Concat(input.Where(c => !char.IsWhiteSpace(c)));
        if (compact.Length < 12 || !compact.StartsWith("acb", StringComparison.Ordinal)
            || !compact.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) return false;
        key = compact;
        return true;
    }

    public static ServerProfile Parse(string text, string? subscription = null)
    {
        try { return ParseCore(text.Trim(), subscription); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { throw new FormatException("Некорректная ссылка подключения. Проверьте протокол, адрес и обязательные параметры."); }
    }

    private static ServerProfile ParseCore(string text, string? source)
    {
        if (text.StartsWith("ss://", StringComparison.OrdinalIgnoreCase)) return ParseShadowsocks(text, source);
        if (text.Length > 32768 || !Uri.TryCreate(text, UriKind.Absolute, out var uri)) throw new FormatException();
        var protocol = uri.Scheme.ToLowerInvariant() switch { "hy2" => "hysteria2", "wg" => "wireguard", var p => p };
        if (protocol is not ("vless" or "hysteria2" or "trojan" or "wireguard")) throw new FormatException();
        var host = uri.IdnHost.Trim('[', ']');
        if (string.IsNullOrWhiteSpace(host)) throw new FormatException();
        var port = uri.Port >= 0 ? uri.Port : protocol is "trojan" or "hysteria2" ? 443 : 0;
        if (port is < 1 or > 65535) throw new FormatException();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            var key = Uri.UnescapeDataString(pair[0]).ToLowerInvariant();
            if (!options.TryAdd(key, pair.Length == 2 ? Uri.UnescapeDataString(pair[1]) : "")) throw new FormatException();
        }
        // Do not translate '+' to spaces: base64 WireGuard keys use literal '+'.
        options["credential"] = Uri.UnescapeDataString(uri.UserInfo);
        string Need(string key) => options.TryGetValue(key, out var v) && v.Length > 0 ? v : throw new FormatException();
        if (protocol == "vless")
        {
            if (!Guid.TryParse(Need("credential"), out _)) throw new FormatException();
            var security = options.GetValueOrDefault("security", "tls");
            if (security is not ("tls" or "reality")) throw new FormatException();
            if (security == "reality")
            {
                var pk = Need("pbk");
                if (DecodeBase64(pk).Length != 32) throw new FormatException();
                var sid = options.GetValueOrDefault("sid", "");
                if (sid.Length > 16 || sid.Length % 2 != 0 || !sid.All(Uri.IsHexDigit)) throw new FormatException();
                Need("sni");
            }
            var transport = options.GetValueOrDefault("type", "tcp");
            if (transport is not ("tcp" or "ws" or "grpc" or "httpupgrade")) throw new FormatException();
        }
        else if (protocol == "wireguard")
        {
            if (DecodeBase64(Need("credential")).Length != 32 || DecodeBase64(Need("publickey")).Length != 32) throw new FormatException();
            var addresses = Need("address").Split(',');
            foreach (var address in addresses)
            {
                var parts = address.Split('/');
                if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var ip) || !int.TryParse(parts[1], out var bits) ||
                    bits < 0 || bits > (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128)) throw new FormatException();
            }
            if (options.TryGetValue("presharedkey", out var psk) && DecodeBase64(psk).Length != 32) throw new FormatException();
            if (options.TryGetValue("reserved", out var reserved) && (reserved.Split(',').Length != 3 || reserved.Split(',').Any(x => !byte.TryParse(x, out _)))) throw new FormatException();
        }
        else Need("credential");
        if (options.GetValueOrDefault("insecure") is "1" or "true" || options.GetValueOrDefault("allowinsecure") is "1" or "true")
            throw new FormatException(); // never silently disable TLS verification
        var name = Uri.UnescapeDataString(uri.Fragment.TrimStart('#'));
        if (string.IsNullOrWhiteSpace(name)) name = host;
        return new(ProfileId(text), name, protocol, host, port, options, source);
    }

    internal static string ProfileId(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static ServerProfile ParseShadowsocks(string text, string? source)
    {
        if (text.Length > 32768) throw new FormatException();
        var split = text[5..].Split('#', 2);
        var parts = split[0].Split('?', 2);
        var authority = parts[0];
        var legacy = !authority.Contains('@');
        var utf8 = new UTF8Encoding(false, true);
        if (legacy) authority = utf8.GetString(DecodeBase64(Uri.UnescapeDataString(authority)));
        var at = authority.LastIndexOf('@');
        if (at < 1) throw new FormatException();
        var credentials = authority[..at];
        if (!legacy)
        {
            credentials = Uri.UnescapeDataString(credentials);
            if (!credentials.Contains(':')) credentials = utf8.GetString(DecodeBase64(credentials));
        }
        var pair = credentials.Split(':', 2);
        if (pair.Length != 2 || pair.Any(string.IsNullOrEmpty)) throw new FormatException();
        var endpoint = new Uri("ss://" + authority[(at + 1)..]);
        if (endpoint.UserInfo.Length != 0 || endpoint.AbsolutePath is not ("" or "/")) throw new FormatException();
        var outbound = new System.Text.Json.Nodes.JsonObject
        {
            ["type"] = "shadowsocks", ["server"] = endpoint.IdnHost.Trim('[', ']'),
            ["server_port"] = endpoint.Port, ["method"] = pair[0], ["password"] = pair[1]
        };
        if (split.Length == 2) outbound["tag"] = Uri.UnescapeDataString(split[1]);
        if (parts.Length == 2)
        {
            foreach (var item in parts[1].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var option = item.Split('=', 2);
                if (option[0] != "plugin") continue;
                if (option.Length != 2 || outbound.ContainsKey("plugin")) throw new FormatException();
                var plugin = Uri.UnescapeDataString(option[1]).Split(';', 2);
                outbound["plugin"] = plugin[0];
                if (plugin.Length == 2) outbound["plugin_opts"] = plugin[1];
            }
        }
        return SingBoxImporter.CreateProfile(outbound, source);
    }

    public static byte[] DecodeBase64(string value)
    {
        var s = string.Concat(value.Where(c => !char.IsWhiteSpace(c))).Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight((s.Length + 3) / 4 * 4, '='));
    }

    public static IReadOnlyList<ServerProfile> ParseSubscription(string body, string? source = null)
        => ParsePayload(body, source, 0);

    internal static IReadOnlyList<ServerProfile> ParsePayload(string body, string? source, int depth)
    {
        if (depth > 5) throw new FormatException("Слишком много вложенных конфигураций.");
        if (body.Length > 4 * 1024 * 1024) throw new FormatException("Подписка слишком большая.");
        body = body.Trim().TrimStart('\uFEFF').TrimStart();
        if (body.StartsWith('{') || body.StartsWith('[') || body.StartsWith('"'))
            return SingBoxImporter.Parse(body, source, depth);
        if (!body.Contains("://", StringComparison.Ordinal))
        {
            try { body = new UTF8Encoding(false, true).GetString(DecodeBase64(body)); }
            catch { throw new FormatException("Ожидается список URI или base64-подписка."); }
            return ParsePayload(body, source, depth + 1);
        }
        var lines = body.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => !x.StartsWith('#')).ToArray();
        if (lines.Length is 0 or > 2000) throw new FormatException("Подписка должна содержать от 1 до 2000 серверов.");
        // Atomic import: a malformed line never replaces a known working subscription.
        return lines.Select(x => Parse(x, source)).DistinctBy(x => x.Id).ToArray();
    }
}
