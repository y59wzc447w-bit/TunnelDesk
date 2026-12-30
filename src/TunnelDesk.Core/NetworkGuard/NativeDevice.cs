using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TunnelDesk.Core.NetworkGuard;

internal static class NativeDevice
{
    // SetupAPI supports all targeted Windows 10 versions; pnputil /remove-device requires newer releases.
    public static void Remove(string instanceId)
    {
        var set = SetupDiGetClassDevs(IntPtr.Zero, null, IntPtr.Zero, 6); // PRESENT | ALLCLASSES
        if (set == new IntPtr(-1)) throw new Win32Exception();
        try
        {
            var device = new DeviceInfo { Size = (uint)Marshal.SizeOf<DeviceInfo>() };
            if (!SetupDiOpenDeviceInfo(set, instanceId, IntPtr.Zero, 0, ref device)) throw new Win32Exception();
            var remove = new RemoveParameters { Header = new InstallHeader { Size = 8, Function = 5 }, Scope = 1 };
            if (!SetupDiSetClassInstallParams(set, ref device, ref remove, (uint)Marshal.SizeOf<RemoveParameters>()) ||
                !SetupDiCallClassInstaller(5, set, ref device)) throw new Win32Exception();
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct DeviceInfo { public uint Size; public Guid ClassGuid; public uint DevInst; public UIntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] private struct InstallHeader { public uint Size, Function; }
    [StructLayout(LayoutKind.Sequential)] private struct RemoveParameters { public InstallHeader Header; public uint Scope, HwProfile; }
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string? enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiOpenDeviceInfo(IntPtr set, string instanceId, IntPtr parent, uint flags, ref DeviceInfo device);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiSetClassInstallParams(IntPtr set, ref DeviceInfo device, ref RemoveParameters parameters, uint size);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiCallClassInstaller(uint function, IntPtr set, ref DeviceInfo device);
    [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
}
