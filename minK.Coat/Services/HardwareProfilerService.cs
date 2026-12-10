using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace mink.Coat.Services
{
    public enum ComputeTierKind
    {
        DiscreteGpu,
        UnifiedApuOrIntegratedGpu,
        CpuOnly
    }

    public sealed record GpuAdapterInfo(
        string Name,
        string Vendor,
        double DedicatedVramGb,
        double SharedMemoryGb,
        bool IsDiscrete);

    public sealed class HardwareProfile
    {
        public string CpuName { get; init; } = "x64 Processor";
        public int LogicalCores { get; init; } = Environment.ProcessorCount;
        public bool HasAvx2 { get; init; }
        public double TotalSystemRamGb { get; init; }
        public double AvailableSystemRamGb { get; init; }
        public List<GpuAdapterInfo> Gpus { get; init; } = new();
        public GpuAdapterInfo? PrimaryGpu { get; init; }
        public ComputeTierKind ComputeKind { get; init; }
        public double EffectiveAcceleratorBudgetGb { get; init; }
        public double FreeDiskGb { get; init; }
        public string TargetDriveRoot { get; init; } = "C:\\";
        public bool IsOnBatteryPower { get; init; }

        public string ComputeHeadline => PrimaryGpu != null
            ? (PrimaryGpu.IsDiscrete
                ? $"{PrimaryGpu.Name} ({PrimaryGpu.DedicatedVramGb:0.0} GB VRAM)"
                : $"{PrimaryGpu.Name} (Unified iGPU • up to {PrimaryGpu.SharedMemoryGb:0.0} GB shared)")
            : $"CPU Inference ({CpuName})";

        public string MemoryAndStorageSummary =>
            $"{TotalSystemRamGb:0.0} GB System RAM ({AvailableSystemRamGb:0.0} GB free)  •  {FreeDiskGb:0.0} GB free on {TargetDriveRoot}  •  {(IsOnBatteryPower ? "Battery Power" : "AC Power")}";
    }

    /// <summary>
    /// Polls 64-bit hardware capabilities directly via DXGI (never capped at 4 GB like 32-bit WMI),
    /// GlobalMemoryStatusEx, CentralProcessor registry metadata, AVX2 intrinsics, and DriveInfo.
    /// Zero external drivers, zero UAC elevation.
    /// </summary>
    public static class HardwareProfilerService
    {
        private static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
        private const uint DXGI_ERROR_NOT_FOUND = 0x887A0002;
        private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ReleaseDelegate(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnumAdapters1Delegate(IntPtr factory, uint adapterIndex, out IntPtr ppAdapter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetDesc1Delegate(IntPtr adapter, out DXGI_ADAPTER_DESC1 desc);

        public static HardwareProfile ScanDevice(string? targetStoragePath = null)
        {
            string cpuName = ReadCpuName();
            bool hasAvx2 = Avx2.IsSupported;
            var (totalRamGb, availRamGb) = ReadSystemMemoryGb();
            var gpus = EnumerateDxgiAdapters();
            bool onBattery = ReadIsOnBattery();

            string probeDir = !string.IsNullOrWhiteSpace(targetStoragePath)
                ? targetStoragePath
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var (driveRoot, freeDiskGb) = ReadFreeDiskSpaceGb(probeDir);

            // Pick strongest GPU: prefer discrete GPU with highest DedicatedVramGb, otherwise highest SharedMemoryGb iGPU
            var primary = gpus
                .OrderByDescending(g => g.IsDiscrete)
                .ThenByDescending(g => g.DedicatedVramGb)
                .ThenByDescending(g => g.SharedMemoryGb)
                .FirstOrDefault();

            ComputeTierKind tier;
            double effectiveBudgetGb;

            if (primary != null && primary.IsDiscrete)
            {
                tier = ComputeTierKind.DiscreteGpu;
                // Reserve ~1.0 GB for Windows DWM + WebView2 so layers stay 100% inside fast VRAM
                effectiveBudgetGb = Math.Max(1.5, primary.DedicatedVramGb - 1.0);
            }
            else if (primary != null && (primary.SharedMemoryGb >= 3.5 || totalRamGb >= 12.0))
            {
                tier = ComputeTierKind.UnifiedApuOrIntegratedGpu;
                double sharedPool = primary.SharedMemoryGb > 0
                    ? Math.Min(primary.SharedMemoryGb + primary.DedicatedVramGb, totalRamGb * 0.62)
                    : totalRamGb * 0.55;
                effectiveBudgetGb = Math.Max(1.5, sharedPool);
            }
            else
            {
                tier = ComputeTierKind.CpuOnly;
                effectiveBudgetGb = Math.Max(1.2, totalRamGb * 0.55);
            }

            return new HardwareProfile
            {
                CpuName = cpuName,
                LogicalCores = Environment.ProcessorCount,
                HasAvx2 = hasAvx2,
                TotalSystemRamGb = Math.Round(totalRamGb, 1),
                AvailableSystemRamGb = Math.Round(availRamGb, 1),
                Gpus = gpus,
                PrimaryGpu = primary,
                ComputeKind = tier,
                EffectiveAcceleratorBudgetGb = Math.Round(effectiveBudgetGb, 1),
                FreeDiskGb = Math.Round(freeDiskGb, 1),
                TargetDriveRoot = driveRoot,
                IsOnBatteryPower = onBattery
            };
        }

        private static List<GpuAdapterInfo> EnumerateDxgiAdapters()
        {
            var results = new List<GpuAdapterInfo>();
            if (!OperatingSystem.IsWindows()) return results;

            IntPtr factory = IntPtr.Zero;
            try
            {
                Guid iid = IID_IDXGIFactory1;
                int hr = CreateDXGIFactory1(ref iid, out factory);
                if (hr < 0 || factory == IntPtr.Zero) return results;

                IntPtr factoryVtbl = Marshal.ReadIntPtr(factory);
                var enumAdapters1 = Marshal.GetDelegateForFunctionPointer<EnumAdapters1Delegate>(
                    Marshal.ReadIntPtr(factoryVtbl, 12 * IntPtr.Size));

                for (uint idx = 0; idx < 16; idx++)
                {
                    int enumHr = enumAdapters1(factory, idx, out IntPtr adapter);
                    if ((uint)enumHr == DXGI_ERROR_NOT_FOUND || enumHr < 0 || adapter == IntPtr.Zero)
                    {
                        break;
                    }

                    try
                    {
                        IntPtr adapterVtbl = Marshal.ReadIntPtr(adapter);
                        var getDesc1 = Marshal.GetDelegateForFunctionPointer<GetDesc1Delegate>(
                            Marshal.ReadIntPtr(adapterVtbl, 10 * IntPtr.Size));

                        if (getDesc1(adapter, out var desc) >= 0)
                        {
                            if ((desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0) continue;
                            string name = (desc.Description ?? "").Trim();
                            if (string.IsNullOrEmpty(name) ||
                                name.Contains("Microsoft Basic Render", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            double dedGb = (ulong)desc.DedicatedVideoMemory / (1024.0 * 1024.0 * 1024.0);
                            double sharedGb = (ulong)desc.SharedSystemMemory / (1024.0 * 1024.0 * 1024.0);
                            string vendor = desc.VendorId switch
                            {
                                0x10DE => "NVIDIA",
                                0x1002 or 0x1022 => "AMD",
                                0x8086 => "Intel",
                                _ => "GPU"
                            };

                            bool isDiscrete = dedGb >= 2.5 ||
                                              (vendor == "NVIDIA" && dedGb >= 1.8) ||
                                              name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase) ||
                                              name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ||
                                              name.Contains("RTX", StringComparison.OrdinalIgnoreCase) ||
                                              name.Contains("Arc A", StringComparison.OrdinalIgnoreCase) ||
                                              name.Contains("Arc B", StringComparison.OrdinalIgnoreCase);

                            if (!results.Any(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase) &&
                                                  Math.Abs(r.DedicatedVramGb - dedGb) < 0.2))
                            {
                                results.Add(new GpuAdapterInfo(
                                    name,
                                    vendor,
                                    Math.Round(dedGb, 1),
                                    Math.Round(sharedGb, 1),
                                    isDiscrete));
                            }
                        }
                    }
                    finally
                    {
                        ReleaseComPtr(adapter);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseComPtr(factory);
            }

            return results;
        }

        private static void ReleaseComPtr(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return;
            try
            {
                IntPtr vtbl = Marshal.ReadIntPtr(ptr);
                var release = Marshal.GetDelegateForFunctionPointer<ReleaseDelegate>(
                    Marshal.ReadIntPtr(vtbl, 2 * IntPtr.Size));
                release(ptr);
            }
            catch { }
        }

        private static string ReadCpuName()
        {
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                    string? raw = key?.GetValue("ProcessorNameString") as string;
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        return raw.Trim();
                    }
                }
                catch { }
            }
            return $"{Environment.ProcessorCount}-Thread x64 CPU";
        }

        private static (double TotalGb, double AvailGb) ReadSystemMemoryGb()
        {
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                    if (GlobalMemoryStatusEx(ref mem))
                    {
                        double total = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                        double avail = mem.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
                        return (total, avail);
                    }
                }
                catch { }
            }

            double gcMem = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024.0 * 1024.0);
            return (Math.Max(4.0, gcMem), Math.Max(2.0, gcMem * 0.5));
        }

        private static (string Root, double FreeGb) ReadFreeDiskSpaceGb(string folderPath)
        {
            try
            {
                string full = Path.GetFullPath(folderPath);
                string root = Path.GetPathRoot(full) ?? "C:\\";
                var di = new DriveInfo(root);
                if (di.IsReady)
                {
                    return (root, di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0));
                }
            }
            catch { }
            return ("C:\\", 50.0);
        }

        private static bool ReadIsOnBattery()
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                if (GetSystemPowerStatus(out var st))
                {
                    return st.ACLineStatus == 0;
                }
            }
            catch { }
            return false;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public nuint DedicatedVideoMemory;
            public nuint DedicatedSystemMemory;
            public nuint SharedSystemMemory;
            public long AdapterLuid;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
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

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("dxgi.dll", ExactSpelling = true)]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);
    }
}
