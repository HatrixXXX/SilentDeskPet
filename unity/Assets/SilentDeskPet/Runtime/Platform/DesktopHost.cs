using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using SilentDeskPet.Core;

namespace SilentDeskPet.Platform
{
    public sealed class DesktopHost : IDesktopHost
    {
        private static readonly Dictionary<IntPtr, DesktopHost> Hosts = new Dictionary<IntPtr, DesktopHost>();
        private static readonly Win32.SubclassProc WindowCallback = WindowProcedure;
        private static readonly Win32.MonitorProc MonitorCallback = EnumerateMonitor;
        private static readonly Win32.WindowEnumProc SurfaceCallback = EnumerateSurface;
        private static readonly UIntPtr SubclassId = new UIntPtr(0x534450);
        private readonly Queue<Action> pending = new Queue<Action>();
        private readonly byte[] rawBuffer = new byte[128];
        private readonly IdleTimeTracker idleClock = new IdleTimeTracker();
        private IReadOnlyList<DisplayInfo> displays = new DisplayInfo[0];
        private IReadOnlyList<DesktopSurface> surfaces = new DesktopSurface[0];
        private Dictionary<string, string> menuLabels = new Dictionary<string, string>();
        private ulong lastSurfaceScan;
        private IntPtr window;
        private int ownerThread;
        private long originalExStyle;
        private bool closeRequested, initialized, disposed, destroying, interactive, locked, sleeping;
        private bool sessionRegistered, rawRegistered, trayAdded, trayVersion4, displayDirty, trayDirty, menuRequested;
        private uint taskbarCreated;
        private Win32.RawInputDevice? previousKeyboard, previousMouse;
        private bool mouseRegistered;
        private Win32.NotifyIcon tray;
        private IntPtr trayIcon;
        private bool ownsTrayIcon;
        private bool pendingLeftPress, pendingRightPress;
        private DesktopPoint pendingLeftPoint, pendingRightPoint;

        public IReadOnlyList<DisplayInfo> Displays => displays;
        public IReadOnlyList<DesktopSurface> Surfaces => surfaces;
        public DesktopRect VirtualBounds { get; private set; }
        public DesktopPoint Cursor { get; private set; }
        public double IdleSeconds { get; private set; }
        public bool IsSuspended => locked || sleeping;
        public bool KeyboardCaptureAvailable => rawRegistered;
        public bool SessionNotificationsAvailable => sessionRegistered;
        public bool TrayAvailable => trayAdded;
        public IntPtr WindowHandle => window;
        public event Action<double> KeyboardPulse;
        public event Action<DesktopPoint, int> Wheel;
        public event Action DisplayChanged;
        public event Action<DesktopCommand> TrayCommand;

