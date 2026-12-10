using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using mink.Models;

namespace mink.Services
{
    public sealed record ThermalSnapshot(
        bool HasTemperatureSensor,
        string SensorSource,
        double? GpuTempCelsius,
        double? CpuTempCelsius,
        double? GpuPowerWatts,
        bool IsOnBatteryPower,
        int? BatteryPercent,
        string? DiagnosticHint,
        double? GpuHotspotCelsius = null)
    {
        public bool HasGpuHotspot => GpuHotspotCelsius.HasValue;

        /// <summary>
        /// Prefers GPU Hotspot / Junction temperature in Celsius when available, falling back to standard GPU core temperature.
        /// </summary>
        public double? PreferredGpuTempCelsius => GpuHotspotCelsius ?? GpuTempCelsius;

        public double? MaxTempCelsius
        {
            get
            {
                double? guardGpu = GpuTempCelsius ?? GpuHotspotCelsius;
                if (guardGpu.HasValue && CpuTempCelsius.HasValue)
                    return Math.Max(guardGpu.Value, CpuTempCelsius.Value);
                return guardGpu ?? CpuTempCelsius;
            }
        }

        public string FormatSummary()
        {
            if (!HasTemperatureSensor)
            {
                string pwr = IsOnBatteryPower
                    ? $"Battery ({BatteryPercent?.ToString() ?? "?"}%)"
                    : "AC Power";
                return string.IsNullOrEmpty(DiagnosticHint)
                    ? $"No active thermal sensor ({pwr})"
                    : $"{DiagnosticHint} ({pwr})";
            }

            var sb = new StringBuilder();
            sb.Append(SensorSource).Append(": ");
            if (GpuHotspotCelsius.HasValue && GpuTempCelsius.HasValue &&
                Math.Abs(GpuHotspotCelsius.Value - GpuTempCelsius.Value) >= 0.5)
            {
                sb.Append($"GPU Hotspot {GpuHotspotCelsius.Value:0.#}°C (Core {GpuTempCelsius.Value:0.#}°C)");
            }
            else if (GpuHotspotCelsius.HasValue)
            {
                sb.Append($"GPU Hotspot {GpuHotspotCelsius.Value:0.#}°C");
            }
            else if (GpuTempCelsius.HasValue)
            {
                sb.Append($"GPU {GpuTempCelsius.Value:0.#}°C");
            }

            if ((GpuHotspotCelsius.HasValue || GpuTempCelsius.HasValue) &&
                GpuPowerWatts.HasValue && GpuPowerWatts.Value > 0.5)
            {
                sb.Append($" ({GpuPowerWatts.Value:0}W)");
            }

            if (CpuTempCelsius.HasValue)
            {
                if (GpuHotspotCelsius.HasValue || GpuTempCelsius.HasValue) sb.Append(" • ");
                sb.Append($"CPU {CpuTempCelsius.Value:0.#}°C");
            }
            if (IsOnBatteryPower)
            {
                sb.Append($" • Battery {BatteryPercent?.ToString() ?? "?"}%");
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Zero-privilege, zero-driver thermal and power reader for Windows.
    /// Reads user-space shared memory exposed by MSI Afterburner (MAHMSharedMemory)
    /// and HWiNFO (Global\HWiNFO_SENS_SM2), falls back to NVIDIA's standard user-mode
    /// nvml.dll in System32 when available, and checks AC/Battery state via Win32.
    /// </summary>
    public sealed class ThermalMonitorService : IDisposable
    {
        private IntPtr _nvmlLib = IntPtr.Zero;
        private bool _nvmlProbed;
        private bool _nvmlInitialized;
        private IntPtr _nvmlDevice = IntPtr.Zero;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlInitDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlShutdownDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlDeviceGetHandleByIndexDelegate(uint index, out IntPtr device);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlDeviceGetTemperatureDelegate(IntPtr device, int sensorType, out uint temp);

        private NvmlShutdownDelegate? _nvmlShutdown;
        private NvmlDeviceGetTemperatureDelegate? _nvmlGetTemp;
        private DateTimeOffset _lastHwInfoProcessProbeUtc = DateTimeOffset.MinValue;
        private bool _cachedHwInfoProcessRunning;

        public static ThermalHeatLevel ClassifyHeatLevel(double? tempCelsius, int thermalPauseThresholdCelsius = 83)
        {
            if (!tempCelsius.HasValue)
            {
                return ThermalHeatLevel.Cool;
            }

            double hotAt = thermalPauseThresholdCelsius >= 55 ? thermalPauseThresholdCelsius : 83.0;
            double warmAt = Math.Min(65.0, hotAt - 10.0);

            if (tempCelsius.Value >= hotAt)
            {
                return ThermalHeatLevel.Hot;
            }
            if (tempCelsius.Value >= warmAt)
            {
                return ThermalHeatLevel.Warm;
            }
            return ThermalHeatLevel.Cool;
        }

        public ThermalSnapshot ReadCurrentSnapshot()
        {
            var (onBattery, batteryPct) = ReadPowerStatus();

            if (!OperatingSystem.IsWindows())
            {
                return new ThermalSnapshot(false, "None", null, null, null, onBattery, batteryPct, null, null);
            }

            // 1. MSI Afterburner Shared Memory (enabled by default whenever Afterburner is open)
            if (TryReadMsiAfterburner(out double? abGpuCore, out double? abGpuHotspot, out double? abCpu, out double? abWatts))
            {
                return new ThermalSnapshot(
                    true,
                    "MSI Afterburner",
                    abGpuCore ?? abGpuHotspot,
                    abCpu,
                    abWatts,
                    onBattery,
                    batteryPct,
                    null,
                    abGpuHotspot);
            }

            // 2. HWiNFO Shared Memory (Global\HWiNFO_SENS_SM2 or session-local HWiNFO_SENS_SM2)
            if (TryReadHwInfo(out double? hwGpuCore, out double? hwGpuHotspot, out double? hwCpu, out double? hwWatts))
            {
                return new ThermalSnapshot(
                    true,
                    "HWiNFO",
                    hwGpuCore ?? hwGpuHotspot,
                    hwCpu,
                    hwWatts,
                    onBattery,
                    batteryPct,
                    null,
                    hwGpuHotspot);
            }

            // 3. Built-in zero-privilege NVIDIA user-space driver (nvml.dll in System32)
            string? hwInfoHint = IsHwInfoProcessRunningCached()
                ? "HWiNFO running — enable 'Shared Memory Support' in HWiNFO Settings for GPU Hotspot + CPU sensors"
                : null;

            if (TryReadNvmlGpuTemp(out double nvmlGpuTemp))
            {
                return new ThermalSnapshot(
                    true,
                    "NVIDIA Driver (NVML)",
                    nvmlGpuTemp,
                    null,
                    null,
                    onBattery,
                    batteryPct,
                    hwInfoHint,
                    null);
            }

            return new ThermalSnapshot(
                false,
                "None",
                null,
                null,
                null,
                onBattery,
                batteryPct,
                hwInfoHint ?? "No sensor active (open MSI Afterburner or HWiNFO Shared Memory)",
                null);
        }

        private static bool TryReadMsiAfterburner(
            out double? gpuCoreTemp,
            out double? gpuHotspotTemp,
            out double? cpuTemp,
            out double? gpuWatts)
        {
            gpuCoreTemp = null;
            gpuHotspotTemp = null;
            cpuTemp = null;
            gpuWatts = null;

            string[] mapNames = { "MAHMSharedMemory", @"Global\MAHMSharedMemory" };
            foreach (string mapName in mapNames)
            {
                try
                {
                    if (!OperatingSystem.IsWindows()) return false;
                    using var mmf = MemoryMappedFile.OpenExisting(mapName, MemoryMappedFileRights.Read);
                    using var accessor = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

                    uint sig = accessor.ReadUInt32(0);
                    // 'MAHM' = 0x4D41484D or 0x4D48414D depending on endian packing
                    if (sig != 0x4D41484Du && sig != 0x4D48414Du) continue;

                    uint headerSize = accessor.ReadUInt32(8);
                    uint numEntries = accessor.ReadUInt32(12);
                    uint entrySize = accessor.ReadUInt32(16);

                    if (headerSize < 16 || entrySize < 1304 || numEntries == 0 || numEntries > 512) continue;

                    byte[] nameBuf = new byte[260];
                    for (uint i = 0; i < numEntries; i++)
                    {
                        long baseOff = headerSize + (long)i * entrySize;
                        float val = accessor.ReadSingle(baseOff + 1300);
                        if (float.IsNaN(val) || float.IsInfinity(val) || val > 5000f || val < -50f) continue;

                        accessor.ReadArray(baseOff, nameBuf, 0, nameBuf.Length);
                        string srcName = DecodeNullTerminatedAnsi(nameBuf);
                        if (string.IsNullOrEmpty(srcName)) continue;

                        if (srcName.Contains("GPU", StringComparison.OrdinalIgnoreCase) &&
                            srcName.Contains("temperature", StringComparison.OrdinalIgnoreCase) &&
                            !srcName.Contains("memory", StringComparison.OrdinalIgnoreCase))
                        {
                            if (val is > 1f and < 140f)
                            {
                                bool isHotspot =
                                    srcName.Contains("hot spot", StringComparison.OrdinalIgnoreCase) ||
                                    srcName.Contains("hotspot", StringComparison.OrdinalIgnoreCase) ||
                                    srcName.Contains("junction", StringComparison.OrdinalIgnoreCase) ||
                                    srcName.EndsWith("temperature 2", StringComparison.OrdinalIgnoreCase);

                                if (isHotspot)
                                {
                                    if (!gpuHotspotTemp.HasValue || val > gpuHotspotTemp.Value)
                                    {
                                        gpuHotspotTemp = Math.Round(val, 1);
                                    }
                                }
                                else
                                {
                                    if (!gpuCoreTemp.HasValue || srcName.Equals("GPU temperature", StringComparison.OrdinalIgnoreCase) || srcName.Equals("GPU1 temperature", StringComparison.OrdinalIgnoreCase))
                                    {
                                        gpuCoreTemp = Math.Round(val, 1);
                                    }
                                }
                            }
                        }
                        else if (srcName.Equals("CPU temperature", StringComparison.OrdinalIgnoreCase) ||
                                 (srcName.StartsWith("CPU", StringComparison.OrdinalIgnoreCase) &&
                                  srcName.Contains("temperature", StringComparison.OrdinalIgnoreCase) &&
                                  !cpuTemp.HasValue))
                        {
                            if (val is > 1f and < 140f)
                            {
                                cpuTemp = Math.Round(val, 1);
                            }
                        }
                        else if (srcName.Equals("GPU power", StringComparison.OrdinalIgnoreCase) ||
                                 srcName.Equals("GPU1 power", StringComparison.OrdinalIgnoreCase))
                        {
                            if (val is >= 0f and < 1500f && !gpuWatts.HasValue)
                            {
                                gpuWatts = Math.Round(val, 1);
                            }
                        }
                    }

                    if (gpuCoreTemp.HasValue || gpuHotspotTemp.HasValue || cpuTemp.HasValue)
                    {
                        return true;
                    }
                }
                catch
                {
                    // Mapping not active
                }
            }

            return false;
        }

        private static bool TryReadHwInfo(
            out double? gpuCoreTemp,
            out double? gpuHotspotTemp,
            out double? cpuTemp,
            out double? gpuWatts)
        {
            gpuCoreTemp = null;
            gpuHotspotTemp = null;
            cpuTemp = null;
            gpuWatts = null;

            string[] mapNames = { @"Global\HWiNFO_SENS_SM2", "HWiNFO_SENS_SM2" };
            foreach (string mapName in mapNames)
            {
                try
                {
                    if (!OperatingSystem.IsWindows()) return false;
                    using var mmf = MemoryMappedFile.OpenExisting(mapName, MemoryMappedFileRights.Read);
                    using var accessor = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

                    uint sig = accessor.ReadUInt32(0);
                    // 'HWiS' = 0x53695748 or 0x48576953
                    if (sig != 0x53695748u && sig != 0x48576953u) continue;

                    uint readingOffset = accessor.ReadUInt32(32);
                    uint readingSize = accessor.ReadUInt32(36);
                    uint numReadings = accessor.ReadUInt32(40);

                    if (readingOffset < 40 || readingSize < 292 || numReadings == 0 || numReadings > 4096) continue;

                    byte[] labelBuf = new byte[128];
                    byte[] userLabelBuf = new byte[128];
                    for (uint i = 0; i < numReadings; i++)
                    {
                        long off = readingOffset + (long)i * readingSize;
                        int readingType = accessor.ReadInt32(off); // 1 = SENSOR_TYPE_TEMP, 5 = SENSOR_TYPE_POWER
                        if (readingType != 1 && readingType != 5) continue;

                        double val = accessor.ReadDouble(off + 284);
                        if (double.IsNaN(val) || double.IsInfinity(val)) continue;

                        accessor.ReadArray(off + 12, labelBuf, 0, labelBuf.Length);
                        string label = DecodeNullTerminatedAnsi(labelBuf);
                        if (string.IsNullOrEmpty(label))
                        {
                            accessor.ReadArray(off + 140, userLabelBuf, 0, userLabelBuf.Length);
                            label = DecodeNullTerminatedAnsi(userLabelBuf);
                        }
                        if (string.IsNullOrEmpty(label)) continue;

                        if (readingType == 1 && val is > 1.0 and < 140.0)
                        {
                            if (label.Contains("GPU", StringComparison.OrdinalIgnoreCase) &&
                                (label.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase) ||
                                 label.Contains("Hotspot", StringComparison.OrdinalIgnoreCase) ||
                                 label.Contains("Junction", StringComparison.OrdinalIgnoreCase)))
                            {
                                if (!gpuHotspotTemp.HasValue || val > gpuHotspotTemp.Value)
                                {
                                    gpuHotspotTemp = Math.Round(val, 1);
                                }
                            }
                            else if (label.Equals("GPU Temperature", StringComparison.OrdinalIgnoreCase) ||
                                     (label.StartsWith("GPU ", StringComparison.OrdinalIgnoreCase) &&
                                      (label.Contains("Temperature", StringComparison.OrdinalIgnoreCase) ||
                                       label.Contains("Thermal Diode", StringComparison.OrdinalIgnoreCase)) &&
                                      !label.Contains("Memory", StringComparison.OrdinalIgnoreCase) &&
                                      !label.Contains("VRM", StringComparison.OrdinalIgnoreCase)))
                            {
                                if (!gpuCoreTemp.HasValue || label.Equals("GPU Temperature", StringComparison.OrdinalIgnoreCase))
                                {
                                    gpuCoreTemp = Math.Round(val, 1);
                                }
                            }
                            else if (label.Contains("CPU (Tctl/Tdie)", StringComparison.OrdinalIgnoreCase) ||
                                     label.Equals("CPU Package", StringComparison.OrdinalIgnoreCase) ||
                                     (label.StartsWith("CPU ", StringComparison.OrdinalIgnoreCase) &&
                                      !cpuTemp.HasValue))
                            {
                                cpuTemp = Math.Round(val, 1);
                            }
                        }
                        else if (readingType == 5 && val is >= 0.0 and < 1500.0)
                        {
                            if (!gpuWatts.HasValue &&
                                (label.Equals("GPU Power", StringComparison.OrdinalIgnoreCase) ||
                                 label.Equals("GPU ASIC Power", StringComparison.OrdinalIgnoreCase) ||
                                 label.Equals("Total Graphics Power (TGP)", StringComparison.OrdinalIgnoreCase)))
                            {
                                gpuWatts = Math.Round(val, 1);
                            }
                        }
                    }

                    if (gpuCoreTemp.HasValue || gpuHotspotTemp.HasValue || cpuTemp.HasValue)
                    {
                        return true;
                    }
                }
                catch
                {
                    // Mapping not active
                }
            }

            return false;
        }

        private bool TryReadNvmlGpuTemp(out double gpuTempC)
        {
            gpuTempC = 0;
            if (!OperatingSystem.IsWindows()) return false;

            if (!_nvmlProbed)
            {
                _nvmlProbed = true;
                try
                {
                    string sysNvml = Path.Combine(Environment.SystemDirectory, "nvml.dll");
                    if (File.Exists(sysNvml) && NativeLibrary.TryLoad(sysNvml, out _nvmlLib))
                    {
                        if ((NativeLibrary.TryGetExport(_nvmlLib, "nvmlInit_v2", out IntPtr initPtr) ||
                             NativeLibrary.TryGetExport(_nvmlLib, "nvmlInit", out initPtr)) &&
                            (NativeLibrary.TryGetExport(_nvmlLib, "nvmlDeviceGetHandleByIndex_v2", out IntPtr getHandlePtr) ||
                             NativeLibrary.TryGetExport(_nvmlLib, "nvmlDeviceGetHandleByIndex", out getHandlePtr)) &&
                            NativeLibrary.TryGetExport(_nvmlLib, "nvmlDeviceGetTemperature", out IntPtr getTempPtr))
                        {
                            var initFn = Marshal.GetDelegateForFunctionPointer<NvmlInitDelegate>(initPtr);
                            var handleFn = Marshal.GetDelegateForFunctionPointer<NvmlDeviceGetHandleByIndexDelegate>(getHandlePtr);
                            _nvmlGetTemp = Marshal.GetDelegateForFunctionPointer<NvmlDeviceGetTemperatureDelegate>(getTempPtr);

                            if (NativeLibrary.TryGetExport(_nvmlLib, "nvmlShutdown", out IntPtr shutPtr))
                            {
                                _nvmlShutdown = Marshal.GetDelegateForFunctionPointer<NvmlShutdownDelegate>(shutPtr);
                            }

                            if (initFn() == 0)
                            {
                                _nvmlInitialized = true;
                                if (handleFn(0, out _nvmlDevice) != 0)
                                {
                                    _nvmlDevice = IntPtr.Zero;
                                }
                            }
                        }
                    }
                }
                catch
                {
                    _nvmlDevice = IntPtr.Zero;
                }
            }

            if (_nvmlInitialized && _nvmlDevice != IntPtr.Zero && _nvmlGetTemp != null)
            {
                try
                {
                    if (_nvmlGetTemp(_nvmlDevice, 0 /* NVML_TEMPERATURE_GPU */, out uint t) == 0 && t is > 0 and < 140)
                    {
                        gpuTempC = t;
                        return true;
                    }
                }
                catch
                {
                    // Ignore driver hiccup
                }
            }

            return false;
        }

        private bool IsHwInfoProcessRunningCached()
        {
            var now = DateTimeOffset.UtcNow;
            if ((now - _lastHwInfoProcessProbeUtc).TotalSeconds < 30)
            {
                return _cachedHwInfoProcessRunning;
            }

            _lastHwInfoProcessProbeUtc = now;
            try
            {
                _cachedHwInfoProcessRunning =
                    Process.GetProcessesByName("HWiNFO64").Length > 0 ||
                    Process.GetProcessesByName("HWiNFO32").Length > 0;
            }
            catch
            {
                _cachedHwInfoProcessRunning = false;
            }
            return _cachedHwInfoProcessRunning;
        }

        private static (bool IsOnBattery, int? BatteryPercent) ReadPowerStatus()
        {
            if (!OperatingSystem.IsWindows()) return (false, null);

            try
            {
                if (GetSystemPowerStatus(out var status))
                {
                    bool onBattery = status.ACLineStatus == 0;
                    int? pct = status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : null;
                    return (onBattery, pct);
                }
            }
            catch
            {
            }
            return (false, null);
        }

        private static string DecodeNullTerminatedAnsi(byte[] buffer)
        {
            int len = Array.IndexOf(buffer, (byte)0);
            if (len < 0) len = buffer.Length;
            return len == 0 ? "" : Encoding.Latin1.GetString(buffer, 0, len).Trim();
        }

        public void Dispose()
        {
            if (_nvmlInitialized && _nvmlShutdown != null)
            {
                try { _nvmlShutdown(); } catch { }
                _nvmlInitialized = false;
            }
            if (_nvmlLib != IntPtr.Zero)
            {
                try { NativeLibrary.Free(_nvmlLib); } catch { }
                _nvmlLib = IntPtr.Zero;
            }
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

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);
    }
}
