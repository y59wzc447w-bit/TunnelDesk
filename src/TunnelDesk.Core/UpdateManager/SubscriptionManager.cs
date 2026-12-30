using System.Text.Json;
using TunnelDesk.Core.KeyParser;
using TunnelDesk.Core.Security;

namespace TunnelDesk.Core.UpdateManager;

public sealed class SubscriptionManager(ProtectedStore store, SotaKeyResolver? resolver = null)
{
    private readonly SotaKeyResolver sota = resolver ?? new();
    public async Task<ClientSettings> RemoveSotaAsync(ClientSettings current, string source)
    {
        var next = Clone(current);
        if (!next.SotaKeys.Remove(source)) throw new InvalidOperationException("Выберите профиль Sota.");
        next.Servers.RemoveAll(p => p.Subscription == source);
        if (next.Servers.All(p => p.Id != next.SelectedId)) next.SelectedId = next.Servers.FirstOrDefault()?.Id;
        await store.SaveAsync(next);
        return next;
    }

    public async Task<ClientSettings> ImportAsync(ClientSettings current, string text, CancellationToken ct = default)
    {
        var isSota = AccessKeyParser.TryNormalizeSotaKey(text, out var key);
        if (isSota) await CredentialVault.EnsureDeviceAsync(current, store);
        var next = Clone(current);
        if (isSota)
        {
            var source = next.SotaKeys.SourceFor(key);
            var profiles = await sota.ResolveAsync(key, next.DeviceId!, source, ct);
            next.SotaKeys[source] = key;
            ReplaceSource(next, source, profiles);
            if (!profiles.Any(p => p.Id == next.SelectedId)) next.SelectedId = profiles[0].Id;
        }
        else if (Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            SafeHttp.RequireHttps(text.Trim());
            await ReplaceAsync(next, text.Trim(), ct);
            if (!next.Subscriptions.Contains(text.Trim())) next.Subscriptions.Add(text.Trim());
        }
        else
        {
            var profiles = AccessKeyParser.ParseSubscription(text);
            foreach (var server in profiles)
                if (next.Servers.All(s => s.Id != server.Id)) next.Servers.Add(server);
            next.SelectedId = profiles[0].Id;
        }
        if (!next.Servers.Any(s => s.Id == next.SelectedId)) next.SelectedId = next.Servers.FirstOrDefault()?.Id;
        await store.SaveAsync(next);
        return next;
    }
    public async Task<ClientSettings> RefreshAsync(ClientSettings current, CancellationToken ct = default)
    {
        if (current.SotaKeys.Count > 0) await CredentialVault.EnsureDeviceAsync(current, store);
        var next = Clone(current);
        // All subscriptions commit together; a failed fetch keeps the existing encrypted store and backup intact.
        foreach (var url in next.Subscriptions) await ReplaceAsync(next, url, ct);
        foreach (var (source, key) in next.SotaKeys)
        {
            var profiles = await sota.ResolveAsync(key, next.DeviceId ?? "", source, ct);
            ReplaceSource(next, source, profiles);
        }
        next.LastSubscriptionCheck = DateTimeOffset.UtcNow;
        if (next.Servers.All(s => s.Id != next.SelectedId)) next.SelectedId = next.Servers.FirstOrDefault()?.Id;
        await store.SaveAsync(next);
        return next;
    }
    private static ClientSettings Clone(ClientSettings value) => JsonSerializer.Deserialize<ClientSettings>(JsonSerializer.Serialize(value))!;
    private static async Task ReplaceAsync(ClientSettings next, string url, CancellationToken ct)
    {
        var body = await SafeHttp.TextAsync(url, 4 * 1024 * 1024, ct);
        var servers = AccessKeyParser.ParseSubscription(body, url);
        ReplaceSource(next, url, servers);
    }
    private static void ReplaceSource(ClientSettings next, string source, IReadOnlyList<ServerProfile> servers)
    {
        next.Servers.RemoveAll(s => s.Subscription == source);
        var seen = next.Servers.Select(s => s.Id).ToHashSet();
        next.Servers.AddRange(servers.Where(s => seen.Add(s.Id)));
    }
}
