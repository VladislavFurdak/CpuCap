# CPU Cap

Author: **Vladyslav Furdak**

A Windows tray app. Once a minute it checks whether CPU and GPU power is capped below nominal and shows
a notification in the bottom-right corner of the screen — at most once every 15 minutes.

Sample notifications:

- **CPU capped by 25 W** — under load it gets ~10 W instead of 35 W, at 1.4 GHz.
- **GPU capped by 5 W** — power limit 40 W instead of 45 W, and the GPU is hitting it.

## Installation

Download [CpuCap-Setup-1.3.1.exe](releases/CpuCap-Setup-1.3.1.exe) (36.5 MB) and run it — over an older version too:
the installer closes the running app itself. The installer shows the license terms below; they have to be
accepted to install.

SHA-256: `0454a6a4e9415ab42f9d453fbdac37519f98da05d9daaca486b1e07991fbece9`

The installer isn't code-signed, so Windows SmartScreen may warn about it: click "More info" → "Run anyway".

It installs for the current user, without administrator rights, into `%LOCALAPPDATA%\Programs\CPU Cap`.
.NET doesn't need to be installed separately: it's bundled with the app.
The wizard has a "Start CPU Cap when I sign in to Windows" checkbox.
Uninstall via Settings → Apps (the settings and the log are removed along with the app).

## Where the numbers come from

**NVIDIA GPU** — exact values from the driver (NVML, `nvml.dll`):
the enforced power limit, the default and maximum limits, power draw.

- Nominal: for laptop GPUs the driver's maximum limit (TGP plus Dynamic Boost), for desktop GPUs the default one.
- A notification appears if the limit is at least 3 W below nominal while the GPU is at least 30% busy
  for half a minute: a capped limit doesn't matter while the GPU is idle.
- The driver is queried only while the GPU is busy (the Windows "GPU Engine" counters show that) —
  otherwise constant queries would keep a laptop's discrete GPU from sleeping.

**CPU** — socket power from the Windows "Energy Meter" counters (AMD and Intel RAPL),
clock and load from "Processor Information".

- The CPU power limit itself (STAPM/PPT on AMD, PL1/PL2 on Intel) can't be read without a kernel-level driver,
  so it's determined from behavior: under load the CPU draws all the power it's allowed. If at 80%+ load
  (or while running below the base clock) it gets noticeably less than nominal, the limit is capped to roughly
  that value. If it draws its nominal power or more, it isn't capped. While idle, the limit isn't visible.
- ~10 seconds of such load are enough for the Status window; a notification appears only if the cap lasts
  at least half a minute.
- At startup CPU Cap measures the limit itself: about 15 seconds after launch it loads all CPU cores for
  10 seconds (the fans will spin up). Turn this off with `CheckOnStartup=false` in the settings.
- Nominal: the typical TDP of the CPU model (Ryzen 7 7735HS → 35 W, Core i7-13700H → 45 W).
  If you need a different value (for example, 54 W, the top of the cTDP range), set `CpuNominalWatts` in the settings.

The bottom line of a notification shows the power source (AC or battery) and the Windows power mode:
common reasons for capped limits. Laptop vendor modes (for example, MSI Center) aren't visible to the app.

## The Status window

Opens with a click on the icon. The title says how much the limits are capped by, for example
"Capped: CPU −25 W, GPU −5 W". Both bars show the **limit relative to nominal**, not the current power draw:

- **CPU limit** — the last measurement under load and its time. Measurements are kept separately for AC and
  battery and for each Windows power mode: with a different power state the limit is usually different too.
  Until there's a measurement, it says "not measured".
- **GPU limit** — the driver's enforced limit. While the GPU sleeps the driver isn't queried, so the last limit
  read is shown with the time it was read. On laptops this limit can change on the fly: for example, it drops
  when the CPU takes a share of the common power budget.

The current CPU and GPU power draw is in the window text, after "Now".

## The "Remove cap" button

Sometimes the laptop caps the CPU deeply — for example, to ~10 of 35 W at 1.4 GHz — and keeps it that way until
Windows is rebooted. When the CPU gets less than half its nominal power, the notification and the Status window
show a "Remove cap" button; the tray menu always has a "Remove CPU cap" item.

What the button does:

1. Asks for administrator rights (the UAC prompt).
2. Restarts the NVIDIA Dynamic Boost driver (NVIDIA Platform Controllers and Framework), which splits power
   between the CPU and the GPU. While the CPU is capped, the GPU limit sits at exactly 40 W, and without the cap
   it floats — hence the suspicion.
3. Loads all CPU cores for 10 seconds and reports the result: power is back, went up (and to how many watts),
   or didn't change.

This is an attempt to avoid a reboot, and whether it helps hasn't been verified yet. If the cap stays, the app
says so — then a reboot removes it. The button doesn't touch the AMD PMF driver: Windows won't restart it
without a reboot. Everything the button does and the check result are written to the log.

