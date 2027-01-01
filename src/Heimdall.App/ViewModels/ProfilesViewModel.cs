using System.Collections.ObjectModel;
using System.Windows.Input;
using Heimdall.Core.Models;
using Heimdall.Core.Services;

namespace Heimdall.App.ViewModels;

public sealed record PowerProfileCardVm(
    PowerProfileId Id,
    string DisplayName,
    string AcCapsText,
    string BatteryCapsText,
    string GpuCapText,
    bool AcCapsProvisional,
    bool BatteryCapsProvisional,
    string ProvisionalTagText,
    string ThermalSummary,
    string BenchmarkNote,
    bool IsSelected,
    string FloorSummaryText);

public sealed record FanModeOptionVm(
    FanProfileMode Mode,
    string Label,
    string Sublabel,
    bool IsSelected);

public sealed record ProfileMatrixCellVm(
    PowerProfileId PowerProfile,
    FanProfileMode FanMode,
    bool IsSelected,
    bool IsBlocked,
    bool IsStaticFloorApplied,
    bool IsDynamicFloorApplied,
    string StatusLabel,
    string DetailLabel,
    string TooltipReason,
    string CellKind); // "Blocked" | "DynamicLift" | "StaticFloor" | "SafeDyn" | "Allowed"

public sealed record ProfileMatrixRowVm(
    PowerProfileId PowerProfile,
    string RowLabel,
    string FloorHint,
    IReadOnlyList<ProfileMatrixCellVm> Cells);

public sealed record ReadbackItemVm(
    string Channel,
    string RequestedText,
    string VerifiedText,
    string StatusText,
    string StatusKind, // "Match" | "Mismatch" | "Unavailable"
    string Detail);

/// <summary>
/// Pure view-state model for Page 02 (Profiles &amp; Curves).
/// ZERO floor/matrix re-implementation: consumes ProfileSafetyMatrixMapper and
/// ProfileReadbackVerifier directly from Heimdall.Core.
/// </summary>
public sealed class ProfilesViewModel : ObservableObject
{
    private static readonly int[] HysteresisChoices = [2, 3, 5];

    private readonly Action<PowerProfileId> _onSelectPower;
    private readonly Action<FanProfileMode> _onSelectFan;
    private readonly Action<int> _onApplyFixedDuty;
    private readonly Action<bool> _onToggleDynBoostOff;
    private readonly Action _onRefreshCurve;
    private readonly Action<string> _onSelectCustomProfile;
    private readonly Action<CustomFanProfile, bool> _onSaveCustomProfile;
    private readonly Action<string, CustomFanProfile?> _onCreateCustomProfile;
    private readonly Action<string> _onDeleteCustomProfile;
    private bool _suppressCustomCallbacks;

    private PowerProfileId _selectedPower = PowerProfileId.Performance;
    private FanProfileMode _selectedFan = FanProfileMode.Normal;
    private int _requestedFixedDuty = AppSettingsV2.DefaultFixedFanDuty;
    private int _effectiveFixedDuty = AppSettingsV2.DefaultFixedFanDuty;
    private bool _dynBoostOff;
    private bool _dynamicFloorActive;
    private string _activePairText = "Performance × Normal";
    private string _effectiveSummaryText = "--";
    private string _readbackSummaryText = "Waiting for telemetry snapshot...";
    private bool _readbackHasMismatch;
    private bool _readbackHasUnavailable;
    private string _fanCurveStatusText = "Read-only EC fan curve (click Refresh when elevated)";
    private bool _isAdmin;

    // Interactive graph & custom fan profile state
    private string? _loadedCustomProfileId;
    private CustomFanProfile? _selectedCustomProfile;
    private bool _isCreatingCustomProfile;
    private string _newCustomProfileName = string.Empty;
    private int _selectedSensorSourceIndex;
    private int _selectedHysteresisIndex = 1; // 3°C
    private bool _hasUnsavedCurveEdits;
    private bool _isDraggingNode;
    private string _curveGraphTitleText = "02.3 // FAN CURVE GRAPH — NORMAL (EC FIRMWARE)";
    private string _liveOperatingPointText = "LIVE: --";
    private string _editingPointsCompactText = string.Empty;
    private double? _liveTempC;
    private int? _liveDutyRaw;
    private int _activeLoadFloorDuty = 160;
    private string? _customEvalReason;

