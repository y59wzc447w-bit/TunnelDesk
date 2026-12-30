using System.Net;
using System.Text.Json.Nodes;
using TunnelDesk.Core;
using TunnelDesk.Core.KeyParser;
using TunnelDesk.Core.SingBoxEngine;
using Xunit;

namespace TunnelDesk.Tests;

public class ConfigTests
{
    private static readonly IPAddress[] Ips = [IPAddress.Parse("203.0.113.10"), IPAddress.Parse("2001:db8::10")];
    public static IEnumerable<object[]> Profiles()
    {
        yield return [ParserTests.Vless];
        yield return [$"vless://{ParserTests.Uuid}@example.com:443?type=ws&security=tls&host=cdn.example.com&path=%2Fws"];
        yield return [$"vless://{ParserTests.Uuid}@example.com:443?type=grpc&serviceName=grpc&security=tls"];
        yield return ["trojan://secret@example.com:443?sni=example.com"];
        yield return ["hy2://secret@example.com:443?sni=example.com&obfs=salamander&obfs-password=test"];
        yield return [$"wg://{ParserTests.Key}@203.0.113.10:51820?publickey={ParserTests.Key}&address=10.8.0.2%2F32"];
    }
    private static string Build(string uri) => ConfigGenerator.Generate(AccessKeyParser.Parse(uri), new ClientSettings { BypassRussianDomains = true, ExcludedExecutables = [@"C:\Apps\browser.exe"] }, Ips, 19090, "test-secret");
    [Fact] public void TunAndDnsAndRoutes()
    {
        var root = JsonNode.Parse(Build(ParserTests.Vless))!;
        var tun = root["inbounds"]![0]!;
        Assert.Equal("tun0", tun["interface_name"]!.GetValue<string>());
        Assert.Equal("172.19.0.1/30", tun["address"]![0]!.GetValue<string>());
        Assert.Equal("fdfe:dcba:9876::1/126", tun["address"]![1]!.GetValue<string>());
        Assert.Equal(1400, tun["mtu"]!.GetValue<int>()); Assert.True(tun["strict_route"]!.GetValue<bool>()); Assert.True(tun["auto_route"]!.GetValue<bool>());
        Assert.Null(tun["inet4_address"]); Assert.Equal("system", tun["stack"]!.GetValue<string>());
        Assert.Equal("proxy", root["dns"]!["servers"]![0]!["detour"]!.GetValue<string>());
        var rules = root["route"]!["rules"]!.AsArray();
        Assert.Equal("hijack-dns", rules[1]!["action"]!.GetValue<string>());
        Assert.Equal(53, rules[1]!["port"]!.GetValue<int>());
        Assert.Contains("203.0.113.10/32", tun["route_exclude_address"]!.ToJsonString());
        Assert.Contains(rules, r => r?["process_path"] is not null);
        Assert.Contains(rules, r => r?["domain_suffix"]?.ToJsonString().Contains("xn--p1ai") == true);
        Assert.Equal("proxy", root["route"]!["final"]!.GetValue<string>());
    }
    [Theory][MemberData(nameof(Profiles))]
    public async Task OfficialCoreAcceptsAllProtocols(string uri)
    {
        // Set by scripts/Test.ps1. No TUN is created by `check`.
        var directory = Environment.GetEnvironmentVariable("TUNNELDESK_CORE");
        Assert.False(string.IsNullOrWhiteSpace(directory), "Run scripts/Test.ps1 to supply the pinned official core.");
        var temp = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(temp, Build(uri));
            var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(directory!, "sing-box.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var arg in new[] { "check", "-c", temp }) psi.ArgumentList.Add(arg);
            using var child = System.Diagnostics.Process.Start(psi)!;
            var stderr = child.StandardError.ReadToEndAsync(); var stdout = child.StandardOutput.ReadToEndAsync();
            await child.WaitForExitAsync();
            Assert.True(child.ExitCode == 0, await stderr + await stdout);
        }
        finally { File.Delete(temp); }
    }
}
