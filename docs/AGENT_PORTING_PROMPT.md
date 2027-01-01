# Using a Local Coding Agent to Port Heimdall to Your Laptop

This file is a drop-in playbook for adapting Heimdall using your own local coding agent (**Claude Code, Antigravity, Codex, Cursor, Gemini CLI**, etc.). Copy the **Safety Contract** plus one phase prompt at a time into your agent session.

---

## Step 0 — Clone the Repo & Open Your Agent

Prerequisites: Windows 10/11 x64, [Git](https://git-scm.com/), [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (optional: [HWiNFO64](https://www.hwinfo.com/) with Shared Memory Support enabled).

```powershell
git clone https://github.com/shamsghani/heimdall.git
cd heimdall
```

Open your local coding agent in the `heimdall` folder, then paste the **Non-Negotiable Safety Contract** below followed by **Prompt P0**.

---

## Non-Negotiable Safety Contract (Paste Into Your Agent's First Message)

> **Rules for adapting Heimdall to this laptop:**
> 1. **Default endpoint is READ-ONLY support.** Keep `HardwareCompatibilityGate` locked (unverified models refused all writes; verified models on a mismatched BIOS version also stay hard-locked until the user explicitly clicks `Accept BIOS Risk`, remembered per BIOS version) until the user explicitly opts into `P3+` write verification.
> 2. **Never invoke any unverified WMI `Set*` / write method blindly.** Only inspect metadata and call read-only getters during discovery (`P0`/`P1`). `scripts/probe-laptop.ps1` must stay 100% read-only.
> 3. **Never write unverified EC flash curves or BIOS MUX flags.** Do not call `SetFanIndexValue` or `SetPEG2orSG2` (keep BIOS MUX read-only via `GpuRoutingInspector`). User-defined **Custom** fan curves must run strictly as deterministic software curves (`CustomFanCurveEvaluator`) over the verified `SetFixedFanSpeed` + `SetFixedFanStatus(1)` path under `heimdall-failsafe.exe`.
> 4. **Require a recovery plan before any live write** (System Restore Point, `powercfg /export` backup, documented EC hard-reset power-button sequence, OEM reset path, BitLocker key handy if encrypted).
> 5. **Always ask me before performing ANY live hardware write** (fan, EC flag, power plan, CPU cap, GPU clock lock, battery charge stop, or Task Scheduler change).
> 6. **Verify every single flag individually & restore using the getter-as-source-of-truth rule.** Real-world example from AORUS 16X ASG BIOS `FF2`: `SetDynamicBoostStatus` has **inverted polarity** (`GetDynamicBoostStatus == NOT SetDynamicBoostStatus` — writing `1` pinned the GPU to `95 W`), and calling `SetFixedFanStatus(1)` before `SetFixedFanSpeed` latched `0 RPM`.
> 7. **Never skip per-flag watchdog kill-tests (`P3`).** Any lever that cannot be restored automatically after force-killing the parent process must stay disabled.
> 8. **Keep the single-writer architecture intact:** all hardware writes go strictly through `AppCoordinator` → `HardwareReconciler`. Do not add hardware logic to ViewModels or XAML code-behind.
> 9. **Never fabricate or guess thermal limits or benchmark numbers.** Label any unmeasured CPU/GPU/battery cap `PROVISIONAL`. Do not promise that the app prevents crashes or shutdowns—firmware remains the primary protection.
> 10. **Run `dotnet build Heimdall.sln -c Release` and `Heimdall.Core.Tests.exe` after every code change**, and stop to report after each phase.
> 11. **Check the full CSV for `guard_state == Cutoff` after any load test**, including gaps between phases.

---

## Phase-by-Phase Prompts

### Prompt P0 — Discovery (100% Read-Only)
```text
I cloned Heimdall to adapt it to my laptop. Read README.md, docs/PORTING.md, and docs/wmi-map.md first.
Follow the Safety Contract in docs/AGENT_PORTING_PROMPT.md strictly (zero hardware writes).
Run scripts/probe-laptop.ps1 (tell me if you need me to run it elevated in Admin PowerShell), then read the generated laptop-probe-report.md and laptop-probe-report.json.
Summarize:
1. Exact model, BIOS, CPU topology (Intel vs AMD), GPU(s), battery, display refresh modes, and HWiNFO64 SHM status.
2. Native extended sensor compatibility: NVIDIA GPU (for default-ON Native NVAPI Hotspot/MemJunc without HWiNFO64), Intel vs AMD CPU (for opt-in `DEMAND_START` PawnIO Intel MSRs vs HWiNFO64 SHM fallback), and whether the user uses FACEIT AC.
3. Which subsystems work as-is, need adaptation, or are unsupported on this laptop.
4. Every discovered vendor root\wmi class, separating read-only getters from write methods (do NOT call any write method).
Stop and wait for my go before P1.
```

### Prompt P1 — Passive OEM Mode Diffing
```text
Let's map my OEM control app's modes read-only (zero writes from us).
1. Give me exact PowerShell instructions to capture Microsoft-Windows-WMI-Activity/Operational events while I toggle through my OEM modes (remember to note and restore the log's original enabled state).
2. Write or run a read-only getter snapshot command for the getters discovered in P0 so I can snapshot each mode at idle.
3. Once I reply with my results, draft an updated docs/wmi-map.md for my laptop noting: mode flag combinations, RPM endianness, fan duty scale, idle tach-underflow quirks, dGPU sleep behavior, missing getters (mark unverifiable), and any suspected inverted polarity.
Stop and wait for my review before editing C# code.
```

### Prompt P2 — Adapt Core Read-Only Layer & Build (Recommended Default Endpoint)
```text
Using our verified docs/wmi-map.md and the Code Touchpoints table in docs/PORTING.md, adapt Heimdall.Core for READ-ONLY support on my laptop first.
- Keep HardwareCompatibilityGate locked so unverified models refuse ALL EC/GPU/power writes (do NOT add my model to VerifiedModels yet).
- Keep AppCoordinator, HardwareReconciler, WatchdogSupervisor, and ThermalGuard intact.
- Degrade gracefully for unsupported features (no EC WMI, non-hybrid CPU, non-NVIDIA GPU, no battery charge stop).
- Extended sensors: keep `NvApiThermalReader` disabled on non-NVIDIA GPUs; keep `PawnIoIntelMsrReader` Intel-only and **OFF by default** (disabled on AMD CPUs; note FACEIT AC blocks `PawnIO.sys` if loaded in the same boot); keep `ExtendedTelemetryMerger` prioritizing Native → HWiNFO64 SHM fallback.
- Custom curves & setups: only adapt `CustomFanCurveEvaluator`, `CustomFanProfileCatalog`, and `ProfilesPage.xaml.cs` if the laptop's Fixed fan duty scale differs from `57..229` (never write `SetFanIndexValue`); update `SetupPresetCatalog` default refresh rates from `60/165 Hz` to match the panel (or `null`).
- Verify OS-level `05 // Power & Display` (`DisplayRefreshController`, `WindowsPowerModeController`, `DisplayBrightnessController`, read-only `GpuRoutingInspector`) and `06 // Settings` (`AlertAudioSettings`, Hardware Gate, Sensors).
- Update unit tests in tests/Heimdall.Core.Tests/CoreTests.cs to cover my RPM decoding, duty scale, and sensor-sanity rules.
- Keep unmeasured profile caps marked PROVISIONAL.
- Do NOT perform any live hardware writes yet.
Build Heimdall.sln -c Release, run Heimdall.Core.Tests.exe, report pass/fail counts and changed files, and stop.
```

### Prompt P3 — *(Optional)* Recovery Plan, Per-Flag Idle Writes & Watchdog Kill-Tests
```text
I want to opt into testing write control on my laptop. Before touching any hardware:
1. Confirm my recovery plan (System Restore Point, powercfg /export backup, EC hard-reset power-button sequence, OEM reset path, BitLocker key if encrypted).
2. Prepare a staged P3 idle verification plan testing ONE flag/lever at a time (OEM app closed, full getter baseline first).
3. Watch explicitly for inverted polarity (like SetDynamicBoostStatus on AORUS 16X ASG BIOS FF2 where getter == NOT setter) and write-order pitfalls (like SetFixedFanStatus(1) before SetFixedFanSpeed latching 0 RPM).
4. Run a forced-kill watchdog restore test for EVERY lever and confirm exact getter/plan/GPU-lock baseline restoration.
5. If Fixed fan writes are enabled, verify `Custom` software fan curve enforcement (`CustomFanCurveEvaluator`: load floor, dynamic floor, hysteresis, fallback to `Normal` on missing sensors, and watchdog kill-test recovery — never write `SetFanIndexValue`).
6. Only suggest adding my model to HardwareCompatibilityGate.VerifiedModels for levers that pass every kill-test.
Show me the exact commands and wait for my go before running any write.
```

### Prompt P4 — CPU Topology & Cap Verification
```text
Verify Windows power plan frequency caps (PROCFREQMAX / PROCFREQMAX1) and PerCoreClockProbe affinity masks on my CPU.
Confirm which setting controls which cores (or all cores on non-hybrid CPUs), verify read-back via powercfg, confirm my original active power plan is restored afterwards, and update WindowsPowerController/PerCoreClockProbe if needed.
Ask before running any live power-plan write.
```

### Prompt P5 — GPU Sweep & Profile Calibration
```text
Prepare a controlled GPU clock/power sweep (using heimdallctl --gpu-sweep or adapted equivalent) at fixed high fans with cool-down targets and a final repeat of Run 1 to check heat drift.
Ask before running it. After I share the benchmark FPS and log folder, analyze watts/temps/hotspots/drift, propose evidence-backed values for ProfileModels.cs (`SetupPresetCatalog`, `CustomFanProfileCatalog` presets such as `Balanced Ramp`/`Aggressive Ramp`) and the `6×4` ProfileSafetyFloor.cs matrix (`Normal`, `Auto`, `Step`, `Quiet`, `Fixed`, `Custom`) matched to my duty scale and thermal headroom (label FPS with the benchmark name, never as universal %), and keep any unmeasured CPU/battery caps marked PROVISIONAL.
```

### Prompt P6 — Log-Only Soak, Replay & Safe Armed Test
```text
Help me run a 10–15 min log-only gaming soak (Governor OFF, CSV ON, HWiNFO64 SHM ON), then run `heimdallctl --analyze-session <csv> --replay-governor` and check the FULL CSV for guard_state == Cutoff.
Confirm zero false clamps and zero false SensorFaults on real data.
Then propose a safe lowered-threshold armed test using the non-persisted Test-Session preset on page 03 to verify real Warning -> Moderate Clamp -> Hard Clamp -> StepDown -> Ladder Release. Restore default thresholds afterwards and print persisted settings.
```

### Prompt P7 — Hardened Install & Daily-Use Gate
```text
Build Release, run Heimdall.Core.Tests.exe, and verify static gates (0 preview leaks, default launch rejects --test-harness, 4 sibling watchdog files present).
Then give me the elevated command to run scripts/install-heimdall.ps1 and verify:
1. C:\Program Files\Heimdall and C:\ProgramData\Heimdall\State ACLs (including `app\modules\IntelMSR.bin` if on an Intel CPU).
2. Optional `scripts\install-pawnio.ps1` (Manual / `DEMAND_START` only — warn that FACEIT AC blocks `PawnIO.sys` if loaded during the same boot).
3. --start-minimized hidden tray launch + second-instance wake.
4. Optional Zero-UAC Task Scheduler registration, tray behavior, boot-loop breaker, and BIOS gate on **`06 // Settings` (`06.2` / `06.3`)** (keep Auto-Arm OFF until I opt in).
Report the final Port Readiness Checklist.
```

---

## Port Readiness Checklist

### Tier A — Read-Only Support (Recommended Default Endpoint)
- [ ] `scripts/probe-laptop.ps1` completed elevated and `docs/wmi-map.md` updated for exact model + BIOS
- [ ] `HardwareCompatibilityGate` remains locked (`UNVERIFIED (RO)`) — all EC/GPU/power writes refused; BIOS-mismatch hard lock verified
- [ ] RPM endianness, duty scale, tach-underflow filter, and dGPU sleep handling verified against HWiNFO64 / OEM app
- [ ] Extended sensors checked: Native NVAPI (NVIDIA only), HWiNFO64 SHM fallback, and PawnIO Intel MSRs (Intel-only, default OFF, `DEMAND_START`)
- [ ] `05 // Power & Display` refresh-rate and power-mode enumeration checked (BIOS MUX stays read-only)
- [ ] `dotnet build -c Release` (`0` errors) and `Heimdall.Core.Tests.exe` green

### Tier B — Optional Write Support (Only After Completing Tier A + Recovery Plan)
- [ ] Recovery plan confirmed (Restore Point, `powercfg /export`, EC hard-reset sequence, BitLocker key if encrypted)
- [ ] Every enabled write flag/lever passed an idle read-back test **and** a forced-kill watchdog restore test
- [ ] `Custom` software fan curve duty scale, load/dynamic floors, hysteresis, missing-sensor fallback, and watchdog recovery verified (zero `SetFanIndexValue` EC flash writes)
- [ ] Flag polarity and write ordering verified via getters (no assumed `Set(1) => Get()==1`; inverted flags handled explicitly)
- [ ] `PROCFREQMAX` / `PROCFREQMAX1` mapping and `PerCoreClockProbe` verified on your CPU
- [ ] `ProfileModels` (`SetupPresetCatalog` panel Hz targets, `CustomFanProfileCatalog`), and `6×4` `ProfileSafetyFloor` calibrated from measured data (unmeasured caps marked `PROVISIONAL`)
- [ ] Log-only gaming soak replayed with **zero false Clamps** and **zero false SensorFaults**
- [ ] Lowered-threshold armed run validated real `Warning → Clamp → StepDown → Release` and left no persisted test thresholds
- [ ] Hardened `%ProgramFiles%\Heimdall` install, ACLs, `--start-minimized`, single-instance wake, `06 // Settings` autostart/boot-recovery controls, and 2-reboot recovery verified