    public event Action? CurveVisualChanged;

    public ObservableCollection<PowerProfileCardVm> PowerProfileCards { get; } = [];
    public ObservableCollection<FanModeOptionVm> FanModeOptions { get; } = [];
    public ObservableCollection<ProfileMatrixRowVm> MatrixRows { get; } = [];
    public ObservableCollection<ReadbackItemVm> ReadbackItems { get; } = [];
    public ObservableCollection<FanCurvePoint> FanCurvePoints { get; } = [];
    public ObservableCollection<CustomFanProfile> CustomFanProfiles { get; } = [];
    public List<CustomFanCurvePoint> EditingCurvePoints { get; } = [];

    public PowerProfileId SelectedPower { get => _selectedPower; set => SetProperty(ref _selectedPower, value); }
    public FanProfileMode SelectedFan
    {
        get => _selectedFan;
        set
        {
            if (SetProperty(ref _selectedFan, value))
            {
                OnPropertyChanged(nameof(IsFixedModeSelected));
                OnPropertyChanged(nameof(IsCustomModeSelected));
                OnPropertyChanged(nameof(IsNotCustomModeSelected));
            }
        }
    }
    public int RequestedFixedDuty
    {
        get => _requestedFixedDuty;
        set
        {
            int clamped = Math.Clamp(value, AppSettingsV2.MinFixedFanDuty, AppSettingsV2.MaxFixedFanDuty);
            if (SetProperty(ref _requestedFixedDuty, clamped))
            {
                OnPropertyChanged(nameof(RequestedFixedDutyText));
                if (IsFixedModeSelected)
                    CurveVisualChanged?.Invoke();
            }
        }
    }
    public int EffectiveFixedDuty => _effectiveFixedDuty;
    public string RequestedFixedDutyText => $"{RequestedFixedDuty}/229 ({RequestedFixedDuty / 229.0 * 100.0:F0}%)";
    public bool IsFixedModeSelected => SelectedFan == FanProfileMode.Fixed;
    public bool IsCustomModeSelected => SelectedFan == FanProfileMode.Custom;
    public bool IsNotCustomModeSelected => SelectedFan != FanProfileMode.Custom;
    public bool DynamicBoostToggleVisible => SelectedPower == PowerProfileId.Performance;
    public bool DynBoostOff { get => _dynBoostOff; set => SetProperty(ref _dynBoostOff, value); }
    public bool DynamicFloorActive { get => _dynamicFloorActive; set => SetProperty(ref _dynamicFloorActive, value); }
    public string ActivePairText { get => _activePairText; set => SetProperty(ref _activePairText, value); }
    public string EffectiveSummaryText { get => _effectiveSummaryText; set => SetProperty(ref _effectiveSummaryText, value); }
    public string ReadbackSummaryText { get => _readbackSummaryText; set => SetProperty(ref _readbackSummaryText, value); }
    public bool ReadbackHasMismatch { get => _readbackHasMismatch; set => SetProperty(ref _readbackHasMismatch, value); }
    public bool ReadbackHasUnavailable { get => _readbackHasUnavailable; set => SetProperty(ref _readbackHasUnavailable, value); }
    public string FanCurveStatusText { get => _fanCurveStatusText; set => SetProperty(ref _fanCurveStatusText, value); }
    public bool IsAdmin { get => _isAdmin; set => SetProperty(ref _isAdmin, value); }

    public CustomFanProfile? SelectedCustomProfile
    {
        get => _selectedCustomProfile;
        set
        {
            if (SetProperty(ref _selectedCustomProfile, value))
            {
                OnPropertyChanged(nameof(CanDeleteCustomProfile));
                if (!_suppressCustomCallbacks && value != null)
                {
                    HasUnsavedCurveEdits = false;
                    LoadEditingBuffer(value);
                    _onSelectCustomProfile(value.Id);
                }
            }
        }
    }

