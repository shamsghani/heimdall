using System.Runtime.InteropServices;
using Heimdall.Core.Models;

namespace Heimdall.Core.Hardware;

public sealed record WindowsPowerModeState(
    bool IsAvailable,
    WindowsPowerModePreset? CurrentMode,
    Guid RawGuid,
    string DisplayName,
    string? Error = null);

public sealed record WindowsPowerModeResult(
    bool Success,
    bool Verified,
    WindowsPowerModePreset RequestedMode,
    WindowsPowerModePreset? ReadbackMode,
    string Message);

/// <summary>
/// Read/write Windows 10/11 overlay power mode controller via powrprof.dll
/// (Best Power Efficiency / Balanced / Best Performance).
/// </summary>
public static class WindowsPowerModeController
{
    public static readonly Guid BestPowerEfficiencyGuid = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    public static readonly Guid BalancedGuid = Guid.Empty;
    public static readonly Guid BalancedAliasGuid = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid BestPerformanceGuid = new("ded574b5-45a0-4f42-8737-46345c09c238");

    [DllImport("powrprof.dll", EntryPoint = "PowerGetActualOverlayScheme")]
    private static extern uint PowerGetActualOverlayScheme(out Guid actualOverlayGuid);

    [DllImport("powrprof.dll", EntryPoint = "PowerGetEffectiveOverlayScheme")]
    private static extern uint PowerGetEffectiveOverlayScheme(out Guid effectiveOverlayGuid);

    [DllImport("powrprof.dll", EntryPoint = "PowerSetActiveOverlayScheme")]
    private static extern uint PowerSetActiveOverlayScheme(ref Guid overlaySchemeGuid);

    public static Guid PresetToGuid(WindowsPowerModePreset preset) => preset switch
    {
        WindowsPowerModePreset.BestPowerEfficiency => BestPowerEfficiencyGuid,
        WindowsPowerModePreset.Balanced => BalancedGuid,
        WindowsPowerModePreset.BestPerformance => BestPerformanceGuid,
        _ => BalancedGuid
    };

    public static WindowsPowerModePreset? TryMapGuidToPreset(Guid guid)
    {
        if (guid == BestPowerEfficiencyGuid) return WindowsPowerModePreset.BestPowerEfficiency;
        if (guid == BalancedGuid || guid == BalancedAliasGuid) return WindowsPowerModePreset.Balanced;
        if (guid == BestPerformanceGuid) return WindowsPowerModePreset.BestPerformance;
        return null;
    }

    public static string FormatPresetName(WindowsPowerModePreset preset) => preset switch
    {
        WindowsPowerModePreset.BestPowerEfficiency => "Best Power Efficiency",
        WindowsPowerModePreset.Balanced => "Balanced",
        WindowsPowerModePreset.BestPerformance => "Best Performance",
        _ => preset.ToString()
    };

    public static WindowsPowerModeState ReadState()
    {
        try
        {
            uint rc = PowerGetEffectiveOverlayScheme(out Guid guid);
            if (rc != 0)
                rc = PowerGetActualOverlayScheme(out guid);

            if (rc != 0)
                return new WindowsPowerModeState(false, null, Guid.Empty, "Unavailable", $"powrprof returned error {rc}");

            WindowsPowerModePreset? mapped = TryMapGuidToPreset(guid);
            string label = mapped.HasValue ? FormatPresetName(mapped.Value) : $"Custom ({guid:D})";
            return new WindowsPowerModeState(true, mapped, guid, label);
        }
        catch (Exception ex)
        {
            return new WindowsPowerModeState(false, null, Guid.Empty, "Unavailable", ex.Message);
        }
    }

    public static WindowsPowerModeResult SetPowerMode(WindowsPowerModePreset mode)
    {
        try
        {
            Guid target = PresetToGuid(mode);
            uint rc = PowerSetActiveOverlayScheme(ref target);
            if (rc != 0)
            {
                WindowsPowerModeState cur = ReadState();
                return new WindowsPowerModeResult(false, false, mode, cur.CurrentMode,
                    $"PowerSetActiveOverlayScheme failed (code {rc}).");
            }

            WindowsPowerModeState after = ReadState();
            bool verified = after.IsAvailable && after.CurrentMode == mode;
            string label = FormatPresetName(mode);
            string msg = verified
                ? $"Windows power mode set to {label} (verified)."
                : $"Windows power mode requested {label}, read back {after.DisplayName}.";
            return new WindowsPowerModeResult(true, verified, mode, after.CurrentMode, msg);
        }
        catch (Exception ex)
        {
            return new WindowsPowerModeResult(false, false, mode, null, $"Windows power mode error: {ex.Message}");
        }
    }
}
