using System.Diagnostics;
using System.Management;
using Heimdall.Core.Models;

namespace Heimdall.Core.Hardware;

public sealed record GpuWakeProcess(int Pid, string Name, long UsedGpuMemoryMb);

public sealed record GpuRoutingSnapshot(
    string ModeLabel,
    bool HasIntelIgpu,
    bool HasNvidiaDgpu,
    bool DgpuAsleep,
    double? DgpuPowerWatts,
    IReadOnlyList<GpuWakeProcess> ActiveProcesses,
    string StatusSummary,
    string MuxSafetyNote);

/// <summary>
/// Strictly read-only GPU routing and wake-process inspector.
/// Never writes unverified BIOS MUX setters (SetPEG2orSG2) or disables devices via pnputil.
/// </summary>
public static class GpuRoutingInspector
{
    public const string DefaultMuxSafetyNote =
        "Hardware BIOS MUX (SetPEG2orSG2) is unverified on BIOS FF2 and locked read-only. " +
        "Use Windows Graphics Settings below to assign apps to Intel UHD iGPU.";

    public static GpuRoutingSnapshot Inspect(NvmlReader? nvml, EcTelemetry? ec, GpuTelemetry? gpu)
    {
        bool hasIntel = false;
        bool hasNvidia = false;
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, Status FROM Win32_VideoController");
            using ManagementObjectCollection results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    string name = obj["Name"]?.ToString() ?? string.Empty;
                    string status = obj["Status"]?.ToString() ?? string.Empty;
                    if (!status.Equals("OK", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.Contains("Intel", StringComparison.OrdinalIgnoreCase)) hasIntel = true;
                    if (name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) hasNvidia = true;
                }
            }
        }
        catch { /* fallback below */ }

        if (!hasNvidia && gpu?.IsAvailable == true) hasNvidia = true;

        string modeLabel = (hasIntel, hasNvidia) switch
        {
            (true, true) => "MSHybrid (Optimus)",
            (false, true) => "dGPU-Only (MUX)",
            (true, false) => "iGPU-Only",
            _ => "Unknown"
        };

        bool asleep = ec?.GpuTempSleeping == true;
        double? powerW = asleep ? 0.0 : gpu?.PowerWatts;

        var wakeProcs = new List<GpuWakeProcess>();
        if (!asleep && nvml != null)
        {
            Dictionary<int, long> pidMem = nvml.GetRunningProcessPids();
            foreach (var (pid, usedMb) in pidMem.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Take(12))
            {
                string procName = ResolveProcessName(pid);
                wakeProcs.Add(new GpuWakeProcess(pid, procName, usedMb));
            }
        }

        string statusSummary = asleep
            ? "dGPU asleep (D3cold — Intel UHD driving display)."
            : (wakeProcs.Count > 0
                ? $"{wakeProcs.Count} process(es) active on RTX dGPU ({powerW?.ToString("F1") ?? "--"} W)."
                : $"dGPU awake ({powerW?.ToString("F1") ?? "--"} W); no NVML client PIDs reported.");

        return new GpuRoutingSnapshot(
            modeLabel,
            hasIntel,
            hasNvidia,
            asleep,
            powerW,
            wakeProcs,
            statusSummary,
            DefaultMuxSafetyNote);
    }

    public static bool OpenWindowsGraphicsSettings(out string? error)
    {
        error = null;
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:display-advancedgraphics") { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string ResolveProcessName(int pid)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            return string.IsNullOrWhiteSpace(p.ProcessName) ? $"PID {pid}" : p.ProcessName;
        }
        catch
        {
            return $"PID {pid}";
        }
    }
}
