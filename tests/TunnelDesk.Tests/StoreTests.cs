using System.Security.Cryptography;
using System.Text;
using TunnelDesk.Core;
using TunnelDesk.Core.Security;
using Xunit;

namespace TunnelDesk.Tests;

public class StoreTests
{
    [Fact] public async Task DpapiRoundTripAndEncryptedBackup()
    {
        var directory = Path.Combine(Path.GetTempPath(), "TunnelDesk-test-" + Guid.NewGuid());
        try
        {
            var store = new ProtectedStore(directory);
            await store.SaveAsync(new ClientSettings { Subscriptions = ["https://example.com/secret-access-token"] });
            Assert.Contains("secret-access-token", (await store.LoadAsync()).Subscriptions[0]);
            Assert.DoesNotContain("secret-access-token", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(Path.Combine(directory, "settings.dpapi"))));
            await store.SaveAsync(new ClientSettings());
            Assert.True(File.Exists(Path.Combine(directory, "settings.dpapi.bak")));
            var backup = ProtectedData.Unprotect(await File.ReadAllBytesAsync(Path.Combine(directory, "settings.dpapi.bak")), null, DataProtectionScope.CurrentUser);
            Assert.Contains("secret-access-token", Encoding.UTF8.GetString(backup));
            CryptographicOperations.ZeroMemory(backup);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
    [Fact] public async Task TamperedStoreIsNeverSilentlyReplaced()
    {
        var directory = Path.Combine(Path.GetTempPath(), "TunnelDesk-test-" + Guid.NewGuid());
        try
        {
            var store = new ProtectedStore(directory);
            var path = Path.Combine(directory, "settings.dpapi");
            var corrupted = new byte[] { 1, 2, 3, 4 };
            await File.WriteAllBytesAsync(path, corrupted);
            await Assert.ThrowsAsync<CryptographicException>(() => store.LoadAsync());
            Assert.Equal(corrupted, await File.ReadAllBytesAsync(path));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