## Icon and menu

The icon's core color follows the same limits as the Status window: teal — not capped, amber — CPU capped,
violet — GPU capped, gray — paused. The tooltip shows the current watts and limits.

- Click the icon — the Status window.
- Right-click — the menu: how much the limits are capped by, the current power draw, "Show status",
  "Remove CPU cap", "Notifications" (turn them on or off for the CPU and the GPU, see examples), "Pause",
  "Start with Windows", "Open settings…", "Open log", "Exit".

## Settings

The file `%LOCALAPPDATA%\CPU Cap\settings.ini` (menu → "Open settings…"). Changes apply within a minute.

| Setting | Default | What it does |
|---|---|---|
| `CheckIntervalSeconds` | 60 | How often to reach a verdict, in seconds |
| `SampleIntervalSeconds` | 2 | How often to take readings within the interval |
| `CooldownMinutes` | 15 | At most one notification every N minutes |
| `PopupSeconds` | 10 | How many seconds a notification stays on screen |
| `NotifyCpu`, `NotifyGpu` | true | Notify about the CPU / GPU |
| `CheckOnStartup` | true | Measure the CPU limit at startup (10 s of full load) |
| `CpuNominalWatts` | 0 | CPU nominal power, W (0 — from the model) |
| `GpuNominalWatts` | 0 | GPU nominal power, W (0 — from the NVIDIA driver) |
| `MinLimitWatts` | 3 | Report a cap of at least N watts |
| `CpuLoadPercent` | 80 | CPU load at which its power draw shows the limit |
| `GpuLoadPercent` | 30 | GPU load at which a capped limit matters |
| `SustainPercent` | 50 | Share of the interval a cap must last |

The check log: `%LOCALAPPDATA%\CPU Cap\cpucap.log` — a line per minute with watts, load and the verdict.

## Limitations

- GPU limits are tracked for NVIDIA only. AMD and Intel GPUs aren't tracked.
- Not every PC has the "Energy Meter" counters: they need AMD or Intel chipset drivers.
  Without them CPU power draw is unknown.
- Notifications aren't visible over games in exclusive fullscreen; they are in windowed and borderless fullscreen.
- Windows 10 1809 or newer, x64.

## Building

You need the .NET 10 SDK and Inno Setup 6.7+. Inno Setup is free for non-commercial use;
for commercial use its authors ask you to buy a license.

```powershell
.\build.ps1
```

The script publishes the self-contained app to `build\app`, runs the self-test and builds the installer into `dist\`.
`.\build.ps1 -SkipInstaller` builds only the app.

Layout:

- `src\CpuCap\Monitoring` — measurements: `PowerSampler` (PDH, NVML), `PowerDetector` (the verdict),
  `KnownLimits` (the last known limits), `MonitorService` (the background thread).
- `src\CpuCap\PowerReset.cs` — the "Remove cap" button and the check under load.
- `src\CpuCap\UI` — the notification (`NotificationPopup`, `PopupRenderer`), icons, the menu.
- `installer\CpuCap.iss` — the Inno Setup script.
- `releases` — ready-made installers (`build.ps1` puts fresh builds into `dist\`, which isn't in git).
- `assets` — the icon and installer images (drawn by the app itself: `--export-assets assets`).

`CpuCap.exe` tool modes:

| Switch | What it does |
|---|---|
| `--diag [seconds]` | Power readings every 2 seconds, then what the Status window would show |
| `--power-check` | The same 10-second check under load as after "Remove cap", without restarting the driver |
| `--reset-power` | Restart the NVIDIA Dynamic Boost driver (needs administrator rights; the app starts the button this way) |
| `--selftest` | Logic checks on synthetic data |
| `--demo cpu\|gpu\|both\|info` | Show a sample notification |
| `--preview <folder>` | Save notification and icon images as PNG |
| `--export-assets <folder>` | Generate the `.ico` and the installer images |
| `--exit` | Close the running copy (the installer uses it) |

## License and disclaimer

Copyright (c) 2027 Vladyslav Furdak. All rights reserved.

CPU Cap is **free for personal, non-commercial use only**. Any commercial use requires a paid commercial
license — see [LICENSE.txt](LICENSE.txt) for the contact.

CPU Cap is distributed **"as is"**, without warranty of any kind, express or implied. The author,
Vladyslav Furdak, accepts no responsibility for anything related to the software and is not liable for any
claim, damages or other liability arising from it or its use — including damage to hardware, overheating,
data loss, system instability and lost time.

CPU Cap fully loads all CPU cores for short periods to measure the CPU power limit, and its "Remove cap" button
restarts a system driver with administrator rights. You use it entirely at your own risk.
The full text is in [LICENSE.txt](LICENSE.txt).
