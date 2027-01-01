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

1. A virtual monitor is added with the same resolution and scaling as the built-in panel (for example 2560×1440 at 125%). Its refresh rate is the highest one it supports that does not exceed the panel's (for example 144 Hz for a 165 Hz panel).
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
- **Running `ScreenOff.exe` again** while the screen is off also wakes it, no matter who starts it. Use this to turn the laptop screen back on from a remote session.
- You can also require a key combination held on a real keyboard. See "Wake with a key combination only" below.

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
     %WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /out:ScreenOff.exe /r:System.Management.dll /win32icon:ScreenOff.ico /resource:ScreenOff.ico ScreenOff.cs
     ```

   The release exe is not code-signed, so Windows SmartScreen may warn. Some antivirus products may also flag it heuristically because it listens to global keyboard and mouse input to detect wake-up; build from source if you prefer.

3. **Turn off the UAC prompt** (once)

   Double-click `ScreenOff.exe` and click 不再询问 (Do not ask again) at the bottom of the window, or run `ScreenOff.exe --install`.

   This shows one UAC prompt and registers a scheduled task named `ScreenOff` that runs with highest privileges. From then on, ScreenOff turns the screen off as administrator through that task, without a UAC prompt.

   Why administrator rights: a normal-privilege program receives no keyboard or mouse input at all while an **elevated window** is in the foreground (for example Clash running as administrator, Task Manager, MSI Afterburner) — Windows UIPI isolation — so the screen would not wake. Without the task, a UAC prompt appears every time you turn the screen off; if you cancel it, ScreenOff runs without elevation and logs a "未提权" (not elevated) warning.

   The window then stops showing that line. It comes back if you move `ScreenOff.exe`: click it again, and set up automatic screen off and the hotkey again. To remove the task, run `ScreenOff.exe --uninstall`.

## Usage

Double-click `ScreenOff.exe` to open the settings window and click 立即息屏 (Turn off now). The screen turns off within a second or two; move the mouse or touchpad to turn it back on, and ScreenOff exits. The window is in Chinese only for now.

Changes in the window are saved immediately. Hover over an item for an explanation:

- **自动息屏 (Automatic screen off)** — turns the screen off after the real keyboard and mouse have been idle for a while; see below. Off by default.
- **唤醒方式 (How to wake)** — 动鼠标或按任意键: move the mouse or press any key; 只用组合键: a key combination only. With a key combination you can also tick 屏蔽本机键盘 (Block the local keyboard).
- **息屏时静音 (Mute while the screen is off)** — mutes the sound and turns it back on together with the screen. If the sound was already muted before, it stays muted. Off by default.
- **快捷键 (Hotkey)** — turns the screen off from anywhere, and wakes it if pressed again. Nothing stays resident: it is a Start menu shortcut (`ScreenOff Now`) with a shortcut key, handled by Windows, so it can take three or four seconds to react. Press Delete in the box to clear it.

### Command line

Running without options opens the window; any option skips it.

| Option | Effect |
| --- | --- |
| `--off` | Turn the screen off without opening the window |
| `--overlay` | Force overlay mode |
| `--no-dim` | Do not change brightness in overlay mode |
| `--wake` | Only wake: wakes the screen if it is off, otherwise does nothing (for scripts) |
| `--wake-keys K` | Wake only while key combination K is held, e.g. `ctrl+alt` or `ctrl+shift+f12`; `any` means any input. Defaults to the setting saved in the window |
| `--block-keyboard [on\|off]` | Block the local keyboard while the screen is off; needs a wake key combination. Defaults to the setting saved in the window |
| `--mute [on\|off]` | Mute the sound while the screen is off and restore it afterwards. Defaults to the setting saved in the window |
| `--idle N` | Turn on automatic screen off after N idle minutes and start it when you sign in to Windows. `--idle off` turns it off |
| `--timeout N` | Wake automatically after N seconds (for testing) |
| `--install` | Register the scheduled task so turning the screen off needs no UAC prompt |
| `--uninstall` | Remove the scheduled task |

### Automatic screen off

This replaces the Windows screen saver and "turn off the display" setting. On Modern Standby laptops, those suspend apps and disconnect the network; ScreenOff does not.

Tick 空闲 N 分钟后 (After N idle minutes) next to 自动息屏 in the window. ScreenOff then stays in the notification area and starts when you sign in to Windows. It uses the wake setting from the window and starts counting again after each wake-up.

- Only the real keyboard, mouse and touchpad count. Scripted clicks and remote control do not count as using the computer.
- The screen stays on while a gamepad (XInput) is in use, on battery power, while Windows is locked, or while an app asks to keep the display on (for example during video playback). Hover over the tray icon to see why it is waiting.
- Some programs ask to keep the display on all the time, such as certain games, so the screen stays on. To turn it off anyway, click 忽略常亮请求的程序 (Programs whose requests to keep the display on are ignored) in the window and add the program to the list: pick it from the running programs or type its name, e.g. `StarRail`. The button appears once automatic screen off is on. UU Remote (`GameViewer` and `GameViewerServer`) is there by default. The tray tooltip and the log show the names. Do not add video players or browsers, or the screen will also turn off while you watch videos.
- Using a gamepad remotely through Moonlight / Sunshine also counts as gamepad use, so the screen stays on.
- N must be smaller than the Windows screen saver and display timeouts, or Windows acts first; the window shows a warning in red. If the screen saver is set to None but "On resume, display logon screen" is still ticked, Windows still locks after that time; clear the box if you do not want that.
- It needs administrator rights; otherwise, working in an elevated window would look idle. If the UAC-free task is not installed, ticking the option shows one UAC prompt to install it.
- Right-click the tray icon to turn the screen off now, pause or exit. After you exit, it starts again the next time you open the settings window or sign in to Windows. Exit before replacing `ScreenOff.exe`, because the file is in use.

### Wake with a key combination only

If you work remotely and do not want someone to light up the screen and see your desktop by touching the mouse, set 唤醒方式 to 只用组合键 in the window, click the box below it and press the keys you want (default `Ctrl + Alt`). For a single run, use `ScreenOff.exe --wake-keys ctrl+alt`.

- Available keys: Ctrl, Alt, Shift, letters, digits and F1 to F12, plus `win` on the command line. On the command line, join them with `+` and no spaces.
- The mouse, the touchpad and other keys do not wake the screen, and neither does the same combination sent by a remote tool.
- If you forget the combination, run `ScreenOff.exe` again from a remote session.
- By default it only keeps the screen dark and **does not block input**: mouse and keyboard input on the laptop still reaches running apps. Tick 屏蔽本机键盘 to block the keyboard.

What **blocking the local keyboard** covers:

- Scripts, Moonlight / Sunshine and the UU Remote touch-mode soft keyboard are not affected.
- UU Remote **keyboard / mouse mode** looks the same as a real keyboard to Windows, so blocking pauses if that mode was used in the last 10 minutes; the local keyboard works during that time too. If keys do nothing right after you connect with UU Remote, move the remote mouse first.
- Modifier keys that are part of the wake combination still pass through. The mouse, the touchpad, `Ctrl + Alt + Del` and the power button cannot be blocked.

## Notes

- **Do not close the lid** — closing it still sleeps according to your power settings.
- **Waking needs no password** — anyone can turn the screen back on by moving the mouse. Require a key combination to prevent casual wake-ups. It does not stop someone who knows the combination and does not replace locking Windows.
- **A pen in Windows Ink mode does not wake the screen** — pen input goes through the digitizer channel, which ScreenOff does not listen to. Mouse mode works.
- A remote tool that uses a generic virtual HID driver such as `vmulti` looks the same as a pen tablet and may wake the screen. Check the device path in the log and add a keyword to `IsVirtualInputDevice`.
- If overlay mode is killed, brightness stays at 0 — use the Fn brightness keys to restore it.
- **Muting only affects the output device in use when the screen turns off** — if the output switches to another device later (for example after unplugging headphones), that device is not muted. Remote tools that capture the system sound (WASAPI loopback) still get it.
- If ScreenOff is killed, or the muted device (such as a Bluetooth headset) is disconnected when the screen comes back on, the sound stays muted — unmute it by hand.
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