        public void Initialize(IntPtr hwnd)
        {
            if (disposed) throw new ObjectDisposedException(nameof(DesktopHost));
            if (initialized) throw new InvalidOperationException("Desktop host is already initialized.");
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) throw new PlatformNotSupportedException();
#if UNITY_EDITOR
            throw new InvalidOperationException("Use NullDesktopHost inside the Unity Editor.");
#else
            uint process;
            uint nativeThread = Win32.GetWindowThreadProcessId(hwnd, out process);
            if (hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd) || process != Win32.GetCurrentProcessId())
                throw new ArgumentException("Expected a live window belonging to this process.", nameof(hwnd));
            if (nativeThread != Win32.GetCurrentThreadId())
                throw new InvalidOperationException("Initialize must run on the window owning thread.");
            if (Hosts.ContainsKey(hwnd)) throw new InvalidOperationException("Window already has a desktop host.");
            window = hwnd;
            ownerThread = Environment.CurrentManagedThreadId;
            originalExStyle = Win32.GetExStyle(window);
            Hosts.Add(window, this);
            if (!Win32.SetWindowSubclass(window, WindowCallback, SubclassId, UIntPtr.Zero))
            {
                Hosts.Remove(window);
                window = IntPtr.Zero;
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not subclass the player window.");
            }
            initialized = true;
            try
            {
                taskbarCreated = Win32.RegisterWindowMessage("TaskbarCreated");
                SetInteractive(false);
                RefreshDisplays();
                rawRegistered = RegisterInput(6, out previousKeyboard);
                mouseRegistered = RegisterInput(2, out previousMouse);
                sessionRegistered = Win32.WTSRegisterSessionNotification(window, 0);
                AddTrayIcon();
                Tick();
            }
            catch { Dispose(); throw; }
#endif
        }

        public void Tick()
        {
            CheckThread();
            if (window == IntPtr.Zero) return;
            using (new PhysicalCoordinates(true))
            {
                Win32.Point cursor;
                if (Win32.GetCursorPos(out cursor)) Cursor = new DesktopPoint(cursor.X, cursor.Y);
            }
            UpdateIdle();
            if (displayDirty) { displayDirty = false; RefreshDisplays(); DisplayChanged?.Invoke(); }
            ulong tick = Win32.GetTickCount64();
            if (lastSurfaceScan == 0 || tick - lastSurfaceScan >= 250)
            { lastSurfaceScan = tick; RefreshSurfaces(); }
            if (trayDirty) { trayDirty = false; AddTrayIcon(); }
            if (menuRequested) { menuRequested = false; ShowTrayMenu(); }
            int available = pending.Count;
            while (available-- > 0 && !disposed && pending.Count > 0) pending.Dequeue()();
        }

        public bool ConsumePointerPress(int button, out DesktopPoint point)
        {
            CheckThread();
            if (button == 0 && pendingLeftPress)
            {
                pendingLeftPress = false; point = pendingLeftPoint; return true;
            }
            if (button == 1 && pendingRightPress)
            {
                pendingRightPress = false; point = pendingRightPoint; return true;
            }
            point = default(DesktopPoint); return false;
        }

        public string GetDisplayDiagnostics()
        {
            CheckThread();
            int awareness = -1;
            try { if (Win32.GetProcessDpiAwareness(IntPtr.Zero, out awareness) != 0) awareness = -1; }
            catch (DllNotFoundException) { awareness = -1; }
            catch (EntryPointNotFoundException) { awareness = -1; }
            Win32.Rect wr;
            using (new PhysicalCoordinates(true)) Win32.GetWindowRect(window, out wr);
            var result = new StringBuilder(string.Format(CultureInfo.InvariantCulture,
                "dpiAwareness={0} virtual=({1},{2} {3}x{4}) win=({5},{6}..{7},{8} {9}x{10}) displays=[",
                awareness, VirtualBounds.X, VirtualBounds.Y, VirtualBounds.Width, VirtualBounds.Height,
                wr.Left, wr.Top, wr.Right, wr.Bottom, wr.Right - wr.Left, wr.Bottom - wr.Top));
            for (int i = 0; i < displays.Count; i++)
            {
                if (i > 0) result.Append(',');
                var display = displays[i];
                result.AppendFormat(CultureInfo.InvariantCulture, "{0}:{1}x{2}@{3}",
                    display.Id, display.Bounds.Width, display.Bounds.Height, display.Dpi);
            }
            return result.Append(']').ToString();
        }

        public void MoveResizeToVirtualDesktop()
        {
            CheckWindow();
            var bounds = VirtualBounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            using (new PhysicalCoordinates(true))
                if (!Win32.SetWindowPos(window, IntPtr.Zero, (int)bounds.X, (int)bounds.Y,
                    (int)bounds.Width, (int)bounds.Height, Win32.SwpNoZOrder | Win32.SwpNoActivate))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public void SetClickThrough(bool enabled)
        {
            CheckWindow();
            ChangeStyle(Win32.ExTransparent, enabled ? Win32.ExTransparent : 0);
        }

        public void SetTopmost(bool enabled)
        {
            CheckWindow();
            if (!Win32.SetWindowPos(window, enabled ? Win32.Topmost : Win32.NotTopmost, 0, 0, 0, 0,
                Win32.SwpNoMove | Win32.SwpNoSize | Win32.SwpNoActivate))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public void SetInteractive(bool enabled)
        {
            CheckWindow();
            interactive = enabled;
            ChangeStyle(Win32.ExNoActivate | Win32.ExToolWindow | Win32.ExAppWindow,
                Win32.ExToolWindow | (enabled ? 0 : Win32.ExNoActivate));
        }

        public IntPtr GetForegroundWindow()
        {
            CheckThread();
            return Win32.GetForegroundWindow();
        }

        // Only call in response to a user's explicit focus action (e.g. closing settings).
        // Windows is allowed to refuse foreground activation; do not attach input queues.
        public bool RestoreForegroundWindow(IntPtr hwnd)
        {
            CheckThread();
            return hwnd != IntPtr.Zero && Win32.IsWindow(hwnd) && Win32.SetForegroundWindow(hwnd);
        }

        public void SetLaunchAtLogin(bool enabled, string executablePath)
        {
            CheckThread();
            const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
            const string valueName = "SilentDeskPet";
            var currentUser = new IntPtr(unchecked((int)0x80000001));
            IntPtr key;
            int status;
            if (enabled)
            {
                if (string.IsNullOrWhiteSpace(executablePath) || executablePath.IndexOf('"') >= 0 ||
                    !Path.IsPathRooted(executablePath) || !File.Exists(executablePath))
                    throw new ArgumentException("Expected an existing absolute executable path.", nameof(executablePath));
                string fullPath = Path.GetFullPath(executablePath);
                if (!string.Equals(Path.GetExtension(fullPath), ".exe", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Startup executable must be an .exe.", nameof(executablePath));
                uint disposition;
                status = Win32.RegCreateKeyEx(currentUser, runKey, 0, null, 0, 2,
                    IntPtr.Zero, out key, out disposition);
                if (status != 0) throw new Win32Exception(status);
                try
                {
                    byte[] data = Encoding.Unicode.GetBytes("\"" + fullPath + "\"\0");
                    status = Win32.RegSetValueEx(key, valueName, 0, 1, data, (uint)data.Length);
                    if (status != 0) throw new Win32Exception(status);
                }
                finally { Win32.RegCloseKey(key); }
            }
            else
            {
                status = Win32.RegOpenKeyEx(currentUser, runKey, 0, 2, out key);
                if (status == 2) return;
                if (status != 0) throw new Win32Exception(status);
                try
                {
                    status = Win32.RegDeleteValue(key, valueName);
                    if (status != 0 && status != 2) throw new Win32Exception(status);
                }
                finally { Win32.RegCloseKey(key); }
            }
        }

        public void SetMenuLabels(Dictionary<string, string> labels)
        {
            CheckThread();
            menuLabels = labels == null ? new Dictionary<string, string>() : new Dictionary<string, string>(labels);
            if (trayAdded)
            {
                tray.Tip = Label("tray.tip", "Silent · right-click for menu");
                if (tray.Tip.Length > 127) tray.Tip = tray.Tip.Substring(0, 127);
                Win32.ShellNotifyIcon(1, ref tray);
            }
        }

        private string Label(string key, string fallback)
        {
            string value;
            return menuLabels.TryGetValue(key, out value) && !string.IsNullOrWhiteSpace(value) ? value : fallback;
        }

        public void Dispose()
        {
            if (disposed) return;
            if (initialized) CheckThread();
            try
            {
                if (window != IntPtr.Zero)
                {
                    if (trayAdded) Win32.ShellNotifyIcon(2, ref tray);
                    trayAdded = false;
                    RestoreInput(6, previousKeyboard, rawRegistered);
                    RestoreInput(2, previousMouse, mouseRegistered);
                    rawRegistered = mouseRegistered = false;
                    if (sessionRegistered) Win32.WTSUnRegisterSessionNotification(window);
                    sessionRegistered = false;
                    if (Win32.IsWindow(window))
                    {
                        try
                        {
                            if (!destroying)
                            {
                                const long mask = Win32.ExNoActivate | Win32.ExToolWindow | Win32.ExAppWindow | Win32.ExTransparent;
                                ChangeStyle(mask, originalExStyle & mask);
                                Win32.SetWindowPos(window, (originalExStyle & 8) != 0 ? Win32.Topmost : Win32.NotTopmost,
                                    0, 0, 0, 0, Win32.SwpNoMove | Win32.SwpNoSize | Win32.SwpNoActivate);
                            }
                        }
                        finally { Win32.RemoveWindowSubclass(window, WindowCallback, SubclassId); }
                    }
                }
            }
            finally
            {
                if (ownsTrayIcon && trayIcon != IntPtr.Zero) Win32.DestroyIcon(trayIcon);
                trayIcon = IntPtr.Zero;
                ownsTrayIcon = false;
                Hosts.Remove(window);
                pending.Clear();
                Array.Clear(rawBuffer, 0, rawBuffer.Length);
                window = IntPtr.Zero;
                disposed = true;
            }
        }

        private void CheckThread()
        {
            if (disposed) throw new ObjectDisposedException(nameof(DesktopHost));
            if (!initialized) throw new InvalidOperationException("Desktop host has not been initialized.");
            if (Environment.CurrentManagedThreadId != ownerThread)
                throw new InvalidOperationException("Desktop host must be used on its window owning thread.");
        }

        private void CheckWindow()
        {
            CheckThread();
            if (window == IntPtr.Zero) throw new InvalidOperationException("Player window has been destroyed.");
        }

        private void ChangeStyle(long mask, long bits)
        {
            long value = (Win32.GetExStyle(window) & ~mask) | bits;
            Win32.SetExStyle(window, value);
            if (!Win32.SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0,
                Win32.SwpNoMove | Win32.SwpNoSize | Win32.SwpNoZOrder | Win32.SwpNoActivate | Win32.SwpFrameChanged))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        private void RefreshDisplays()
        {
            var next = new List<DisplayInfo>();
            var context = GCHandle.Alloc(next);
            try
            {
                using (new PhysicalCoordinates(true))
                    if (!Win32.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, MonitorCallback, GCHandle.ToIntPtr(context)))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally { context.Free(); }
            displays = next.AsReadOnly();
            VirtualBounds = DesktopGeometry.Union(displays);
            lastSurfaceScan = 0;
        }

        private sealed class SurfaceScan
        {
            public DesktopHost Host;
            public readonly List<DesktopSurface> Items = new List<DesktopSurface>();
        }

        public void RefreshSurfaces()
        {
            var scan = new SurfaceScan { Host = this };
            var handle = GCHandle.Alloc(scan);
            try
            {
                using (new PhysicalCoordinates(true)) Win32.EnumWindows(SurfaceCallback, GCHandle.ToIntPtr(handle));
                surfaces = scan.Items.AsReadOnly();
            }
            finally { handle.Free(); }
        }

        public bool TryTrackSurface(string id, out DesktopSurface surface)
        {
            surface = null;
            if (string.IsNullOrEmpty(id) || !long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long raw)) return false;
            IntPtr hwnd = new IntPtr(raw);
            if (hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd) || !Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd)) return false;
            IntPtr root = Win32.GetAncestor(hwnd, 3);
            if (root != IntPtr.Zero && root != hwnd)
            {
                if (!Win32.IsWindowVisible(root) || Win32.IsIconic(root)) return false;
                if (Win32.DwmGetWindowCloaked(root, 14, out int rootCloaked, 4) == 0 && rootCloaked != 0) return false;
            }
            if (Win32.DwmGetWindowCloaked(hwnd, 14, out int cloaked, 4) == 0 && cloaked != 0) return false;
            long style = Win32.GetExStyle(hwnd);
            if ((style & Win32.ExLayered) != 0 && Win32.GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out uint flags) &&
                (flags & Win32.LayerAlpha) != 0 && alpha == 0) return false;
            var buffer = new StringBuilder(256);
            Win32.GetClassName(hwnd, buffer, buffer.Capacity);
            string type = buffer.ToString();
            if (type == "Progman" || type == "WorkerW") return false;
            bool taskbar = type == "Shell_TrayWnd" || type == "Shell_SecondaryTrayWnd";
            Win32.Rect rect;
            using (new PhysicalCoordinates(true))
            {
                if (taskbar || Win32.DwmGetWindowAttribute(hwnd, 9, out rect, (uint)Marshal.SizeOf(typeof(Win32.Rect))) != 0)
                    if (!Win32.GetWindowRect(hwnd, out rect)) return false;
            }
            var bounds = Rect(rect);
            if (bounds.Width <= 0 || bounds.Height <= 0 || !taskbar && (bounds.Width < 80 || bounds.Height < 40)) return false;
            bool onScreen = false;
            foreach (var display in displays)
                onScreen |= bounds.X < display.Bounds.X + display.Bounds.Width && bounds.X + bounds.Width > display.Bounds.X &&
                    bounds.Y < display.Bounds.Y + display.Bounds.Height && bounds.Y + bounds.Height > display.Bounds.Y;
            if (!onScreen) return false;
            surface = new DesktopSurface { Id = id, Bounds = bounds, IsTaskbar = taskbar, OccluderOnly = false };
            return true;
        }

