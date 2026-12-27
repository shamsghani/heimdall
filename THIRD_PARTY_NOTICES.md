# Third-Party Notices

Heimdall itself is licensed under the MIT License (see [LICENSE](LICENSE)).

## PawnIO `IntelMSR.bin` Module (`modules\IntelMSR.bin`)
- **Source:** [`namazso/PawnIO.Modules`](https://github.com/namazso/PawnIO.Modules) (`IntelMSR.p`) — prebuilt binary obtained from [`LibreHardwareMonitor/LibreHardwareMonitor`](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (`LibreHardwareMonitorLib/Resources/PawnIo/IntelMSR.bin`).
- **Copyright:** Copyright (C) 2025 namazso `<admin@namazso.eu>`.
- **License:** **GNU Lesser General Public License v2.1 or later (LGPL-2.1-or-later)**.
- **Distribution:** Shipped as a separate, user-replaceable binary file at `modules\IntelMSR.bin` (NOT linked or embedded into Heimdall's MIT assemblies). You may replace `modules\IntelMSR.bin` with your own compatible build from `namazso/PawnIO.Modules`.

## PawnIO Kernel Driver (Optional, Not Bundled)
- Heimdall does **not** bundle the PawnIO kernel driver (`PawnIO.sys`).
- If you opt into native Intel CPU MSR telemetry (Package Temp, Core Max, Package Power / RAPL, PROCHOT flags), install the official signed PawnIO driver from [`namazso/PawnIO.Setup`](https://github.com/namazso/PawnIO.Setup/releases/latest) (or run `scripts\install-pawnio.ps1` as Administrator, which installs it and sets the service to **Manual / Demand-Start**).
- **Anti-cheat note:** When PawnIO CPU MSRs are toggled **OFF** and the service is stopped at boot (`DEMAND_START`), `PawnIO.sys` is never loaded into the kernel. Strict anti-cheats such as **FACEIT Anti-Cheat** block `PawnIO.sys` and may require a Windows reboot if the driver was loaded earlier during the same boot session.
