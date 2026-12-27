using System.Reflection;
using System.Windows.Input;
using Heimdall.Core.Models;
using Heimdall.Core.Services;

namespace Heimdall.App.ViewModels;

/// <summary>
/// Pure view-state model for Page 06 (Settings).
/// Houses alert audio gating, startup/autostart/tray controls, hardware gate &amp; sensor status,
/// and hotkey/state paths without any direct hardware writes.
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly Action<Func<AlertAudioSettings, AlertAudioSettings>> _onUpdateAlertAudio;
    private readonly Action<string> _onTestSound;
    private readonly Action _onEnableAutostart;
    private readonly Action _onDisableAutostart;
    private readonly Action<bool> _onSetStartMinimized;
    private readonly Action<bool> _onSetAutoArmOnLaunch;
    private readonly Action _onResetBootLoopBreaker;
    private readonly Action _onAcceptBiosRisk;
    private readonly Action _onOpenStateFolder;
    private readonly Action _onOpenHotkeyConfigPage;
    private bool _suppressCallbacks;

    // 06.1 Alerts & Audio
    private bool _cutoffAlarmSoundEnabled = true;
    private bool _governorClampSoundEnabled = true;
    private bool _sensorFaultSoundEnabled = true;
    private bool _hardwareVerificationSoundEnabled = true;
    private bool _taskbarFlashOnCutoff = true;
    private bool _trayNotificationsEnabled = true;

    // 06.2 Startup, Autostart & Tray
    private bool _isAdmin;
    private bool _isHardwareVerified = true;
    private bool _isInstallPathSecure;
    private string _installPathBadgeText = "PORTABLE / LOCKED";
    private string _installSecurityMessage = "Checking install path ACL...";
    private bool _autostartTaskInstalled;
    private string _autostartStatusText = "Checking Task Scheduler...";
    private bool _startMinimizedChecked = true;
    private bool _autoArmOnLaunchChecked;
    private bool _bootLoopBreakerTripped;
    private string _autoArmStatusText = "Auto-arm OFF (manual arm required each launch).";
    private string _bootRecoveryStatusText = "Pending startup check...";
    private int _trayBehaviorIndex;

    // 06.3 Hardware Gate & Telemetry Sources
    private string _dmiIdentityText = "DMI pending...";
    private string _hardwareGateBadgeText = "PENDING";
    private string _hardwareGateStatusText = "Evaluating DMI/BIOS allowlist...";
    private bool _hardwareGateOk = true;
    private bool _requiresBiosAcceptance;
    private string _acceptBiosButtonText = "Accept BIOS Risk";
    private string _hwinfoStatusText = "HWiNFO64 SHM: checking...";
    private bool _hwinfoAvailable;

    // 06.4 Hotkeys & State
    private string _hotkeyStatusLabel = "Ctrl+Shift+M (Registered)";
    private bool _hotkeyRegistered = true;
    private string _settingsPathText = AppSettingsStore.DefaultPath;
    private string _appVersionText;

    public bool CutoffAlarmSoundEnabled
    {
        get => _cutoffAlarmSoundEnabled;
        set
        {
            if (SetProperty(ref _cutoffAlarmSoundEnabled, value))
            {
                OnPropertyChanged(nameof(HasAnyMutedAudio));
                OnPropertyChanged(nameof(CutoffMutedWarningVisible));
                if (!_suppressCallbacks)
                    _onUpdateAlertAudio(a => a with { CutoffAlarmSoundEnabled = value });
            }
        }
    }

    public bool GovernorClampSoundEnabled
    {
        get => _governorClampSoundEnabled;
        set
        {
            if (SetProperty(ref _governorClampSoundEnabled, value))
            {
                OnPropertyChanged(nameof(HasAnyMutedAudio));
                if (!_suppressCallbacks)
                    _onUpdateAlertAudio(a => a with { GovernorClampSoundEnabled = value });
            }
        }
    }

    public bool SensorFaultSoundEnabled
    {
        get => _sensorFaultSoundEnabled;
        set
        {
            if (SetProperty(ref _sensorFaultSoundEnabled, value))
            {
                OnPropertyChanged(nameof(HasAnyMutedAudio));
                if (!_suppressCallbacks)
                    _onUpdateAlertAudio(a => a with { SensorFaultSoundEnabled = value });
            }
        }
    }

    public bool HardwareVerificationSoundEnabled
    {
        get => _hardwareVerificationSoundEnabled;
        set
        {
            if (SetProperty(ref _hardwareVerificationSoundEnabled, value))
            {
                OnPropertyChanged(nameof(HasAnyMutedAudio));
                if (!_suppressCallbacks)
                    _onUpdateAlertAudio(a => a with { HardwareVerificationSoundEnabled = value });
            }
        }
    }

    public bool TaskbarFlashOnCutoff
    {
        get => _taskbarFlashOnCutoff;
        set
        {
            if (SetProperty(ref _taskbarFlashOnCutoff, value) && !_suppressCallbacks)
                _onUpdateAlertAudio(a => a with { TaskbarFlashOnCutoff = value });
        }
    }

    public bool TrayNotificationsEnabled
    {
        get => _trayNotificationsEnabled;
        set
        {
            if (SetProperty(ref _trayNotificationsEnabled, value) && !_suppressCallbacks)
                _onUpdateAlertAudio(a => a with { TrayNotificationsEnabled = value });
        }
    }

    public bool HasAnyMutedAudio =>
        !CutoffAlarmSoundEnabled ||
        !GovernorClampSoundEnabled ||
        !SensorFaultSoundEnabled ||
        !HardwareVerificationSoundEnabled;

    public bool CutoffMutedWarningVisible => !CutoffAlarmSoundEnabled;

    public bool IsAdmin
    {
        get => _isAdmin;
        set
        {
            if (SetProperty(ref _isAdmin, value))
            {
                OnPropertyChanged(nameof(CanWriteHardware));
                OnPropertyChanged(nameof(CanEnableAutostart));
                OnPropertyChanged(nameof(CanDisableAutostart));
                OnPropertyChanged(nameof(CanAcceptBiosRisk));
            }
        }
    }

    public bool IsHardwareVerified
    {
        get => _isHardwareVerified;
        set
        {
            if (SetProperty(ref _isHardwareVerified, value))
            {
                OnPropertyChanged(nameof(CanWriteHardware));
                OnPropertyChanged(nameof(CanEnableAutostart));
            }
        }
    }

    public bool CanWriteHardware => IsAdmin && IsHardwareVerified;
    public bool IsInstallPathSecure { get => _isInstallPathSecure; set { if (SetProperty(ref _isInstallPathSecure, value)) OnPropertyChanged(nameof(CanEnableAutostart)); } }
    public bool CanEnableAutostart => IsAdmin && IsHardwareVerified && IsInstallPathSecure;
    public bool CanDisableAutostart => IsAdmin;
    public string InstallPathBadgeText { get => _installPathBadgeText; set => SetProperty(ref _installPathBadgeText, value); }
    public string InstallSecurityMessage { get => _installSecurityMessage; set => SetProperty(ref _installSecurityMessage, value); }
    public bool AutostartTaskInstalled { get => _autostartTaskInstalled; set => SetProperty(ref _autostartTaskInstalled, value); }
    public string AutostartStatusText { get => _autostartStatusText; set => SetProperty(ref _autostartStatusText, value); }

    public bool StartMinimizedChecked
    {
        get => _startMinimizedChecked;
        set
        {
            if (SetProperty(ref _startMinimizedChecked, value) && !_suppressCallbacks)
                _onSetStartMinimized(value);
        }
    }

    public bool AutoArmOnLaunchChecked
    {
        get => _autoArmOnLaunchChecked;
        set
        {
            if (SetProperty(ref _autoArmOnLaunchChecked, value) && !_suppressCallbacks)
                _onSetAutoArmOnLaunch(value);
        }
    }

    public bool BootLoopBreakerTripped { get => _bootLoopBreakerTripped; set => SetProperty(ref _bootLoopBreakerTripped, value); }
    public string AutoArmStatusText { get => _autoArmStatusText; set => SetProperty(ref _autoArmStatusText, value); }
    public string BootRecoveryStatusText { get => _bootRecoveryStatusText; set => SetProperty(ref _bootRecoveryStatusText, value); }

    public int TrayBehaviorIndex
    {
        get => _trayBehaviorIndex;
        set
        {
            int clamped = Math.Clamp(value, 0, 1);
            if (SetProperty(ref _trayBehaviorIndex, clamped) && !_suppressCallbacks)
                _onUpdateAlertAudio(a => a with { TrayBehaviorIndex = clamped });
        }
    }

    public string DmiIdentityText { get => _dmiIdentityText; set => SetProperty(ref _dmiIdentityText, value); }
    public string HardwareGateBadgeText { get => _hardwareGateBadgeText; set => SetProperty(ref _hardwareGateBadgeText, value); }
    public string HardwareGateStatusText { get => _hardwareGateStatusText; set => SetProperty(ref _hardwareGateStatusText, value); }
    public bool HardwareGateOk { get => _hardwareGateOk; set => SetProperty(ref _hardwareGateOk, value); }
    public bool RequiresBiosAcceptance { get => _requiresBiosAcceptance; set { if (SetProperty(ref _requiresBiosAcceptance, value)) OnPropertyChanged(nameof(CanAcceptBiosRisk)); } }
    public bool CanAcceptBiosRisk => IsAdmin && RequiresBiosAcceptance;
    public string AcceptBiosButtonText { get => _acceptBiosButtonText; set => SetProperty(ref _acceptBiosButtonText, value); }
    public string HwinfoStatusText { get => _hwinfoStatusText; set => SetProperty(ref _hwinfoStatusText, value); }
    public bool HwinfoAvailable { get => _hwinfoAvailable; set => SetProperty(ref _hwinfoAvailable, value); }

    public string HotkeyStatusLabel { get => _hotkeyStatusLabel; set => SetProperty(ref _hotkeyStatusLabel, value); }
    public bool HotkeyRegistered { get => _hotkeyRegistered; set => SetProperty(ref _hotkeyRegistered, value); }
    public string SettingsPathText { get => _settingsPathText; set => SetProperty(ref _settingsPathText, value); }
    public string AppVersionText { get => _appVersionText; set => SetProperty(ref _appVersionText, value); }

    public ICommand TestCutoffSoundCommand { get; }
    public ICommand TestAlertSoundCommand { get; }
    public ICommand EnableAutostartCommand { get; }
    public ICommand DisableAutostartCommand { get; }
    public ICommand ResetBootLoopBreakerCommand { get; }
    public ICommand AcceptBiosRiskCommand { get; }
    public ICommand OpenStateFolderCommand { get; }
    public ICommand OpenHotkeyConfigCommand { get; }

    public SettingsViewModel(
        Action<Func<AlertAudioSettings, AlertAudioSettings>> onUpdateAlertAudio,
        Action<string> onTestSound,
        Action onEnableAutostart,
        Action onDisableAutostart,
        Action<bool> onSetStartMinimized,
        Action<bool> onSetAutoArmOnLaunch,
        Action onResetBootLoopBreaker,
        Action onAcceptBiosRisk,
        Action onOpenStateFolder,
        Action onOpenHotkeyConfigPage)
    {
        _onUpdateAlertAudio = onUpdateAlertAudio;
        _onTestSound = onTestSound;
        _onEnableAutostart = onEnableAutostart;
        _onDisableAutostart = onDisableAutostart;
        _onSetStartMinimized = onSetStartMinimized;
        _onSetAutoArmOnLaunch = onSetAutoArmOnLaunch;
        _onResetBootLoopBreaker = onResetBootLoopBreaker;
        _onAcceptBiosRisk = onAcceptBiosRisk;
        _onOpenStateFolder = onOpenStateFolder;
        _onOpenHotkeyConfigPage = onOpenHotkeyConfigPage;

        Version? v = Assembly.GetEntryAssembly()?.GetName().Version;
        _appVersionText = v != null ? $"v{v.Major}.{v.Minor}.{v.Build}" : "v0.7.x";

        TestCutoffSoundCommand = new RelayCommand(() => _onTestSound("cutoff"));
        TestAlertSoundCommand = new RelayCommand(() => _onTestSound("alert"));
        EnableAutostartCommand = new RelayCommand(_onEnableAutostart);
        DisableAutostartCommand = new RelayCommand(_onDisableAutostart);
        ResetBootLoopBreakerCommand = new RelayCommand(_onResetBootLoopBreaker);
        AcceptBiosRiskCommand = new RelayCommand(_onAcceptBiosRisk);
        OpenStateFolderCommand = new RelayCommand(_onOpenStateFolder);
        OpenHotkeyConfigCommand = new RelayCommand(_onOpenHotkeyConfigPage);
    }

    public void UpdateFromSettingsAndTelemetry(
        AlertAudioSettings audio,
        TelemetrySnapshot snap,
        bool isAdmin,
        HardwareCompatibilityResult? hardwareCompat,
        string hotkeyDisplayLabel,
        bool hotkeyRegistered)
    {
        _suppressCallbacks = true;
        try
        {
            AlertAudioSettings safe = (audio ?? new AlertAudioSettings()).Sanitize();
            CutoffAlarmSoundEnabled = safe.CutoffAlarmSoundEnabled;
            GovernorClampSoundEnabled = safe.GovernorClampSoundEnabled;
            SensorFaultSoundEnabled = safe.SensorFaultSoundEnabled;
            HardwareVerificationSoundEnabled = safe.HardwareVerificationSoundEnabled;
            TaskbarFlashOnCutoff = safe.TaskbarFlashOnCutoff;
            TrayNotificationsEnabled = safe.TrayNotificationsEnabled;
            TrayBehaviorIndex = safe.TrayBehaviorIndex;

            IsAdmin = isAdmin;
            IsHardwareVerified = hardwareCompat?.IsVerified ?? true;

            if (hardwareCompat != null)
            {
                DmiIdentityText = $"{hardwareCompat.Identity.Manufacturer} · {hardwareCompat.Identity.Model} · SKU {hardwareCompat.Identity.Sku} · BIOS {hardwareCompat.Identity.BiosVersion}";
                HardwareGateOk = hardwareCompat.IsVerified && !hardwareCompat.BiosAcceptedByUser;
                HardwareGateBadgeText = hardwareCompat.BadgeText;
                HardwareGateStatusText = hardwareCompat.StatusReason;
                RequiresBiosAcceptance = hardwareCompat.RequiresBiosAcceptance;
                AcceptBiosButtonText = $"Accept BIOS {hardwareCompat.Identity.BiosVersion} Risk";
            }

            HwinfoAvailable = snap.Hwinfo.IsAvailable;
            HwinfoStatusText = snap.Hwinfo.IsAvailable
                ? $"CONNECTED (Pkg {snap.Hwinfo.CpuPackageTempC?.ToString("F0") ?? "--"}°C · Hotspot {snap.Hwinfo.GpuHotspotTempC?.ToString("F1") ?? "--"}°C · MemJunc {snap.Hwinfo.GpuMemoryJunctionTempC?.ToString("F1") ?? "--"}°C)"
                : (string.IsNullOrWhiteSpace(snap.Hwinfo.Error) ? "DISCONNECTED (optional — enable Shared Memory in HWiNFO64)" : snap.Hwinfo.Error!);

            HotkeyRegistered = hotkeyRegistered;
            HotkeyStatusLabel = hotkeyRegistered ? $"{hotkeyDisplayLabel} (Registered)" : $"{hotkeyDisplayLabel} (Unavailable / Conflict)";
        }
        finally
        {
            _suppressCallbacks = false;
        }
    }

    public void UpdateStage7bState(
        bool isInstallPathSecure,
        string installSecurityMessage,
        bool autostartInstalled,
        string autostartStatusText,
        bool startMinimized,
        bool autoArmOnLaunch,
        bool bootLoopBreakerTripped,
        string autoArmStatusText,
        string bootRecoveryStatusText)
    {
        _suppressCallbacks = true;
        try
        {
            IsInstallPathSecure = isInstallPathSecure;
            InstallPathBadgeText = isInstallPathSecure ? "SECURE %PROGRAMFILES%" : "PORTABLE / LOCKED";
            InstallSecurityMessage = installSecurityMessage;
            AutostartTaskInstalled = autostartInstalled;
            AutostartStatusText = autostartStatusText;
            StartMinimizedChecked = startMinimized;
            AutoArmOnLaunchChecked = autoArmOnLaunch;
            BootLoopBreakerTripped = bootLoopBreakerTripped;
            AutoArmStatusText = autoArmStatusText;
            BootRecoveryStatusText = bootRecoveryStatusText;
        }
        finally
        {
            _suppressCallbacks = false;
        }
    }
}
