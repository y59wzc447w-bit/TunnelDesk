using System.Text.Json;
using System.Text.Json.Nodes;

namespace TunnelDesk.Core.KeyParser;

/// <summary>Imports only standalone server definitions. Remote routing, DNS, listeners and files are never loaded.</summary>
internal static class SingBoxImporter
{
    private static readonly string[] Common = ["type", "tag", "server", "server_port", "network", "connect_timeout",
        "tcp_fast_open", "tcp_multi_path", "udp_fragment", "udp_timeout"];
    private static readonly Dictionary<string, string[]> Fields = new()
    {
        ["vless"] = ["uuid", "flow", "packet_encoding", "tls", "transport", "multiplex"],
        ["trojan"] = ["password", "tls", "transport", "multiplex"],
        ["hysteria2"] = ["password", "up_mbps", "down_mbps", "obfs", "tls", "server_ports", "hop_interval", "brutal_debug"],
        ["shadowsocks"] = ["method", "password", "plugin", "plugin_opts", "udp_over_tcp", "multiplex"]
    };

    public static IReadOnlyList<ServerProfile> Parse(string body, string? source, int depth)
    {
        try
        {
            var result = Read(JsonNode.Parse(body), source, depth).DistinctBy(p => p.Id).Take(2001).ToList();
            if (result.Count is 0 or > 2000) throw new FormatException();
            return result;
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException
            or ArgumentException or OverflowException or InvalidDataException)
        {
            throw new FormatException("Не удалось импортировать конфигурацию sing-box. Проверьте серверы, TLS и формат данных.");
        }
    }

    private static IEnumerable<ServerProfile> Read(JsonNode? node, string? source, int depth)
    {
        if (depth > 5) throw new FormatException();
        if (node is JsonValue value)
        {
            foreach (var p in AccessKeyParser.ParsePayload(value.GetValue<string>(), source, depth + 1)) yield return p;
            yield break;
        }
        if (node is JsonArray list)
        {
            foreach (var child in list)
                foreach (var p in Read(child, source, depth + 1)) yield return p;
            yield break;
        }
        if (node is not JsonObject obj) throw new FormatException();
        if (obj.ContainsKey("outbounds") || obj.ContainsKey("endpoints"))
        {
            foreach (var field in new[] { "outbounds", "endpoints" })
            {
                if (obj[field] is null) continue;
                foreach (var item in obj[field]!.AsArray())
                    foreach (var p in Leaf(item?.AsObject() ?? throw new FormatException(), source)) yield return p;
            }
            yield break;
        }
        if (obj.ContainsKey("type"))
        {
            foreach (var p in Leaf(obj, source)) yield return p;
            yield break;
        }
        foreach (var field in new[] { "configuration", "response", "subscription", "data", "servers", "links" })
        {
            if (obj[field] is null) continue;
            foreach (var p in Read(obj[field], source, depth + 1)) yield return p;
            yield break;
        }
        throw new FormatException();
    }

    private static IEnumerable<ServerProfile> Leaf(JsonObject outbound, string? source)
    {
        var type = Required(outbound, "type");
        if (type != "wireguard" && !Fields.ContainsKey(type)) yield break;
        if (outbound["detour"] is not null) throw new FormatException();
        if (type != "wireguard")
        {
            var leaf = CopyFields(outbound, Common.Concat(Fields[type]));
            yield return CreateProfile(leaf, source);
            yield break;
        }
        // Both pre-1.11 outbounds and current WireGuard endpoints become userspace endpoints.
        var peers = outbound["peers"]?.AsArray();
        var addresses = outbound["local_address"] ?? outbound["address"] ?? throw new FormatException();
        if (peers?.Count == 0) throw new FormatException();
        for (var index = 0; index < (peers?.Count ?? 1); index++)
        {
            var original = peers is null ? outbound : peers[index]?.AsObject() ?? throw new FormatException();
            var peer = CopyFields(original, ["pre_shared_key", "allowed_ips", "reserved", "persistent_keepalive_interval"]);
            var host = Required(original, original.ContainsKey("server") ? "server" : "address");
            var port = Port(original["server_port"] ?? original["port"]);
            peer["address"] = host;
            peer["port"] = port;
            peer["public_key"] = WgKey(Required(original, original.ContainsKey("peer_public_key") ? "peer_public_key" : "public_key"));
            if (peer["pre_shared_key"] is not null) peer["pre_shared_key"] = WgKey(Required(peer, "pre_shared_key"));
            peer["allowed_ips"] ??= new JsonArray("0.0.0.0/0", "::/0");
            var endpoint = CopyFields(outbound, ["tag", "mtu", "workers", "udp_timeout"]);
            endpoint["type"] = type;
            endpoint["system"] = false;
            endpoint["private_key"] = WgKey(Required(outbound, "private_key"));
            endpoint["address"] = addresses.DeepClone();
            endpoint["peers"] = new JsonArray(peer);
            if (peers?.Count > 1) endpoint["tag"] = (outbound["tag"]?.GetValue<string>() ?? "WireGuard") + " · " + (index + 1);
            yield return Profile(endpoint, source, type, host, port);
        }
    }

