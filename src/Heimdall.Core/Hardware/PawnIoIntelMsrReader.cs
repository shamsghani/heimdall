using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Heimdall.Core.Hardware;

public sealed record PawnIoCpuSnapshot(
    bool IsAvailable,
    double? CpuPackageTempC,
    double? CoreMaxTempC,
    double? CpuPackagePowerW,
    bool? CoreThermalThrottling,
    bool? PackageThermalThrottling,
    bool? ProchotActive,
    bool? PowerLimitExceeded,
    int? TjMaxC,
    string? Error = null);

/// <summary>
/// Strictly read-only Intel MSR telemetry reader via the optional signed PawnIO driver
/// and external LGPL-2.1 IntelMSR.bin module (modules\IntelMSR.bin).
/// Only executes ioctl_read_msr; never writes MSRs or probes EC/SMBus.
/// </summary>
public sealed class PawnIoIntelMsrReader : IDisposable
{
    public const string DevicePath = @"\\?\GLOBALROOT\Device\PawnIO";
    private const uint DeviceType = 41394u << 16;
    private const uint IoctlLoadBinary = DeviceType | (0x821u << 2);
    private const uint IoctlExecuteFn = DeviceType | (0x841u << 2);
    private const int FnNameLength = 32;

    private const uint MsrTemperatureTarget = 0x1A2;
    private const uint MsrIa32ThermStatus = 0x19C;
    private const uint MsrIa32PackageThermStatus = 0x1B1;
    private const uint MsrRaplPowerUnit = 0x606;
    private const uint MsrPkgEnergyStatus = 0x611;

    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x00000080;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        byte[]? lpInBuffer,
        uint nInBufferSize,
        byte[]? lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll")]
    private static extern UIntPtr SetThreadAffinityMask(IntPtr hThread, UIntPtr dwThreadAffinityMask);

    private readonly object _lock = new();
    private SafeFileHandle? _handle;
    private int _tjMaxC = 100;
    private double _energyUnitJoules = Math.Pow(0.5, 14);
    private uint? _prevEnergyCounter;
    private DateTime _prevEnergyUtc;
    private bool _disposed;

    public bool IsOpen
    {
        get
        {
            lock (_lock)
                return _handle is { IsInvalid: false, IsClosed: false };
        }
    }

    public static int DecodeTjMaxC(ulong msr1A2)
    {
        int tj = (int)((msr1A2 >> 16) & 0xFF);
        return tj is >= 70 and <= 125 ? tj : 100;
    }

    public static double? DecodeDigitalTempC(ulong thermStatus, int tjMaxC)
    {
        if ((thermStatus & 0x80000000UL) == 0)
            return null;
        int delta = (int)((thermStatus >> 16) & 0x7F);
        double c = tjMaxC - delta;
        return c is >= 0.0 and <= 125.0 ? Math.Round(c, 1) : null;
    }

    public static (bool ThermalThrottling, bool Prochot, bool PowerLimitExceeded) DecodeThrottleFlags(ulong thermStatus)
    {
        bool therm = (thermStatus & 1UL) != 0;
        bool prochot = (thermStatus & (1UL << 2)) != 0;
        bool pwrLim = (thermStatus & (1UL << 10)) != 0;
        return (therm, prochot, pwrLim);
    }

    public static double DecodeRaplEnergyUnitJoules(ulong msr606)
    {
        int esu = (int)((msr606 >> 8) & 0x1F);
        return esu is >= 1 and <= 31 ? Math.Pow(0.5, esu) : Math.Pow(0.5, 14);
    }

    public static double? ComputeRaplPowerWatts(uint prevCounter, uint curCounter, double deltaSec, double energyUnitJoules)
    {
        if (deltaSec < 0.1 || deltaSec > 30.0 || energyUnitJoules <= 0.0 || double.IsNaN(energyUnitJoules))
            return null;

        uint diff = unchecked(curCounter - prevCounter);
        double watts = (diff * energyUnitJoules) / deltaSec;
        return watts is >= 0.0 and <= 300.0 ? Math.Round(watts, 2) : null;
    }

    public bool TryOpen(string? modulePath, out string? error)
    {
        lock (_lock)
        {
            error = null;
            if (_disposed)
            {
                error = "PawnIO MSR reader disposed";
                return false;
            }

            CloseCore();

            string resolvedPath = string.IsNullOrWhiteSpace(modulePath)
                ? Path.Combine(AppContext.BaseDirectory, "modules", "IntelMSR.bin")
                : modulePath;

            if (!File.Exists(resolvedPath))
            {
                error = $"IntelMSR.bin module not found at '{resolvedPath}'.";
                return false;
            }

            SafeFileHandle h = CreateFileW(
                DevicePath,
                GenericRead | GenericWrite,
                FileShareRead | FileShareWrite,
                IntPtr.Zero,
                OpenExisting,
                FileAttributeNormal,
                IntPtr.Zero);

            if (h.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                h.Dispose();
                error = $"Cannot open PawnIO device (Win32 {err}). Ensure PawnIO is installed and started.";
                return false;
            }

            try
            {
                byte[] bin = File.ReadAllBytes(resolvedPath);
                if (!DeviceIoControl(h, IoctlLoadBinary, bin, (uint)bin.Length, null, 0, out _, IntPtr.Zero))
                {
                    int err = Marshal.GetLastWin32Error();
                    h.Dispose();
                    error = $"PawnIO LoadBinary failed for IntelMSR.bin (Win32 {err}).";
                    return false;
                }

                _handle = h;
                if (TryReadMsrCore(MsrTemperatureTarget, out ulong tjRaw))
                    _tjMaxC = DecodeTjMaxC(tjRaw);
                if (TryReadMsrCore(MsrRaplPowerUnit, out ulong unitRaw))
                    _energyUnitJoules = DecodeRaplEnergyUnitJoules(unitRaw);

                _prevEnergyCounter = null;
                return true;
            }
            catch (Exception ex)
            {
                h.Dispose();
                _handle = null;
                error = $"PawnIO open error: {ex.Message}";
                return false;
            }
        }
    }

