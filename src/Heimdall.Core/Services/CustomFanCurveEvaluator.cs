using Heimdall.Core.Models;

namespace Heimdall.Core.Services;

public sealed record CustomFanCurveEvaluation(
    bool SensorUnavailable,
    double? SensorTempC,
    string SensorLabel,
    int RawCurveDuty,
    int EffectiveDuty,
    bool LoadFloorApplied,
    bool DynamicFloorApplied,
    string ProfileName,
    string Reason);

/// <summary>
/// Evaluates a user-defined software fan curve into a watchdog-protected Fixed fan duty
/// with linear interpolation, hysteresis anti-chatter smoothing, power-profile load floors
/// (>= 70°C), and dynamic thermal floor integration (160/229).
/// Never writes unverified EC flash curve tables.
/// </summary>
public sealed class CustomFanCurveEvaluator
{
    public const double LoadFloorEngageTempC = 70.0;
    public const int DynamicFloorMinDuty = 160;
    private const int MinDutyStepDelta = 4;
    private const double MinStepDownIntervalSec = 3.0;

    private int? _lastAppliedDuty;
    private double? _lastAppliedTempC;
    private DateTime _lastChangeUtc = DateTime.MinValue;
    private string? _lastProfileId;

    public int? LastAppliedDuty => _lastAppliedDuty;

    public void Reset()
    {
        _lastAppliedDuty = null;
        _lastAppliedTempC = null;
        _lastChangeUtc = DateTime.MinValue;
        _lastProfileId = null;
    }

    public static int InterpolateDuty(IReadOnlyList<CustomFanCurvePoint> points, double tempC)
    {
        if (points == null || points.Count == 0)
            return AppSettingsV2.DefaultFixedFanDuty;

        if (tempC <= points[0].TempC)
            return Math.Clamp(points[0].DutyRaw, AppSettingsV2.MinFixedFanDuty, AppSettingsV2.MaxFixedFanDuty);

        if (tempC >= points[^1].TempC)
            return Math.Clamp(points[^1].DutyRaw, AppSettingsV2.MinFixedFanDuty, AppSettingsV2.MaxFixedFanDuty);

        for (int i = 0; i < points.Count - 1; i++)
        {
            CustomFanCurvePoint a = points[i];
            CustomFanCurvePoint b = points[i + 1];
            if (tempC >= a.TempC && tempC <= b.TempC)
            {
                double span = b.TempC - a.TempC;
                if (span <= 0.0001)
                    return Math.Clamp(Math.Max(a.DutyRaw, b.DutyRaw), AppSettingsV2.MinFixedFanDuty, AppSettingsV2.MaxFixedFanDuty);

                double t = (tempC - a.TempC) / span;
                int duty = (int)Math.Round(a.DutyRaw + t * (b.DutyRaw - a.DutyRaw));
                return Math.Clamp(duty, AppSettingsV2.MinFixedFanDuty, AppSettingsV2.MaxFixedFanDuty);
            }
        }

        return Math.Clamp(points[^1].DutyRaw, AppSettingsV2.MinFixedFanDuty, AppSettingsV2.MaxFixedFanDuty);
    }

    public static (double? TempC, string Label) ResolveControlTemperature(
        FanCurveSensorSource source,
        EcTelemetry ec,
        GpuTelemetry gpu,
        HwinfoTelemetry? hwinfo)
    {
        int? ecCpu = TelemetrySanity.SanitizeTempC(ec.CpuTempC);
        int? hwPkg = hwinfo is { IsAvailable: true, CpuPackageTempC: double pkgC }
            ? TelemetrySanity.SanitizeTempC((int)Math.Round(pkgC))
            : null;
        int? hwCore = hwinfo is { IsAvailable: true, CoreMaxTempC: double coreC }
            ? TelemetrySanity.SanitizeTempC((int)Math.Round(coreC))
            : null;
        double? cpuTemp = MaxDouble(ecCpu, MaxDouble(hwPkg, hwCore));

        int? ecGpu = ec.GpuTempSleeping ? null : TelemetrySanity.SanitizeEcGpuTempC(ec.GpuTempC, out _);
        int? nvmlGpu = ec.GpuTempSleeping ? null : TelemetrySanity.SanitizeTempC(gpu.TempC);
        double? gpuTemp = MaxDouble(ecGpu, nvmlGpu);

        return source switch
        {
            FanCurveSensorSource.CpuOnly => (cpuTemp, "CPU"),
            FanCurveSensorSource.GpuOnly => gpuTemp.HasValue
                ? (gpuTemp, "GPU")
                : (cpuTemp.HasValue ? (cpuTemp, "GPU(Sleep)→CPU") : (null, "GPU")),
            _ => (MaxDouble(cpuTemp, gpuTemp), "Max(CPU/GPU)")
        };
    }

