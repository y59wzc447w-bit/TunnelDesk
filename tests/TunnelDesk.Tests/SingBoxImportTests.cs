using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using TunnelDesk.Core;
using TunnelDesk.Core.KeyParser;
using TunnelDesk.Core.Security;
using TunnelDesk.Core.SingBoxEngine;
using TunnelDesk.Core.UpdateManager;
using Xunit;

namespace TunnelDesk.Tests;

public class SingBoxImportTests
{
    private const string Json = """
        {
          "experimental":{"clash_api":{"external_controller":"0.0.0.0:9900"}},
          "inbounds":[{"type":"mixed","listen":"0.0.0.0"}],
          "route":{"final":"direct"},
          "outbounds":[
            {"type":"selector","tag":"select","outbounds":["Reality","Trojan"]},
            {"type":"direct","tag":"direct"},
            {"type":"vless","tag":"Reality","server":"node.example","server_port":443,
             "uuid":"5cc6f843-158b-4b17-a70b-c873159a0672","flow":"xtls-rprx-vision",
             "tls":{"enabled":true,"server_name":"front.example","alpn":["h2","http/1.1"],
              "utls":{"enabled":true,"fingerprint":"firefox"},
              "reality":{"enabled":true,"public_key":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","short_id":"abcd"}}},
            {"type":"vless","tag":"WebSocket","server":"ws.example","server_port":443,
             "uuid":"5cc6f843-158b-4b17-a70b-c873159a0672","tls":{"enabled":true},
             "transport":{"type":"ws","path":"/prefix","headers":{"Host":"example.com"},"max_early_data":100}},
            {"type":"hysteria2","tag":"Hysteria","server":"hy.example","server_port":8443,"password":"test",
             "tls":{"enabled":true,"server_name":"hy.example","alpn":["h3"]},"obfs":{"type":"salamander","password":"test"}},
            {"type":"trojan","tag":"Trojan","server":"t.example","server_port":443,"password":"test",
             "tls":{"enabled":true,"server_name":"front.example"},"transport":{"type":"grpc","service_name":"example"}},
            {"type":"shadowsocks","tag":"SS","server":"ss.example","server_port":8388,"method":"aes-256-gcm","password":"test"},
            {"type":"wireguard","tag":"WG legacy","local_address":["10.8.0.2/32"],
             "private_key":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=","server":"wg.example","server_port":51820,
             "peer_public_key":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=","reserved":[1,2,3]}
          ],
          "endpoints":[
            {"type":"wireguard","tag":"WG endpoint","system":true,"address":["10.9.0.2/32"],
             "private_key":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=",
             "peers":[{"address":"wg1.example","port":51820,"public_key":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=","allowed_ips":["0.0.0.0/0","::/0"]},
                      {"address":"wg2.example","port":51821,"public_key":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=","allowed_ips":["0.0.0.0/0"]}]}
          ]
        }
        """;
    private static string Generate(ServerProfile p) => ConfigGenerator.Generate(p, new(),
        [IPAddress.Parse("203.0.113.11")], 19090, "test-secret");

