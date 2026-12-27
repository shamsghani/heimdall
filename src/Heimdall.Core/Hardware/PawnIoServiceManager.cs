using System.Diagnostics;
using Microsoft.Win32;

namespace Heimdall.Core.Hardware;

public sealed record PawnIoDriverStatus(
    bool IsInstalled,
    string? InstalledVersion,
    bool ServiceExists,
    bool IsRunning,
    bool IsDemandStart,
    string StatusSummary);

/// <summary>
/// Manages the optional signed PawnIO kernel service strictly in Manual (DEMAND_START) mode
/// so it never loads at Windows boot unless the user opts in inside Heimdall.
/// </summary>
public static class PawnIoServiceManager
{
    public const string ServiceName = "PawnIO";
    public const string OfficialReleaseUrl = "https://github.com/namazso/PawnIO.Setup/releases/latest";

    public static PawnIoDriverStatus QueryStatus()
    {
        string? regVersion = GetInstalledVersionFromRegistry();
        var (qCode, qOut) = RunSc("query " + ServiceName);
        if (qCode == 1060 || qOut.Contains("1060", StringComparison.Ordinal))
        {
            return ParseScQueryAndQc(qOut, string.Empty, regVersion);
        }

        var (_, qcOut) = RunSc("qc " + ServiceName);
        return ParseScQueryAndQc(qOut, qcOut, regVersion);
    }

    public static PawnIoDriverStatus ParseScQueryAndQc(string queryOut, string qcOut, string? regVersion)
    {
        bool serviceMissing = string.IsNullOrWhiteSpace(queryOut) ||
                              queryOut.Contains("1060", StringComparison.Ordinal) ||
                              queryOut.Contains("does not exist", StringComparison.OrdinalIgnoreCase);

        bool serviceExists = !serviceMissing;
        bool isRunning = serviceExists && queryOut.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
        bool isDemand = serviceExists && qcOut.Contains("DEMAND_START", StringComparison.OrdinalIgnoreCase);
        bool isInstalled = serviceExists || !string.IsNullOrWhiteSpace(regVersion);

        string summary;
        if (!isInstalled)
            summary = "NOT INSTALLED (optional — run scripts\\install-pawnio.ps1)";
        else if (!serviceExists)
            summary = $"Registry v{regVersion ?? "?"} present, service missing";
        else if (isRunning)
            summary = isDemand ? "RUNNING (DEMAND_START)" : "RUNNING (auto-start — switch to demand recommended)";
        else
            summary = isDemand ? "STOPPED (DEMAND_START — unloaded)" : "STOPPED (check start type)";

        return new PawnIoDriverStatus(isInstalled, regVersion, serviceExists, isRunning, isDemand, summary);
    }

    public static bool EnsureDemandStartAndStart(out string message)
    {
        var (cfgCode, cfgOut) = RunSc($"config {ServiceName} start= demand");
        if (cfgCode != 0 && cfgCode != 1060)
        {
            message = $"sc config {ServiceName} start= demand failed ({cfgCode}): {cfgOut}";
            return false;
        }

        var (startCode, startOut) = RunSc($"start {ServiceName}");
        // 1056 = ERROR_SERVICE_ALREADY_RUNNING
        if (startCode == 0 || startCode == 1056 || startOut.Contains("1056", StringComparison.Ordinal))
        {
            message = startCode == 0 ? "PawnIO service started (DEMAND_START)." : "PawnIO service already running (DEMAND_START).";
            return true;
        }

        message = $"sc start {ServiceName} failed ({startCode}): {startOut}";
        return false;
    }

    public static bool StopAndEnsureDemandStart(out string message)
    {
        var (stopCode, stopOut) = RunSc($"stop {ServiceName}");
        bool stoppedOk = stopCode == 0 || stopCode == 1062 || stopCode == 1060 ||
                         stopOut.Contains("1062", StringComparison.Ordinal) ||
                         stopOut.Contains("1060", StringComparison.Ordinal);

        var (cfgCode, cfgOut) = RunSc($"config {ServiceName} start= demand");
        bool cfgOk = cfgCode == 0 || cfgCode == 1060;

        if (stoppedOk && cfgOk)
        {
            message = "PawnIO service stopped and locked to Manual (DEMAND_START).";
            return true;
        }

        message = $"PawnIO stop/config warning: stop({stopCode})={stopOut} | config({cfgCode})={cfgOut}";
        return false;
    }

    public static bool OpenOfficialReleasePage(out string? error)
    {
        error = null;
        try
        {
            Process.Start(new ProcessStartInfo(OfficialReleaseUrl) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string? GetInstalledVersionFromRegistry()
    {
        const string keyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";
        try
        {
            using RegistryKey? k = Registry.LocalMachine.OpenSubKey(keyPath);
            if (k?.GetValue("DisplayVersion") is string v && !string.IsNullOrWhiteSpace(v))
                return v.Trim();
        }
        catch { /* ignore */ }

        try
        {
            using RegistryKey root64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? k64 = root64.OpenSubKey(keyPath);
            if (k64?.GetValue("DisplayVersion") is string v64 && !string.IsNullOrWhiteSpace(v64))
                return v64.Trim();
        }
        catch { /* ignore */ }

        return null;
    }

    private static (int ExitCode, string Output) RunSc(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("sc.exe", args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using Process? p = Process.Start(psi);
            if (p == null) return (-1, "Failed to start sc.exe");
            string stdout = p.StandardOutput.ReadToEnd();
            string stderr = p.StandardError.ReadToEnd();
            p.WaitForExit(5000);
            string combined = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}";
            return (p.ExitCode, combined.Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
