using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SilentDeskPet.Platform
{
    internal static class Win32
    {
        internal const int GwlExStyle = -20;
        internal const long ExTransparent = 0x20, ExToolWindow = 0x80, ExAppWindow = 0x40000,
            ExNoActivate = 0x08000000, ExLayered = 0x80000;
        internal const uint LayerAlpha = 2;
        internal const uint SwpNoSize = 1, SwpNoMove = 2, SwpNoZOrder = 4,
            SwpNoActivate = 0x10, SwpFrameChanged = 0x20;
        internal const uint WmInput = 0xff, WmDisplayChange = 0x7e, WmDpiChanged = 0x2e0, WmSettingChange = 0x1a,
            WmWtsSessionChange = 0x2b1, WmPowerBroadcast = 0x218,
            WmClose = 0x10, WmMouseActivate = 0x21, WmNcDestroy = 0x82, TrayMessage = 0x8031;
        internal const uint RawInputSink = 0x100, RawInputRemove = 1;
        internal const uint WmLButtonDown = 0x201, WmRButtonDown = 0x204;
        internal static readonly IntPtr Topmost = new IntPtr(-1), NotTopmost = new IntPtr(-2);

        [StructLayout(LayoutKind.Sequential)]
        internal struct Point { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct MonitorInfo
        {
            public uint Size;
            public Rect Bounds, Work;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct LastInput { public uint Size, Tick; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct RawInputDevice { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct NotifyIcon
        {
            public uint Size;
            public IntPtr Window;
            public uint Id, Flags, Callback;
            public IntPtr Icon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
            public uint State, StateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
            public uint Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
            public uint InfoFlags;
            public Guid Guid;
            public IntPtr BalloonIcon;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        internal delegate IntPtr SubclassProc(IntPtr hwnd, uint message, UIntPtr wParam,
            IntPtr lParam, UIntPtr subclassId, UIntPtr referenceData);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        internal delegate bool MonitorProc(IntPtr monitor, IntPtr hdc, ref Rect rect, IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        internal delegate bool WindowEnumProc(IntPtr hwnd, IntPtr data);

        [DllImport("user32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("shcore")] internal static extern int GetProcessDpiAwareness(IntPtr process, out int value);
        [DllImport("user32", SetLastError = true)] internal static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32")] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint colorKey, out byte alpha, out uint flags);
        [DllImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32")] internal static extern IntPtr GetWindow(IntPtr hwnd, uint command);
        [DllImport("user32")] internal static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
        internal static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder className, int maxCount);
        [DllImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool EnumWindows(WindowEnumProc callback, IntPtr data);
        [DllImport("dwmapi")] internal static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attribute, out Rect rect, uint size);
        [DllImport("dwmapi", EntryPoint = "DwmGetWindowAttribute")]
        internal static extern int DwmGetWindowCloaked(IntPtr hwnd, uint attribute, out int value, uint size);
        [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("kernel32")] internal static extern uint GetCurrentThreadId();
        [DllImport("kernel32")] internal static extern uint GetCurrentProcessId();
        [DllImport("kernel32")] internal static extern ulong GetTickCount64();
        [DllImport("kernel32")] private static extern void SetLastError(uint error);
        [DllImport("user32", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int index);
        [DllImport("user32", EntryPoint = "GetWindowLongW", SetLastError = true)]
        private static extern int GetWindowLong32(IntPtr hwnd, int index);
        [DllImport("user32", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hwnd, int index, IntPtr value);
        [DllImport("user32", EntryPoint = "SetWindowLongW", SetLastError = true)]
        private static extern int SetWindowLong32(IntPtr hwnd, int index, int value);
        internal static long GetExStyle(IntPtr hwnd) => IntPtr.Size == 8
            ? GetWindowLongPtr64(hwnd, GwlExStyle).ToInt64() : (uint)GetWindowLong32(hwnd, GwlExStyle);
        internal static void SetExStyle(IntPtr hwnd, long value)
        {
            SetLastError(0);
            long previous = IntPtr.Size == 8 ? SetWindowLongPtr64(hwnd, GwlExStyle, new IntPtr(value)).ToInt64()
                : SetWindowLong32(hwnd, GwlExStyle, unchecked((int)value));
            int error = Marshal.GetLastWin32Error();
            // Changing a zero style can succeed while a synchronous window callback sets last-error.
            if (previous == 0 && error != 0 && (!IsWindow(hwnd) || GetExStyle(hwnd) != value))
                throw new Win32Exception(error);
        }
        [DllImport("user32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetCursorPos(out Point point);
        [DllImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetLastInputInfo(ref LastInput info);
        [DllImport("user32")] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorProc callback, IntPtr data);
        [DllImport("user32", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("shcore")] internal static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
        [DllImport("comctl32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc callback, UIntPtr id, UIntPtr data);
        [DllImport("comctl32")] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc callback, UIntPtr id);
        [DllImport("comctl32")]
        internal static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam);
        [DllImport("user32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool RegisterRawInputDevices([In] RawInputDevice[] devices, uint count, uint size);
        [DllImport("user32", SetLastError = true)]
        internal static extern uint GetRegisteredRawInputDevices([Out] RawInputDevice[] devices, ref uint count, uint size);
        [DllImport("user32", SetLastError = true)]
        internal static extern uint GetRawInputData(IntPtr input, uint command, [Out] byte[] data, ref uint size, uint headerSize);
        [DllImport("wtsapi32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WTSRegisterSessionNotification(IntPtr hwnd, uint flags);
        [DllImport("wtsapi32")] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WTSUnRegisterSessionNotification(IntPtr hwnd);
        [DllImport("shell32", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool ShellNotifyIcon(uint message, ref NotifyIcon data);
        [DllImport("user32", EntryPoint = "LoadIconW")] internal static extern IntPtr LoadIcon(IntPtr module, IntPtr name);
        [DllImport("shell32", EntryPoint = "ExtractIconExW", CharSet = CharSet.Unicode)]
        internal static extern uint ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, uint icons);
        [DllImport("user32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DestroyIcon(IntPtr icon);
        [DllImport("user32", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
        internal static extern uint RegisterWindowMessage(string name);
        [DllImport("user32")] internal static extern IntPtr CreatePopupMenu();
        [DllImport("user32", EntryPoint = "AppendMenuW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string text);
        [DllImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32")]
        internal static extern uint TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);
        [DllImport("user32")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32", EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool PostMessage(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam);
        [DllImport("advapi32", EntryPoint = "RegCreateKeyExW", CharSet = CharSet.Unicode)]
        internal static extern int RegCreateKeyEx(IntPtr root, string subKey, uint reserved, string keyClass,
            uint options, uint access, IntPtr security, out IntPtr key, out uint disposition);
        [DllImport("advapi32", EntryPoint = "RegOpenKeyExW", CharSet = CharSet.Unicode)]
        internal static extern int RegOpenKeyEx(IntPtr root, string subKey, uint options, uint access, out IntPtr key);
        [DllImport("advapi32", EntryPoint = "RegSetValueExW", CharSet = CharSet.Unicode)]
        internal static extern int RegSetValueEx(IntPtr key, string name, uint reserved, uint type, byte[] data, uint size);
        [DllImport("advapi32", EntryPoint = "RegDeleteValueW", CharSet = CharSet.Unicode)]
        internal static extern int RegDeleteValue(IntPtr key, string name);
        [DllImport("advapi32")] internal static extern int RegCloseKey(IntPtr key);
    }
}
