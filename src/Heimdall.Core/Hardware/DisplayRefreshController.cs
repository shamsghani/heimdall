using System.Runtime.InteropServices;

namespace Heimdall.Core.Hardware;

public sealed record DisplayRefreshState(
    bool IsAvailable,
    int Width,
    int Height,
    int BitsPerPel,
    int CurrentHz,
    IReadOnlyList<int> SupportedRatesHz,
    string? Error = null);

public sealed record DisplayActionResult(
    bool Success,
    bool Verified,
    int RequestedHz,
    int? ReadbackHz,
    string Message);

/// <summary>
/// Read/write display refresh rate controller using user-mode Win32 EnumDisplaySettingsEx /
/// ChangeDisplaySettingsEx (no kernel driver, no restart required).
/// </summary>
public static class DisplayRefreshController
{
    private const int EnumCurrentSettings = -1;
    private const uint DmDisplayFrequency = 0x00400000;
    private const uint CdsUpdateRegistry = 0x00000001;
    private const int DispChangeSuccessful = 0;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsEx(string? lpszDeviceName, int iModeNum, ref DevMode lpDevMode, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string? lpszDeviceName, ref DevMode lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    public static DisplayRefreshState ReadState()
    {
        try
        {
            var cur = new DevMode { dmSize = (ushort)Marshal.SizeOf<DevMode>() };
            if (!EnumDisplaySettingsEx(null, EnumCurrentSettings, ref cur, 0))
            {
                return new DisplayRefreshState(false, 0, 0, 0, 0, [], "EnumDisplaySettingsEx failed for current display mode.");
            }

            var rates = new SortedSet<int>();
            var probe = new DevMode { dmSize = (ushort)Marshal.SizeOf<DevMode>() };
            for (int i = 0; EnumDisplaySettingsEx(null, i, ref probe, 0); i++)
            {
                if (probe.dmPelsWidth == cur.dmPelsWidth &&
                    probe.dmPelsHeight == cur.dmPelsHeight &&
                    probe.dmBitsPerPel == cur.dmBitsPerPel &&
                    probe.dmDisplayFrequency is >= 24 and <= 480)
                {
                    rates.Add((int)probe.dmDisplayFrequency);
                }
            }

            if (cur.dmDisplayFrequency is >= 24 and <= 480)
                rates.Add((int)cur.dmDisplayFrequency);

            return new DisplayRefreshState(
                true,
                (int)cur.dmPelsWidth,
                (int)cur.dmPelsHeight,
                (int)cur.dmBitsPerPel,
                (int)cur.dmDisplayFrequency,
                rates.ToList());
        }
        catch (Exception ex)
        {
            return new DisplayRefreshState(false, 0, 0, 0, 0, [], ex.Message);
        }
    }

    public static DisplayActionResult SetRefreshRate(int targetHz)
    {
        DisplayRefreshState cur = ReadState();
        if (!cur.IsAvailable)
            return new DisplayActionResult(false, false, targetHz, null, $"Display query failed: {cur.Error}");

        if (!cur.SupportedRatesHz.Contains(targetHz))
        {
            return new DisplayActionResult(
                false, false, targetHz, cur.CurrentHz,
                $"Refresh rate {targetHz} Hz not supported at {cur.Width}×{cur.Height} (available: {string.Join("/", cur.SupportedRatesHz)} Hz).");
        }

        if (cur.CurrentHz == targetHz)
            return new DisplayActionResult(true, true, targetHz, cur.CurrentHz, $"Display already at {targetHz} Hz.");

        try
        {
            var dm = new DevMode { dmSize = (ushort)Marshal.SizeOf<DevMode>() };
            if (!EnumDisplaySettingsEx(null, EnumCurrentSettings, ref dm, 0))
                return new DisplayActionResult(false, false, targetHz, cur.CurrentHz, "Could not read current DEVMODE before applying refresh rate.");

            dm.dmDisplayFrequency = (uint)targetHz;
            dm.dmFields = DmDisplayFrequency;
            int rc = ChangeDisplaySettingsEx(null, ref dm, IntPtr.Zero, CdsUpdateRegistry, IntPtr.Zero);
            if (rc != DispChangeSuccessful)
                return new DisplayActionResult(false, false, targetHz, cur.CurrentHz, $"ChangeDisplaySettingsEx failed (code {rc}).");

            DisplayRefreshState after = ReadState();
            bool verified = after.IsAvailable && after.CurrentHz == targetHz;
            string msg = verified
                ? $"Display refresh rate set to {targetHz} Hz (verified)."
                : $"Display refresh rate requested {targetHz} Hz, read back {after.CurrentHz} Hz.";
            return new DisplayActionResult(true, verified, targetHz, after.IsAvailable ? after.CurrentHz : null, msg);
        }
        catch (Exception ex)
        {
            return new DisplayActionResult(false, false, targetHz, cur.CurrentHz, $"Refresh rate change error: {ex.Message}");
        }
    }
}
