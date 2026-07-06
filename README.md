# Gamer Utility Tool

![Dashboard](image.png)

A lightweight C# .NET 8 WPF utility for Windows gaming. It provides an ETW-based FPS monitor, a 0.5ms system timer adjustment to reduce input lag, smart background process pausing, and a RAM cleaner. Built as a standalone executable that relies on native Windows APIs instead of third-party DLL injections or heavy background services.

## :warning: Why does Windows Defender flag this as Malware? :warning:

If you download the `.exe` or compile it yourself, Windows Defender or other Antivirus software will likely flag it as a Trojan or generic malware. This is a false positive. Here is exactly why it happens:

1. **Undocumented APIs:** To maximize performance, this tool hooks into low-level Windows Kernel APIs (such as `NtSetTimerResolution` for the 0.5ms timer and `NtSuspendProcess` to freeze background apps). Antivirus software generally flags applications that utilize these methods.
2. **ETW Tracing & Hardware Sensors:** Reading raw DXGI frames via ETW and querying CPU/GPU temperatures directly requires administrative privileges. This behavior can appear suspicious to automated AV heuristic scanners.
3. **Single-File Publish:** The tool is packed into a single `.exe` file without loose DLLs. Malware often uses this exact packing method to obfuscate code.
4. **No Code Signing Certificate:** This is an independent open-source project, not commercial software. It does not include an Extended Validation (EV) code signing certificate to verify its publisher identity with Microsoft.

The code is completely open-source. If you prefer not to run the pre-compiled `.exe`, you can review the source code in this repository and compile it yourself using the build instructions below.

## Core Features

* **Passive FPS Monitoring:** Uses Event Tracing for Windows (ETW) with a custom debounce filter to read DXGI "Present" events. This method is entirely passive—no game hooks, no DLL injections, and no risk of anti-cheat bans.
* **Timer Resolution & Power Plan:** Calls the `NtSetTimerResolution` API to force a 0.5ms system timer while a game is active to reduce input lag. It automatically switches the system to a high-performance power plan.
* **Smart Process Pauser:** Select specific background applications (e.g., Discord, web browsers, or game launchers) in the dashboard. The tool will suspend their processes (reducing CPU usage to 0%) when a game starts and instantly resume them upon closing the game.
* **System Tweaks:** Temporarily forces TCP No-Delay (disabling Nagle's algorithm for lower network latency), pauses Windows Updates, and disables Sticky Keys during gameplay. All changes revert cleanly upon exit.
* **Background Memory Management:** Interacts with native Windows APIs to flush the working set and standby list, featuring a minimal floating UI overlay to display freed memory.
* **Hardware Sensing:** Integrates `LibreHardwareMonitor` using a recursive scanning approach to accurately retrieve CPU and GPU temperatures, as well as active load percentages.
* **Customizable OSD & Theming:** Includes a WPF On-Screen Display (OSD) and a main dashboard with adjustable opacity, modular layouts, and deep color theming options.

## Known Issues

* **On-Screen Display (OSD):** Depending on the game engine, the OSD overlay may require the game to run in "Windowed Borderless" mode to render correctly over the game window. Exclusive Fullscreen mode can sometimes obscure the overlay.

## Technical Stack

* **Framework:** .NET 8.0 (WPF)
* **Architecture:** x64 targeted WinExe
* **Key Libraries:** `LibreHardwareMonitorLib`, `Microsoft.Diagnostics.Tracing.TraceEvent`, `Microsoft.Xaml.Behaviors.Wpf`

## Build Instructions

The project is structured to compile into a single, optimized executable without external DLL files. Run the following commands in the project directory:

```bash
dotnet clean
dotnet publish GamerUtilityTool.csproj -c Release -r win-x64 -p:PublishSingleFile=true --self-contained false
