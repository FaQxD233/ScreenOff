# ScreenOff

[English](README.md) | 简体中文

让 Windows 笔记本的屏幕**真正熄灭**（面板断电、0 亮度），但所有程序、分辨率、网络和远程控制都照常运行；动一下鼠标或触摸板就亮回来。效果类似 UU 远程的「超级屏」。

**息屏期间可以照常远程控制。** 用 **UU 远程**或 **Moonlight**（Sunshine 串流）连上来正常使用电脑，笔记本屏幕保持熄灭，远程的键盘、鼠标、触屏软键盘输入都不会把它点亮。

适合挂机脚本、下载、渲染、远程串流或远程办公时把本机屏幕关掉，既省电又防窥。

## 为什么不能直接关屏

很多新笔记本用的是 **新型待机（Modern Standby / S0 低电量待机）**，可以用 `powercfg /a` 查看。这类机器上，只要 Windows 认为屏幕关了，就会进入待机：

- 桌面程序被挂起
- 网络断开（远程控制显示离线）
- 唤醒后要重新登录

而且程序里申请“保持系统运行”（`SetThreadExecutionState`）也拦不住。所以 `nircmd monitor off`、`SC_MONITORPOWER` 这类关屏方法在这些机器上都不能用。

## 原理

ScreenOff 用 [Parsec 虚拟显示器驱动](https://github.com/nomi-san/parsec-vdd) 加一块虚拟屏，再把输出切到「仅第二屏幕」：

1. 加一块虚拟屏，分辨率、刷新率、缩放都和内屏一致（比如 2560×1440、125%），软件感觉不到变化；
2. 切到「仅第二屏幕」（相当于 Win+P），笔记本面板断电，背光彻底关闭；
3. Windows 认为虚拟屏一直亮着，所以不会待机，程序、网络、远程控制、截图都正常；
4. 检测到真实的键盘、鼠标或触摸板操作，就恢复原来的显示配置，移除虚拟屏。

安全兜底：驱动要求程序持续发送保活信号，超过 1 秒收不到就自动拔掉虚拟屏。所以即使 ScreenOff 崩溃或被结束，内屏也会自己亮回来。

没装驱动或切换失败时，自动退回**黑窗口模式**：全屏黑色置顶窗口加亮度调到 0。截图和远程软件看不到这个黑窗口，但 LCD 背光不会完全熄灭。

## 唤醒规则

只有真实的输入设备能唤醒：

| 输入 | 会唤醒吗 |
| --- | --- |
| 笔记本键盘、触摸板、USB / 蓝牙鼠标键盘 | 会 |
| 用 `SendInput` 注入的输入（脚本、自动化工具、Moonlight / Sunshine） | 不会 |
| UU 远程键鼠模式（UUYCInput 驱动，基于 VHF 虚拟 HID） | 不会 |
| UU 远程触屏模式的软键盘（`Microsoft Keyboard RID` 伪设备） | 不会 |
| 其他虚拟键鼠（设备路径含 `VHF` 或 `ROOT`，如飞智映射） | 不会 |

- 鼠标要累计移动约 20 个单位才会唤醒，桌子轻微震动不会误触。
- 进入息屏后的前 1.2 秒不响应输入。
- 唤醒用的那一下按键或点击会照常传给前台程序，**用鼠标或触摸板滑一下唤醒最稳妥**。

每次的唤醒原因，以及被忽略的虚拟设备，都记在 `%TEMP%\ScreenOff.log`。

## 安装

1. **安装 Parsec 虚拟显示器驱动**（只需装一次，需要管理员权限）

   下载官方安装包 [parsec-vdd-0.41.0.0.exe](https://builds.parsec.app/vdd/parsec-vdd-0.41.0.0.exe)，双击安装，或者静默安装：

   ```bat
   parsec-vdd-0.41.0.0.exe /S
   ```

   装好后平时不会多出显示器，只有 ScreenOff 运行时才会加上虚拟屏。卸载时在「设置 → 应用」里搜 Parsec Virtual Display Driver。

2. **获取 ScreenOff**

   - 从 [Releases](https://github.com/FaQxD233/ScreenOff/releases) 下载 `ScreenOff.exe`；或者
   - 用 Windows 自带的 .NET Framework 编译器自己编译（不用装任何东西）：双击 `build.cmd`，或者运行

     ```bat
     %WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /out:ScreenOff.exe /r:System.Management.dll ScreenOff.cs
     ```

   Releases 里的 exe 没有代码签名，Windows SmartScreen 可能会提示。另外它为了判断唤醒会监听全局键盘鼠标输入，部分杀毒软件可能会启发式报毒；介意的话可以自己从源码编译。

3. **注册免 UAC 启动**（只需一次）

   ```bat
   ScreenOff.exe --install
   ```

   会弹一次 UAC，然后注册一个名为 `ScreenOff` 的计划任务（最高权限运行）。之后双击或用快捷键启动时，会自动通过这个任务以管理员身份运行，不再弹 UAC。

   为什么要管理员权限：普通权限的程序在**管理员窗口**（如以管理员运行的 Clash、任务管理器、MSI Afterburner）位于前台时，收不到任何键盘鼠标输入（Windows 的 UIPI 隔离），屏幕会唤不醒。没注册任务时每次启动都会弹 UAC；UAC 点了取消，就以普通权限运行，日志里会记一句“未提权”。

   挪动了 `ScreenOff.exe` 的位置要重新 `--install`；删除任务用 `ScreenOff.exe --uninstall`。

## 使用

双击 `ScreenOff.exe`，一两秒后屏幕熄灭；动一下鼠标或触摸板就亮回来，程序随之退出。

想用快捷键的话：给 `ScreenOff.exe` 建一个桌面快捷方式，在快捷方式「属性 → 快捷键」里设一个组合键，比如 `Ctrl + Alt + B`。

| 参数 | 作用 |
| --- | --- |
| `--overlay` | 强制用黑窗口模式 |
| `--no-dim` | 黑窗口模式下不调亮度 |
| `--timeout N` | N 秒后自动唤醒（测试用） |
| `--install` | 注册计划任务，以后启动不再弹 UAC |
| `--uninstall` | 删除计划任务 |

## 注意事项

- **不要合上盖子**：合盖仍会按电源设置睡眠。
- **唤醒不需要密码**：任何人动一下鼠标就能点亮屏幕。离开时如果需要保密，请配合 Windows 锁屏。
- **Windows Ink 模式下的数位笔不会唤醒**：笔的输入走数字化器通道，程序没有监听。鼠标模式下可以唤醒。
- 如果某个远程软件用的是 `vmulti` 这类通用虚拟 HID 驱动，它和数位板在系统里没法区分，可能会唤醒屏幕。可以查看日志里的设备路径，再自行修改 `IsVirtualInputDevice` 的关键词。
- 黑窗口模式下如果程序被强制结束，亮度会停在 0，用 Fn 亮度键调回来即可。
- Windows 会记住「内屏 + Parsec 虚拟屏」这个组合上次用的是「仅第二屏幕」。如果你在别的场合也用 Parsec 虚拟屏，它可能一接上就切成仅虚拟屏，按 Win+P 改回来即可。

## 测试环境

- Windows 11 22H2（22621），支持新型待机（网络断开型）
- NVIDIA 独显直连笔记本，内屏 2560×1440@165Hz，缩放 125%
- Parsec VDD 0.41
- UU 远程 4.44（键鼠模式、触屏模式）、Moonlight + Sunshine

## 致谢

- [nomi-san/parsec-vdd](https://github.com/nomi-san/parsec-vdd)：Parsec 虚拟显示器驱动的控制接口文档
- [Parsec](https://parsec.app)：虚拟显示器驱动

## 许可证

[MIT](LICENSE)
