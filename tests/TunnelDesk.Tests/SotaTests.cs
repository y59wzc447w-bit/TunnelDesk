using System.Net;
using System.Text;
using System.Text.Json;
using TunnelDesk.Core;
using TunnelDesk.Core.KeyParser;
using TunnelDesk.Core.Security;
using TunnelDesk.Core.SingBoxEngine;
using TunnelDesk.Core.UpdateManager;
using Xunit;

namespace TunnelDesk.Tests;

public class SotaTests : IDisposable
{
    private const string Token = "acbXxXxxx123456";
    private static readonly string Device = new('a', 64);
    private const string List = """
        {"code":200,"response":[
            {"id":7, "name":"Берлин", "shortname":"DE", "gateways":[{"name":"DE West & 2","address":"192.0.2.4"}]},
            {"id":11,"name":"Париж","shortname":"FR"}
        ]}
        """;
    private const string Config = """
        {"configuration":{"outbounds":[
          {"type":"urltest","tag":"auto","outbounds":["de1","de2"]},
          {"type":"trojan","tag":"de1","server":"one.example.com","server_port":443,"password":"fixture","tls":{"enabled":true}},
          {"type":"shadowsocks","tag":"de2","server":"two.example.com","server_port":8388,"method":"aes-256-gcm","password":"fixture"},
          {"type":"direct","tag":"direct"}
        ]}}
        """;
    private readonly string dir = Path.Combine(Path.GetTempPath(), "TunnelDesk-sota-" + Guid.NewGuid());
    public void Dispose() { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

    private sealed class Api(params (int Status, string Body)[] replies) : HttpMessageHandler
    {
        public List<(string Target, string HwId)> Calls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.StartsWith(SotaKeyResolver.Origin, request.RequestUri!.AbsoluteUri);
            Assert.Equal(Token, request.Headers.GetValues("X-Access-Key").Single());
            Assert.Contains("TunnelDesk", request.Headers.UserAgent.ToString());
            Assert.DoesNotContain(Token, request.RequestUri.ToString());
            var hwid = request.Headers.GetValues("X-HWID").Single();
            Assert.Matches("^[a-f0-9]{64}$", hwid);
            var (status, payload) = replies[Calls.Count];
            Calls.Add((request.RequestUri.PathAndQuery, hwid));
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(payload) });
        }
    }

    [Theory]
    [InlineData("acbxxxxxxxxxxxx", "acbxxxxxxxxxxxx")]
    [InlineData(" \r\n a c bXxXxxx 12\t34\n56 ", Token)]
    [InlineData("acb12_-34 567", "acb12_-34567")]
    public void NormalizesWhitespaceWithoutChangingCase(string input, string expected)
    {
        Assert.True(AccessKeyParser.TryNormalizeSotaKey(input, out var key));
        Assert.Equal(expected, key);
    }

    [Theory]
    [InlineData("acb")]
    [InlineData("acb12345678")]
    [InlineData(ParserTests.Uuid)]
    [InlineData("acb123!xyz")]
    [InlineData("acb://xxxxxxxxxxxx")]
    [InlineData("https://host.example/acbxxxxxxxxxxxx")]
    [InlineData("acb1234КИРИЛЛИЦА")]
    [InlineData("someother1234")]
    public void DoesNotSendUnrelatedInput(string value) => Assert.False(AccessKeyParser.TryNormalizeSotaKey(value, out _));

    [Fact] public async Task ListRefreshAndConnectUseOnePersistedDeviceAndOnlyOneReservation()
    {
        var api = new Api((200,List),(200,List),(200,List),(200,Config),(204,""));
        using var http = new HttpClient(api);
        var resolver = new SotaKeyResolver(http);
        var store = new ProtectedStore(dir);
        var manager = new SubscriptionManager(store, resolver);
        var settings = await manager.ImportAsync(new(), Token);
        Assert.Equal(3, settings.Servers.Count);
        var gateway = settings.Servers.Single(p => p.Location?.GatewayName != null);
        Assert.Equal(7, gateway.Location!.GateId);
        Assert.DoesNotContain(Token, JsonSerializer.Serialize(settings.Servers));
        Assert.DoesNotContain(Token, Encoding.UTF8.GetString(await File.ReadAllBytesAsync(Path.Combine(dir, "settings.dpapi"))));
        settings = await manager.ImportAsync(settings, Token);
        Assert.Single(settings.SotaKeys);
        Assert.Equal(3, settings.Servers.Count);
        var reloaded = await new ProtectedStore(dir).LoadAsync();
        Assert.Equal(Token, reloaded.SotaKeys.Single().Value);
        reloaded.SelectedId = gateway.Id;
        settings = await manager.RefreshAsync(reloaded);
        Assert.Equal(gateway.Id, settings.SelectedId);
        Assert.All(api.Calls, c => Assert.EndsWith("/connection/list", c.Target));
        var session = new SotaSession(resolver, dir);
        var leaves = await session.OpenAsync(gateway, settings, default);
        Assert.Equal(["trojan", "shadowsocks"], leaves.Select(p => p.Protocol));
        foreach (var leaf in leaves)
        {
            var json = ConfigGenerator.Generate(leaf, settings, [IPAddress.Parse("192.0.2.4")], 19090, "test-only");
            Assert.DoesNotContain(Token, json);
            var path = Path.Combine(dir, "test-config.json");
            await File.WriteAllTextAsync(path, json);
            await TunnelEngine.CheckConfigAsync(Environment.GetEnvironmentVariable("TUNNELDESK_CORE")!, path);
        }
        Assert.EndsWith("connection/connect?gate_id=7&gateway_name=DE%20West%20%26%202", api.Calls[3].Target);
        Assert.DoesNotContain(Token, await File.ReadAllTextAsync(Path.Combine(dir, "sota-session.pending")));
        await session.CloseAsync();
        await session.CloseAsync();
        Assert.Equal(5, api.Calls.Count);
        Assert.EndsWith("connection/disconnect", api.Calls.Last().Target);
        Assert.All(api.Calls, c => Assert.Equal(settings.DeviceId, c.HwId));
        Assert.False(File.Exists(Path.Combine(dir, "sota-session.pending")));
    }

    [Fact] public async Task BadFirstImportPersistsOnlyDeviceAndRetryReusesIt()
    {
        var api = new Api((401,"denied"), (200,List), (503,"offline"));
        using var http = new HttpClient(api);
        var store = new ProtectedStore(dir);
        var manager = new SubscriptionManager(store, new SotaKeyResolver(http));
        await Assert.ThrowsAsync<SotaException>(() => manager.ImportAsync(new(), Token));
        var data = await store.LoadAsync();
        Assert.Empty(data.SotaKeys);
        Assert.Equal(api.Calls[0].HwId, data.DeviceId);
        data = await manager.ImportAsync(data, Token);
        var before = await File.ReadAllBytesAsync(Path.Combine(dir, "settings.dpapi"));
        await Assert.ThrowsAsync<SotaException>(() => manager.RefreshAsync(data));
        Assert.Equal(before, await File.ReadAllBytesAsync(Path.Combine(dir, "settings.dpapi")));
        Assert.Equal(3, (await store.LoadAsync()).Servers.Count);
        Assert.All(api.Calls, c => Assert.Equal(data.DeviceId, c.HwId));
    }

    [Fact] public async Task RecoverPendingReservationAfterRestart()
    {
        var api = new Api((200,List),(200,Config),(204,""));
        using var http = new HttpClient(api);
        var resolver = new SotaKeyResolver(http);
        var store = new ProtectedStore(dir);
        var data = await new SubscriptionManager(store, resolver).ImportAsync(new(), Token);
        await new SotaSession(resolver, dir).OpenAsync(data.Servers[0], data, default);
        await new SotaSession(resolver, dir).RecoverAsync(await store.LoadAsync());
        Assert.EndsWith("connection/disconnect", api.Calls.Last().Target);
    }

    [Fact] public async Task ForgetKeyStopsRefreshWithoutLosingManualServersOrChangingDevice()
    {
        var api = new Api((200,List));
        using var http = new HttpClient(api);
        var store = new ProtectedStore(dir);
        var manager = new SubscriptionManager(store, new SotaKeyResolver(http));
        var settings = await manager.ImportAsync(new(), "trojan://fixture@manual.example:443");
        settings = await manager.ImportAsync(settings, Token);
        var oldId = settings.DeviceId;
        await manager.RemoveSotaAsync(settings, settings.SotaKeys.Keys.Single());
        settings = await manager.RefreshAsync(await store.LoadAsync());
        Assert.Single(api.Calls);
        Assert.Empty(settings.SotaKeys);
        Assert.Equal("manual.example", settings.Servers.Single().Host);
        Assert.Equal(oldId, settings.DeviceId);
    }

    [Fact] public async Task NestedApiErrorDoesNotReplaceProfiles()
    {
        using var http = new HttpClient(new Api((200,"""{"code":200,"response":{"error":{"code":"SUBSCRIPTION_EXPIRED"}}}""")));
        var error = await Assert.ThrowsAsync<SotaException>(() => new SotaKeyResolver(http).ResolveAsync(Token, Device, "source"));
        Assert.Equal(SotaError.Expired, error.Reason);
    }

    [Theory]
    [InlineData(401,"invalid_key",SotaError.InvalidKey)]
    [InlineData(403,"subscription_expired",SotaError.Expired)]
    [InlineData(403,"device_limit_exceeded",SotaError.DeviceLimit)]
    [InlineData(429,"too many sessions",SotaError.DeviceLimit)]
    [InlineData(429,"rate limit",SotaError.DeviceLimit)]
    [InlineData(503,"offline",SotaError.Network)]
    [InlineData(200,"invalid_access_key",SotaError.InvalidKey)]
    [InlineData(200,"session_limit",SotaError.DeviceLimit)]
    [InlineData(302,"redirect",SotaError.InvalidResponse)]
    public async Task ApiErrorsNeverDiscloseKey(int status,string message,SotaError expected)
    {
        var api = new Api((status,JsonSerializer.Serialize(new { error = message, detail = Token })));
        using var http = new HttpClient(api);
        var resolver = new SotaKeyResolver(http);
        var ex = await Assert.ThrowsAsync<SotaException>(() => resolver.ResolveAsync(Token, Device, "source"));
        Assert.Equal(expected, ex.Reason);
        Assert.DoesNotContain(Token, ex.ToString());
        Assert.Single(api.Calls);
    }

    [Fact] public async Task DoesNotDisconnectAnUnrelatedSessionOnDeviceLimit()
    {
        var api = new Api((200,List),(200,"""{"code":403,"response":{"message":"device_limit"}}"""));
        using var http = new HttpClient(api);
        var resolver = new SotaKeyResolver(http);
        var data = await new SubscriptionManager(new ProtectedStore(dir), resolver).ImportAsync(new(), Token);
        var session = new SotaSession(resolver, dir);
        var ex = await Assert.ThrowsAsync<SotaException>(() => session.OpenAsync(data.Servers[0], data, default));
        Assert.Equal(SotaError.DeviceLimit, ex.Reason);
        await session.CloseAsync();
        Assert.Equal(2, api.Calls.Count);
        Assert.False(File.Exists(Path.Combine(dir, "sota-session.pending")));
    }

    [Fact] public async Task UnusableConnectReplyClosesOwnReservation()
    {
        var api = new Api((200,List),(200,"{}"),(204,""));
        using var http = new HttpClient(api);
        var resolver = new SotaKeyResolver(http);
        var data = await new SubscriptionManager(new ProtectedStore(dir), resolver).ImportAsync(new(), Token);
        var session = new SotaSession(resolver, dir);
        await Assert.ThrowsAsync<SotaException>(() => session.OpenAsync(data.Servers[0], data, default));
        Assert.EndsWith("connection/disconnect", api.Calls.Last().Target);
    }

    private sealed class JsonHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://api.example/activate", request.RequestUri!.AbsoluteUri);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal(Token, json.RootElement.GetProperty("access_key").GetString());
            Assert.Equal(Device, json.RootElement.GetProperty("device_id").GetString());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Config) };
        }
    }

    [Fact] public async Task CustomActivationUsesConfiguredJsonFields()
    {
        using var http = new HttpClient(new JsonHandler());
        var api = new SotaRestClient(http, new SotaApiOptions {
            BaseUri = new("https://api.example/"), ListPath = "activate", PostJson = true,
            KeyField = "access_key", DeviceField = "device_id"
        });
        Assert.Equal(2, (await new SotaKeyResolver(api).ResolveAsync(Token, Device, "source")).Count);
    }

    private sealed class MockApi(int status, string payload) : ISotaApiClient
    {
        public Task<SotaReply> SendAsync(SotaOperation operation, string key, string deviceId, SotaLocation? location, CancellationToken ct)
        {
            Assert.Equal(SotaOperation.List, operation);
            Assert.Equal(Token, key);
            Assert.Equal(Device, deviceId);
            Assert.Null(location);
            return Task.FromResult(new SotaReply(status, payload));
        }
    }

    [Theory]
    [InlineData(401, SotaError.InvalidKey)]
    [InlineData(404, SotaError.InvalidKey)]
    [InlineData(402, SotaError.Expired)]
    [InlineData(403, SotaError.Expired)]
    [InlineData(409, SotaError.DeviceLimit)]
    [InlineData(429, SotaError.DeviceLimit)]
    public async Task MapsEmptyErrorReplies(int status, SotaError expected)
    {
        var resolver = new SotaKeyResolver(new MockApi(status, ""));
        var error = await Assert.ThrowsAsync<SotaException>(() => resolver.ResolveAsync(Token, Device, "source"));
        Assert.Equal(expected, error.Reason);
    }

    [Fact] public async Task SupportsDirectWrappedStringConfigAndSubscriptions()
    {
        const string links = "trojan://pass@one.example:443#One\nhy2://pass@two.example:443#Two";
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(links));
        foreach (var payload in new[] { Config, JsonSerializer.Serialize(new { response = new { configuration = Config } }),
                 links, encoded, JsonSerializer.Serialize(new { subscription = encoded }), JsonSerializer.Serialize(links.Split('\n')) })
        {
            var profiles = await new SotaKeyResolver(new MockApi(200,payload)).ResolveAsync(Token, Device, "source");
            Assert.Equal(2, profiles.Count);
            Assert.All(profiles, p => Assert.Equal("source", p.Subscription));
        }
    }
}
