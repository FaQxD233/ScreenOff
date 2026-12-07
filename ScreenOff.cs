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
// 每次唤醒原因记在 %TEMP%\ScreenOff.log。
//
// 管理员权限：普通权限的进程在管理员窗口（Clash Party、任务管理器等）位于前台时收不到任何键鼠输入（UIPI），
// 会唤不醒。所以总是以管理员身份运行：优先用 --install 注册的计划任务提权（不弹 UAC），没有就弹 UAC。
//
// 编译（系统自带 .NET Framework 编译器）：
//   C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /out:ScreenOff.exe /r:System.Management.dll ScreenOff.cs
//
// 参数：
//   --overlay       强制用黑窗口模式
//   --no-dim        黑窗口模式下不调亮度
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
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace ScreenOff
{
    static class Native
    {
        public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        public const int WH_MOUSE_LL = 14;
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

            Native.DEVMODE cur = NewDevMode();
            if (Native.EnumDisplaySettings(gdi, Native.ENUM_CURRENT_SETTINGS, ref cur)
                && cur.dmPelsWidth == width && cur.dmPelsHeight == height) return;

            int bestHz = 0;
            Native.DEVMODE dm = NewDevMode();
            for (int m = 0; Native.EnumDisplaySettings(gdi, m, ref dm); m++)
            {
                if (dm.dmPelsWidth != width || dm.dmPelsHeight != height) continue;
                if (dm.dmDisplayFrequency <= hz && dm.dmDisplayFrequency > bestHz) bestHz = dm.dmDisplayFrequency;
            }
            if (bestHz == 0) return;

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
            return RunTask(string.Join(" ", args)) || RunAs(args);
        }

        public static bool RunAs(string[] args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, ElevatedFlag + " " + string.Join(" ", args));
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                Process.Start(psi);
                return true;
            }
            catch (Win32Exception) { return false; }
        }

        static bool RunTask(string args)
        {
            try
            {
                object task = Call(RootFolder(), "GetTask", TaskName);
                // 任务指向的不是当前这个 exe（移动过位置）就不用，免得启动旧版本
                string xml = (string)task.GetType().InvokeMember("Xml", BindingFlags.GetProperty, null, task, null);
                if (xml.IndexOf(SecurityElement.Escape(Application.ExecutablePath), StringComparison.OrdinalIgnoreCase) < 0) return false;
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

    static class Program
    {
        const int ArmDelayMs = 1200;     // 进入息屏后这段时间内不响应输入（避免启动时的点击/松开快捷键立刻唤醒）
        const int MoveThreshold = 20;     // 物理鼠标/触摸板累计移动超过这个量才唤醒，防止桌面轻微震动误触

        static readonly List<OverlayForm> forms = new List<OverlayForm>();
        static readonly Native.HookProc mouseProc = MouseProc; // 静态引用，防止委托被 GC
        static readonly Dictionary<IntPtr, string> deviceNames = new Dictionary<IntPtr, string>();
        static readonly HashSet<IntPtr> ignoredLogged = new HashSet<IntPtr>();
        static readonly string logPath = Path.Combine(Path.GetTempPath(), "ScreenOff.log");
        static IntPtr mouseHook = IntPtr.Zero;
        static RawInputWindow rawInput;
        static Control invoker;
        static VirtualScreen virtualScreen;

        static bool armed;
        static bool waking;
        static bool woke;
        static bool lastMouseInjected;
        static long moveAccum;
        static DateTime lastPhysicalMove = DateTime.MinValue;
        static int savedBrightness = -1;

        [STAThread]
        static int Main(string[] args)
        {
            bool dim = true, forceOverlay = false, install = false, uninstall = false, triedElevation = false;
            int timeoutSec = 0;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--no-dim") dim = false;
                else if (a == "--overlay") forceOverlay = true;
                else if (a == "--timeout" && i + 1 < args.Length) int.TryParse(args[++i], out timeoutSec);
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
                AppDomain.CurrentDomain.UnhandledException += delegate { RestoreBrightness(); };

                try
                {
                    Run(dim, forceOverlay, timeoutSec);
                }
                finally
                {
                    Unhook();
                    if (virtualScreen != null) virtualScreen.Stop();
                    RestoreBrightness();
                    Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
                }
            }
            return 0;
        }

        static void Run(bool dim, bool forceOverlay, int timeoutSec)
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

            // 显示切换完成后再开始监听：钩子回调在本线程执行，线程卡住太久钩子会被系统摘掉
            rawInput = new RawInputWindow();
            rawInput.Input += OnRawInput;
            mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, mouseProc, Native.GetModuleHandle(null), 0);

            System.Windows.Forms.Timer armTimer = new System.Windows.Forms.Timer();
            armTimer.Interval = ArmDelayMs;
            armTimer.Tick += delegate { armTimer.Stop(); armed = true; };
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
            if (!armed || waking) return;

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
                        LogIgnoredOnce(device, "虚拟键鼠 " + source);
                        return;
                    }
                }

                string reason = null;
                if (type == Native.RIM_TYPEKEYBOARD)
                {
                    int flags = Marshal.ReadInt16(buf, data + 2) & 0xFFFF;
                    int vkey = Marshal.ReadInt16(buf, data + 6) & 0xFFFF;
                    if ((flags & Native.RI_KEY_BREAK) == 0 && vkey != 0xFF) reason = "按键";
                }
                else if (type == Native.RIM_TYPEMOUSE)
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

                Log("唤醒：" + reason + "，来源 " + source);
                RequestWake();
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
            string n = name.ToUpperInvariant();
            if (n.Contains("VHF") || n.Contains("ROOT#") || n.Contains("ROOT&")) return true;
            string rest = n.StartsWith(@"\\?\") ? n.Substring(4) : n;
            return rest.IndexOf('\\') >= 0;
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

        static void Unhook()
        {
            if (mouseHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(mouseHook); mouseHook = IntPtr.Zero; }
            if (rawInput != null) { rawInput.DestroyHandle(); rawInput = null; }
        }

        // 每个被忽略的来源只记一次，方便确认远程软件的输入确实被挡住了
        static void LogIgnoredOnce(IntPtr device, string what)
        {
            if (ignoredLogged.Add(device)) Log("忽略：" + what);
        }

        static void Log(string message)
        {
            try { File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine); }
            catch (Exception) { }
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
