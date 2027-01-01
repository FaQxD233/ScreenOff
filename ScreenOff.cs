// ScreenOff：真息屏但程序继续运行（类似 UU 远程“超级屏”）
//
// 默认模式（虚拟屏）：用 Parsec 虚拟显示器驱动加一块和内屏同分辨率、同缩放的虚拟屏，
// 把输出切到“仅第二屏幕”，笔记本面板真正断电（0 亮度）。Windows 仍认为有屏幕亮着，
// 所以不会进入 Modern Standby，程序、网络、远程控制、截图都照常工作。
// 程序崩溃或被结束时，驱动在 1 秒内收不到保活信号会自动拔掉虚拟屏，内屏自动恢复。
//
// 备用模式（黑窗口）：没装驱动或切换失败时，用全屏黑色置顶窗口 + 亮度 0 盖住屏幕，
// 黑窗口对截图/远程不可见。
//
// 唤醒：只认真实键盘 / 鼠标 / 触摸板。程序注入的输入（脚本、Moonlight/Sunshine），以及远程软件的虚拟键鼠
// （UU 远程的 UUYCInput 走 VHF 虚拟 HID、触屏模式软键盘走 Microsoft Keyboard RID 伪设备、飞智等 ROOT 下的虚拟设备）都不会唤醒。
// 唤醒用的那一下按键/点击会照常传给前台程序，用鼠标或触摸板滑一下唤醒最稳妥。
// 息屏时再运行一次 ScreenOff 也会唤醒（远程时用）。--wake-keys 可以改成只有按住指定组合键才唤醒。
// 每次唤醒原因记在 %TEMP%\ScreenOff.log。
//
// 管理员权限：普通权限的进程在管理员窗口（Clash Party、任务管理器等）位于前台时收不到任何键鼠输入（UIPI），
// 会唤不醒。所以总是以管理员身份运行：优先用 --install 注册的计划任务提权（不弹 UAC），没有就弹 UAC。
//
// 编译：运行 build.cmd（用系统自带的 .NET Framework 编译器）
//
// 不带参数运行时打开设置窗口（正在息屏时则是唤醒）。
//
// 参数：
//   --off           直接息屏，不打开窗口
//   --overlay       强制用黑窗口模式
//   --no-dim        黑窗口模式下不调亮度
//   --wake          只唤醒：正在息屏就唤醒，没在息屏就什么也不做
//   --wake-keys K   只有真实键盘同时按住组合键 K 才唤醒，如 ctrl+alt、ctrl+shift+f12；any 表示任何输入都唤醒。不写就用窗口里保存的设置
//   --block-keyboard [on|off]  只用组合键唤醒时，息屏期间屏蔽本机键盘。不写就用窗口里保存的设置
//   --mute [on|off]  息屏期间静音，亮屏后恢复；息屏前就已经静音的不会恢复。不写就用窗口里保存的设置
//   --idle N        空闲 N 分钟自动息屏：常驻托盘、登录时自动启动。--idle off 关闭；只写 --idle 是启动常驻程序本身
//   --timeout N     N 秒后自动唤醒（测试用）
//   --install       注册计划任务，以后启动不再弹 UAC（会弹一次 UAC）
//   --uninstall     删除计划任务

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ScreenOff
{
    static class Native
    {
        public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        public const int WH_KEYBOARD_LL = 13;
        public const int WH_MOUSE_LL = 14;
        public const uint LLKHF_INJECTED = 0x10;
        public const uint LLKHF_UP = 0x80;
        public const uint LLMHF_INJECTED = 0x01;
        public const uint LLMHF_LOWER_IL_INJECTED = 0x02;

        public const int WM_INPUT = 0x00FF;
        public const uint RID_INPUT = 0x10000003;
        public const uint RIDI_DEVICENAME = 0x20000007;
        public const uint RIDEV_INPUTSINK = 0x00000100;
        public const int RIM_TYPEMOUSE = 0;
        public const int RIM_TYPEKEYBOARD = 1;
        public const int MOUSE_MOVE_ABSOLUTE = 0x01;
        public const int RI_KEY_BREAK = 0x01;
        // RI_MOUSE_{LEFT,RIGHT,MIDDLE,BUTTON_4,BUTTON_5}_DOWN | RI_MOUSE_WHEEL | RI_MOUSE_HWHEEL
        public const int RI_MOUSE_PRESS_OR_WHEEL = 0x0001 | 0x0004 | 0x0010 | 0x0040 | 0x0100 | 0x0400 | 0x0800;

        public const uint ES_CONTINUOUS = 0x80000000;
        public const uint ES_SYSTEM_REQUIRED = 0x00000001;
        public const uint ES_DISPLAY_REQUIRED = 0x00000002;

        public const int WS_EX_TOPMOST = 0x00000008;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_LAYERED = 0x00080000;
        public const int WS_EX_NOACTIVATE = 0x08000000;

        public const uint LWA_ALPHA = 0x2;
        public const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOACTIVATE = 0x0010;

        // 显示配置
        public const uint QDC_ALL_PATHS = 0x1;
        public const uint QDC_ONLY_ACTIVE_PATHS = 0x2;
        public const uint SDC_TOPOLOGY_INTERNAL = 0x1;
        public const uint SDC_TOPOLOGY_EXTERNAL = 0x8;
        public const uint SDC_USE_SUPPLIED_DISPLAY_CONFIG = 0x20;
        public const uint SDC_APPLY = 0x80;
        public const uint SDC_ALLOW_CHANGES = 0x400;
        public const int ENUM_CURRENT_SETTINGS = -1;
        public const uint CDS_UPDATEREGISTRY = 0x1;
        public const int DM_PELSWIDTH = 0x80000;
        public const int DM_PELSHEIGHT = 0x100000;
        public const int DM_DISPLAYFREQUENCY = 0x400000;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        struct XINPUT_STATE { public uint Packet; public ushort Buttons; public byte LeftTrigger, RightTrigger; public short LX, LY, RX, RY; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICE { public ushort usUsagePage; public ushort usUsage; public uint dwFlags; public IntPtr hwndTarget; }

        [StructLayout(LayoutKind.Sequential)]
        public struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, int size);
        [DllImport("user32.dll")]
        public static extern uint GetRawInputData(IntPtr hRawInput, uint command, IntPtr data, ref uint size, uint headerSize);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint command, IntPtr data, ref uint size);
        [DllImport("kernel32.dll")]
        public static extern uint SetThreadExecutionState(uint esFlags);
        [DllImport("powrprof.dll")]
        static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")]
        static extern uint PowerReadACValueIndex(IntPtr root, IntPtr scheme, ref Guid subGroup, ref Guid setting, out uint value);
        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr p);
        [DllImport("powrprof.dll")]
        static extern uint CallNtPowerInformation(int level, IntPtr input, uint inputSize, out uint output, uint outputSize);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
        [DllImport("user32.dll")]
        static extern bool SystemParametersInfo(uint action, uint param, ref int value, uint flags);
        [DllImport("xinput1_4.dll")]
        static extern uint XInputGetState(uint index, out XINPUT_STATE state);
        [DllImport("user32.dll")]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")]
        public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
        [DllImport("user32.dll")]
        public static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint dwAffinity);
        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        public static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
        [DllImport("user32.dll")]
        public static extern int QueryDisplayConfig(uint flags, ref uint numPaths, IntPtr paths, ref uint numModes, IntPtr modes, IntPtr topologyId);
        [DllImport("user32.dll")]
        public static extern int SetDisplayConfig(uint numPaths, IntPtr paths, uint numModes, IntPtr modes, uint flags);
        [DllImport("user32.dll")]
        public static extern int DisplayConfigGetDeviceInfo(IntPtr packet);
        [DllImport("user32.dll")]
        public static extern int DisplayConfigSetDeviceInfo(IntPtr packet);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE dm);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int ChangeDisplaySettingsEx(string device, ref DEVMODE dm, IntPtr hwnd, uint flags, IntPtr lParam);
        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
        [DllImport("shcore.dll")]
        public static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr hwnd, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr devInfo, IntPtr devInfoData, ref Guid g, uint idx, ref SP_DEVICE_INTERFACE_DATA d);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devInfo, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, int size, out int required, IntPtr devInfoData);
        [DllImport("setupapi.dll")]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr devInfo);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateFile(string path, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(IntPtr h, uint code, IntPtr inBuf, int inSize, IntPtr outBuf, int outSize, IntPtr bytesReturned, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetOverlappedResultEx(IntPtr h, IntPtr overlapped, out uint transferred, int ms, bool alertable);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetOverlappedResult(IntPtr h, IntPtr overlapped, out uint transferred, bool wait);
        [DllImport("kernel32.dll")]
        public static extern bool CancelIoEx(IntPtr h, IntPtr overlapped);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateEvent(IntPtr sa, bool manualReset, bool initialState, string name);
        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr h);

        // 插电时空闲多少分钟后 Windows 会关屏，0 表示不会
        public static int DisplayOffMinutes()
        {
            Guid video = new Guid("7516b95f-f776-4464-8c53-06167f40cc99"), displayOff = new Guid("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");
            IntPtr scheme;
            uint seconds;
            if (PowerGetActiveScheme(IntPtr.Zero, out scheme) != 0) return 0;
            if (PowerReadACValueIndex(IntPtr.Zero, scheme, ref video, ref displayOff, out seconds) != 0) seconds = 0;
            LocalFree(scheme);
            return (int)(seconds / 60);
        }

        // 屏保的等待分钟数，0 表示没开。屏保选了“无”，但还勾着“在恢复时显示登录屏幕”的话，到时间照样会锁屏，这时 locksOnly 为 true
        public static int ScreenSaverMinutes(out bool locksOnly)
        {
            int active = 0, seconds = 0, secure = 0;
            locksOnly = false;
            if (!SystemParametersInfo(0x10, 0, ref active, 0) || active == 0) return 0; // SPI_GETSCREENSAVEACTIVE
            if (!SystemParametersInfo(0x0E, 0, ref seconds, 0)) return 0; // SPI_GETSCREENSAVETIMEOUT
            if (string.IsNullOrEmpty(Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "SCRNSAVE.EXE", null) as string))
            {
                if (!SystemParametersInfo(0x76, 0, ref secure, 0) || secure == 0) return 0; // SPI_GETSCREENSAVESECURE
                locksOnly = true;
            }
            return seconds / 60;
        }

        // 有没有程序在要求系统保持亮屏
        public static bool DisplayRequested()
        {
            uint state;
            return CallNtPowerInformation(16, IntPtr.Zero, 0, out state, 4) == 0 && (state & ES_DISPLAY_REQUIRED) != 0; // SystemExecutionState
        }

        // 有没有手柄正按着键或推着摇杆。不看状态有没有变化：摇杆静止时读数也会轻微抖动
        public static bool GamepadActive()
        {
            for (uint i = 0; i < 4; i++)
            {
                XINPUT_STATE s;
                if (XInputGetState(i, out s) != 0) continue;
                if (s.Buttons != 0 || s.LeftTrigger > 30 || s.RightTrigger > 30
                    || Math.Abs((int)s.LX) > 8000 || Math.Abs((int)s.LY) > 8000 || Math.Abs((int)s.RX) > 9000 || Math.Abs((int)s.RY) > 9000) return true;
            }
            return false;
        }

        public static IntPtr AllocZeroed(int size)
        {
            IntPtr p = Marshal.AllocHGlobal(size);
            Marshal.Copy(new byte[size], 0, p, size);
            return p;
        }

        public static uint PrimaryMonitorDpi()
        {
            POINT origin = new POINT();
            IntPtr mon = MonitorFromPoint(origin, 1); // MONITOR_DEFAULTTOPRIMARY
            uint dx, dy;
            return GetDpiForMonitor(mon, 0, out dx, out dy) == 0 ? dx : 96;
        }
    }

    // QueryDisplayConfig 的结果，直接按原始内存偏移读写，原样交回 SetDisplayConfig 即可恢复
    sealed class ConfigSnapshot : IDisposable
    {
        public const int PathSize = 72;
        public const int ModeSize = 64;
        // DISPLAYCONFIG_PATH_INFO 字段偏移
        public const int SrcAdapterLow = 0, SrcAdapterHigh = 4, SrcId = 8;
        public const int TgtAdapterLow = 20, TgtAdapterHigh = 24, TgtId = 28, TgtAvailable = 60;

        public IntPtr Paths, Modes;
        public uint PathCount, ModeCount;

        public static ConfigSnapshot Take(uint flags)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint np, nm;
                if (Native.GetDisplayConfigBufferSizes(flags, out np, out nm) != 0) return null;
                ConfigSnapshot s = new ConfigSnapshot();
                s.Paths = Marshal.AllocHGlobal((int)Math.Max(1, np) * PathSize);
                s.Modes = Marshal.AllocHGlobal((int)Math.Max(1, nm) * ModeSize);
                s.PathCount = np;
                s.ModeCount = nm;
                int r = Native.QueryDisplayConfig(flags, ref s.PathCount, s.Paths, ref s.ModeCount, s.Modes, IntPtr.Zero);
                if (r == 0) return s;
                s.Dispose();
                if (r != 122) return null; // ERROR_INSUFFICIENT_BUFFER：配置刚好变了，重试
            }
            return null;
        }

        public int Read(int pathIndex, int offset)
        {
            return Marshal.ReadInt32(Paths, pathIndex * PathSize + offset);
        }

        public string TargetDevicePath(int i)
        {
            // DISPLAYCONFIG_TARGET_DEVICE_NAME：420 字节，monitorDevicePath 在偏移 164
            IntPtr p = Native.AllocZeroed(420);
            try
            {
                Marshal.WriteInt32(p, 0, 2); // DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME
                Marshal.WriteInt32(p, 4, 420);
                Marshal.WriteInt32(p, 8, Read(i, TgtAdapterLow));
                Marshal.WriteInt32(p, 12, Read(i, TgtAdapterHigh));
                Marshal.WriteInt32(p, 16, Read(i, TgtId));
                if (Native.DisplayConfigGetDeviceInfo(p) != 0) return "";
                return Marshal.PtrToStringUni(new IntPtr(p.ToInt64() + 164)) ?? "";
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        public string SourceGdiName(int i)
        {
            // DISPLAYCONFIG_SOURCE_DEVICE_NAME：84 字节，viewGdiDeviceName 在偏移 20
            IntPtr p = Native.AllocZeroed(84);
            try
            {
                Marshal.WriteInt32(p, 0, 1); // DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME
                Marshal.WriteInt32(p, 4, 84);
                Marshal.WriteInt32(p, 8, Read(i, SrcAdapterLow));
                Marshal.WriteInt32(p, 12, Read(i, SrcAdapterHigh));
                Marshal.WriteInt32(p, 16, Read(i, SrcId));
                if (Native.DisplayConfigGetDeviceInfo(p) != 0) return null;
                return Marshal.PtrToStringUni(new IntPtr(p.ToInt64() + 20));
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        public bool Apply()
        {
            return Native.SetDisplayConfig(PathCount, Paths, ModeCount, Modes,
                Native.SDC_APPLY | Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG | Native.SDC_ALLOW_CHANGES) == 0;
        }

        public void Dispose()
        {
            if (Paths != IntPtr.Zero) { Marshal.FreeHGlobal(Paths); Paths = IntPtr.Zero; }
            if (Modes != IntPtr.Zero) { Marshal.FreeHGlobal(Modes); Modes = IntPtr.Zero; }
        }
    }

    // Parsec 虚拟显示器驱动控制（接口见 github.com/nomi-san/parsec-vdd）
    sealed class ParsecVdd : IDisposable
    {
        static readonly Guid InterfaceGuid = new Guid("00b41627-04c4-429e-a26e-0265cf50c8fa");
        const uint IOCTL_ADD = 0x0022E004;
        const uint IOCTL_REMOVE = 0x0022A008;
        const uint IOCTL_UPDATE = 0x0022A00C;

        readonly object ioLock = new object();
        IntPtr handle = Native.INVALID_HANDLE_VALUE;
        Thread keepAlive;
        volatile bool stopping;

        public static ParsecVdd Open()
        {
            Guid g = InterfaceGuid;
            IntPtr devInfo = Native.SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x2 | 0x10); // DIGCF_PRESENT | DIGCF_DEVICEINTERFACE
            if (devInfo == Native.INVALID_HANDLE_VALUE) return null;
            IntPtr handle = Native.INVALID_HANDLE_VALUE;
            try
            {
                Native.SP_DEVICE_INTERFACE_DATA d = new Native.SP_DEVICE_INTERFACE_DATA();
                d.cbSize = Marshal.SizeOf(typeof(Native.SP_DEVICE_INTERFACE_DATA));
                for (uint i = 0; handle == Native.INVALID_HANDLE_VALUE && Native.SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref g, i, ref d); i++)
                {
                    int size;
                    Native.SetupDiGetDeviceInterfaceDetail(devInfo, ref d, IntPtr.Zero, 0, out size, IntPtr.Zero);
                    IntPtr detail = Marshal.AllocHGlobal(size);
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6); // sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W)
                        if (Native.SetupDiGetDeviceInterfaceDetail(devInfo, ref d, detail, size, out size, IntPtr.Zero))
                        {
                            string path = Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4));
                            // GENERIC_READ|WRITE, 共享读写, OPEN_EXISTING, NORMAL|NO_BUFFERING|OVERLAPPED|WRITE_THROUGH
                            handle = Native.CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3,
                                0x80 | 0x20000000 | 0x40000000 | 0x80000000, IntPtr.Zero);
                        }
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(devInfo); }
            if (handle == Native.INVALID_HANDLE_VALUE) return null;

            ParsecVdd vdd = new ParsecVdd();
            vdd.handle = handle;
            // 驱动要求持续保活，1 秒收不到就拔掉所有虚拟屏
            vdd.keepAlive = new Thread(vdd.KeepAliveLoop);
            vdd.keepAlive.IsBackground = true;
            vdd.keepAlive.Start();
            return vdd;
        }

        void KeepAliveLoop()
        {
            bool ok;
            while (!stopping)
            {
                IoCtl(IOCTL_UPDATE, null, 1000, out ok);
                Thread.Sleep(80);
            }
        }

        public int AddDisplay()
        {
            bool ok;
            int index = IoCtl(IOCTL_ADD, null, 5000, out ok);
            IoCtl(IOCTL_UPDATE, null, 1000, out ok);
            return ok ? index : -1;
        }

        public void RemoveDisplay(int index)
        {
            bool ok;
            IoCtl(IOCTL_REMOVE, new byte[] { 0, (byte)(index & 0xFF) }, 1000, out ok); // 16 位大端序
            IoCtl(IOCTL_UPDATE, null, 1000, out ok);
        }

        int IoCtl(uint code, byte[] input, int timeoutMs, out bool ok)
        {
            lock (ioLock)
            {
                ok = false;
                if (handle == Native.INVALID_HANDLE_VALUE) return -1;
                int ovSize = IntPtr.Size == 8 ? 32 : 20; // sizeof(OVERLAPPED)，hEvent 是最后一个字段
                IntPtr inBuf = Native.AllocZeroed(32), outBuf = Native.AllocZeroed(4), ov = Native.AllocZeroed(ovSize);
                IntPtr ev = Native.CreateEvent(IntPtr.Zero, true, false, null);
                try
                {
                    if (input != null) Marshal.Copy(input, 0, inBuf, Math.Min(input.Length, 32));
                    Marshal.WriteIntPtr(ov, ovSize - IntPtr.Size, ev);
                    Native.DeviceIoControl(handle, code, inBuf, 32, outBuf, 4, IntPtr.Zero, ov);
                    uint n;
                    ok = Native.GetOverlappedResultEx(handle, ov, out n, timeoutMs, false);
                    if (!ok)
                    {
                        // 超时也要等 I/O 真正结束，才能释放缓冲区
                        Native.CancelIoEx(handle, ov);
                        Native.GetOverlappedResult(handle, ov, out n, true);
                    }
                    return Marshal.ReadInt32(outBuf);
                }
                finally
                {
                    Native.CloseHandle(ev);
                    Marshal.FreeHGlobal(inBuf);
                    Marshal.FreeHGlobal(outBuf);
                    Marshal.FreeHGlobal(ov);
                }
            }
        }

        public void Dispose()
        {
            stopping = true;
            if (keepAlive != null) keepAlive.Join(2000);
            lock (ioLock)
            {
                if (handle != Native.INVALID_HANDLE_VALUE) { Native.CloseHandle(handle); handle = Native.INVALID_HANDLE_VALUE; }
            }
        }
    }

    // 把画面切到虚拟屏，内屏断电；Stop 时恢复原来的显示配置
    sealed class VirtualScreen
    {
        static readonly int[] DpiPercents = { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 };

        ParsecVdd vdd;
        int index = -1;
        ConfigSnapshot original;
        readonly object stopLock = new object();
        bool stopped;

        public static VirtualScreen TryStart()
        {
            VirtualScreen vs = new VirtualScreen();
            if (vs.Start()) return vs;
            vs.Stop();
            return null;
        }

        bool Start()
        {
            original = ConfigSnapshot.Take(Native.QDC_ONLY_ACTIVE_PATHS);
            if (original == null) return false;

            Native.DEVMODE cur = NewDevMode();
            if (!Native.EnumDisplaySettings(null, Native.ENUM_CURRENT_SETTINGS, ref cur)) return false;
            int width = cur.dmPelsWidth, height = cur.dmPelsHeight, hz = cur.dmDisplayFrequency;
            uint dpi = Native.PrimaryMonitorDpi();

            vdd = ParsecVdd.Open();
            if (vdd == null) return false;
            index = vdd.AddDisplay();
            if (index < 0) return false;

            if (!WaitFor(delegate { return HasAvailableVirtualTarget(); }, 5000)) return false;

            // 等同于 Win+P “仅第二屏幕”，虚拟屏是唯一的外接屏
            for (int attempt = 0; attempt < 2 && !OnlyVirtualActive(); attempt++)
            {
                Native.SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, Native.SDC_APPLY | Native.SDC_TOPOLOGY_EXTERNAL);
                WaitFor(delegate { return OnlyVirtualActive(); }, 3000);
            }
            if (!OnlyVirtualActive()) return false;

            MatchMode(width, height, hz);
            MatchDpi(dpi);
            return true;
        }

        public void Stop()
        {
            lock (stopLock)
            {
                if (stopped) return;
                stopped = true;
                if (original != null)
                {
                    if (!original.Apply())
                        Native.SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, Native.SDC_APPLY | Native.SDC_TOPOLOGY_INTERNAL);
                    original.Dispose();
                }
                if (vdd != null)
                {
                    if (index >= 0) vdd.RemoveDisplay(index);
                    vdd.Dispose();
                }
            }
        }

        static bool WaitFor(Func<bool> condition, int timeoutMs)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (true)
            {
                if (condition()) return true;
                if (DateTime.UtcNow > end) return false;
                Thread.Sleep(100);
            }
        }

        static bool IsVirtual(string devicePath)
        {
            return devicePath.IndexOf("PSCCDD", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool HasAvailableVirtualTarget()
        {
            using (ConfigSnapshot all = ConfigSnapshot.Take(Native.QDC_ALL_PATHS))
            {
                if (all == null) return false;
                for (int i = 0; i < all.PathCount; i++)
                    if (all.Read(i, ConfigSnapshot.TgtAvailable) != 0 && IsVirtual(all.TargetDevicePath(i))) return true;
            }
            return false;
        }

        static bool OnlyVirtualActive()
        {
            using (ConfigSnapshot active = ConfigSnapshot.Take(Native.QDC_ONLY_ACTIVE_PATHS))
            {
                if (active == null || active.PathCount == 0) return false;
                for (int i = 0; i < active.PathCount; i++)
                    if (!IsVirtual(active.TargetDevicePath(i))) return false;
            }
            return true;
        }

        static Native.DEVMODE NewDevMode()
        {
            Native.DEVMODE dm = new Native.DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(Native.DEVMODE));
            return dm;
        }

        // 虚拟屏分辨率对齐内屏；刷新率优先相同，没有就取不超过它的最高值
        static void MatchMode(int width, int height, int hz)
        {
            string gdi;
            using (ConfigSnapshot active = ConfigSnapshot.Take(Native.QDC_ONLY_ACTIVE_PATHS))
            {
                if (active == null || active.PathCount == 0) return;
                gdi = active.SourceGdiName(0);
            }
            if (gdi == null) return;

            int bestHz = 0;
            Native.DEVMODE dm = NewDevMode();
            for (int m = 0; Native.EnumDisplaySettings(gdi, m, ref dm); m++)
            {
                if (dm.dmPelsWidth != width || dm.dmPelsHeight != height) continue;
                // 放宽 1Hz：59.94Hz 的内屏可能报成 59，要能匹配到虚拟屏的 60
                if (dm.dmDisplayFrequency <= hz + 1 && dm.dmDisplayFrequency > bestHz) bestHz = dm.dmDisplayFrequency;
            }
            if (bestHz == 0) return;

            Native.DEVMODE cur = NewDevMode();
            if (Native.EnumDisplaySettings(gdi, Native.ENUM_CURRENT_SETTINGS, ref cur)
                && cur.dmPelsWidth == width && cur.dmPelsHeight == height && cur.dmDisplayFrequency == bestHz) return;

            Native.DEVMODE target = NewDevMode();
            target.dmPelsWidth = width;
            target.dmPelsHeight = height;
            target.dmDisplayFrequency = bestHz;
            target.dmFields = Native.DM_PELSWIDTH | Native.DM_PELSHEIGHT | Native.DM_DISPLAYFREQUENCY;
            Native.ChangeDisplaySettingsEx(gdi, ref target, IntPtr.Zero, Native.CDS_UPDATEREGISTRY, IntPtr.Zero);
        }

        static int PercentIndex(uint dpi)
        {
            int pct = (int)Math.Round(dpi * 100.0 / 96), best = 0;
            for (int i = 1; i < DpiPercents.Length; i++)
                if (Math.Abs(DpiPercents[i] - pct) < Math.Abs(DpiPercents[best] - pct)) best = i;
            return best;
        }

        // 缩放对齐内屏（Windows 按显示器记住，之后每次自动沿用）。
        // 用的是“设置”里改缩放时调用的未公开接口：DisplayConfig{Get,Set}DeviceInfo 类型 -3/-4，值是相对推荐缩放的档位差
        static void MatchDpi(uint wantedDpi)
        {
            uint currentDpi = Native.PrimaryMonitorDpi();
            if (currentDpi == wantedDpi) return;

            int adapterLow, adapterHigh, sourceId;
            using (ConfigSnapshot active = ConfigSnapshot.Take(Native.QDC_ONLY_ACTIVE_PATHS))
            {
                if (active == null || active.PathCount == 0) return;
                adapterLow = active.Read(0, ConfigSnapshot.SrcAdapterLow);
                adapterHigh = active.Read(0, ConfigSnapshot.SrcAdapterHigh);
                sourceId = active.Read(0, ConfigSnapshot.SrcId);
            }

            IntPtr get = Native.AllocZeroed(32), set = Native.AllocZeroed(24);
            try
            {
                Marshal.WriteInt32(get, 0, -3);
                Marshal.WriteInt32(get, 4, 32);
                Marshal.WriteInt32(get, 8, adapterLow);
                Marshal.WriteInt32(get, 12, adapterHigh);
                Marshal.WriteInt32(get, 16, sourceId);
                if (Native.DisplayConfigGetDeviceInfo(get) != 0) return;
                int minRel = Marshal.ReadInt32(get, 20), curRel = Marshal.ReadInt32(get, 24), maxRel = Marshal.ReadInt32(get, 28);

                int recommended = PercentIndex(currentDpi) - curRel;
                int rel = Math.Max(minRel, Math.Min(maxRel, PercentIndex(wantedDpi) - recommended));

                Marshal.WriteInt32(set, 0, -4);
                Marshal.WriteInt32(set, 4, 24);
                Marshal.WriteInt32(set, 8, adapterLow);
                Marshal.WriteInt32(set, 12, adapterHigh);
                Marshal.WriteInt32(set, 16, sourceId);
                Marshal.WriteInt32(set, 20, rel);
                Native.DisplayConfigSetDeviceInfo(set);
            }
            finally
            {
                Marshal.FreeHGlobal(get);
                Marshal.FreeHGlobal(set);
            }
        }
    }

    // 不显示的窗口，用来接收全局原始输入（RIDEV_INPUTSINK）。原始输入带来源设备句柄，
    // 能区分真实键鼠和远程软件的虚拟键鼠驱动
    sealed class RawInputWindow : NativeWindow
    {
        public event Action<IntPtr> Input;

        public RawInputWindow()
        {
            CreateHandle(new CreateParams());
            Native.RAWINPUTDEVICE[] devices = new Native.RAWINPUTDEVICE[2];
            devices[0].usUsagePage = 0x01; devices[0].usUsage = 0x02; // 鼠标（含触摸板）
            devices[1].usUsagePage = 0x01; devices[1].usUsage = 0x06; // 键盘
            for (int i = 0; i < devices.Length; i++)
            {
                devices[i].dwFlags = Native.RIDEV_INPUTSINK;
                devices[i].hwndTarget = Handle;
            }
            Native.RegisterRawInputDevices(devices, (uint)devices.Length, Marshal.SizeOf(typeof(Native.RAWINPUTDEVICE)));
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_INPUT && Input != null) Input(m.LParam);
            base.WndProc(ref m);
        }
    }

    class OverlayForm : Form
    {
        public OverlayForm(Rectangle bounds)
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            BackColor = Color.Black;
            ShowInTaskbar = false;
            Text = "ScreenOffOverlay";
        }

        // 显示时不抢焦点，前台的游戏/程序保持前台
        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // 置顶 + 不进 Alt-Tab + 不激活 + 鼠标穿透（脚本的点击能落到下面的窗口）
                cp.ExStyle |= Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE
                            | Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.SetLayeredWindowAttributes(Handle, 0, 255, Native.LWA_ALPHA);
            // 截图 / 录屏 / 远程桌面看不到这个黑窗口，看到的是下面的真实画面
            Native.SetWindowDisplayAffinity(Handle, Native.WDA_EXCLUDEFROMCAPTURE);
        }

        public void KeepOnTop()
        {
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
    }

    // 提权：计划任务（RunLevel=HighestAvailable）由任务计划程序以管理员身份启动，普通权限进程可以直接运行它而不弹 UAC
    static class Elevation
    {
        const string TaskName = "ScreenOff";
        public const string ElevatedFlag = "--elevated"; // 标记“已经尝试过提权”，防止非管理员账户反复重启自己

        public static bool IsElevated()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        // 交给管理员实例：先走计划任务，没有就弹 UAC。返回 false 表示没能提权（UAC 被取消）
        public static bool Relaunch(string[] args)
        {
            return RunTask(string.Join(" ", args)) || RunAs(args) != null;
        }

        // 返回 null 表示 UAC 被取消
        public static Process RunAs(string[] args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, ElevatedFlag + " " + string.Join(" ", args));
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                return Process.Start(psi);
            }
            catch (Win32Exception) { return null; }
        }

        public static bool IsInstalled()
        {
            try { return FindTask() != null; }
            catch (Exception) { return false; }
        }

        // 没有任务时抛异常；任务指向的不是当前这个 exe（移动过位置）返回 null，免得启动旧版本
        static object FindTask()
        {
            object task = Call(RootFolder(), "GetTask", TaskName);
            string xml = (string)task.GetType().InvokeMember("Xml", BindingFlags.GetProperty, null, task, null);
            return xml.IndexOf(SecurityElement.Escape(Application.ExecutablePath), StringComparison.OrdinalIgnoreCase) >= 0 ? task : null;
        }

        static bool RunTask(string args)
        {
            try
            {
                object task = FindTask();
                if (task == null) return false;
                Call(task, "Run", args); // 填进任务参数里的 $(Arg0)
                return true;
            }
            catch (Exception) { return false; }
        }

        // 返回 null 表示成功，否则是错误信息
        public static string Install()
        {
            string exe = Application.ExecutablePath;
            string xml =
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<RegistrationInfo><Description>以管理员身份启动 ScreenOff，不弹 UAC</Description></RegistrationInfo>" +
                "<Principals><Principal id=\"Author\">" +
                "<UserId>" + SecurityElement.Escape(WindowsIdentity.GetCurrent().Name) + "</UserId>" +
                "<LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel>" +
                "</Principal></Principals>" +
                // 默认设置会在用电池时不启动、运行 3 天后结束、以低于正常的优先级运行，都要改掉
                "<Settings><MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>" +
                "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
                "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority></Settings>" +
                "<Actions Context=\"Author\"><Exec>" +
                "<Command>" + SecurityElement.Escape(exe) + "</Command>" +
                "<Arguments>" + ElevatedFlag + " $(Arg0)</Arguments>" +
                "<WorkingDirectory>" + SecurityElement.Escape(Path.GetDirectoryName(exe)) + "</WorkingDirectory>" +
                "</Exec></Actions></Task>";
            try
            {
                Call(RootFolder(), "RegisterTask", TaskName, xml, 6, null, null, 3, null); // CREATE_OR_UPDATE, LOGON_INTERACTIVE_TOKEN
                return null;
            }
            catch (Exception e) { return Unwrap(e); }
        }

        public static string Uninstall()
        {
            try
            {
                Call(RootFolder(), "DeleteTask", TaskName, 0);
                return null;
            }
            catch (Exception e) { return Unwrap(e); }
        }

        static object RootFolder()
        {
            object service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
            Call(service, "Connect");
            return Call(service, "GetFolder", "\\");
        }

        static object Call(object o, string method, params object[] args)
        {
            return o.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, o, args);
        }

        static string Unwrap(Exception e)
        {
            return (e is TargetInvocationException && e.InnerException != null ? e.InnerException : e).Message;
        }
    }

    // 系统静音（和任务栏音量图标的静音是同一个开关），接口见 mmdeviceapi.h / endpointvolume.h
    static class Sound
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumerator { }

        // 三个接口都只声明到用得着的方法为止，前面的方法用来占住虚表位置，顺序不能变
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            void EnumAudioEndpoints(int dataFlow, uint stateMask, out IntPtr devices);
            void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
            void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            void Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
            void OpenPropertyStore(uint access, out IntPtr properties);
            void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            void RegisterControlChangeNotify(IntPtr notify);
            void UnregisterControlChangeNotify(IntPtr notify);
            void GetChannelCount(out uint count);
            void SetMasterVolumeLevel(float db, IntPtr context);
            void SetMasterVolumeLevelScalar(float level, IntPtr context);
            void GetMasterVolumeLevel(out float db);
            void GetMasterVolumeLevelScalar(out float level);
            void SetChannelVolumeLevel(uint channel, float db, IntPtr context);
            void SetChannelVolumeLevelScalar(uint channel, float level, IntPtr context);
            void GetChannelVolumeLevel(uint channel, out float db);
            void GetChannelVolumeLevelScalar(uint channel, out float level);
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr context);
            void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        // 静音当前的默认输出设备，返回它的 ID；本来就静音时什么也不做，返回 null
        public static string MuteDefault()
        {
            IMMDevice device;
            ((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(0, 0, out device); // eRender, eConsole
            IAudioEndpointVolume volume = VolumeOf(device);
            bool muted;
            volume.GetMute(out muted);
            if (muted) return null;
            string id;
            device.GetId(out id);
            volume.SetMute(true, IntPtr.Zero);
            return id;
        }

        // 按 ID 找回当时静音的设备：息屏期间默认设备可能换过
        public static void Unmute(string id)
        {
            IMMDevice device;
            ((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDevice(id, out device);
            VolumeOf(device).SetMute(false, IntPtr.Zero);
        }

        static IAudioEndpointVolume VolumeOf(IMMDevice device)
        {
            Guid iid = typeof(IAudioEndpointVolume).GUID;
            object volume;
            device.Activate(ref iid, 23, IntPtr.Zero, out volume); // CLSCTX_ALL
            return (IAudioEndpointVolume)volume;
        }
    }

    // 窗口里保存的设置。命令行参数优先于这里
    static class Settings
    {
        public const string WakeAny = "any";
        const string Key = @"HKEY_CURRENT_USER\Software\ScreenOff";

        // "any" 或组合键，如 "ctrl+alt"
        public static string WakeKeys
        {
            get { return Registry.GetValue(Key, "WakeKeys", null) as string ?? WakeAny; }
            set { Registry.SetValue(Key, "WakeKeys", value); }
        }

        public static bool BlockKeyboard
        {
            get { return Convert.ToInt32(Registry.GetValue(Key, "BlockKeyboard", null) ?? 0) != 0; }
            set { Registry.SetValue(Key, "BlockKeyboard", value ? 1 : 0); }
        }

        public static bool Mute
        {
            get { return Convert.ToInt32(Registry.GetValue(Key, "Mute", null) ?? 0) != 0; }
            set { Registry.SetValue(Key, "Mute", value ? 1 : 0); }
        }

        public static int IdleMinutes
        {
            get { return Convert.ToInt32(Registry.GetValue(Key, "IdleMinutes", null) ?? 15); }
            set { Registry.SetValue(Key, "IdleMinutes", value); }
        }

        // 这些程序要求屏幕常亮时不理会，存成用逗号隔开的一串。默认忽略 UU 远程，它连接时会一直要求亮屏
        public static List<string> IdleIgnore
        {
            get { return SplitNames(Registry.GetValue(Key, "IdleIgnore", null) as string ?? "GameViewer, GameViewerServer"); }
            set { Registry.SetValue(Key, "IdleIgnore", string.Join(", ", value.ToArray())); }
        }

        public static List<string> SplitNames(string text)
        {
            List<string> names = new List<string>();
            foreach (string item in text.Split(',', '，', ';', '；'))
                if (item.Trim() != "") names.Add(item.Trim());
            return names;
        }

        // 上次被真实键盘唤醒的时间
        public static DateTime LastKeyWake
        {
            get { return DateTime.FromBinary(Convert.ToInt64(Registry.GetValue(Key, "LastKeyWake", null) ?? 0L)); }
            set { Registry.SetValue(Key, "LastKeyWake", value.ToBinary(), RegistryValueKind.QWord); }
        }
    }

    // 息屏快捷键：开始菜单里一个带快捷键的快捷方式，由资源管理器响应，不需要程序常驻
    static class OffShortcut
    {
        // 文件名用英文：WScript.Shell 在非中文系统上存不了中文文件名
        static readonly string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "ScreenOff Now.lnk");

        // 没设置，或者指向别的位置的 exe（移动过位置），返回空字符串
        public static string Hotkey
        {
            get
            {
                if (!File.Exists(path)) return "";
                dynamic link = Open();
                if (!string.Equals((string)link.TargetPath, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)) return "";
                return KeyBox.Normalize(((string)link.Hotkey).ToLowerInvariant().Split('+'));
            }
            set
            {
                if (value == "") { File.Delete(path); return; }
                dynamic link = Open();
                link.TargetPath = Application.ExecutablePath;
                link.Arguments = "--off " + Program.HotkeyFlag;
                link.WorkingDirectory = Path.GetDirectoryName(Application.ExecutablePath);
                link.Hotkey = value;
                link.Save();
            }
        }

        static dynamic Open()
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            return shell.CreateShortcut(path);
        }
    }

    // 自动息屏：常驻托盘，真实键鼠空闲够久就启动一个息屏进程。两个进程分开，息屏进程出问题不影响这里
    sealed class IdleWatcher : ApplicationContext
    {
        const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValue = "ScreenOff";
        const int TickMs = 5000;
        const int RelistenSeconds = 10;  // 收到真实输入后停听这么久，有人用电脑时几乎不占 CPU
        const int RequesterCacheSeconds = 60;

        readonly NotifyIcon tray = new NotifyIcon();
        readonly ToolStripMenuItem pause = new ToolStripMenuItem("暂停自动息屏");
        readonly Control invoker = new Control();
        DateTime lastInput = DateTime.UtcNow, lastTick = DateTime.UtcNow, requestersRead;
        List<string> requesters; // 正在要求亮屏的程序，null 表示没有
        string loggedRequesters = "";
        bool listening, locked;
        Process off;

        static string RunCommand { get { return "\"" + Application.ExecutablePath + "\" --idle"; } }

        // 开关就是登录启动项本身，常驻程序发现它没了就退出
        public static bool Enabled
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath))
                    return key != null && string.Equals(key.GetValue(RunValue) as string, RunCommand, StringComparison.OrdinalIgnoreCase);
            }
        }

        public static void SetEnabled(bool on)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
            {
                if (on) key.SetValue(RunValue, RunCommand);
                else key.DeleteValue(RunValue, false);
            }
            if (on) Start();
        }

        // 已经在运行的话，新的那个会自己退出
        public static void Start()
        {
            Process.Start(Application.ExecutablePath, "--idle");
        }

        public static void Run()
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\ScreenOff_Idle", out createdNew))
            {
                if (!createdNew) return;
                Program.Watching = true;
                Native.SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Program.Log("自动息屏出错：" + e.Exception.Message); };
                using (IdleWatcher watcher = new IdleWatcher()) Application.Run(watcher);
                Program.Unhook();
            }
        }

        IdleWatcher()
        {
            invoker.CreateControl();
            SystemEvents.SessionSwitch += delegate(object s, SessionSwitchEventArgs e)
            {
                if (e.Reason == SessionSwitchReason.SessionLock) locked = true;
                else if (e.Reason == SessionSwitchReason.SessionUnlock) locked = false;
            };

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("打开设置", null, delegate { OpenSettings(); });
            menu.Items.Add("立即息屏", null, delegate { TurnOff(); });
            pause.CheckOnClick = true;
            menu.Items.Add(pause);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出（打开设置或重新登录时再启动）", null, delegate { ExitThread(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { OpenSettings(); };
            tray.Icon = Program.LoadIcon(SystemInformation.SmallIconSize);
            tray.Visible = true;

            System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
            timer.Interval = TickMs;
            timer.Tick += delegate { Tick(); };
            timer.Start();
            Tick();
        }

        protected override void ExitThreadCore()
        {
            tray.Visible = false; // 不然图标会残留到鼠标划过
            base.ExitThreadCore();
        }

        void Tick()
        {
            if (!Enabled) { ExitThread(); return; }

            DateTime now = DateTime.UtcNow;
            if ((now - lastTick).TotalSeconds > 6 * TickMs / 1000) lastInput = now; // 刚从睡眠醒来，睡着的时间不算空闲
            lastTick = now;

            int minutes = Settings.IdleMinutes;
            string hold = HoldReason();
            if (hold != null)
            {
                lastInput = now;
                StopListening();
            }
            else if (!listening && (now - lastInput).TotalSeconds >= RelistenSeconds)
            {
                listening = true;
                Program.StartListening(OnRealInput);
            }
            string text = "ScreenOff：" + (hold ?? "空闲 " + minutes + " 分钟后息屏");
            tray.Text = text.Length > 63 ? text.Substring(0, 63) : text; // NotifyIcon 的上限

            if ((now - lastInput).TotalMinutes < minutes) return;
            Program.Log("空闲 " + minutes + " 分钟，自动息屏");
            lastInput = now;
            StopListening();
            TurnOff();
        }

        // 现在不该息屏的原因，null 表示可以计时
        string HoldReason()
        {
            if (pause.Checked) return "已暂停自动息屏";
            if (off != null && !off.HasExited || Program.IsScreenOff()) return "正在息屏";
            // 用电池时交给 Windows 按原设置关屏、睡眠，免得把电池耗光
            if (SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline) return "用电池时不自动息屏";
            if (locked) return "锁屏时不自动息屏"; // 锁屏时收不到键鼠，息屏后会唤不醒
            if (Native.GamepadActive()) return "正在用手柄";

            if (!Native.DisplayRequested())
            {
                requesters = null;
                return null;
            }
            if (requesters == null || (DateTime.UtcNow - requestersRead).TotalSeconds > RequesterCacheSeconds)
            {
                requesters = DisplayRequesters();
                requestersRead = DateTime.UtcNow;
                string all = string.Join(", ", requesters.ToArray());
                if (all != loggedRequesters) Program.Log("正在要求亮屏的程序：" + all);
                loggedRequesters = all;
            }
            if (requesters.Count == 0) return "有程序要求亮屏";
            foreach (string name in requesters)
                if (!IsIgnored(name, Settings.IdleIgnore)) return name + " 要求亮屏";
            return null;
        }

        void OnRealInput(string reason, string source, bool keyboard)
        {
            if (!listening) return;
            lastInput = DateTime.UtcNow;
            // 正在原始输入窗口的消息处理里，不能当场销毁它
            invoker.BeginInvoke(new MethodInvoker(StopListening));
        }

        void StopListening()
        {
            if (!listening) return;
            listening = false;
            Program.Unhook();
        }

        void TurnOff()
        {
            // 本进程已经是管理员，子进程不用再提权
            off = Process.Start(Application.ExecutablePath, "--off " + Elevation.ElevatedFlag);
        }

        static void OpenSettings()
        {
            Process.Start("explorer.exe", "\"" + Application.ExecutablePath + "\""); // 让资源管理器启动，设置窗口就是普通权限
        }

        public static bool IsIgnored(string name, List<string> ignored)
        {
            foreach (string item in ignored)
                if (string.Equals(WithoutExe(item), WithoutExe(name), StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static string WithoutExe(string name)
        {
            return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;
        }

        static List<string> DisplayRequesters()
        {
            ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), "/requests");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            using (Process p = Process.Start(psi)) return ParseRequests(p.StandardOutput.ReadToEnd());
        }

        // powercfg /requests 的输出按 "DISPLAY:"、"SYSTEM:" 等分段，每项形如 "[PROCESS] \Device\HarddiskVolume3\...\chrome.exe"，下一行是说明
        static List<string> ParseRequests(string output)
        {
            List<string> names = new List<string>();
            bool inDisplay = false;
            foreach (string raw in output.Split('\n'))
            {
                string line = raw.Trim();
                int end = line.IndexOf(']');
                if (line.StartsWith("[") && end > 0)
                {
                    string name = line.Substring(end + 1).Trim();
                    if (line.StartsWith("[PROCESS]")) name = name.Substring(name.LastIndexOf('\\') + 1);
                    if (inDisplay && !names.Contains(name)) names.Add(name);
                }
                else if (line.EndsWith(":") && line == line.ToUpperInvariant()) inDisplay = line == "DISPLAY:";
            }
            return names;
        }
    }

    // 按下什么组合键就填什么的输入框，全部松开时算输入完成
    sealed class KeyBox : TextBox
    {
        static readonly string[] Modifiers = { "ctrl", "alt", "shift" };

        readonly HashSet<string> held = new HashSet<string>();
        readonly List<string> typed = new List<string>();
        string value = "";

        public string Prompt = "按下组合键"; // 点进来时显示

        public event Action<string> Entered; // 参数如 "ctrl+alt+b"，按 Delete / Backspace 时为空字符串

        public KeyBox()
        {
            ReadOnly = true;
            BackColor = SystemColors.Window;
            ShortcutsEnabled = false;
            ImeMode = ImeMode.Disable; // 中文输入法会把按键变成 ProcessKey
        }

        public string Value
        {
            get { return value; }
            set { this.value = value; ShowKeys(value); }
        }

        // 去掉空项，按 Ctrl、Alt、Shift、其他键的顺序拼起来
        public static string Normalize(IEnumerable<string> names)
        {
            List<string> all = new List<string>(names), ordered = new List<string>();
            foreach (string m in Modifiers) if (all.Contains(m)) ordered.Add(m);
            foreach (string n in all) if (n != "" && !ordered.Contains(n)) ordered.Add(n);
            return string.Join("+", ordered.ToArray());
        }

        // 能直接设成快捷方式的快捷键：至少两个修饰键，加一个普通键
        public static bool IsHotkey(string keys)
        {
            int modifiers = 0, others = 0;
            foreach (string n in keys.Split('+'))
                if (Array.IndexOf(Modifiers, n) >= 0) modifiers++; else others++;
            return modifiers >= 2 && others == 1;
        }

        void ShowKeys(string keys)
        {
            string[] names = keys.Split('+');
            for (int i = 0; i < names.Length; i++)
                if (names[i] != "") names[i] = char.ToUpperInvariant(names[i][0]) + names[i].Substring(1);
            Text = keys == "" ? "未设置" : string.Join(" + ", names);
        }

        static string NameOf(Keys key)
        {
            if (key == Keys.ControlKey) return "ctrl";
            if (key == Keys.Menu) return "alt";
            if (key == Keys.ShiftKey) return "shift";
            if (key >= Keys.A && key <= Keys.Z) return key.ToString().ToLowerInvariant();
            if (key >= Keys.D0 && key <= Keys.D9) return ((char)key).ToString();
            if (key >= Keys.F1 && key <= Keys.F12) return key.ToString().ToLowerInvariant();
            return null;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (held.Count == 0 && (key == Keys.Delete || key == Keys.Back))
            {
                if (Entered != null) Entered("");
                return true;
            }
            string name = NameOf(key);
            if (name == null) return base.ProcessCmdKey(ref msg, keyData); // Tab 等照常处理
            if (held.Add(name))
            {
                typed.Add(name);
                ShowKeys(Normalize(typed));
            }
            return true;
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            string name = NameOf(e.KeyCode);
            if (name != null)
            {
                e.Handled = true; // 不然单独松开 Alt 会激活窗口菜单
                if (held.Remove(name) && held.Count == 0)
                {
                    string keys = Normalize(typed);
                    typed.Clear();
                    ShowKeys(value);
                    if (Entered != null) Entered(keys);
                }
            }
            base.OnKeyUp(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Text = Prompt;
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            // 没按完就切走了：恢复原值
            held.Clear();
            typed.Clear();
            ShowKeys(value);
            base.OnLostFocus(e);
        }
    }

    // 忽略名单窗口：一行一个程序，改动立即保存
    sealed class IgnoreForm : Form
    {
        const int CB_SETCUEBANNER = 0x1703;
        static readonly string[] NotOffered = { "ScreenOff", "explorer", "svchost", "ApplicationFrameHost", "TextInputHost" }; // 有窗口，但不是用户开的程序

        readonly ListBox list = new ListBox();
        readonly ComboBox input = new ComboBox(); // 可以直接输入，也可以从正在运行的程序里选
        readonly Button add = new Button(), remove = new Button();

        public IgnoreForm()
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 9F);
            Text = "忽略这些程序的屏幕常亮请求";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            TableLayoutPanel table = new TableLayoutPanel();
            table.ColumnCount = 2;
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.Padding = new Padding(12);
            Controls.Add(table);

            list.IntegralHeight = false;
            list.Size = new Size(240, 116);
            list.Margin = new Padding(0, 0, 8, 8);
            remove.Text = "删除";
            remove.Size = new Size(72, 27);
            remove.Margin = new Padding(0);
            input.Width = 240;
            input.Margin = new Padding(0, 1, 8, 0);
            add.Text = "添加";
            add.Size = new Size(72, 27);
            add.Margin = new Padding(0);
            Label hint = new Label();
            hint.Text = "不要加播放器和浏览器，否则看视频时也会息屏。";
            hint.ForeColor = SystemColors.GrayText;
            hint.AutoSize = true;
            hint.Margin = new Padding(0, 10, 0, 0);
            table.Controls.Add(list, 0, 0);
            table.Controls.Add(remove, 1, 0);
            table.Controls.Add(input, 0, 1);
            table.Controls.Add(add, 1, 1);
            table.Controls.Add(hint, 0, 2);
            table.SetColumnSpan(hint, 2);

            list.Items.AddRange(Settings.IdleIgnore.ToArray());
            remove.Enabled = false;
            list.SelectedIndexChanged += delegate { remove.Enabled = list.SelectedIndex >= 0; };
            list.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Delete) RemoveSelected(); };
            remove.Click += delegate { RemoveSelected(); };
            input.HandleCreated += delegate { Native.SendMessage(input.Handle, CB_SETCUEBANNER, IntPtr.Zero, "选择或输入程序名"); };
            input.DropDown += delegate { ListRunning(); };
            add.Click += delegate { AddInput(); };
            AcceptButton = add;
            ActiveControl = list; // 焦点在输入框时不显示提示文字
            ResumeLayout(true);
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessDialogKey(keyData);
        }

        List<string> Names()
        {
            List<string> names = new List<string>();
            foreach (string name in list.Items) names.Add(name);
            return names;
        }

        // 下拉框里列出有窗口的程序，已经在名单里的不列
        void ListRunning()
        {
            SortedDictionary<string, bool> running = new SortedDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (Process p in Process.GetProcesses())
                using (p)
                    if (p.MainWindowHandle != IntPtr.Zero && Array.IndexOf(NotOffered, p.ProcessName) < 0 && !IdleWatcher.IsIgnored(p.ProcessName, Names()))
                        running[p.ProcessName] = true;
            input.Items.Clear();
            foreach (string name in running.Keys) input.Items.Add(name);
        }

        void AddInput()
        {
            foreach (string name in Settings.SplitNames(input.Text))
                if (!IdleWatcher.IsIgnored(name, Names())) list.SelectedIndex = list.Items.Add(name);
            input.Text = "";
            input.Focus();
            Settings.IdleIgnore = Names();
        }

        void RemoveSelected()
        {
            int i = list.SelectedIndex;
            if (i < 0) return;
            list.Items.RemoveAt(i);
            list.SelectedIndex = Math.Min(i, list.Items.Count - 1);
            remove.Enabled = list.SelectedIndex >= 0;
            Settings.IdleIgnore = Names();
        }
    }

    // 设置窗口。改动立即保存，没有“确定”按钮；说明放在悬停提示里，用不到的行不显示
    sealed class SettingsForm : Form
    {
        const int BoxWidth = 190;

        readonly TableLayoutPanel table = new TableLayoutPanel();
        readonly ToolTip tips = new ToolTip();
        readonly CheckBox autoOff = new CheckBox();
        readonly NumericUpDown idleMinutes = new NumericUpDown();
        readonly Button ignoreList = new Button();
        readonly ComboBox wakeMode = new ComboBox(); // 0：任何输入，1：只用组合键
        readonly KeyBox wakeBox = new KeyBox();
        readonly CheckBox blockKeyboard = new CheckBox();
        readonly CheckBox mute = new CheckBox();
        readonly KeyBox hotkeyBox = new KeyBox();
        readonly LinkLabel uacLink, warning;
        string hotkeyError, windowsPage;
        int rows;

        public SettingsForm()
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 9F);
            Text = "ScreenOff";
            Icon = Program.LoadIcon(SystemInformation.IconSize);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            tips.AutoPopDelay = 20000;

            table.ColumnCount = 2;
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.Padding = new Padding(16, 16, 16, 12);
            Controls.Add(table);

            Button off = new Button();
            off.Text = "立即息屏";
            off.Font = new Font(Font.FontFamily, 11F);
            off.Height = 42;
            off.Margin = new Padding(0, 0, 0, 10);
            off.Click += delegate
            {
                Process.Start(Application.ExecutablePath, "--off");
                Close();
            };
            AcceptButton = off;
            AddWide(off);

            AddRow("自动息屏", IdleRow(), "看视频、用手柄、用电池或锁屏时不会息屏。\n脚本和远程操作不算在用电脑。");
            ignoreList.Height = 27;
            ignoreList.Click += delegate
            {
                using (IgnoreForm form = new IgnoreForm()) form.ShowDialog(this);
                UpdateRows();
            };
            AddRow("", ignoreList, "有些程序会一直要求屏幕常亮，比如挂机的游戏，这时不会自动息屏。\n加进这个名单的程序除外，它们开着也照样息屏。");
            wakeMode.DropDownStyle = ComboBoxStyle.DropDownList;
            wakeMode.Items.AddRange(new object[] { "动鼠标或按任意键", "只用组合键" });
            AddRow("唤醒方式", wakeMode, "选“只用组合键”，动鼠标或按别的键都不会亮。\n忘了组合键，就再运行一次 ScreenOff，也会亮。");
            AddRow("", wakeBox, "点一下，再按想用的组合键。");
            blockKeyboard.Text = "屏蔽本机键盘";
            blockKeyboard.AutoSize = true;
            AddRow("", blockKeyboard, "息屏时别人按键盘不会影响正在运行的程序，鼠标不屏蔽。\n用 UU 键鼠模式远程时会自动暂停屏蔽。");
            mute.Text = "息屏时静音";
            mute.AutoSize = true;
            AddRow("声音", mute, "亮屏后自动恢复声音。\n息屏前就已经静音的话，亮屏后还是静音。");
            hotkeyBox.Prompt = "按下快捷键，Delete 清除";
            AddRow("快捷键", hotkeyBox, "在任何地方按下就息屏，再按一次唤醒，远程也能用。");

            warning = AddLink("", "", OpenWindowsSettings);
            warning.ForeColor = Color.Firebrick;
            uacLink = AddLink("每次息屏都要确认管理员权限。", "不再询问", delegate { InstallTask(delegate { }); });
            uacLink.Visible = !Elevation.IsInstalled();
            // 没装驱动时会自动改用黑窗口模式，屏幕看着黑但没断电，要让用户知道
            bool hasDriver;
            using (ParsecVdd vdd = ParsecVdd.Open()) hasDriver = vdd != null;
            if (!hasDriver)
                AddLink("没装虚拟显示器驱动，屏幕只变黑、不断电。", "下载驱动", delegate { Process.Start("https://builds.parsec.app/vdd/parsec-vdd-0.41.0.0.exe"); });

            string saved = Settings.WakeKeys;
            wakeBox.Value = saved == Settings.WakeAny ? "ctrl+alt" : saved;
            wakeMode.SelectedIndex = saved == Settings.WakeAny ? 0 : 1;
            blockKeyboard.Checked = Settings.BlockKeyboard;
            mute.Checked = Settings.Mute;
            hotkeyBox.Value = OffShortcut.Hotkey;
            autoOff.Checked = IdleWatcher.Enabled;
            idleMinutes.Value = Math.Max(idleMinutes.Minimum, Math.Min(idleMinutes.Maximum, Settings.IdleMinutes));
            UpdateRows();
            // 勾着却没在运行（从托盘退出过）就启动。没装计划任务时会弹 UAC，就不自动启动了
            if (autoOff.Checked && Elevation.IsInstalled()) IdleWatcher.Start();

            autoOff.AutoCheck = false; // 可能要先过 UAC，成功了才变
            autoOff.Click += delegate { ToggleAutoOff(); };
            idleMinutes.ValueChanged += delegate
            {
                Settings.IdleMinutes = (int)idleMinutes.Value;
                UpdateRows();
            };
            wakeMode.SelectedIndexChanged += delegate { SaveWake(); };
            wakeBox.Entered += delegate(string keys)
            {
                if (keys == "") { wakeMode.SelectedIndex = 0; return; }
                wakeBox.Value = keys;
                SaveWake();
            };
            blockKeyboard.CheckedChanged += delegate { Settings.BlockKeyboard = blockKeyboard.Checked; };
            mute.CheckedChanged += delegate { Settings.Mute = mute.Checked; };
            hotkeyBox.Entered += SaveHotkey;
            Activated += delegate { UpdateRows(); }; // 可能刚去改了 Windows 的设置
            ResumeLayout(true);
        }

        // “空闲 [15] 分钟后”
        Control IdleRow()
        {
            FlowLayoutPanel row = new FlowLayoutPanel();
            row.AutoSize = true;
            row.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            row.WrapContents = false;
            autoOff.Text = "空闲";
            autoOff.AutoSize = true;
            autoOff.Margin = new Padding(0, 3, 0, 0);
            idleMinutes.Minimum = 1;
            idleMinutes.Maximum = 600;
            idleMinutes.Width = 52;
            idleMinutes.Margin = new Padding(0, 0, 2, 0);
            Label after = new Label();
            after.Text = "分钟后";
            after.AutoSize = true;
            after.Margin = new Padding(0, 4, 0, 0);
            row.Controls.AddRange(new Control[] { autoOff, idleMinutes, after });
            return row;
        }

        // 左边标签，右边控件。标签记在 Tag 里，隐藏时一起隐藏
        void AddRow(string text, Control control, string tip)
        {
            Label label = new Label();
            label.Text = text;
            label.AutoSize = true;
            label.Anchor = AnchorStyles.Left;
            label.Margin = new Padding(0, 5, 12, 0); // 和右边控件里的文字对齐
            control.Anchor = AnchorStyles.Left;
            control.Margin = new Padding(0, 5, 0, 5);
            if (!control.AutoSize || control is TextBox) control.Width = BoxWidth;
            control.Tag = label;
            tips.SetToolTip(label, tip);
            tips.SetToolTip(control, tip);
            foreach (Control child in control.Controls) tips.SetToolTip(child, tip);
            // 位置要写死，自动排列的话显示、隐藏某一行时会左右错位
            table.Controls.Add(label, 0, rows);
            table.Controls.Add(control, 1, rows++);
        }

        void AddWide(Control control)
        {
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            table.Controls.Add(control, 0, rows++);
            table.SetColumnSpan(control, 2);
        }

        LinkLabel AddLink(string text, string link, Action click)
        {
            LinkLabel l = new LinkLabel();
            SetLink(l, text, link);
            l.AutoSize = true;
            l.Margin = new Padding(0, 6, 0, 0);
            l.LinkClicked += delegate { click(); };
            AddWide(l);
            return l;
        }

        static void SetLink(LinkLabel l, string text, string link)
        {
            if (l.Text == text + link) return; // 重设会丢掉正在进行的点击，比如从别的窗口直接点过来时
            l.Text = text + link;
            l.LinkArea = new LinkArea(text.Length, link.Length);
        }

        static void ShowRow(Control control, bool visible)
        {
            control.Visible = visible;
            ((Control)control.Tag).Visible = visible;
        }

        void UpdateRows()
        {
            ShowRow(ignoreList, autoOff.Checked);
            ignoreList.Text = "忽略常亮请求的程序（" + Settings.IdleIgnore.Count + "）…";
            ShowRow(wakeBox, wakeMode.SelectedIndex == 1);
            ShowRow(blockKeyboard, wakeMode.SelectedIndex == 1);

            bool locksOnly;
            int saver = Native.ScreenSaverMinutes(out locksOnly), display = Native.DisplayOffMinutes();
            bool saverFirst = saver > 0 && (display == 0 || saver <= display);
            int windows = saverFirst ? saver : display;
            string tip = null;
            if (hotkeyError != null) SetLink(warning, hotkeyError, "");
            else if (autoOff.Checked && windows > 0 && idleMinutes.Value >= windows)
            {
                string what = !saverFirst ? "先关屏" : locksOnly ? "自动锁屏" : "先进屏保";
                SetLink(warning, "Windows 会在空闲 " + windows + " 分钟时" + what + "。", "去设置");
                tip = (saverFirst && locksOnly ? "屏保选了“无”，但“在恢复时显示登录屏幕”还勾着，到时间照样会锁屏。\n取消勾选" : "把它关掉")
                    + "，或者把上面的分钟数填小一点。";
                windowsPage = saverFirst ? "control.exe desk.cpl,,@screensaver" : "ms-settings:powersleep";
            }
            else SetLink(warning, "", "");
            tips.SetToolTip(warning, tip);
            warning.Visible = warning.Text != "";
        }

        void OpenWindowsSettings()
        {
            string[] parts = windowsPage.Split(new char[] { ' ' }, 2);
            Process.Start(parts[0], parts.Length > 1 ? parts[1] : "");
        }

        void ToggleAutoOff()
        {
            if (autoOff.Checked) SetAutoOff(false);
            else if (Elevation.IsInstalled()) SetAutoOff(true);
            // 自动息屏必须以管理员身份常驻，没有计划任务的话每次登录都会弹 UAC
            else InstallTask(delegate { if (Elevation.IsInstalled()) SetAutoOff(true); });
        }

        void SetAutoOff(bool on)
        {
            IdleWatcher.SetEnabled(on);
            autoOff.Checked = IdleWatcher.Enabled;
            UpdateRows();
        }

        void SaveWake()
        {
            Settings.WakeKeys = wakeMode.SelectedIndex == 1 ? wakeBox.Value : Settings.WakeAny;
            UpdateRows();
        }

        void SaveHotkey(string keys)
        {
            hotkeyError = null;
            if (keys != "" && !KeyBox.IsHotkey(keys)) hotkeyError = "快捷键要有两个修饰键，如 Ctrl + Alt + B。";
            else
            {
                try
                {
                    OffShortcut.Hotkey = keys;
                    hotkeyBox.Value = keys;
                }
                catch (Exception e) { hotkeyError = "没保存成功：" + e.Message; }
            }
            UpdateRows();
        }

        // 弹一次 UAC 安装计划任务，结束后调用 done
        void InstallTask(Action done)
        {
            Process p = Elevation.RunAs(new string[] { "--install" });
            if (p == null) return;
            uacLink.Enabled = autoOff.Enabled = false;
            p.SynchronizingObject = this;
            p.Exited += delegate
            {
                uacLink.Visible = !Elevation.IsInstalled();
                uacLink.Enabled = autoOff.Enabled = true;
                done();
            };
            p.EnableRaisingEvents = true;
        }
    }

    static class Program
    {
        const int ArmDelayMs = 1200;     // 进入息屏后这段时间内不响应输入（避免启动时的点击/松开快捷键立刻唤醒）
        const int MoveThreshold = 20;     // 物理鼠标/触摸板累计移动超过这个量才唤醒，防止桌面轻微震动误触
        const int HotkeyGuardSeconds = 8; // 刚被键盘唤醒后这段时间内，快捷键启动的实例不息屏：在本机按息屏快捷键来唤醒时，
                                          // 头一个键就唤醒了，而资源管理器要过 3 秒左右才启动快捷方式，不拦住会又息屏
        const int RemotePauseMinutes = 10; // 这段时间内用过虚拟 HID 键鼠就暂停屏蔽键盘
        const string WakeSignalName = "Local\\ScreenOff_Wake";
        public const string HotkeyFlag = "--hotkey"; // 标记“由息屏快捷键启动”

        static readonly List<OverlayForm> forms = new List<OverlayForm>();
        static readonly Native.HookProc mouseProc = MouseProc; // 静态引用，防止委托被 GC
        static readonly Dictionary<IntPtr, string> deviceNames = new Dictionary<IntPtr, string>();
        static readonly HashSet<IntPtr> ignoredLogged = new HashSet<IntPtr>();
        static readonly string logPath = Path.Combine(Path.GetTempPath(), "ScreenOff.log");
        static IntPtr mouseHook = IntPtr.Zero;
        static RawInputWindow rawInput;
        static Control invoker;
        static VirtualScreen virtualScreen;
        static EventWaitHandle wakeSignal; // 只在能响应唤醒时存在，再次启动的实例靠它判断是否正在息屏
        static HashSet<int> wakeKeys;      // --wake-keys 指定的虚拟键码，null 表示任何真实输入都唤醒
        static readonly HashSet<int> keysDown = new HashSet<int>(); // 真实键盘上正按着的键，只在 wakeKeys 模式下用
        static readonly Native.HookProc keyboardProc = KeyboardProc;
        static IntPtr keyboardHook = IntPtr.Zero;                   // 只在屏蔽本机键盘时安装
        static DateTime lastVirtualHid = DateTime.MinValue;         // 最近一次收到虚拟 HID 键鼠（UU 远程键鼠模式）输入的时间
        static readonly int[] ModifierKeys = { (int)Keys.ControlKey, (int)Keys.Menu, (int)Keys.ShiftKey, (int)Keys.LWin };
        static Action<string, string, bool> onRealInput;            // 收到真实输入时调用：原因、来源、是不是键盘

        public static bool Watching; // 本进程是等待空闲的常驻程序，不是息屏的那个

        static bool armed;
        static bool waking;
        static bool woke;
        static bool lastMouseInjected;
        static long moveAccum;
        static DateTime lastPhysicalMove = DateTime.MinValue;
        static int savedBrightness = -1;
        static string mutedDevice; // 由本程序静音、亮屏后要恢复的设备，null 表示没有

        [STAThread]
        static int Main(string[] args)
        {
            bool dim = true, forceOverlay = false, install = false, uninstall = false, wakeOnly = false, byHotkey = false, triedElevation = false;
            int timeoutSec = 0;
            string wakeText = null;
            bool? blockArg = null, muteArg = null;
            bool idle = false;
            string idleText = null;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--no-dim") dim = false;
                else if (a == "--overlay") forceOverlay = true;
                else if (a == "--timeout" && i + 1 < args.Length) int.TryParse(args[++i], out timeoutSec);
                else if (a == "--wake") wakeOnly = true;
                else if (a == HotkeyFlag) byHotkey = true;
                else if (a == "--wake-keys") wakeText = i + 1 < args.Length ? args[++i].ToLowerInvariant() : "";
                else if (a == "--block-keyboard") blockArg = ReadSwitch(args, ref i);
                else if (a == "--mute") muteArg = ReadSwitch(args, ref i);
                else if (a == "--idle")
                {
                    idle = true;
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) idleText = args[++i].ToLowerInvariant();
                }
                else if (a == "--install") install = true;
                else if (a == "--uninstall") uninstall = true;
                else if (a == Elevation.ElevatedFlag) triedElevation = true;
            }

            bool elevated = Elevation.IsElevated();
            if (install || uninstall)
            {
                if (!elevated)
                {
                    if (triedElevation) MessageBox.Show("需要管理员权限。", "ScreenOff");
                    else Elevation.RunAs(args);
                    return 0;
                }
                string error = install ? Elevation.Install() : Elevation.Uninstall();
                MessageBox.Show(error != null ? "失败：" + error
                    : install ? "已安装计划任务，以后启动 ScreenOff 不再弹 UAC。" : "已删除计划任务。", "ScreenOff");
                return 0;
            }

            if (idle && idleText != null)
            {
                int minutes = 0;
                if (idleText != "off" && (!int.TryParse(idleText, out minutes) || minutes < 1))
                {
                    MessageBox.Show("--idle 后面要写分钟数，例如 --idle 15；写 off 关闭。", "ScreenOff");
                    return 1;
                }
                if (minutes > 0) Settings.IdleMinutes = minutes;
                IdleWatcher.SetEnabled(minutes > 0);
                return 0;
            }
            if (idle)
            {
                if (!elevated && !triedElevation && Elevation.Relaunch(args)) return 0;
                // 普通权限收不到管理员窗口里的键鼠，会把正在用电脑当成空闲
                if (!elevated) { Log("自动息屏需要管理员权限，没有启动"); return 1; }
                IdleWatcher.Run();
                return 0;
            }

            // 正在息屏时再运行一次就是唤醒。放在提权之前，不用弹 UAC
            if (SignalWake() || wakeOnly) return 0;
            if (byHotkey && (DateTime.UtcNow - Settings.LastKeyWake).TotalSeconds < HotkeyGuardSeconds) return 0;

            if (args.Length == 0)
            {
                Native.SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.Run(new SettingsForm());
                return 0;
            }

            if (wakeText == null) wakeText = Settings.WakeKeys;
            if (wakeText != Settings.WakeAny)
            {
                wakeKeys = ParseKeys(wakeText);
                if (wakeKeys == null)
                {
                    // 写错了不能当作没写：用户以为别人唤不醒，实际动一下鼠标就亮
                    MessageBox.Show("唤醒组合键“" + wakeText + "”写法不对。用 + 连接，中间不要空格，例如 ctrl+alt 或 ctrl+shift+f12。\n"
                        + "可用的键：ctrl、alt、shift、win、字母、数字、f1 到 f12；写 any 表示任何输入都唤醒。", "ScreenOff");
                    return 1;
                }
            }

            bool blockKeyboard = wakeKeys != null && (blockArg ?? Settings.BlockKeyboard);

            // 普通权限启动时交给管理员实例；提权失败（UAC 被取消）才以普通权限继续
            if (!elevated && !triedElevation && Elevation.Relaunch(args)) return 0;

            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\ScreenOff_SingleInstance", out createdNew))
            {
                if (!createdNew) return 0;

                // 必须在访问 Screen / 创建窗口之前设置，才能拿到物理像素尺寸和真实 DPI
                try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); }
                catch (EntryPointNotFoundException) { Native.SetProcessDPIAware(); }

                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log("出错：" + e.Exception.Message); Wake(); };
                AppDomain.CurrentDomain.UnhandledException += delegate { RestoreBrightness(); RestoreSound(); };
                // 息屏时关机或注销不会走到下面的 finally，而静音状态重启后还在
                SystemEvents.SessionEnded += delegate { RestoreSound(); };

                try
                {
                    Run(dim, forceOverlay, blockKeyboard, muteArg ?? Settings.Mute, timeoutSec);
                }
                finally
                {
                    Unhook();
                    if (virtualScreen != null) virtualScreen.Stop();
                    RestoreBrightness();
                    RestoreSound();
                    Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
                }
            }
            return 0;
        }

        // --block-keyboard 这类开关：后面可以跟 on 或 off，不跟就是 on
        static bool ReadSwitch(string[] args, ref int i)
        {
            string next = i + 1 < args.Length ? args[i + 1].ToLowerInvariant() : "";
            if (next == "on" || next == "off") i++;
            return next != "off";
        }

        static void Run(bool dim, bool forceOverlay, bool blockKeyboard, bool mute, int timeoutSec)
        {
            // 阻止系统睡眠和自动关屏（关屏在 Modern Standby 机器上会进入待机、断网）
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED | Native.ES_DISPLAY_REQUIRED);

            invoker = new Control();
            invoker.CreateControl();

            if (!forceOverlay) virtualScreen = VirtualScreen.TryStart();
            Log((virtualScreen != null ? "开始：虚拟屏模式" : "开始：黑窗口模式")
                + (Elevation.IsElevated() ? "" : "（未提权：管理员窗口在前台时收不到键鼠，可能唤不醒）"));

            if (virtualScreen == null)
            {
                foreach (Screen s in Screen.AllScreens)
                {
                    OverlayForm f = new OverlayForm(s.Bounds);
                    forms.Add(f);
                    f.Show();
                }
                if (dim)
                {
                    savedBrightness = GetBrightness();
                    if (savedBrightness >= 0) SetBrightness(0);
                }

                // 其他置顶窗口（任务栏等）可能盖上来，定时重新置顶
                System.Windows.Forms.Timer topTimer = new System.Windows.Forms.Timer();
                topTimer.Interval = 2000;
                topTimer.Tick += delegate
                {
                    if (woke) return;
                    foreach (OverlayForm f in forms) f.KeepOnTop();
                };
                topTimer.Start();
            }

            // 也要等显示切换完成：用外接显示器的喇叭时，切换后默认输出设备会变
            if (mute) MuteSound();

            // 显示切换完成后再开始监听：钩子回调在本线程执行，线程卡住太久钩子会被系统摘掉
            StartListening(delegate(string reason, string source, bool keyboard)
            {
                Log("唤醒：" + reason + "，来源 " + source);
                if (keyboard) Settings.LastKeyWake = DateTime.UtcNow;
                RequestWake();
            });
            if (blockKeyboard) keyboardHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, keyboardProc, Native.GetModuleHandle(null), 0);

            System.Windows.Forms.Timer armTimer = new System.Windows.Forms.Timer();
            armTimer.Interval = ArmDelayMs;
            armTimer.Tick += delegate { armTimer.Stop(); armed = true; ListenWakeSignal(); };
            armTimer.Start();

            if (timeoutSec > 0)
            {
                System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
                t.Interval = timeoutSec * 1000;
                t.Tick += delegate { t.Stop(); Log("唤醒：到时间"); RequestWake(); };
                t.Start();
            }

            Application.Run();
        }

        // 开始监听全局键鼠，用 Unhook 停止
        public static void StartListening(Action<string, string, bool> handler)
        {
            onRealInput = handler;
            deviceNames.Clear(); // 常驻时设备可能拔插过，句柄会被别的设备重用
            rawInput = new RawInputWindow();
            rawInput.Input += OnRawInput;
            mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, mouseProc, Native.GetModuleHandle(null), 0);
        }

        // 有没有实例正在息屏
        // 图标编译在 exe 里，见 build.cmd
        public static Icon LoadIcon(Size size)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ScreenOff.ico")) return new Icon(s, size);
        }

        public static bool IsScreenOff()
        {
            try
            {
                EventWaitHandle.OpenExisting(WakeSignalName, EventWaitHandleRights.Synchronize).Dispose();
                return true;
            }
            catch (WaitHandleCannotBeOpenedException) { return false; }
        }

        // 通知正在息屏的实例唤醒。返回 false 表示没有实例在息屏
        static bool SignalWake()
        {
            try
            {
                using (EventWaitHandle signal = EventWaitHandle.OpenExisting(WakeSignalName, EventWaitHandleRights.Modify)) signal.Set();
                return true;
            }
            catch (WaitHandleCannotBeOpenedException) { return false; }
        }

        static void ListenWakeSignal()
        {
            // 管理员进程创建的对象默认不让普通权限进程操作，要显式放行当前用户
            EventWaitHandleSecurity security = new EventWaitHandleSecurity();
            security.AddAccessRule(new EventWaitHandleAccessRule(WindowsIdentity.GetCurrent().User,
                EventWaitHandleRights.FullControl, AccessControlType.Allow));
            bool createdNew;
            wakeSignal = new EventWaitHandle(false, EventResetMode.AutoReset, WakeSignalName, out createdNew, security);
            ThreadPool.RegisterWaitForSingleObject(wakeSignal, delegate
            {
                if (waking) return;
                Log("唤醒：再次运行了 ScreenOff");
                RequestWake();
            }, null, Timeout.Infinite, true);
        }

        // 把 "ctrl+alt" 这样的组合键解析成虚拟键码，写法不对返回 null
        static HashSet<int> ParseKeys(string text)
        {
            HashSet<int> keys = new HashSet<int>();
            foreach (string name in text.ToLowerInvariant().Split('+'))
            {
                int number;
                if (name == "ctrl") keys.Add((int)Keys.ControlKey);
                else if (name == "alt") keys.Add((int)Keys.Menu);
                else if (name == "shift") keys.Add((int)Keys.ShiftKey);
                else if (name == "win") keys.Add((int)Keys.LWin);
                else if (name.Length == 1 && (name[0] >= 'a' && name[0] <= 'z' || name[0] >= '0' && name[0] <= '9'))
                    keys.Add(char.ToUpperInvariant(name[0]));
                else if (name.StartsWith("f") && int.TryParse(name.Substring(1), out number) && number >= 1 && number <= 12)
                    keys.Add((int)Keys.F1 + number - 1);
                else return null;
            }
            return keys;
        }

        // 记录真实键盘的按下/松开，返回这一下之后组合键是否已全部按住
        static bool WakeKeysHeld(int vkey, bool down)
        {
            // 原始输入里左右 Ctrl / Alt / Shift 是同一个键码，只有 Win 键分左右
            if (vkey == (int)Keys.RWin) vkey = (int)Keys.LWin;
            if (!down)
            {
                keysDown.Remove(vkey);
                return false;
            }
            keysDown.Add(vkey);
            return wakeKeys.IsSubsetOf(keysDown);
        }

        static IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && armed && !waking
                && ShouldBlockKey(Marshal.ReadInt32(lParam, 0), (uint)Marshal.ReadInt32(lParam, 8))) // KBDLLHOOKSTRUCT.vkCode / flags
                return new IntPtr(1);
            return Native.CallNextHookEx(keyboardHook, nCode, wParam, lParam);
        }

        // 钩子里不知道按键来自哪个设备，而且拦下的键不会再产生原始输入，所以：
        // - 注入的（脚本、Moonlight、UU 触屏软键盘）放行
        // - UU 键鼠模式走虚拟 HID，和真实键盘分不开。最近用过它就全部放行，宁可漏拦也不能拦掉远程的键盘
        // - 唤醒组合键放行，由原始输入判断是不是真实键盘按的
        static bool ShouldBlockKey(int vkey, uint flags)
        {
            // 松开一律放行，免得息屏前按下的键卡住
            if ((flags & (Native.LLKHF_INJECTED | Native.LLKHF_UP)) != 0) return false;
            if ((DateTime.UtcNow - lastVirtualHid).TotalMinutes < RemotePauseMinutes) return false;

            // 钩子里的修饰键分左右，换成和 wakeKeys 一样不分左右的键码
            bool modifier = true;
            if (vkey == (int)Keys.RWin) vkey = (int)Keys.LWin;
            if (vkey == (int)Keys.LControlKey || vkey == (int)Keys.RControlKey) vkey = (int)Keys.ControlKey;
            else if (vkey == (int)Keys.LMenu || vkey == (int)Keys.RMenu) vkey = (int)Keys.Menu;
            else if (vkey == (int)Keys.LShiftKey || vkey == (int)Keys.RShiftKey) vkey = (int)Keys.ShiftKey;
            else modifier = vkey == (int)Keys.LWin;

            if (!wakeKeys.Contains(vkey)) return true;
            if (modifier) return false;
            // 组合键里的普通键，要修饰键都按住了才放行，不然单独按它会传给程序
            foreach (int k in ModifierKeys)
                if (wakeKeys.Contains(k) && !keysDown.Contains(k)) return true;
            return false;
        }

        // 只用来记下最近一次鼠标事件是不是程序注入的：精确式触摸板的原始输入不带设备句柄，
        // 和 SendInput 注入的输入在原始输入里分不开，要靠这个标记区分
        static IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                uint flags = (uint)Marshal.ReadInt32(lParam, 12); // MSLLHOOKSTRUCT.flags
                lastMouseInjected = (flags & (Native.LLMHF_INJECTED | Native.LLMHF_LOWER_IL_INJECTED)) != 0;
            }
            return Native.CallNextHookEx(mouseHook, nCode, wParam, lParam);
        }

        static void OnRawInput(IntPtr hRawInput)
        {
            if (!armed && !Watching || waking) return;

            uint headerSize = (uint)(8 + 2 * IntPtr.Size); // RAWINPUTHEADER
            uint size = 0;
            Native.GetRawInputData(hRawInput, Native.RID_INPUT, IntPtr.Zero, ref size, headerSize);
            if (size == 0) return;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (Native.GetRawInputData(hRawInput, Native.RID_INPUT, buf, ref size, headerSize) == uint.MaxValue) return;
                int type = Marshal.ReadInt32(buf, 0);
                IntPtr device = Marshal.ReadIntPtr(buf, 8);
                int data = (int)headerSize;

                string source;
                if (device == IntPtr.Zero)
                {
                    // 没有设备句柄：键盘是注入的；鼠标可能是注入的，也可能是精确式触摸板
                    if (type != Native.RIM_TYPEMOUSE || lastMouseInjected)
                    {
                        LogIgnoredOnce(device, "程序注入的输入");
                        return;
                    }
                    source = "精确式触摸板";
                }
                else
                {
                    source = DeviceName(device);
                    if (IsVirtualInputDevice(source))
                    {
                        if (IsVirtualHid(source)) lastVirtualHid = DateTime.UtcNow;
                        LogIgnoredOnce(device, "虚拟键鼠 " + source);
                        return;
                    }
                }

                string reason = null;
                if (type == Native.RIM_TYPEKEYBOARD)
                {
                    int flags = Marshal.ReadInt16(buf, data + 2) & 0xFFFF;
                    int vkey = Marshal.ReadInt16(buf, data + 6) & 0xFFFF;
                    bool down = (flags & Native.RI_KEY_BREAK) == 0;
                    if (vkey == 0xFF) return;
                    if (wakeKeys == null) { if (down) reason = "按键"; }
                    else if (WakeKeysHeld(vkey, down)) reason = "组合键";
                }
                else if (type == Native.RIM_TYPEMOUSE && wakeKeys == null)
                {
                    int usFlags = Marshal.ReadInt16(buf, data) & 0xFFFF;
                    int buttons = Marshal.ReadInt16(buf, data + 4) & 0xFFFF;
                    int dx = Marshal.ReadInt32(buf, data + 12), dy = Marshal.ReadInt32(buf, data + 16);
                    if ((buttons & Native.RI_MOUSE_PRESS_OR_WHEEL) != 0) reason = "鼠标按键/滚轮";
                    else if ((usFlags & Native.MOUSE_MOVE_ABSOLUTE) != 0) reason = "绝对坐标指针";
                    else
                    {
                        DateTime now = DateTime.UtcNow;
                        if ((now - lastPhysicalMove).TotalMilliseconds > 1000) moveAccum = 0;
                        lastPhysicalMove = now;
                        moveAccum += Math.Abs(dx) + Math.Abs(dy);
                        if (moveAccum >= MoveThreshold) reason = "鼠标移动";
                    }
                }
                if (reason == null) return;

                onRealInput(reason, source, type == Native.RIM_TYPEKEYBOARD);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        static string DeviceName(IntPtr device)
        {
            string name;
            if (deviceNames.TryGetValue(device, out name)) return name;
            name = "";
            uint chars = 0;
            Native.GetRawInputDeviceInfo(device, Native.RIDI_DEVICENAME, IntPtr.Zero, ref chars);
            if (chars > 0)
            {
                IntPtr p = Marshal.AllocHGlobal((int)chars * 2 + 2);
                try
                {
                    if (Native.GetRawInputDeviceInfo(device, Native.RIDI_DEVICENAME, p, ref chars) != uint.MaxValue)
                        name = Marshal.PtrToStringUni(p) ?? "";
                }
                finally { Marshal.FreeHGlobal(p); }
            }
            deviceNames[device] = name;
            return name;
        }

        // 不算真实输入的设备：
        // - VHF 虚拟 HID（UU 远程键鼠模式的 UUYCInput 等）
        // - ROOT 下枚举的软件设备（飞智虚拟键鼠等）
        // - 不是标准设备接口路径的伪设备，如 \\?\Microsoft Keyboard RID\0
        //   （触摸键盘 / 文本输入，UU 远程触屏模式的软键盘走这里）。真实设备的路径形如 \\?\HID#VID_xxx#...#{GUID}，前缀之后没有反斜杠
        static bool IsVirtualInputDevice(string name)
        {
            if (IsVirtualHid(name)) return true;
            string rest = name.StartsWith(@"\\?\") ? name.Substring(4) : name;
            return rest.IndexOf('\\') >= 0;
        }

        static bool IsVirtualHid(string name)
        {
            string n = name.ToUpperInvariant();
            return n.Contains("VHF") || n.Contains("ROOT#") || n.Contains("ROOT&");
        }

        static void RequestWake()
        {
            if (waking) return;
            waking = true;
            invoker.BeginInvoke(new MethodInvoker(Wake));
        }

        static void Wake()
        {
            if (woke) return;
            woke = true;
            waking = true;

            foreach (OverlayForm f in forms)
            {
                try { f.Hide(); } catch (Exception) { }
            }
            RestoreBrightness();

            // 切回内屏可能要一两秒，放到后台线程，保证鼠标钩子回调不被卡住
            Thread restore = null;
            if (virtualScreen != null)
            {
                VirtualScreen vs = virtualScreen;
                restore = new Thread(delegate() { vs.Stop(); });
                restore.Start();
            }

            System.Windows.Forms.Timer exitTimer = new System.Windows.Forms.Timer();
            exitTimer.Interval = 200;
            exitTimer.Tick += delegate
            {
                if (restore != null && restore.IsAlive) return;
                exitTimer.Stop();
                Unhook();
                Application.ExitThread();
            };
            exitTimer.Start();
        }

        public static void Unhook()
        {
            if (mouseHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(mouseHook); mouseHook = IntPtr.Zero; }
            if (keyboardHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(keyboardHook); keyboardHook = IntPtr.Zero; }
            if (rawInput != null) { rawInput.DestroyHandle(); rawInput = null; }
        }

        // 每个被忽略的来源只记一次，方便确认远程软件的输入确实被挡住了
        static void LogIgnoredOnce(IntPtr device, string what)
        {
            if (!Watching && ignoredLogged.Add(device)) Log("忽略：" + what);
        }

        public static void Log(string message)
        {
            try { File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine); }
            catch (Exception) { }
        }

        static void MuteSound()
        {
            try
            {
                mutedDevice = Sound.MuteDefault();
                Log(mutedDevice != null ? "已静音" : "本来就是静音，亮屏后不恢复");
            }
            catch (Exception e) { Log("没能静音：" + e.Message); } // 比如没有输出设备
        }

        static void RestoreSound()
        {
            string id = mutedDevice;
            mutedDevice = null;
            if (id == null) return;
            try
            {
                Sound.Unmute(id);
                Log("已恢复声音");
            }
            catch (Exception e) { Log("没能恢复声音：" + e.Message); } // 比如蓝牙耳机已经断开
        }

        static void RestoreBrightness()
        {
            int level = savedBrightness;
            savedBrightness = -1;
            if (level >= 0) SetBrightness(level);
        }

        static int GetBrightness()
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("root\\WMI",
                    "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        using (o) return Convert.ToInt32(o["CurrentBrightness"]);
                    }
                }
            }
            catch (Exception) { }
            return -1;
        }

        static void SetBrightness(int level)
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("root\\WMI",
                    "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        using (o) o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)level });
                    }
                }
            }
            catch (Exception) { }
        }
    }
}
