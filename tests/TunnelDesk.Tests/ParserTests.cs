using System.Text;
using TunnelDesk.Core.KeyParser;
using Xunit;

namespace TunnelDesk.Tests;

public class ParserTests
{
    public const string Uuid = "5cc6f843-158b-4b17-a70b-c873159a0672";
    public const string Key = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
    public static string Vless => $"vless://{Uuid}@vpn.example.com:443?security=reality&sni=example.com&pbk={Key}&sid=abcd&fp=chrome#Berlin";
    [Fact] public void RealityFieldsAndName() { var s = AccessKeyParser.Parse(Vless); Assert.Equal("Berlin", s.Name); Assert.Equal("reality", s.Options["security"]); Assert.Equal(Uuid, s.Options["credential"]); }
    [Theory]
    [InlineData("trojan://p%40ss@[2001:db8::1]:443?sni=example.com#Paris", "trojan", "2001:db8::1")]
    [InlineData("hy2://secret@vpn.example.com?sni=example.com", "hysteria2", "vpn.example.com")]
    [InlineData("hysteria2://secret@vpn.example.com:8443", "hysteria2", "vpn.example.com")]
    public void SupportedUris(string uri, string protocol, string host) { var s = AccessKeyParser.Parse(uri); Assert.Equal(protocol, s.Protocol); Assert.Equal(host, s.Host); }
    [Fact] public void PasswordDecodedOnce() => Assert.Equal("p@ss", AccessKeyParser.Parse("trojan://p%40ss@vpn.example.com:443").Options["credential"]);
    [Fact] public void WireGuard() { var s = AccessKeyParser.Parse($"wg://{Uri.EscapeDataString(Key)}@1.2.3.4:51820?publickey={Uri.EscapeDataString(Key)}&address=10.8.0.2%2F32,fd00%3A%3A2%2F128&reserved=1,2,3"); Assert.Equal("wireguard", s.Protocol); Assert.Equal(Key, s.Options["credential"]); }
    [Theory]
    [InlineData("ss://a@host:443")][InlineData("vless://bad@host:443")][InlineData("trojan://@host:443")]
    [InlineData("trojan://secret@host:0")][InlineData("trojan://secret@host:443?insecure=1")]
    [InlineData("trojan://secret@host:443?sni=a&sni=b")][InlineData("wg://a@host:123?publickey=abc&address=foo")]
    public void RejectMalformed(string value) => Assert.Throws<FormatException>(() => AccessKeyParser.Parse(value));
    [Fact] public void RejectMalformedReality() => Assert.Throws<FormatException>(() => AccessKeyParser.Parse($"vless://{Uuid}@host:443?security=reality&pbk=bad"));
    [Fact] public void Base64SubscriptionDeduplicates() { var body = Vless + "\n" + Vless + "\ntrojan://secret@host:443"; var servers = AccessKeyParser.ParseSubscription(Convert.ToBase64String(Encoding.UTF8.GetBytes(body)), "https://example.com/sub"); Assert.Equal(2, servers.Count); Assert.All(servers, s => Assert.Equal("https://example.com/sub", s.Subscription)); }
    [Fact] public void ImportIsAtomic() => Assert.Throws<FormatException>(() => AccessKeyParser.ParseSubscription(Vless + "\nbad", "https://example.com"));
    [Fact] public void ErrorDoesNotExposeCredential() { var ex = Assert.Throws<FormatException>(() => AccessKeyParser.Parse("trojan://super-secret@host:443?insecure=1")); Assert.DoesNotContain("super-secret", ex.ToString()); }
}
