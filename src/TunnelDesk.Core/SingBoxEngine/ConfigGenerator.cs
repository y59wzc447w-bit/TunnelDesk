using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TunnelDesk.Core.SingBoxEngine;

public static class ConfigGenerator
{
    private static JsonArray Arr(IEnumerable<string> values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
    public static string Generate(ServerProfile profile, ClientSettings settings, IReadOnlyList<IPAddress> serverIps,
        int apiPort, string apiSecret, IEnumerable<(string Tag, string Path)>? ruleSets = null)
    {
        if (serverIps.Count == 0) throw new ArgumentException("Не удалось разрешить адрес VPN-сервера.");
        var o = profile.Options;
        string Get(string k, string fallback = "") => o.GetValueOrDefault(k, fallback);
        var tls = new JsonObject { ["enabled"] = true, ["server_name"] = Get("sni", profile.Host) };
        if (Get("alpn") is { Length: > 0 } alpn) tls["alpn"] = Arr(alpn.Split(','));
        if (profile.Protocol == "vless")
        {
            tls["utls"] = new JsonObject { ["enabled"] = true, ["fingerprint"] = Get("fp", "chrome") };
            if (Get("security") == "reality")
                tls["reality"] = new JsonObject { ["enabled"] = true, ["public_key"] = Convert.ToBase64String(KeyParser.AccessKeyParser.DecodeBase64(Get("pbk"))).TrimEnd('=').Replace('+', '-').Replace('/', '_'), ["short_id"] = Get("sid") };
        }
        var proxy = new JsonObject { ["type"] = profile.Protocol, ["tag"] = "proxy", ["server"] = serverIps[0].ToString(), ["server_port"] = profile.Port };
        JsonArray? endpoints = null;
        if (profile.Location is not null) throw new InvalidOperationException("Сначала получите конфигурацию локации Sota.");
        if (profile.Outbound is not null)
        {
            proxy = profile.Outbound.DeepClone().AsObject();
            proxy["tag"] = "proxy";
            if (profile.Protocol == "wireguard")
            {
                proxy["peers"]![0]!["address"] = serverIps[0].ToString();
                endpoints = [proxy];
            }
            else
            {
                proxy["server"] = serverIps[0].ToString();
                if (proxy["tls"] is JsonObject importedTls && importedTls["enabled"]?.GetValue<bool>() == true
                    && string.IsNullOrEmpty(importedTls["server_name"]?.GetValue<string>()))
                    importedTls["server_name"] = profile.Host;
            }
        }
        else if (profile.Protocol == "wireguard")
        {
            var peer = new JsonObject
            {
                ["address"] = serverIps[0].ToString(), ["port"] = profile.Port, ["public_key"] = Get("publickey"),
                ["allowed_ips"] = Arr(["0.0.0.0/0", "::/0"]), ["persistent_keepalive_interval"] = 25
            };
            if (Get("presharedkey").Length > 0) peer["pre_shared_key"] = Get("presharedkey");
            if (Get("reserved").Length > 0) peer["reserved"] = new JsonArray(Get("reserved").Split(',').Select(x => (JsonNode?)JsonValue.Create(byte.Parse(x))).ToArray());
            endpoints = [new JsonObject { ["type"] = "wireguard", ["tag"] = "proxy", ["system"] = false, ["mtu"] = 1380,
                ["address"] = Arr(Get("address").Split(',')), ["private_key"] = Get("credential"), ["peers"] = new JsonArray(peer) }];
        }
        else
        {
            proxy["tls"] = tls;
            if (profile.Protocol == "vless")
            {
                proxy["uuid"] = Get("credential");
                if (Get("flow").Length > 0) proxy["flow"] = Get("flow");
                var type = Get("type", "tcp");
                if (type != "tcp")
                {
                    var transport = new JsonObject { ["type"] = type };
                    if (type == "grpc") transport["service_name"] = Get("servicename", Get("serviceName"));
                    else
                    {
                        transport["path"] = Get("path", "/");
                        if (Get("host").Length > 0)
                        {
                            if (type == "httpupgrade") transport["host"] = Get("host");
                            else transport["headers"] = new JsonObject { ["Host"] = Get("host") };
                        }
                    }
                    proxy["transport"] = transport;
                }
            }
            else proxy["password"] = Get("credential");
            if (profile.Protocol == "hysteria2" && Get("obfs").Length > 0)
                proxy["obfs"] = new JsonObject { ["type"] = Get("obfs"), ["password"] = Get("obfs-password") };
        }
        var outbounds = new JsonArray();
        if (endpoints is null) outbounds.Add(proxy);
        outbounds.Add(new JsonObject { ["type"] = "direct", ["tag"] = "direct" });
        var ips = serverIps.Select(ip => ip + (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? "/32" : "/128")).ToArray();
        var rules = new JsonArray
        {
            new JsonObject { ["action"] = "sniff" },
            new JsonObject { ["port"] = 53, ["action"] = "hijack-dns" },
            new JsonObject { ["protocol"] = "dns", ["action"] = "hijack-dns" },
            new JsonObject { ["ip_cidr"] = Arr(ips), ["action"] = "route", ["outbound"] = "direct" },
            new JsonObject { ["ip_is_private"] = true, ["action"] = "route", ["outbound"] = "direct" }
        };
        if (settings.ExcludedExecutables.Count > 0)
            rules.Add(new JsonObject { ["process_path"] = Arr(settings.ExcludedExecutables), ["action"] = "route", ["outbound"] = "direct" });
        if (settings.BypassRussianDomains)
            rules.Add(new JsonObject { ["domain_suffix"] = Arr(["ru", "xn--p1ai"]), ["action"] = "route", ["outbound"] = "direct" });
        var sets = new JsonArray();
        foreach (var (tag, path) in ruleSets ?? [])
        {
            sets.Add(new JsonObject { ["type"] = "local", ["tag"] = tag, ["format"] = "binary", ["path"] = path });
            rules.Add(new JsonObject { ["rule_set"] = Arr([tag]), ["action"] = "route", ["outbound"] = "direct" });
        }
        var root = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = "error", ["timestamp"] = true },
            ["dns"] = new JsonObject
            {
                ["servers"] = new JsonArray(new JsonObject { ["type"] = "https", ["tag"] = "secure-dns", ["server"] = "1.1.1.1", ["path"] = "/dns-query", ["detour"] = "proxy" }),
                ["final"] = "secure-dns", ["strategy"] = "prefer_ipv4", ["independent_cache"] = true
            },
            ["inbounds"] = new JsonArray(new JsonObject
            {
                ["type"] = "tun", ["tag"] = "tun-in", ["interface_name"] = "tun0",
                ["address"] = Arr(["172.19.0.1/30", "fdfe:dcba:9876::1/126"]), ["mtu"] = 1400,
                ["auto_route"] = true, ["strict_route"] = true, ["stack"] = "system", ["route_exclude_address"] = Arr(ips)
            }),
            ["outbounds"] = outbounds,
            ["route"] = new JsonObject { ["auto_detect_interface"] = true, ["rules"] = rules, ["rule_set"] = sets, ["final"] = "proxy", ["default_domain_resolver"] = "secure-dns" },
            ["experimental"] = new JsonObject { ["clash_api"] = new JsonObject { ["external_controller"] = $"127.0.0.1:{apiPort}", ["secret"] = apiSecret } }
        };
        if (endpoints is not null) root["endpoints"] = endpoints;
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}