    public CustomFanCurveEvaluation Evaluate(
        DateTime nowUtc,
        CustomFanProfile profile,
        EcTelemetry ec,
        GpuTelemetry gpu,
        HwinfoTelemetry? hwinfo,
        PowerProfileId powerProfile,
        bool dynamicFloorActive)
    {
        CustomFanProfile safe = (profile ?? CustomFanProfileCatalog.CreateDefaults()[0]).Sanitize();
        var (tempOpt, sensorLabel) = ResolveControlTemperature(safe.SensorSource, ec, gpu, hwinfo);
        if (!tempOpt.HasValue)
        {
            Reset();
            return new CustomFanCurveEvaluation(
                SensorUnavailable: true,
                SensorTempC: null,
                SensorLabel: sensorLabel,
                RawCurveDuty: 0,
                EffectiveDuty: 0,
                LoadFloorApplied: false,
                DynamicFloorApplied: false,
                ProfileName: safe.Name,
                Reason: $"Sensor '{sensorLabel}' unavailable — falling back to Normal firmware control.");
        }

        double tempC = tempOpt.Value;
        int rawDuty = InterpolateDuty(safe.Points, tempC);

        int loadMin = ProfileSafetyFloor.GetRule(powerProfile).MinFixedFanDuty;
        bool loadFloorApplied = tempC >= LoadFloorEngageTempC && rawDuty < loadMin;
        int targetDuty = loadFloorApplied ? loadMin : rawDuty;

        bool dynFloorApplied = dynamicFloorActive && targetDuty < DynamicFloorMinDuty;
        if (dynFloorApplied)
            targetDuty = DynamicFloorMinDuty;

        bool profileChanged = !string.Equals(_lastProfileId, safe.Id, StringComparison.OrdinalIgnoreCase);
        if (profileChanged || !_lastAppliedDuty.HasValue || !_lastAppliedTempC.HasValue)
        {
            _lastProfileId = safe.Id;
            _lastAppliedDuty = targetDuty;
            _lastAppliedTempC = tempC;
            _lastChangeUtc = nowUtc;
        }
        else
        {
            int cur = _lastAppliedDuty.Value;
            double lastTemp = _lastAppliedTempC.Value;
            if (targetDuty > cur)
            {
                bool rampUpNow = (targetDuty - cur) >= MinDutyStepDelta ||
                                 targetDuty == AppSettingsV2.MaxFixedFanDuty ||
                                 loadFloorApplied ||
                                 dynFloorApplied;
                if (rampUpNow)
                {
                    _lastAppliedDuty = targetDuty;
                    _lastAppliedTempC = tempC;
                    _lastChangeUtc = nowUtc;
                }
            }
            else if (targetDuty < cur)
            {
                bool cooldownMet = (nowUtc - _lastChangeUtc).TotalSeconds >= MinStepDownIntervalSec;
                bool hystMet = (lastTemp - tempC) >= safe.HysteresisC;
                bool deltaMet = (cur - targetDuty) >= MinDutyStepDelta;
                if (cooldownMet && hystMet && deltaMet)
                {
                    _lastAppliedDuty = targetDuty;
                    _lastAppliedTempC = tempC;
                    _lastChangeUtc = nowUtc;
                }
            }
        }

        int effDuty = _lastAppliedDuty!.Value;
        string reason = $"{safe.Name} ({sensorLabel} {tempC:F0}°C): curve {rawDuty}/229 → {effDuty}/229" +
                        (loadFloorApplied ? $" [load floor ≥{loadMin}]" : string.Empty) +
                        (dynFloorApplied ? $" [dyn floor ≥{DynamicFloorMinDuty}]" : string.Empty);

        return new CustomFanCurveEvaluation(
            SensorUnavailable: false,
            SensorTempC: tempC,
            SensorLabel: sensorLabel,
            RawCurveDuty: rawDuty,
            EffectiveDuty: effDuty,
            LoadFloorApplied: loadFloorApplied,
            DynamicFloorApplied: dynFloorApplied,
            ProfileName: safe.Name,
            Reason: reason);
    }

    private static double? MaxDouble(double? a, double? b) =>
        a.HasValue && b.HasValue ? Math.Max(a.Value, b.Value) : (a ?? b);
}
