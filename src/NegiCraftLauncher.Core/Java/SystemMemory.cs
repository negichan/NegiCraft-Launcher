using System;
using System.Runtime.InteropServices;

namespace NegiCraftLauncher.Core.Java;

public readonly record struct SystemMemorySnapshot(long TotalMb, long AvailableMb)
{
    public long UsedMb => Math.Max(0, TotalMb - AvailableMb);
    public double TotalGb => TotalMb / 1024.0;
    public double UsedGb => UsedMb / 1024.0;
}

/// <summary>
/// Reads physical memory stats so the settings page can render the live used/allocated bar
/// and compute a sensible automatic heap allocation.
/// </summary>
public static class SystemMemory
{
    public static SystemMemorySnapshot Read()
    {
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref status) && status.ullTotalPhys > 0)
            {
                return new SystemMemorySnapshot(
                    (long)(status.ullTotalPhys / (1024 * 1024)),
                    (long)(status.ullAvailPhys / (1024 * 1024)));
            }
        }

        var totalBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var totalMb = totalBytes > 0 ? totalBytes / (1024 * 1024) : 8192;
        return new SystemMemorySnapshot(totalMb, totalMb / 2);
    }

    public static int ComputeRecommendedMb(SystemMemorySnapshot snapshot)
    {
        var capGb = Math.Max(2, (int)Math.Floor(snapshot.TotalGb * 0.5));
        var availGb = Math.Max(1, (int)Math.Floor(snapshot.AvailableMb / 1024.0 * 0.7));
        var targetGb = Math.Clamp(Math.Min(capGb, Math.Max(2, availGb)), 2, 8);
        return targetGb * 1024;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);
}
