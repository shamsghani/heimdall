using System.Runtime.InteropServices;

namespace Heimdall.Core.Hardware;

public sealed record NvApiThermalSnapshot(
    bool IsAvailable,
    double? CoreTempC,
    double? HotspotTempC,
    double? MemoryJunctionTempC,
    string? GpuName,
    string? Error = null);

/// <summary>
/// Pure user-mode, zero-driver reader for NVIDIA GPU Core, Hotspot, and Memory Junction
/// temperatures via nvapi64.dll (private interface 0x65FE3AAD / NvAPI_GPU_GetThermalSensors).
/// Callers must skip polling while the dGPU is asleep (D3cold) to avoid waking it on battery.
/// </summary>
public sealed class NvApiThermalReader : IDisposable
{
    private const uint IdInitialize = 0x0150E828;
    private const uint IdUnload = 0xD22BDD7E;
    private const uint IdEnumPhysicalGpus = 0xE5AC921F;
    private const uint IdGpuGetThermalSensors = 0x65FE3AAD;
    private const int ThermalSensorReservedCount = 8;
    private const int ThermalSensorTemperatureCount = 32;

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct NvThermalSensors
    {
        public uint Version;
        public uint Mask;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = ThermalSensorReservedCount)]
        public int[] Reserved;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = ThermalSensorTemperatureCount)]
        public int[] Temperatures;
    }

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr NvAPI_QueryInterface(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvApiInitializeDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvApiUnloadDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvApiEnumPhysicalGpusDelegate([Out] IntPtr[] handles, out uint count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvApiGpuGetThermalSensorsDelegate(IntPtr handle, ref NvThermalSensors sensors);

    private readonly object _lock = new();
    private bool _initialized;
    private bool _unsupported;
    private bool _disposed;
    private IntPtr _gpuHandle;
    private uint _sensorMask;
    private string? _lastError;
    private NvApiUnloadDelegate? _unload;
    private NvApiGpuGetThermalSensorsDelegate? _getThermalSensors;

    public static (double? CoreC, double? HotspotC, double? MemJuncC) ExtractTemperatures(
        int[]? temperatures,
        string? gpuName)
    {
        if (temperatures == null || temperatures.Length < 8)
            return (null, null, null);

        static double? DecodeC(int raw)
        {
            if (raw <= 0) return null;
            double c = raw / 256.0;
            return c is > 0.0 and <= 140.0 ? Math.Round(c, 1) : null;
        }

        string name = gpuName ?? string.Empty;
        if (name.Contains("RTX 50", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Blackwell", StringComparison.OrdinalIgnoreCase))
        {
            return (DecodeC(temperatures[1]), null, DecodeC(temperatures[2]));
        }

        if (string.IsNullOrWhiteSpace(name) ||
            name.Contains("RTX 40", StringComparison.OrdinalIgnoreCase))
        {
            return (DecodeC(temperatures[0]), DecodeC(temperatures[1]), DecodeC(temperatures[7]));
        }

        // RTX 30xx / 20xx / older
        double? mem = temperatures.Length > 9 ? DecodeC(temperatures[9]) : null;
        return (DecodeC(temperatures[0]), DecodeC(temperatures[1]), mem);
    }

    public NvApiThermalSnapshot ReadSnapshot(string? gpuName = null)
    {
        lock (_lock)
        {
            if (_disposed)
                return new NvApiThermalSnapshot(false, null, null, null, gpuName, "NVAPI reader disposed");

            if (_unsupported)
                return new NvApiThermalSnapshot(false, null, null, null, gpuName, _lastError ?? "NVAPI unavailable");

            if (!EnsureInitialized())
                return new NvApiThermalSnapshot(false, null, null, null, gpuName, _lastError ?? "NVAPI initialization failed");

            if (_sensorMask == 0 || _getThermalSensors == null)
                return new NvApiThermalSnapshot(false, null, null, null, gpuName, "No NVAPI thermal sensors exposed");

            try
            {
                var data = CreateSensorStruct(_sensorMask);
                int rc = _getThermalSensors(_gpuHandle, ref data);
                if (rc != 0)
                    return new NvApiThermalSnapshot(false, null, null, null, gpuName, $"NvAPI_GPU_GetThermalSensors returned {rc}");

                var (coreC, hotspotC, memJuncC) = ExtractTemperatures(data.Temperatures, gpuName);
                bool any = coreC.HasValue || hotspotC.HasValue || memJuncC.HasValue;
                return new NvApiThermalSnapshot(any, coreC, hotspotC, memJuncC, gpuName, any ? null : "NVAPI returned zero/invalid sensor values");
            }
            catch (Exception ex)
            {
                return new NvApiThermalSnapshot(false, null, null, null, gpuName, $"NVAPI error: {ex.Message}");
            }
        }
    }

    private bool EnsureInitialized()
    {
        if (_initialized && _gpuHandle != IntPtr.Zero && _getThermalSensors != null)
            return true;

        try
        {
            IntPtr pInit = NvAPI_QueryInterface(IdInitialize);
            IntPtr pUnload = NvAPI_QueryInterface(IdUnload);
            IntPtr pEnum = NvAPI_QueryInterface(IdEnumPhysicalGpus);
            IntPtr pTherm = NvAPI_QueryInterface(IdGpuGetThermalSensors);

            if (pInit == IntPtr.Zero || pEnum == IntPtr.Zero || pTherm == IntPtr.Zero)
            {
                _unsupported = true;
                _lastError = "nvapi64.dll missing required thermal sensor entry points";
                return false;
            }

            var init = Marshal.GetDelegateForFunctionPointer<NvApiInitializeDelegate>(pInit);
            _unload = pUnload != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<NvApiUnloadDelegate>(pUnload) : null;
            var enumGpus = Marshal.GetDelegateForFunctionPointer<NvApiEnumPhysicalGpusDelegate>(pEnum);
            _getThermalSensors = Marshal.GetDelegateForFunctionPointer<NvApiGpuGetThermalSensorsDelegate>(pTherm);

            int rc = init();
            if (rc != 0)
            {
                _lastError = $"NvAPI_Initialize failed (code {rc})";
                return false;
            }
            _initialized = true;

            var handles = new IntPtr[64];
            rc = enumGpus(handles, out uint count);
            if (rc != 0 || count == 0 || handles[0] == IntPtr.Zero)
            {
                _lastError = $"NvAPI_EnumPhysicalGPUs failed (code {rc}, count={count})";
                return false;
            }
            _gpuHandle = handles[0];

            // Discover contiguous thermal sensor mask (yields 0xFF on RTX 4070 Laptop GPU).
            uint mask = 0;
            bool foundAny = false;
            for (int bit = 0; bit < ThermalSensorTemperatureCount; bit++)
            {
                var probe = CreateSensorStruct(1u << bit);
                if (_getThermalSensors(_gpuHandle, ref probe) == 0)
                {
                    foundAny = true;
                    mask = 1u << bit;
                }
                else
                {
                    mask = foundAny ? (1u << bit) - 1u : 0u;
                    break;
                }
            }
            _sensorMask = mask;
            if (_sensorMask == 0)
            {
                _unsupported = true;
                _lastError = "GPU exposes no NVAPI extended thermal sensor bits";
                return false;
            }

            _lastError = null;
            return true;
        }
        catch (DllNotFoundException)
        {
            _unsupported = true;
            _lastError = "nvapi64.dll not found";
            return false;
        }
        catch (Exception ex)
        {
            _lastError = $"NVAPI init error: {ex.Message}";
            return false;
        }
    }

    private static NvThermalSensors CreateSensorStruct(uint mask) => new()
    {
        Version = (uint)(Marshal.SizeOf<NvThermalSensors>() | (2 << 16)),
        Mask = mask,
        Reserved = new int[ThermalSensorReservedCount],
        Temperatures = new int[ThermalSensorTemperatureCount]
    };

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            if (_initialized && _unload != null)
            {
                try { _ = _unload(); } catch { /* ignore on teardown */ }
            }
            _initialized = false;
            _gpuHandle = IntPtr.Zero;
            _getThermalSensors = null;
            _unload = null;
        }
    }
}