#if UNITY_5_3_OR_NEWER
        [AOT.MonoPInvokeCallback(typeof(Win32.WindowEnumProc))]
#endif
        private static bool EnumerateSurface(IntPtr hwnd, IntPtr data)
        {
            try
            {
                var scan = (SurfaceScan)GCHandle.FromIntPtr(data).Target;
                uint process; Win32.GetWindowThreadProcessId(hwnd, out process);
                if (process == Win32.GetCurrentProcessId() || !Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd)) return true;
                IntPtr root = Win32.GetAncestor(hwnd, 3);
                if (root != IntPtr.Zero && root != hwnd)
                {
                    if (!Win32.IsWindowVisible(root) || Win32.IsIconic(root)) return true;
                    if (Win32.DwmGetWindowCloaked(root, 14, out int rootCloaked, 4) == 0 && rootCloaked != 0) return true;
                }
                var buffer = new StringBuilder(256);
                Win32.GetClassName(hwnd, buffer, buffer.Capacity);
                string type = buffer.ToString();
                bool taskbar = type == "Shell_TrayWnd" || type == "Shell_SecondaryTrayWnd";
                if (type == "Progman" || type == "WorkerW") return true;
                long style=Win32.GetExStyle(hwnd);
                // Some overlays remain WS_VISIBLE across the whole monitor at zero opacity.
                if((style&Win32.ExLayered)!=0 && Win32.GetLayeredWindowAttributes(hwnd,out _,out byte alpha,out uint flags) &&
                    (flags&Win32.LayerAlpha)!=0 && alpha==0)return true;
                bool occluderOnly=!taskbar && ((style&Win32.ExToolWindow)!=0 ||
                    Win32.GetWindow(hwnd,4)!=IntPtr.Zero || type=="#32768");
                int cloaked;
                if (Win32.DwmGetWindowCloaked(hwnd, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                Win32.Rect rect;
                if (taskbar || Win32.DwmGetWindowAttribute(hwnd, 9, out rect, (uint)Marshal.SizeOf(typeof(Win32.Rect))) != 0)
                    if (!Win32.GetWindowRect(hwnd, out rect)) return true;
                var bounds = Rect(rect);
                if (bounds.Width <= 0 || bounds.Height <= 0) return true;
                occluderOnly |= !taskbar && (bounds.Width < 80 || bounds.Height < 40);
                bool onScreen = false;
                foreach (var display in scan.Host.displays)
                    onScreen |= bounds.X < display.Bounds.X + display.Bounds.Width && bounds.X + bounds.Width > display.Bounds.X &&
                        bounds.Y < display.Bounds.Y + display.Bounds.Height && bounds.Y + bounds.Height > display.Bounds.Y;
                if (onScreen) scan.Items.Add(new DesktopSurface { Id = hwnd.ToInt64().ToString(CultureInfo.InvariantCulture), Bounds = bounds, IsTaskbar = taskbar, OccluderOnly = occluderOnly });
            }
            catch (Exception) { /* A disappearing window must not abort enumeration. */ }
            return true;
        }

#if UNITY_5_3_OR_NEWER
        [AOT.MonoPInvokeCallback(typeof(Win32.MonitorProc))]
#endif
        private static bool EnumerateMonitor(IntPtr monitor, IntPtr hdc, ref Win32.Rect bounds, IntPtr data)
        {
            try
            {
                var next = (List<DisplayInfo>)GCHandle.FromIntPtr(data).Target;
                var info = new Win32.MonitorInfo { Size = (uint)Marshal.SizeOf(typeof(Win32.MonitorInfo)) };
                if (!Win32.GetMonitorInfo(monitor, ref info)) return true;
                uint x = 96, y;
                try { if (Win32.GetDpiForMonitor(monitor, 0, out x, out y) != 0) x = 96; }
                catch (DllNotFoundException) { x = 96; }
                catch (EntryPointNotFoundException) { x = 96; }
                next.Add(new DisplayInfo { Id = info.Device, Bounds = Rect(info.Bounds),
                    WorkArea = Rect(info.Work), Dpi = x, Primary = (info.Flags & 1) != 0 });
                return true;
            }
            catch (Exception) { return false; }
        }

        private static DesktopRect Rect(Win32.Rect value)
            => new DesktopRect(value.Left, value.Top, value.Right - value.Left, value.Bottom - value.Top);

        private void UpdateIdle()
        {
            var info = new Win32.LastInput { Size = (uint)Marshal.SizeOf(typeof(Win32.LastInput)) };
            if (!Win32.GetLastInputInfo(ref info)) return;
            IdleSeconds = idleClock.Update(info.Tick, Win32.GetTickCount64());
        }

        private static Win32.RawInputDevice? ReadRegistration(ushort usage)
        {
            uint count = 0, size = (uint)Marshal.SizeOf(typeof(Win32.RawInputDevice));
            if (Win32.GetRegisteredRawInputDevices(null, ref count, size) == uint.MaxValue || count == 0) return null;
            var devices = new Win32.RawInputDevice[count];
            uint read = Win32.GetRegisteredRawInputDevices(devices, ref count, size);
            if (read == uint.MaxValue) return null;
            for (int i = 0; i < read; i++)
                if (devices[i].UsagePage == 1 && devices[i].Usage == usage) return devices[i];
            return null;
        }

        private static uint SinkFlags(Win32.RawInputDevice? previous)
        {
            // Keep Unity's existing input options, replacing the conditional background sink if present.
            return ((previous?.Flags ?? 0) & ~0x1000u) | Win32.RawInputSink;
        }

        private bool RegisterInput(ushort usage, out Win32.RawInputDevice? previous)
        {
            previous = ReadRegistration(usage);
            var registration = new Win32.RawInputDevice { UsagePage = 1, Usage = usage,
                Flags = SinkFlags(previous), Target = window };
            return Win32.RegisterRawInputDevices(new[] { registration }, 1, (uint)Marshal.SizeOf(typeof(Win32.RawInputDevice)));
        }

        private void RestoreInput(ushort usage, Win32.RawInputDevice? previous, bool registered)
        {
            if (!registered) return;
            var current = ReadRegistration(usage);
            if (!current.HasValue || current.Value.Target != window || current.Value.Flags != SinkFlags(previous)) return;
            var restore = previous ?? new Win32.RawInputDevice { UsagePage = 1, Usage = usage, Flags = Win32.RawInputRemove };
            Win32.RegisterRawInputDevices(new[] { restore }, 1, (uint)Marshal.SizeOf(typeof(Win32.RawInputDevice)));
        }

        private void ReadInput(IntPtr input)
        {
            uint size = (uint)rawBuffer.Length, header = IntPtr.Size == 8 ? 24u : 16u;
            try
            {
                uint read = Win32.GetRawInputData(input, 0x10000003, rawBuffer, ref size, header);
                if (read == uint.MaxValue || read < header + 4 || IsSuspended || pending.Count >= 512) return;
                uint kind = BitConverter.ToUInt32(rawBuffer, 0);
                if (kind == 0) // RAWMOUSE buttons union starts at byte 4.
                {
                    if (read >= header + 8 && (BitConverter.ToUInt16(rawBuffer, (int)header + 4) & 0x0400) != 0)
                    {
                        int delta = BitConverter.ToInt16(rawBuffer, (int)header + 6);
                        using (new PhysicalCoordinates(true))
                        {
                            if (Win32.GetCursorPos(out var cursor))
                            {
                                var point = new DesktopPoint(cursor.X, cursor.Y);
                                pending.Enqueue(() => Wheel?.Invoke(point, delta));
                            }
                        }
                    }
                    return;
                }
                if (kind != 1) return;
                // Read only RAWKEYBOARD.Flags. Virtual keys, scan codes, characters
                // and the packet itself are neither retained nor emitted.
                ushort flags = BitConverter.ToUInt16(rawBuffer, (int)header + 2);
                if ((flags & 1) == 0)
                {
                    double seconds = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
                    pending.Enqueue(() => { if (!IsSuspended) KeyboardPulse?.Invoke(seconds); });
                }
            }
            finally { Array.Clear(rawBuffer, 0, rawBuffer.Length); }
        }

        private IntPtr LoadTrayIcon()
        {
            if (trayIcon != IntPtr.Zero) return trayIcon;
            try
            {
                string executable = Process.GetCurrentProcess().MainModule?.FileName;
                if (!string.IsNullOrEmpty(executable))
                {
                    var small = new IntPtr[1];
                    if (Win32.ExtractIconEx(executable, 0, null, small, 1) > 0 && small[0] != IntPtr.Zero)
                    {
                        trayIcon = small[0];
                        ownsTrayIcon = true;
                        return trayIcon;
                    }
                }
            }
            catch { }
            trayIcon = Win32.LoadIcon(IntPtr.Zero, new IntPtr(32512));
            ownsTrayIcon = false;
            return trayIcon;
        }

        private void AddTrayIcon()
        {
            tray = new Win32.NotifyIcon { Size = (uint)Marshal.SizeOf(typeof(Win32.NotifyIcon)),
                Window = window, Id = 1, Flags = 1 | 2 | 4 | 0x80, Callback = Win32.TrayMessage,
                Icon = LoadTrayIcon(), Tip = Label("tray.tip", "Silent · right-click for menu"),
                Info = "", InfoTitle = "" };
            trayAdded = Win32.ShellNotifyIcon(0, ref tray);
            trayVersion4 = false;
            if (trayAdded) { tray.Version = 4; trayVersion4 = Win32.ShellNotifyIcon(4, ref tray); }
        }

        private void ShowTrayMenu()
        {
            IntPtr menu = Win32.CreatePopupMenu();
            if (menu == IntPtr.Zero) return;
            IntPtr foreground = Win32.GetForegroundWindow();
            try
            {
                Win32.AppendMenu(menu, 0, new UIntPtr((uint)DesktopCommand.Recall), Label("tray.recall", "Recall copies"));
                Win32.AppendMenu(menu, 0, new UIntPtr((uint)DesktopCommand.Settings), Label("tray.settings", "Settings"));
                Win32.AppendMenu(menu, 0x800, UIntPtr.Zero, null);
                Win32.AppendMenu(menu, 0, new UIntPtr((uint)DesktopCommand.Exit), Label("tray.exit", "Exit"));
                Win32.Point cursor;
                Win32.GetCursorPos(out cursor);
                // Required by the shell menu dismissal contract, and only performed
                // after the user explicitly opens this tray context menu.
                Win32.SetForegroundWindow(window);
                uint command = Win32.TrackPopupMenu(menu, 0x100 | 0x2 | 0x80, cursor.X, cursor.Y,
                    0, window, IntPtr.Zero);
                Win32.PostMessage(window, 0, UIntPtr.Zero, IntPtr.Zero);
                if (foreground != window && foreground != IntPtr.Zero && Win32.GetForegroundWindow() == window)
                    Win32.SetForegroundWindow(foreground);
                if (command == (uint)DesktopCommand.Recall || command == (uint)DesktopCommand.Settings || command == (uint)DesktopCommand.Exit)
                {
                    var selected = (DesktopCommand)command;
                    pending.Enqueue(() => TrayCommand?.Invoke(selected));
                }
            }
            finally { Win32.DestroyMenu(menu); }
        }

#if UNITY_5_3_OR_NEWER
        [AOT.MonoPInvokeCallback(typeof(Win32.SubclassProc))]
#endif
        private static IntPtr WindowProcedure(IntPtr hwnd, uint message, UIntPtr wParam,
            IntPtr lParam, UIntPtr id, UIntPtr data)
        {
            DesktopHost host;
            if (Hosts.TryGetValue(hwnd, out host))
            {
                // Managed exceptions must never unwind through a native window proc.
                try
                {
                    if (message == Win32.WmClose && !host.destroying)
                    {
                        // Let Unity save and detach its window integrations while
                        // the HWND is still alive. Never quit inside the callback.
                        if (!host.closeRequested)
                        {
                            host.closeRequested = true;
                            host.pending.Enqueue(() => host.TrayCommand?.Invoke(DesktopCommand.Exit));
                        }
                        return IntPtr.Zero;
                    }
                    if (message == Win32.WmInput) host.ReadInput(lParam);
                    else if ((message == Win32.WmLButtonDown || message == Win32.WmRButtonDown) && !host.IsSuspended)
                    {
                        using (new PhysicalCoordinates(true))
                        {
                            if (Win32.GetCursorPos(out var pt))
                            {
                                var point = new DesktopPoint(pt.X, pt.Y);
                                if (message == Win32.WmLButtonDown)
                                { host.pendingLeftPress = true; host.pendingLeftPoint = point; }
                                else
                                { host.pendingRightPress = true; host.pendingRightPoint = point; }
                            }
                        }
                    }
                    else if (message == Win32.WmDisplayChange || message == Win32.WmDpiChanged || message == Win32.WmSettingChange)
                        host.displayDirty = true;
                    else if (message == Win32.WmWtsSessionChange)
                    {
                        uint change = (uint)wParam.ToUInt64();
                        if (change == 7) host.locked = true;
                        else if (change == 8) host.locked = false;
                    }
                    else if (message == Win32.WmPowerBroadcast)
                    {
                        uint change = (uint)wParam.ToUInt64();
                        if (change == 4) host.sleeping = true;
                        else if (change == 7 || change == 18) { host.sleeping = false; host.displayDirty = true; }
                    }
                    else if (message == Win32.WmMouseActivate && !host.interactive)
                        return new IntPtr(3); // MA_NOACTIVATE, allow pet mouse interaction.
                    else if (message == Win32.TrayMessage)
                    {
                        uint notification = unchecked((uint)lParam.ToInt64()) & 0xffff;
                        if (notification == 0x7b || notification == 0x205) host.menuRequested = true;
                        else if ((host.trayVersion4 && (notification == 0x400 || notification == 0x401)) ||
                                 (!host.trayVersion4 && notification == 0x203))
                        {
                            if (host.pending.Count < 512)
                                host.pending.Enqueue(() => host.TrayCommand?.Invoke(DesktopCommand.Settings));
                        }
                    }
                    else if (message == host.taskbarCreated && host.taskbarCreated != 0)
                    { host.trayAdded = false; host.trayDirty = true; }
                    else if (message == Win32.WmNcDestroy)
                    {
                        host.destroying = true;
                        host.Dispose();
                    }
                }
                catch (Exception) { /* Keep Unity's native message chain alive. */ }
            }
            return Win32.DefSubclassProc(hwnd, message, wParam, lParam);
        }

        private struct PhysicalCoordinates : IDisposable
        {
            private readonly IntPtr previous;
            internal PhysicalCoordinates(bool enabled)
            {
                try { previous = Win32.SetThreadDpiAwarenessContext(new IntPtr(-4)); }
                catch (EntryPointNotFoundException) { previous = IntPtr.Zero; }
            }
            public void Dispose()
            {
                if (previous != IntPtr.Zero) Win32.SetThreadDpiAwarenessContext(previous);
            }
        }
    }
}