    public bool CanDeleteCustomProfile => CustomFanProfiles.Count > 1 && SelectedCustomProfile != null;
    public bool IsCreatingCustomProfile { get => _isCreatingCustomProfile; set => SetProperty(ref _isCreatingCustomProfile, value); }
    public string NewCustomProfileName { get => _newCustomProfileName; set => SetProperty(ref _newCustomProfileName, value); }

    public int SelectedSensorSourceIndex
    {
        get => _selectedSensorSourceIndex;
        set
        {
            int c = Math.Clamp(value, 0, 2);
            if (SetProperty(ref _selectedSensorSourceIndex, c) && !_suppressCustomCallbacks)
            {
                HasUnsavedCurveEdits = true;
                UpdateEditingPointsCompactText();
                CurveVisualChanged?.Invoke();
            }
        }
    }

    public int SelectedHysteresisIndex
    {
        get => _selectedHysteresisIndex;
        set
        {
            int c = Math.Clamp(value, 0, 2);
            if (SetProperty(ref _selectedHysteresisIndex, c) && !_suppressCustomCallbacks)
            {
                HasUnsavedCurveEdits = true;
                UpdateEditingPointsCompactText();
            }
        }
    }

    public bool HasUnsavedCurveEdits { get => _hasUnsavedCurveEdits; set => SetProperty(ref _hasUnsavedCurveEdits, value); }
    public string CurveGraphTitleText { get => _curveGraphTitleText; set => SetProperty(ref _curveGraphTitleText, value); }
    public string LiveOperatingPointText { get => _liveOperatingPointText; set => SetProperty(ref _liveOperatingPointText, value); }
    public string EditingPointsCompactText { get => _editingPointsCompactText; set => SetProperty(ref _editingPointsCompactText, value); }
    public double? LiveTempC => _liveTempC;
    public int? LiveDutyRaw => _liveDutyRaw;
    public int ActiveLoadFloorDuty => _activeLoadFloorDuty;
    public string? CustomEvalReason => _customEvalReason;

    public ICommand SelectPowerCommand { get; }
    public ICommand SelectFanCommand { get; }
    public ICommand SelectMatrixCellCommand { get; }
    public ICommand ApplyFixedDutyCommand { get; }
    public ICommand ToggleDynBoostOffCommand { get; }
    public ICommand RefreshCurveCommand { get; }
    public ICommand SwitchToCustomModeCommand { get; }
    public ICommand ToggleCreateCustomCommand { get; }
    public ICommand ConfirmCreateCustomCommand { get; }
    public ICommand CancelCreateCustomCommand { get; }
    public ICommand SaveCustomCurveCommand { get; }
    public ICommand ResetCustomCurveEditsCommand { get; }
    public ICommand DeleteCustomProfileCommand { get; }

