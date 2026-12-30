using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace TunnelDesk.Core.Security;

public sealed class ProtectedStore
{
    public string DirectoryPath { get; }
    private readonly string path;
    private readonly SemaphoreSlim gate = new(1, 1);
    public ProtectedStore(string directory)
    {
        DirectoryPath = directory;
        SecureDirectory(directory);
        path = Path.Combine(directory, "settings.dpapi");
    }
    public static void SecureDirectory(string directory)
    {
        Directory.CreateDirectory(directory);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { WindowsIdentity.GetCurrent().User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(directory).SetAccessControl(security);
    }
    public async Task<ClientSettings> LoadAsync()
    {
        await gate.WaitAsync();
        try { return File.Exists(path) ? Decode(await File.ReadAllBytesAsync(path)) : new(); }
        finally { gate.Release(); }
    }
    private static ClientSettings Decode(byte[] bytes)
    {
        var clear = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<ClientSettings>(clear) ?? throw new InvalidDataException("Пустое хранилище."); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
    public async Task SaveAsync(ClientSettings settings)
    {
        await gate.WaitAsync();
        try
        {
            var clear = JsonSerializer.SerializeToUtf8Bytes(settings);
            byte[] encrypted;
            try { encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser); }
            finally { CryptographicOperations.ZeroMemory(clear); }
            await File.WriteAllBytesAsync(path + ".tmp", encrypted);
            if (File.Exists(path)) File.Replace(path + ".tmp", path, path + ".bak", true);
            else File.Move(path + ".tmp", path);
        }
        finally { gate.Release(); }
    }
}
