using Heimdall.Core.Hardware;
using Heimdall.Core.Models;

namespace Heimdall.Core.Services;

/// <summary>
/// Merges native extended sensors (NVAPI GPU Hotspot/MemJunc, opt-in PawnIO Intel CPU MSRs)
/// with optional HWiNFO64 Shared Memory telemetry using strict native-first priority.
/// </summary>
public static class ExtendedTelemetryMerger
{
    public static HwinfoTelemetry Merge(
        NvApiThermalSnapshot? nvapi,
        PawnIoCpuSnapshot? pawnio,
        HwinfoTelemetry? hwinfo)
    {
        bool hasNvApi = nvapi is { IsAvailable: true } &&
                        (nvapi.HotspotTempC.HasValue || nvapi.MemoryJunctionTempC.HasValue);
        bool hasPawnIo = pawnio is { IsAvailable: true } &&
                         (pawnio.CpuPackageTempC.HasValue || pawnio.CoreMaxTempC.HasValue || pawnio.CpuPackagePowerW.HasValue);
        bool hasHwinfo = hwinfo is { IsAvailable: true };

        bool? coreThrot = pawnio?.CoreThermalThrottling ?? hwinfo?.CoreThermalThrottling;
        bool? pkgThrot = pawnio?.PackageThermalThrottling ?? hwinfo?.PackageThermalThrottling;
        bool? prochot = pawnio?.ProchotActive ?? hwinfo?.ProchotActive;
        bool? pwrLim = pawnio?.PowerLimitExceeded ?? hwinfo?.PowerLimitExceeded;

        var flags = new List<string>(4);
        if (coreThrot == true) flags.Add("CoreThermThrot");
        if (pkgThrot == true) flags.Add("PkgThermThrot");
        if (prochot == true) flags.Add("PROCHOT");
        if (pwrLim == true) flags.Add("PwrLimExceeded");

        string sourceSummary = (hasNvApi, hasPawnIo, hasHwinfo) switch
        {
            (true, true, _) => "Native (NVAPI + PawnIO)",
            (true, false, true) => "Native (NVAPI) + HWiNFO",
            (true, false, false) => "Native (NVAPI)",
            (false, true, true) => "Native (PawnIO) + HWiNFO",
            (false, true, false) => "Native (PawnIO)",
            (false, false, true) => "HWiNFO SHM",
            _ => "None"
        };

        bool isAvailable = hasNvApi || hasPawnIo || hasHwinfo;
        string? err = isAvailable ? null : (hwinfo?.Error ?? nvapi?.Error ?? pawnio?.Error);

        return new HwinfoTelemetry
        {
            IsAvailable = isAvailable,
            Error = err,
            CpuPackageTempC = pawnio?.CpuPackageTempC ?? hwinfo?.CpuPackageTempC,
            CoreMaxTempC = pawnio?.CoreMaxTempC ?? hwinfo?.CoreMaxTempC,
            CpuPackagePowerW = pawnio?.CpuPackagePowerW ?? hwinfo?.CpuPackagePowerW,
            GpuHotspotTempC = nvapi?.HotspotTempC ?? hwinfo?.GpuHotspotTempC,
            GpuMemoryJunctionTempC = nvapi?.MemoryJunctionTempC ?? hwinfo?.GpuMemoryJunctionTempC,
            BatteryChargeRateW = hwinfo?.BatteryChargeRateW,
            CoreThermalThrottling = coreThrot,
            PackageThermalThrottling = pkgThrot,
            ProchotActive = prochot,
            PowerLimitExceeded = pwrLim,
            ThrottleSummary = flags.Count > 0 ? string.Join("|", flags) : "None",
            SourceSummary = sourceSummary,
            AuxTempsC = hwinfo?.AuxTempsC ?? new Dictionary<string, double>(),
            AuxTempsSummary = hwinfo?.AuxTempsSummary ?? string.Empty
        };
    }
}