    public ProfilesViewModel(
        Action<PowerProfileId> onSelectPower,
        Action<FanProfileMode> onSelectFan,
        Action<int> onApplyFixedDuty,
        Action<bool> onToggleDynBoostOff,
        Action onRefreshCurve,
        Action<string>? onSelectCustomProfile = null,
        Action<CustomFanProfile, bool>? onSaveCustomProfile = null,
        Action<string, CustomFanProfile?>? onCreateCustomProfile = null,
        Action<string>? onDeleteCustomProfile = null)
    {
        _onSelectPower = onSelectPower;
        _onSelectFan = onSelectFan;
        _onApplyFixedDuty = onApplyFixedDuty;
        _onToggleDynBoostOff = onToggleDynBoostOff;
        _onRefreshCurve = onRefreshCurve;
        _onSelectCustomProfile = onSelectCustomProfile ?? (_ => { });
        _onSaveCustomProfile = onSaveCustomProfile ?? ((_, _) => { });
        _onCreateCustomProfile = onCreateCustomProfile ?? ((_, _) => { });
        _onDeleteCustomProfile = onDeleteCustomProfile ?? (_ => { });

        SelectPowerCommand = new RelayCommand(p =>
        {
            if (p is PowerProfileId id) _onSelectPower(id);
            else if (p is string s && Enum.TryParse<PowerProfileId>(s, true, out PowerProfileId parsed)) _onSelectPower(parsed);
        });
        SelectFanCommand = new RelayCommand(p =>
        {
            if (p is FanProfileMode m) _onSelectFan(m);
            else if (p is string s && Enum.TryParse<FanProfileMode>(s, true, out FanProfileMode parsed)) _onSelectFan(parsed);
        });
        SelectMatrixCellCommand = new RelayCommand(p =>
        {
            if (p is ProfileMatrixCellVm cell)
            {
                _onSelectPower(cell.PowerProfile);
                _onSelectFan(cell.FanMode);
            }
        });
        ApplyFixedDutyCommand = new RelayCommand(() => _onApplyFixedDuty(RequestedFixedDuty));
        ToggleDynBoostOffCommand = new RelayCommand(() => _onToggleDynBoostOff(!DynBoostOff));
        RefreshCurveCommand = new RelayCommand(_onRefreshCurve);
        SwitchToCustomModeCommand = new RelayCommand(() =>
        {
            string? id = SelectedCustomProfile?.Id ?? CustomFanProfiles.FirstOrDefault()?.Id;
            if (!string.IsNullOrWhiteSpace(id))
                _onSelectCustomProfile(id);
            else
                _onSelectFan(FanProfileMode.Custom);
        });
        ToggleCreateCustomCommand = new RelayCommand(() =>
        {
            IsCreatingCustomProfile = !IsCreatingCustomProfile;
            if (IsCreatingCustomProfile) NewCustomProfileName = string.Empty;
        });
        ConfirmCreateCustomCommand = new RelayCommand(() =>
        {
            string name = (NewCustomProfileName ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(name)) return;
            IsCreatingCustomProfile = false;
            NewCustomProfileName = string.Empty;
            HasUnsavedCurveEdits = false;
            _onCreateCustomProfile(name, BuildCurrentEditingProfileOrNull());
        });
        CancelCreateCustomCommand = new RelayCommand(() =>
        {
            IsCreatingCustomProfile = false;
            NewCustomProfileName = string.Empty;
        });
        SaveCustomCurveCommand = new RelayCommand(() =>
        {
            CustomFanProfile? edited = BuildCurrentEditingProfileOrNull();
            if (edited == null) return;
            HasUnsavedCurveEdits = false;
            _onSaveCustomProfile(edited, true);
        });
        ResetCustomCurveEditsCommand = new RelayCommand(() =>
        {
            if (SelectedCustomProfile != null)
            {
                LoadEditingBuffer(SelectedCustomProfile);
                HasUnsavedCurveEdits = false;
                CurveVisualChanged?.Invoke();
            }
        });
        DeleteCustomProfileCommand = new RelayCommand(() =>
        {
            if (SelectedCustomProfile != null && CustomFanProfiles.Count > 1)
            {
                HasUnsavedCurveEdits = false;
                _onDeleteCustomProfile(SelectedCustomProfile.Id);
            }
        });
    }

    public void BeginDrag() => _isDraggingNode = true;

    public void EndDrag()
    {
        _isDraggingNode = false;
        UpdateEditingPointsCompactText();
    }

