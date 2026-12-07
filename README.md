# ScreenOff

English | [简体中文](README.zh-CN.md)

Truly turn off a Windows laptop screen — panel powered off, zero backlight — while every app, the resolution, the network and remote control keep running. Move the mouse or swipe the touchpad and the screen comes back. Similar to the "Super Screen" (超级屏) feature of UU Remote.

**Remote control keeps working while the screen is off.** Connect with **UU Remote (UU远程)** or **Moonlight** (Sunshine host) and use the PC as usual: the laptop screen stays dark, and remote keyboard / mouse / touch-keyboard input never wakes it.

Useful for game automation, downloads, rendering, remote play or remote work — save power and keep the screen private.

## Why not just turn the display off?

Many recent laptops use **Modern Standby (S0 Low Power Idle)** — check with `powercfg /a`. On these machines, as soon as Windows thinks the display is off, it enters standby:

- desktop apps are suspended
- the network disconnects (remote control shows the PC as offline)
- you have to sign in again after waking

Requesting "keep the system running" (`SetThreadExecutionState`) does not prevent this, so `nircmd monitor off`, `SC_MONITORPOWER` and similar tricks do not work on these laptops.

## How it works

ScreenOff adds a virtual monitor with the [Parsec Virtual Display Driver](https://github.com/nomi-san/parsec-vdd) and switches output to "second screen only":

1. A virtual monitor is added with the same resolution, refresh rate and scaling as the built-in panel (for example 2560×1440 at 125%), so apps notice no change.
2. Output switches to "second screen only" (like Win+P). The laptop panel powers off and the backlight is completely dark.
3. Windows still sees an active display, so it never enters standby. Apps, network, remote control and screen capture all keep working.
4. When real keyboard / mouse / touchpad input arrives, the original display configuration is restored and the virtual monitor is removed.

Fail-safe: the driver needs a keep-alive signal and unplugs the virtual monitor if it gets none for 1 second. If ScreenOff crashes or is killed, the laptop screen comes back on by itself.

Without the driver, or if switching fails, ScreenOff falls back to **overlay mode**: a full-screen black topmost window plus brightness 0. Screen capture and remote tools cannot see the black window, but an LCD backlight is not fully off.

## What wakes the screen

Only real input devices:

| Input | Wakes? |
| --- | --- |
| Laptop keyboard, touchpad, USB / Bluetooth mouse and keyboard | Yes |
| Input injected with `SendInput` (scripts, automation, Moonlight / Sunshine) | No |
| UU Remote keyboard / mouse mode (UUYCInput driver, a VHF virtual HID) | No |
| UU Remote touch-mode soft keyboard (`Microsoft Keyboard RID` pseudo device) | No |
| Other virtual input devices (path contains `VHF` or `ROOT`, e.g. Feizhi mapping) | No |

- The mouse has to move about 20 units in total, so a bumped desk does not wake it.
- Input is ignored for the first 1.2 seconds after the screen turns off.
- The key press or click that wakes the screen is passed on to the foreground app. **Moving the mouse or touchpad is the safest way to wake it.**

Every wake reason, and every ignored virtual device, is logged to `%TEMP%\ScreenOff.log`.

## Install

1. **Install the Parsec Virtual Display Driver** (once; needs administrator rights)

   Download the official installer [parsec-vdd-0.41.0.0.exe](https://builds.parsec.app/vdd/parsec-vdd-0.41.0.0.exe) and run it, or install silently:

   ```bat
   parsec-vdd-0.41.0.0.exe /S
   ```

   No extra monitor appears in normal use; the virtual monitor exists only while ScreenOff is running. To uninstall, search for "Parsec Virtual Display Driver" in Settings → Apps.

2. **Get ScreenOff**

   - Download `ScreenOff.exe` from [Releases](https://github.com/FaQxD233/ScreenOff/releases), or
   - build it with the .NET Framework compiler that ships with Windows (nothing to install): double-click `build.cmd`, or run

     ```bat
     %WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /out:ScreenOff.exe /r:System.Management.dll ScreenOff.cs
     ```

   The release exe is not code-signed, so Windows SmartScreen may warn. Some antivirus products may also flag it heuristically because it listens to global keyboard and mouse input to detect wake-up; build from source if you prefer.

3. **Register UAC-free startup** (once)

   ```bat
   ScreenOff.exe --install
   ```

   This shows one UAC prompt and registers a scheduled task named `ScreenOff` that runs with highest privileges. From then on, double-clicking or using the hotkey starts ScreenOff as administrator through that task, without a UAC prompt.

   Why administrator rights: a normal-privilege program receives no keyboard or mouse input at all while an **elevated window** is in the foreground (for example Clash running as administrator, Task Manager, MSI Afterburner) — Windows UIPI isolation — so the screen would not wake. Without the task, every start shows a UAC prompt; if you cancel it, ScreenOff runs without elevation and logs a "未提权" (not elevated) warning.

   Run `--install` again after moving `ScreenOff.exe`; remove the task with `ScreenOff.exe --uninstall`.

## Usage

Double-click `ScreenOff.exe`. The screen turns off within a second or two; move the mouse or touchpad to turn it back on, and ScreenOff exits.

For a hotkey, create a desktop shortcut to `ScreenOff.exe` and set a key such as `Ctrl + Alt + B` under Properties → Shortcut key.

| Option | Effect |
| --- | --- |
| `--overlay` | Force overlay mode |
| `--no-dim` | Do not change brightness in overlay mode |
| `--timeout N` | Wake automatically after N seconds (for testing) |
| `--install` | Register the scheduled task so later starts need no UAC prompt |
| `--uninstall` | Remove the scheduled task |

## Notes

- **Do not close the lid** — closing it still sleeps according to your power settings.
- **Waking needs no password** — anyone can turn the screen back on by moving the mouse. Lock Windows if privacy matters while you are away.
- **A pen in Windows Ink mode does not wake the screen** — pen input goes through the digitizer channel, which ScreenOff does not listen to. Mouse mode works.
- A remote tool that uses a generic virtual HID driver such as `vmulti` looks the same as a pen tablet and may wake the screen. Check the device path in the log and add a keyword to `IsVirtualInputDevice`.
- If overlay mode is killed, brightness stays at 0 — use the Fn brightness keys to restore it.
- Windows remembers that the "built-in + Parsec virtual monitor" combination was last used as "second screen only". If you also use the Parsec virtual monitor elsewhere, it may start in that mode; press Win+P to switch back.

## Tested on

- Windows 11 22H2 (22621) with Modern Standby (network disconnected)
- NVIDIA laptop GPU in dGPU-only mode, built-in panel 2560×1440 @ 165 Hz, 125% scaling
- Parsec VDD 0.41
- UU Remote 4.44 (keyboard / mouse mode and touch mode), Moonlight + Sunshine

## Credits

- [nomi-san/parsec-vdd](https://github.com/nomi-san/parsec-vdd) — documentation of the Parsec virtual display driver control interface
- [Parsec](https://parsec.app) — the virtual display driver

## License

[MIT](LICENSE)
