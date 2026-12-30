using System.Text.Json;
using TunnelDesk.Core.KeyParser;
using TunnelDesk.Core.Security;

namespace TunnelDesk.Core.UpdateManager;

public sealed class SubscriptionManager(ProtectedStore store)
{
    public async Task<ClientSettings> ImportAsync(ClientSettings current, string text, CancellationToken ct = default)
    {
        var next = Clone(current);
        if (Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            SafeHttp.RequireHttps(text.Trim());
            await ReplaceAsync(next, text.Trim(), ct);
            if (!next.Subscriptions.Contains(text.Trim())) next.Subscriptions.Add(text.Trim());
        }
        else
        {
            var server = AccessKeyParser.Parse(text);
            if (next.Servers.All(s => s.Id != server.Id)) next.Servers.Add(server);
            next.SelectedId = server.Id;
        }
        next.SelectedId ??= next.Servers.FirstOrDefault()?.Id;
        await store.SaveAsync(next);
        return next;
    }
    public async Task<ClientSettings> RefreshAsync(ClientSettings current, CancellationToken ct = default)
    {
        var next = Clone(current);
        // All subscriptions commit together; a failed fetch keeps the existing encrypted store and backup intact.
        foreach (var url in next.Subscriptions) await ReplaceAsync(next, url, ct);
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
        next.Servers.RemoveAll(s => s.Subscription == url);
        next.Servers.AddRange(servers.Where(s => next.Servers.All(old => old.Id != s.Id)));
    }
}