    public bool UpdateEditingPoint(int index, int tempC, int dutyRaw)
    {
        if (index < 0 || index >= EditingCurvePoints.Count) return false;
        int minTemp = index == 0 ? 30 : EditingCurvePoints[index - 1].TempC + 2;
        int maxTemp = index == EditingCurvePoints.Count - 1 ? 95 : EditingCurvePoints[index + 1].TempC - 2;
        if (minTemp > maxTemp) return false;

        int safeTemp = Math.Clamp(tempC, minTemp, maxTemp);
        int minDuty = index == 0 ? AppSettingsV2.MinFixedFanDuty : EditingCurvePoints[index - 1].DutyRaw;
        int maxDuty = index == EditingCurvePoints.Count - 1 ? AppSettingsV2.MaxFixedFanDuty : EditingCurvePoints[index + 1].DutyRaw;
        int safeDuty = Math.Clamp(dutyRaw, minDuty, maxDuty);

        EditingCurvePoints[index] = new CustomFanCurvePoint(safeTemp, safeDuty);
        HasUnsavedCurveEdits = true;
        UpdateEditingPointsCompactText();
        return true;
    }

    public bool AddEditingPoint(int tempC, int dutyRaw)
    {
        if (EditingCurvePoints.Count >= CustomFanProfile.MaxPoints) return false;
        int safeTemp = Math.Clamp(tempC, 30, 95);
        if (EditingCurvePoints.Any(p => Math.Abs(p.TempC - safeTemp) < 2))
            return false;

        int safeDuty = Math.Clamp(dutyRaw, AppSettingsV2.MinFixedFanDuty, AppSettingsV2.MaxFixedFanDuty);
        EditingCurvePoints.Add(new CustomFanCurvePoint(safeTemp, safeDuty));
        List<CustomFanCurvePoint> normalized = CustomFanProfile.SanitizePoints(EditingCurvePoints);
        EditingCurvePoints.Clear();
        EditingCurvePoints.AddRange(normalized);
        HasUnsavedCurveEdits = true;
        UpdateEditingPointsCompactText();
        return true;
    }

    public bool RemoveEditingPoint(int index)
    {
        if (EditingCurvePoints.Count <= CustomFanProfile.MinPoints) return false;
        if (index < 0 || index >= EditingCurvePoints.Count) return false;
        EditingCurvePoints.RemoveAt(index);
        HasUnsavedCurveEdits = true;
        UpdateEditingPointsCompactText();
        return true;
    }

    private CustomFanProfile? BuildCurrentEditingProfileOrNull()
    {
        if (SelectedCustomProfile == null) return null;
        return (SelectedCustomProfile with
        {
            SensorSource = (FanCurveSensorSource)Math.Clamp(SelectedSensorSourceIndex, 0, 2),
            HysteresisC = HysteresisChoices[Math.Clamp(SelectedHysteresisIndex, 0, HysteresisChoices.Length - 1)],
            Points = EditingCurvePoints.Select(p => new CustomFanCurvePoint(p.TempC, p.DutyRaw)).ToList()
        }).Sanitize();
    }

    private void LoadEditingBuffer(CustomFanProfile profile)
    {
        _suppressCustomCallbacks = true;
        try
        {
            _loadedCustomProfileId = profile.Id;
            _selectedSensorSourceIndex = (int)profile.SensorSource;
            OnPropertyChanged(nameof(SelectedSensorSourceIndex));
            int hIdx = Array.IndexOf(HysteresisChoices, profile.HysteresisC);
            _selectedHysteresisIndex = hIdx >= 0 ? hIdx : (profile.HysteresisC <= 2 ? 0 : (profile.HysteresisC >= 5 ? 2 : 1));
            OnPropertyChanged(nameof(SelectedHysteresisIndex));

            EditingCurvePoints.Clear();
            foreach (CustomFanCurvePoint pt in profile.Points)
                EditingCurvePoints.Add(pt);
            UpdateEditingPointsCompactText();
        }
        finally
        {
            _suppressCustomCallbacks = false;
        }
    }

    private void UpdateEditingPointsCompactText()
    {
        if (EditingCurvePoints.Count == 0)
        {
            EditingPointsCompactText = string.Empty;
            return;
        }
        string pts = string.Join("  ·  ", EditingCurvePoints.Select(p => $"{p.TempC}°C:{p.DutyRaw}"));
        string src = SelectedSensorSourceIndex switch { 1 => "CPU", 2 => "GPU", _ => "Max(CPU/GPU)" };
        int hyst = HysteresisChoices[Math.Clamp(SelectedHysteresisIndex, 0, HysteresisChoices.Length - 1)];
        EditingPointsCompactText = $"[{src} · Hyst {hyst}°C]  {pts}";
    }