    [Fact] public async Task RoundTripAllImportedOutboundsAndCheckWithPinnedCore()
    {
        var dir = Path.Combine(Path.GetTempPath(), "TunnelDesk-import-" + Guid.NewGuid());
        var core = Environment.GetEnvironmentVariable("TUNNELDESK_CORE")!;
        try
        {
            var store = new ProtectedStore(dir);
            await new SubscriptionManager(store).ImportAsync(new(), Json);
            var profiles = (await store.LoadAsync()).Servers;
            Assert.Equal(8, profiles.Count);
            Assert.Equal(3, profiles.Count(p => p.Protocol == "wireguard"));
            foreach (var profile in profiles)
            {
                var config = Generate(profile);
                var root = JsonNode.Parse(config)!;
                Assert.Equal("tun0", root["inbounds"]![0]!["interface_name"]!.ToString());
                Assert.Equal("proxy", root["route"]!["final"]!.ToString());
                Assert.Equal("127.0.0.1:19090", root["experimental"]!["clash_api"]!["external_controller"]!.ToString());
                if (profile.Protocol == "wireguard")
                {
                    var endpoint = root["endpoints"]![0]!;
                    Assert.False(endpoint["system"]!.GetValue<bool>());
                    Assert.Equal("203.0.113.11", endpoint["peers"]![0]!["address"]!.ToString());
                }
                else
                {
                    var leaf = root["outbounds"]![0]!;
                    Assert.Equal("proxy", leaf["tag"]!.ToString());
                    Assert.Equal("203.0.113.11", leaf["server"]!.ToString());
                    if (profile.Name == "WebSocket")
                    {
                        Assert.Equal("ws.example",leaf["tls"]!["server_name"]!.ToString());
                        Assert.Equal("example.com",leaf["transport"]!["headers"]!["Host"]!.ToString());
                    }
                    if (profile.Name == "Reality")
                    {
                        Assert.Equal("firefox",leaf["tls"]!["utls"]!["fingerprint"]!.ToString());
                        Assert.Equal("abcd",leaf["tls"]!["reality"]!["short_id"]!.ToString());
                        Assert.Equal("xtls-rprx-vision", leaf["flow"]!.ToString());
                    }
                    Assert.True(JsonNode.DeepEquals(profile.Outbound!["transport"], leaf["transport"]));
                }
                var path = Path.Combine(dir, "check.json");
                await File.WriteAllTextAsync(path, config);
                await TunnelEngine.CheckConfigAsync(core, path);
            }
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact] public void SIP002AndLegacySsPreservePasswordAndIpv6()
    {
        const string user = "aes-256-gcm:a:b@c+d";
        const string host = "[2001:db8::1]:8388";
        static string Encode(string input) => Convert.ToBase64String(Encoding.UTF8.GetBytes(input)).TrimEnd('=').Replace('/', '_').Replace('+','-');
        foreach (var body in new[] { Encode(user)+"@"+host, Encode(user+"@"+host), "aes-256-gcm:a%3Ab%40c%2Bd@"+host })
        {
            var server = AccessKeyParser.Parse("ss://" + body + "#Test%20SS");
            Assert.Equal("2001:db8::1", server.Host);
            Assert.Equal("Test SS", server.Name);
            var outbound = JsonNode.Parse(Generate(server))!["outbounds"]![0]!;
            Assert.Equal("shadowsocks", outbound["type"]!.ToString());
            Assert.Equal("a:b@c+d", outbound["password"]!.ToString());
            Assert.Equal("aes-256-gcm", outbound["method"]!.ToString());
        }
    }

    [Fact] public void SsPluginOptionsPreserved()
    {
        var server = AccessKeyParser.Parse("ss://aes-128-gcm:password@host.example:443/?plugin=obfs-local%3Bobfs%3Dhttp%3Bobfs-host%3Dexample.com#UK");
        Assert.Equal("obfs-local", server.Outbound!["plugin"]!.ToString());
        Assert.Equal("obfs=http;obfs-host=example.com", server.Outbound["plugin_opts"]!.ToString());
    }

    [Theory]
    [InlineData("""{"outbounds":[{"type":"direct"}]}""")]
    [InlineData("""{"outbounds":[null]}""")]
    [InlineData("""{"outbounds":[{"type":"trojan","server":"a","server_port":443,"password":"secret","tls":{"enabled":true,"certificate_path":"C:/private.pem"}}]}""")]
    [InlineData("""{"outbounds":[{"type":"trojan","server":"a","server_port":443,"password":"secret","tls":{"enabled":true,"insecure":true}}]}""")]
    [InlineData("""{"outbounds":[{"type":"vless","server":"a","server_port":443,"uuid":"bad"}]}""")]
    [InlineData("""{"outbounds":[{"type":"shadowsocks","server":"a","server_port":443,"method":"aes-256-gcm","password":"secret","plugin":"custom.exe"}]}""")]
    public void UnsupportedOrUnsafeDefinitionsAreNotImported(string body)
    {
        var ex = Assert.Throws<FormatException>(() => AccessKeyParser.ParseSubscription(body));
        Assert.DoesNotContain("secret", ex.ToString());
    }
}