    internal static ServerProfile CreateProfile(JsonObject leaf, string? source)
    {
        var type = Required(leaf, "type");
        var host = Required(leaf, "server");
        var port = leaf["server_port"] is null && type == "hysteria2" && leaf["server_ports"] is not null
            ? 443 : Port(leaf["server_port"]);
        if (type == "vless")
        {
            if (!Guid.TryParse(Required(leaf, "uuid"), out _)) throw new FormatException();
        }
        else _ = Required(leaf, "password");
        if (type == "shadowsocks")
        {
            _ = Required(leaf, "method");
            if (leaf["plugin"] is not null && Required(leaf, "plugin") is not ("obfs-local" or "v2ray-plugin"))
                throw new FormatException();
        }
        if (leaf["tls"] is JsonObject tls && tls["insecure"]?.GetValue<bool>() == true) throw new FormatException();
        if (leaf["tls"]?["reality"] is JsonObject reality && reality["enabled"]?.GetValue<bool>() == true)
        {
            var publicKey = WgKey(Required(reality, "public_key"));
            reality["public_key"] = publicKey.TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }
        return Profile(leaf, source, type, host, port);
    }

    private static ServerProfile Profile(JsonObject leaf, string? source, string type, string host, int port)
    {
        host = host.Trim('[', ']');
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || host.Contains('%')) throw new FormatException();
        RejectExternalReferences(leaf);
        var name = leaf["tag"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(name)) name = host;
        if (name.Length > 256 || name.Any(char.IsControl)) throw new FormatException();
        var id = AccessKeyParser.ProfileId(leaf.ToJsonString());
        return new(id, name, type, host, port, new(), source, leaf);
    }

    private static void RejectExternalReferences(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var (key, value) in obj)
            {
                if ((key.EndsWith("_path", StringComparison.OrdinalIgnoreCase) && key != "tcp_multi_path") || key is "detour" or "domain_resolver"
                    or "certificate_provider" or "key_log_file" or "key_log" or "acme") throw new FormatException();
                RejectExternalReferences(value);
            }
        }
        else if (node is JsonArray array)
            foreach (var item in array) RejectExternalReferences(item);
    }

    private static JsonObject CopyFields(JsonObject obj, IEnumerable<string> fields)
    {
        var copy = new JsonObject();
        foreach (var field in fields)
            if (obj[field] is { } item) copy[field] = item.DeepClone();
        return copy;
    }
    private static string Required(JsonObject obj, string key)
    {
        var value = obj[key]?.GetValue<string>();
        return string.IsNullOrWhiteSpace(value) ? throw new FormatException() : value;
    }
    private static int Port(JsonNode? node) => node?.GetValue<int>() is >= 1 and <= 65535 ? node.GetValue<int>() : throw new FormatException();
    private static string WgKey(string value)
    {
        var bytes = AccessKeyParser.DecodeBase64(value);
        return bytes.Length == 32 ? Convert.ToBase64String(bytes) : throw new FormatException();
    }
}