    public void UpdateFromPureState(
        AppSettingsV2 settings,
        DynamicThermalFloorTracker dynamicFloor,
        HardwareDesiredState? desired,
        ProfileReadbackReport report,
        bool isAdmin,
        IReadOnlyList<FanCurvePoint> curvePoints,
        string? curveError,
        double? liveTempC = null,
        int? liveDutyRaw = null,
        string? customEvalReason = null)
    {
        IsAdmin = isAdmin;
        SelectedPower = settings.SelectedPowerProfile;
        SelectedFan = settings.SelectedFanProfile;
        DynBoostOff = settings.PerformanceDisableDynamicBoost;
        OnPropertyChanged(nameof(DynamicBoostToggleVisible));

        if (!IsFixedModeSelected)
            RequestedFixedDuty = settings.FixedFanDuty;

        StaticFanFloorRule activeRule = ProfileSafetyFloor.GetRule(SelectedPower);
        _activeLoadFloorDuty = activeRule.MinFixedFanDuty;
        _liveTempC = liveTempC;
        _liveDutyRaw = liveDutyRaw;
        _customEvalReason = customEvalReason;

        FanSafetyResolution staticRes = ProfileSafetyFloor.ResolveStatic(SelectedPower, SelectedFan, settings.FixedFanDuty);
        _effectiveFixedDuty = desired?.DesiredFixedFanDuty ?? staticRes.EffectiveFixedDuty;

        // Sync Custom Fan Profiles list (never clobber active drag / unsaved edits on same profile!)
        List<CustomFanProfile> list = CustomFanProfileCatalog.SanitizeList(settings.CustomFanProfiles);
        CustomFanProfile activeCustom = settings.GetSelectedCustomFanProfile();

        _suppressCustomCallbacks = true;
        try
        {
            bool listChanged = CustomFanProfiles.Count != list.Count;
            if (!listChanged)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (!string.Equals(CustomFanProfiles[i].Id, list[i].Id, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(CustomFanProfiles[i].Name, list[i].Name, StringComparison.Ordinal))
                    {
                        listChanged = true;
                        break;
                    }
                }
            }

            if (listChanged)
            {
                CustomFanProfiles.Clear();
                foreach (CustomFanProfile p in list)
                    CustomFanProfiles.Add(p);
            }

            CustomFanProfile? selectedObj = CustomFanProfiles.FirstOrDefault(
                p => string.Equals(p.Id, activeCustom.Id, StringComparison.OrdinalIgnoreCase)) ?? CustomFanProfiles.FirstOrDefault();
            _selectedCustomProfile = selectedObj;
            OnPropertyChanged(nameof(SelectedCustomProfile));
            OnPropertyChanged(nameof(CanDeleteCustomProfile));

            bool profileIdChanged = !string.Equals(_loadedCustomProfileId, activeCustom.Id, StringComparison.OrdinalIgnoreCase);
            if (!_isDraggingNode && (profileIdChanged || (!HasUnsavedCurveEdits && EditingCurvePoints.Count == 0) || (!HasUnsavedCurveEdits && profileIdChanged)))
            {
                LoadEditingBuffer(activeCustom);
            }
            else if (!_isDraggingNode && !HasUnsavedCurveEdits && EditingCurvePoints.Count != activeCustom.Points.Count)
            {
                LoadEditingBuffer(activeCustom);
            }
        }
        finally
        {
            _suppressCustomCallbacks = false;
        }

        ActivePairText = SelectedFan == FanProfileMode.Custom
            ? $"{SelectedPower} × Custom ({activeCustom.Name})"
            : $"{SelectedPower} × {SelectedFan}";
        EffectiveSummaryText = desired?.Summary ?? "Pending first reconcile";

