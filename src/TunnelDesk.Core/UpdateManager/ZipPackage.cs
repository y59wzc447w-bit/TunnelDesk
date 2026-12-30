using System.IO.Compression;

namespace TunnelDesk.Core.UpdateManager;

public static class ZipPackage
{
    public static void Extract(string archive, string destination)
    {
        Directory.CreateDirectory(destination);
        var root = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(archive);
        if (zip.Entries.Count > 10000) throw new InvalidDataException("Слишком много файлов в ZIP.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            var target = Path.GetFullPath(Path.Combine(root, name));
            if (name.StartsWith('/') || name.Contains(':') || name.Split('/').Any(x => x is "." or ".." || x.EndsWith(' ') || x.EndsWith('.')) ||
                !target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !names.Add(target) || (entry.ExternalAttributes >> 16 & 0xF000) == 0xA000)
                throw new InvalidDataException("Небезопасный путь в ZIP.");
            total = checked(total + entry.Length);
            if (total > 2L * 1024 * 1024 * 1024) throw new InvalidDataException("ZIP превышает 2 GiB после распаковки.");
            if (name.EndsWith('/')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, false);
        }
        foreach (var required in new[] { "TunnelDesk.exe", "TunnelDesk.dll", "TunnelDesk.Updater.exe", "Apply-Update.ps1", "core/sing-box.exe", "core/wintun.dll" })
            if (!File.Exists(Path.Combine(root, required))) throw new InvalidDataException("ZIP не содержит полный клиент.");
    }
}