    public PawnIoCpuSnapshot ReadSnapshot()
    {
        lock (_lock)
        {
            if (_disposed || _handle is not { IsInvalid: false, IsClosed: false })
                return new PawnIoCpuSnapshot(false, null, null, null, null, null, null, null, null, "PawnIO MSR reader not open");

            try
            {
                double? pkgTempC = null;
                bool? pkgThrot = null;
                bool? prochot = null;
                bool? pwrLim = null;

                if (TryReadMsrCore(MsrIa32PackageThermStatus, out ulong pkgRaw))
                {
                    pkgTempC = DecodeDigitalTempC(pkgRaw, _tjMaxC);
                    var pkgFlags = DecodeThrottleFlags(pkgRaw);
                    pkgThrot = pkgFlags.ThermalThrottling;
                    prochot = pkgFlags.Prochot;
                    pwrLim = pkgFlags.PowerLimitExceeded;
                }
                else
                {
                    CloseCore();
                    return new PawnIoCpuSnapshot(false, null, null, null, null, null, null, null, _tjMaxC,
                        "PawnIO ioctl_read_msr failed — handle closed.");
                }

                double? pkgPowerW = null;
                DateTime nowUtc = DateTime.UtcNow;
                if (TryReadMsrCore(MsrPkgEnergyStatus, out ulong energyRaw))
                {
                    uint curCounter = (uint)(energyRaw & 0xFFFFFFFFUL);
                    if (_prevEnergyCounter.HasValue)
                    {
                        double deltaSec = (nowUtc - _prevEnergyUtc).TotalSeconds;
                        pkgPowerW = ComputeRaplPowerWatts(_prevEnergyCounter.Value, curCounter, deltaSec, _energyUnitJoules);
                    }
                    _prevEnergyCounter = curCounter;
                    _prevEnergyUtc = nowUtc;
                }

                double? coreMaxC = null;
                bool? coreThrot = null;
                int logicalCount = Math.Min(Environment.ProcessorCount, 32);
                IntPtr hThread = GetCurrentThread();
                for (int cpu = 0; cpu < logicalCount; cpu++)
                {
                    UIntPtr prevAff = SetThreadAffinityMask(hThread, new UIntPtr(1UL << cpu));
                    try
                    {
                        if (prevAff == UIntPtr.Zero) continue;
                        if (TryReadMsrCore(MsrIa32ThermStatus, out ulong coreRaw))
                        {
                            double? ct = DecodeDigitalTempC(coreRaw, _tjMaxC);
                            if (ct.HasValue && (!coreMaxC.HasValue || ct.Value > coreMaxC.Value))
                                coreMaxC = ct.Value;

                            var flags = DecodeThrottleFlags(coreRaw);
                            coreThrot = (coreThrot ?? false) || flags.ThermalThrottling;
                            prochot = (prochot ?? false) || flags.Prochot;
                            pwrLim = (pwrLim ?? false) || flags.PowerLimitExceeded;
                        }
                    }
                    finally
                    {
                        if (prevAff != UIntPtr.Zero)
                            _ = SetThreadAffinityMask(hThread, prevAff);
                    }
                }

                bool available = pkgTempC.HasValue || coreMaxC.HasValue || pkgPowerW.HasValue;
                return new PawnIoCpuSnapshot(
                    available, pkgTempC, coreMaxC, pkgPowerW,
                    coreThrot, pkgThrot, prochot, pwrLim, _tjMaxC,
                    available ? null : "MSR read returned no valid readings");
            }
            catch (Exception ex)
            {
                CloseCore();
                return new PawnIoCpuSnapshot(false, null, null, null, null, null, null, null, _tjMaxC, $"PawnIO read error: {ex.Message}");
            }
        }
    }

    private bool TryReadMsrCore(uint msrIndex, out ulong value)
    {
        value = 0;
        if (_handle is not { IsInvalid: false, IsClosed: false })
            return false;

        byte[] inBuf = new byte[FnNameLength + sizeof(long)];
        byte[] nameBytes = Encoding.ASCII.GetBytes("ioctl_read_msr");
        Buffer.BlockCopy(nameBytes, 0, inBuf, 0, Math.Min(FnNameLength - 1, nameBytes.Length));
        Buffer.BlockCopy(BitConverter.GetBytes((long)msrIndex), 0, inBuf, FnNameLength, sizeof(long));

        byte[] outBuf = new byte[sizeof(long)];
        if (!DeviceIoControl(_handle, IoctlExecuteFn, inBuf, (uint)inBuf.Length, outBuf, (uint)outBuf.Length, out uint bytesRet, IntPtr.Zero))
            return false;
        if (bytesRet < sizeof(long))
            return false;

        value = BitConverter.ToUInt64(outBuf, 0);
        return true;
    }

    public void Close()
    {
        lock (_lock)
            CloseCore();
    }

    private void CloseCore()
    {
        _handle?.Dispose();
        _handle = null;
        _prevEnergyCounter = null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            CloseCore();
        }
    }
}