        CurveGraphTitleText = SelectedFan switch
        {
            FanProfileMode.Normal => "02.3 // FAN CURVE GRAPH — NORMAL (EC FIRMWARE)",
            FanProfileMode.Auto => "02.3 // FAN CURVE GRAPH — AUTO (EC AutoFan=1)",
            FanProfileMode.Step => "02.3 // FAN CURVE GRAPH — STEP (EC StepFan=1)",
            FanProfileMode.Quiet => "02.3 // FAN CURVE GRAPH — QUIET (0 RPM + DYN LIFT)",
            FanProfileMode.Fixed => $"02.3 // FAN CURVE GRAPH — FIXED ({_effectiveFixedDuty}/229)",
            FanProfileMode.Custom => $"02.3 // CUSTOM FAN CURVE — {activeCustom.Name.ToUpperInvariant()}{(HasUnsavedCurveEdits ? " *" : "")}",
            _ => "02.3 // FAN CURVE GRAPH"
        };

        LiveOperatingPointText = liveTempC.HasValue && liveDutyRaw.HasValue
            ? $"LIVE: {liveTempC.Value:F0}°C → {liveDutyRaw.Value}/229 ({liveDutyRaw.Value / 229.0 * 100.0:F0}%)"
            : (liveTempC.HasValue ? $"LIVE: {liveTempC.Value:F0}°C → --" : "LIVE: --");

        // 1. Power Profile Cards (straight from AppSettingsV2 / ProfileCatalog / ProfileSafetyFloor)
        PowerProfileCards.Clear();
        foreach (PowerProfileId id in ProfileSafetyMatrixMapper.PowerOrder)
        {
            PowerProfileSpec spec = settings.GetProfile(id);
            StaticFanFloorRule rule = ProfileSafetyFloor.GetRule(id);
            string provTag = (spec.AcCpuCapsProvisional, spec.BatteryCapsProvisional) switch
            {
                (true, true) => "PROVISIONAL (AC + BATT CPU)",
                (false, true) => "BATT CPU PROVISIONAL",
                (true, false) => "AC CPU PROVISIONAL",
                _ => "MEASURED"
            };
            string gpuCap = spec.GpuMaxClockMHz.HasValue ? $"{spec.GpuMaxClockMHz.Value} MHz max" : "Unlocked (DynBoost opt.)";
            string floorSummary = rule.AllowQuiet
                ? $"Quiet OK (+Dyn ≥78/72°C) · Min Fixed {rule.MinFixedFanDuty}/229 (~{rule.ApproxMinRpm:N0} RPM)"
                : $"Quiet BLOCKED · Min Fixed {rule.MinFixedFanDuty}/229 (~{rule.ApproxMinRpm:N0} RPM)";

            PowerProfileCards.Add(new PowerProfileCardVm(
                Id: id,
                DisplayName: spec.DisplayName,
                AcCapsText: $"E{spec.AcCpuCaps.ProcFreqMaxMHz} / P{spec.AcCpuCaps.ProcFreqMax1MHz} MHz",
                BatteryCapsText: $"E{spec.BatteryCpuCaps.ProcFreqMaxMHz} / P{spec.BatteryCpuCaps.ProcFreqMax1MHz} MHz",
                GpuCapText: gpuCap,
                AcCapsProvisional: spec.AcCpuCapsProvisional,
                BatteryCapsProvisional: spec.BatteryCapsProvisional,
                ProvisionalTagText: provTag,
                ThermalSummary: spec.ThermalSummary,
                BenchmarkNote: spec.BenchmarkReferenceNote ?? string.Empty,
                IsSelected: id == SelectedPower,
                FloorSummaryText: floorSummary));
        }

