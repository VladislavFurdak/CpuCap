# CPU Cap

Author: **Vladyslav Furdak**

A Windows tray app that shows how many watts your CPU and GPU are capped below their nominal power,
and notifies you when it happens (at most once every 15 minutes).

![Status window](docs/screenshots/status.png)

<p>
  <img src="docs/screenshots/notification-cpu.png" width="49%" alt="CPU capped notification">
  <img src="docs/screenshots/notification-gpu.png" width="49%" alt="GPU capped notification">
</p>

## Install

Download [CpuCap-Setup-1.3.1.exe](releases/CpuCap-Setup-1.3.1.exe) (36.5 MB) and run it.
No administrator rights or .NET install needed. Windows 10 1809+ x64.

SHA-256: `0454a6a4e9415ab42f9d453fbdac37519f98da05d9daaca486b1e07991fbece9`.
The installer isn't code-signed: if SmartScreen warns, click "More info" → "Run anyway".

## How it works

- **GPU (NVIDIA):** the exact power limit from the driver (NVML), compared to the driver's maximum limit.
- **CPU:** the limit can't be read directly, so CPU Cap measures power draw under load. At startup it loads
  the CPU for 10 seconds to measure it (`CheckOnStartup=false` turns that off).
- Click the tray icon for the Status window. The icon turns amber when the CPU is capped, violet for the GPU.
- **Remove cap** restarts the NVIDIA Dynamic Boost driver (UAC prompt) and re-checks the CPU.
  It doesn't help on every laptop — a reboot does.

Settings live in `%LOCALAPPDATA%\CPU Cap\settings.ini` (tray menu → "Open settings…"), with every option explained.

## Build

Needs the .NET 10 SDK and Inno Setup 6.7+. `.\build.ps1` publishes the app, runs the self-test and puts the installer
into `dist\`. `CpuCap.exe --screenshots` redraws the images above.

## License

Copyright (c) 2027 Vladyslav Furdak. All rights reserved.
Free for personal, non-commercial use only; commercial use requires a paid license.
Provided "as is", without warranty of any kind; the author accepts no liability. See [LICENSE.txt](LICENSE.txt).
