using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Text.RegularExpressions;

namespace Heimdall.Core.Hardware;

public sealed record BrightnessState(
    bool IsAvailable,
    int? CurrentPercent,
    string? Error = null);

public sealed record BrightnessActionResult(
    bool Success,
    bool Verified,
    int RequestedPercent,
    int? ReadbackPercent,
    string Message);

public sealed record DisplaySleepState(
    bool IsAvailable,
    int? AcSeconds,
    int? DcSeconds,
    string? Error = null);

public sealed record DisplaySleepActionResult(
    bool Success,
    bool Verified,
    int RequestedDcSeconds,
    int? ReadbackDcSeconds,
    string Message);

/// <summary>
/// Controls built-in laptop panel brightness (root\wmi WmiMonitorBrightness)
/// and active-scheme display sleep timeout on battery (powercfg VIDEOIDLE).
/// </summary>
public static class DisplayBrightnessController
{
    private static readonly Regex AcIndexRegex = new(
        @"Current AC Power Setting Index:\s*0x([0-9a-fA-F]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex DcIndexRegex = new(
        @"Current DC Power Setting Index:\s*0x([0-9a-fA-F]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static BrightnessState ReadBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            using ManagementObjectCollection results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    if (obj["CurrentBrightness"] != null)
                    {
                        int pct = Math.Clamp(Convert.ToInt32(obj["CurrentBrightness"], CultureInfo.InvariantCulture), 0, 100);
                        return new BrightnessState(true, pct);
                    }
                }
            }
            return new BrightnessState(false, null, "No WmiMonitorBrightness instance found (external display only?).");
        }
        catch (Exception ex)
        {
            return new BrightnessState(false, null, ex.Message);
        }
    }

    public static BrightnessActionResult SetBrightness(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        try
        {
            bool invoked = false;
            using (var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM WmiMonitorBrightnessMethods"))
            using (ManagementObjectCollection results = searcher.Get())
            {
                foreach (ManagementObject mObj in results)
                {
                    using (mObj)
                    {
                        mObj.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)clamped });
                        invoked = true;
                        break;
                    }
                }
            }

            if (!invoked)
                return new BrightnessActionResult(false, false, clamped, null, "WmiMonitorBrightnessMethods unavailable.");

            BrightnessState after = ReadBrightness();
            bool verified = after.IsAvailable && after.CurrentPercent.HasValue && Math.Abs(after.CurrentPercent.Value - clamped) <= 1;
            string msg = verified
                ? $"Brightness set to {after.CurrentPercent}% (verified)."
                : $"Brightness requested {clamped}%, read back {after.CurrentPercent?.ToString() ?? "--"}%.";
            return new BrightnessActionResult(true, verified, clamped, after.CurrentPercent, msg);
        }
        catch (Exception ex)
        {
            return new BrightnessActionResult(false, false, clamped, null, $"Brightness set error: {ex.Message}");
        }
    }

    public static (int? AcSeconds, int? DcSeconds) ParseVideoIdleSeconds(string powercfgOutput)
    {
        if (string.IsNullOrWhiteSpace(powercfgOutput))
            return (null, null);

        int? ac = null;
        int? dc = null;

        Match acMatch = AcIndexRegex.Match(powercfgOutput);
        if (acMatch.Success && uint.TryParse(acMatch.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint acRaw))
            ac = (int)Math.Min(acRaw, int.MaxValue);

        Match dcMatch = DcIndexRegex.Match(powercfgOutput);
        if (dcMatch.Success && uint.TryParse(dcMatch.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint dcRaw))
            dc = (int)Math.Min(dcRaw, int.MaxValue);

        return (ac, dc);
    }

    public static DisplaySleepState ReadDisplaySleepTimeouts()
    {
        try
        {
            var (rc, stdout, stderr) = RunPowercfg("/q SCHEME_CURRENT SUB_VIDEO VIDEOIDLE");
            if (rc != 0)
                return new DisplaySleepState(false, null, null, string.IsNullOrWhiteSpace(stderr) ? $"powercfg exit {rc}" : stderr.Trim());

            var (ac, dc) = ParseVideoIdleSeconds(stdout);
            if (!ac.HasValue && !dc.HasValue)
                return new DisplaySleepState(false, null, null, "Could not parse VIDEOIDLE from powercfg output.");

            return new DisplaySleepState(true, ac, dc);
        }
        catch (Exception ex)
        {
            return new DisplaySleepState(false, null, null, ex.Message);
        }
    }

    public static DisplaySleepActionResult SetBatteryDisplaySleepSeconds(int seconds)
    {
        int clamped = Math.Clamp(seconds, 60, 3600);
        try
        {
            var (rc1, _, err1) = RunPowercfg($"/setdcvalueindex SCHEME_CURRENT SUB_VIDEO VIDEOIDLE {clamped}");
            if (rc1 != 0)
                return new DisplaySleepActionResult(false, false, clamped, null, $"powercfg setdcvalueindex failed ({rc1}): {err1.Trim()}");

            var (rc2, _, err2) = RunPowercfg("/setactive SCHEME_CURRENT");
            if (rc2 != 0)
                return new DisplaySleepActionResult(false, false, clamped, null, $"powercfg setactive failed ({rc2}): {err2.Trim()}");

            DisplaySleepState after = ReadDisplaySleepTimeouts();
            bool verified = after.IsAvailable && after.DcSeconds == clamped;
            string msg = verified
                ? $"Battery display sleep set to {clamped / 60} min ({clamped}s, verified)."
                : $"Battery display sleep requested {clamped}s, read back {after.DcSeconds?.ToString() ?? "--"}s.";
            return new DisplaySleepActionResult(true, verified, clamped, after.DcSeconds, msg);
        }
        catch (Exception ex)
        {
            return new DisplaySleepActionResult(false, false, clamped, null, $"Display sleep error: {ex.Message}");
        }
    }

    private static (int ExitCode, string StdOut, string StdErr) RunPowercfg(string arguments)
    {
        var psi = new ProcessStartInfo("powercfg.exe", arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using Process? proc = Process.Start(psi);
        if (proc == null)
            return (-1, string.Empty, "Failed to start powercfg.exe");
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(5000);
        return (proc.ExitCode, stdout, stderr);
    }
}