        // 2. Fan Mode Options (6 verified/safe modes including software Custom curve)
        FanModeOptions.Clear();
        FanModeOptions.Add(new FanModeOptionVm(FanProfileMode.Normal, "Normal", "Firmware default", SelectedFan == FanProfileMode.Normal));
        FanModeOptions.Add(new FanModeOptionVm(FanProfileMode.Auto, "Auto", "EC AutoFan=1", SelectedFan == FanProfileMode.Auto));
        FanModeOptions.Add(new FanModeOptionVm(FanProfileMode.Step, "Step", "EC StepFan=1", SelectedFan == FanProfileMode.Step));
        FanModeOptions.Add(new FanModeOptionVm(FanProfileMode.Quiet, "Quiet", "0 RPM idle (NvTgt=1)", SelectedFan == FanProfileMode.Quiet));
        FanModeOptions.Add(new FanModeOptionVm(FanProfileMode.Fixed, "Fixed", "Manual duty /229", SelectedFan == FanProfileMode.Fixed));
        FanModeOptions.Add(new FanModeOptionVm(FanProfileMode.Custom, "Custom", "Software curve", SelectedFan == FanProfileMode.Custom));

        // 3. 6×4 Fan×Power Safety Matrix (straight from Core ProfileSafetyMatrixMapper)
        ProfileSafetyMatrixSnapshot matrix = ProfileSafetyMatrixMapper.Build(
            dynamicFloor,
            settings.FixedFanDuty,
            SelectedPower,
            SelectedFan);
        DynamicFloorActive = matrix.DynamicFloorActive;

        MatrixRows.Clear();
        foreach (PowerProfileId power in ProfileSafetyMatrixMapper.PowerOrder)
        {
            StaticFanFloorRule rule = ProfileSafetyFloor.GetRule(power);
            var rowCells = matrix.Cells
                .Where(c => c.PowerProfile == power)
                .Select(c =>
                {
                    string kind = c.IsBlocked
                        ? "Blocked"
                        : (c.IsDynamicFloorApplied
                            ? "DynamicLift"
                            : (c.IsStaticFloorApplied
                                ? "StaticFloor"
                                : (c.FanMode == FanProfileMode.Quiet ? "SafeDyn" : "Allowed")));
                    return new ProfileMatrixCellVm(
                        c.PowerProfile,
                        c.FanMode,
                        c.IsSelected,
                        c.IsBlocked,
                        c.IsStaticFloorApplied,
                        c.IsDynamicFloorApplied,
                        c.StatusLabel,
                        c.DetailLabel,
                        c.TooltipReason,
                        kind);
                })
                .ToList();
            MatrixRows.Add(new ProfileMatrixRowVm(power, power.ToString().ToUpperInvariant(), $"Min Fixed {rule.MinFixedFanDuty}", rowCells));
        }

        // 4. Requested vs Verified (Read-Back) Report
        ReadbackSummaryText = report.SummaryBannerText;
        ReadbackHasMismatch = report.HasAnyMismatch;
        ReadbackHasUnavailable = report.Items.Any(i => i.IsUnavailable && !i.IsMatch);

        ReadbackItems.Clear();
        foreach (ProfileReadbackItem item in report.Items)
        {
            string kind = item.IsUnavailable
                ? "Unavailable"
                : (item.IsMatch ? "Match" : "Mismatch");
            string status = item.IsUnavailable
                ? (item.IsMatch ? "UNMANAGED" : "N/A")
                : (item.IsMatch ? "MATCH" : "MISMATCH");
            ReadbackItems.Add(new ReadbackItemVm(
                item.Channel,
                item.RequestedText,
                item.VerifiedText,
                status,
                kind,
                item.Detail));
        }

        // 5. Read-Only 15-pt EC Fan Curve (used as live Normal graph + reference curve)
        FanCurvePoints.Clear();
        foreach (FanCurvePoint pt in curvePoints)
            FanCurvePoints.Add(pt);

        if (curvePoints.Count > 0)
            FanCurveStatusText = $"EC firmware curve: {curvePoints.Count} points loaded (read-only reference)";
        else if (!string.IsNullOrWhiteSpace(curveError))
            FanCurveStatusText = curveError;
        else
            FanCurveStatusText = isAdmin ? "Click Refresh EC to load firmware curve" : "Run as Admin to load EC firmware curve";

        CurveVisualChanged?.Invoke();
    }
}
