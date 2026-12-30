using System.Text.Json.Serialization;
using System.Text.Json.Nodes;

namespace TunnelDesk.Core;

public enum TunnelState { Disconnected, Connecting, Connected, Disconnecting, Faulted }
public sealed record SotaLocation(long GateId, string? GatewayName = null);
public sealed record ServerProfile(string Id, string Name, string Protocol, string Host, int Port,
    Dictionary<string, string> Options, string? Subscription = null, JsonObject? Outbound = null, SotaLocation? Location = null)
{
    public override string ToString() => $"{Name} · {Protocol.ToUpperInvariant()}";
}
public sealed class ClientSettings
{
    public List<ServerProfile> Servers { get; set; } = [];
    public List<string> Subscriptions { get; set; } = [];
    public string? DeviceId { get; set; }
    // Opaque source ID -> access key. Only the DPAPI settings store persists this map.
    public Security.CredentialVault SotaKeys { get; set; } = new();
    public string? SelectedId { get; set; }
    public List<string> ExcludedExecutables { get; set; } = [];
    public bool BypassRussianDomains { get; set; }
    public DateTimeOffset LastSubscriptionCheck { get; set; }
}
public sealed record RouteSetSource(string Tag, string ManifestUrl);
public sealed class ReleaseSettings
{
    public string? GitHubRepository { get; set; }
    public List<string> PublisherThumbprints { get; set; } = [];
    // Retained as an alias for installations using the original SHA-256 certificate pins.
    public List<string> PublisherCertificateSha256 { get; set; } = [];
    public List<RouteSetSource> RuleSets { get; set; } = [];
}
public sealed record UpdateManifest(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("download_url")] string DownloadUrl,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("changelog")] string Changelog,
    [property: JsonPropertyName("mandatory")] bool Mandatory);
public sealed record TrafficSample(long Up, long Down);
