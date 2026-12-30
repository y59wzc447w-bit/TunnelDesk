using System.Security.Cryptography;

namespace TunnelDesk.Core.Security;

// Serialized as the original source -> key map within ProtectedStore's DPAPI transaction.
public sealed class CredentialVault : Dictionary<string, string>
{
    public string SourceFor(string key) =>
        this.FirstOrDefault(entry => entry.Value == key).Key ?? "sota:" + Guid.NewGuid().ToString("N");

    public static async Task EnsureDeviceAsync(ClientSettings settings, ProtectedStore store)
    {
        if (settings.DeviceId is not null) return;
        settings.DeviceId = Convert.ToHexString(SHA256.HashData(Guid.NewGuid().ToByteArray())).ToLowerInvariant();
        try { await store.SaveAsync(settings); }
        catch { settings.DeviceId = null; throw; }
    }
}
