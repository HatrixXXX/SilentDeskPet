using System;
using System.Collections.Generic;
using SilentDeskPet.Core;

namespace SilentDeskPet.Platform
{
    public enum DesktopCommand { Recall = 3, Settings = 4, Exit = 5 }

    public sealed class DesktopSurface
    {
        public string Id = "";
        public DesktopRect Bounds;
        public bool IsTaskbar, OccluderOnly;
    }

    public interface IDesktopHost : IDisposable
    {
        IReadOnlyList<DisplayInfo> Displays { get; }
        IReadOnlyList<DesktopSurface> Surfaces { get; }
        DesktopRect VirtualBounds { get; }
        DesktopPoint Cursor { get; }
        double IdleSeconds { get; }
        bool IsSuspended { get; }
        event Action<double> KeyboardPulse;
        event Action<DesktopPoint, int> Wheel;
        event Action DisplayChanged;
        event Action<DesktopCommand> TrayCommand;
        void Initialize(IntPtr hwnd);
        void Tick();
        bool ConsumePointerPress(int button, out DesktopPoint point);
        string GetDisplayDiagnostics();
        void RefreshSurfaces();
        bool TryTrackSurface(string id, out DesktopSurface surface);
        void MoveResizeToVirtualDesktop();
        void SetClickThrough(bool enabled);
        void SetTopmost(bool enabled);
        void SetInteractive(bool enabled);
        void SetLaunchAtLogin(bool enabled, string executablePath);
        void SetMenuLabels(Dictionary<string, string> labels);
        IntPtr GetForegroundWindow();
        bool RestoreForegroundWindow(IntPtr hwnd);
    }

    public static class DesktopHostFactory
    {
        public static IDesktopHost Create()
        {
#if UNITY_EDITOR
            return new NullDesktopHost();
#else
            return System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
                System.Runtime.InteropServices.OSPlatform.Windows)
                ? (IDesktopHost)new DesktopHost() : new NullDesktopHost();
#endif
        }

        // Call as early as possible in a standalone player. A player manifest should
        // declare PerMonitorV2 because Windows may already have fixed process awareness.
        public static bool EnablePerMonitorV2Awareness()
        {
#if UNITY_EDITOR
            return false;
#else
            if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
                System.Runtime.InteropServices.OSPlatform.Windows)) return false;
            try { return Win32.SetProcessDpiAwarenessContext(new IntPtr(-4)); }
            catch (EntryPointNotFoundException) { return false; }
#endif
        }
    }

    public sealed class NullDesktopHost : IDesktopHost
    {
        public IReadOnlyList<DisplayInfo> Displays { get; } = new DisplayInfo[0];
        public IReadOnlyList<DesktopSurface> Surfaces { get; } = new DesktopSurface[0];
        public DesktopRect VirtualBounds => default(DesktopRect);
        public DesktopPoint Cursor => default(DesktopPoint);
        public double IdleSeconds => 0;
        public bool IsSuspended => false;
#pragma warning disable CS0067
        public event Action<double> KeyboardPulse;
        public event Action<DesktopPoint, int> Wheel;
        public event Action DisplayChanged;
        public event Action<DesktopCommand> TrayCommand;
#pragma warning restore CS0067
        public void Initialize(IntPtr hwnd) { }
        public void Tick() { }
        public bool ConsumePointerPress(int button, out DesktopPoint point)
        { point = default(DesktopPoint); return false; }
        public string GetDisplayDiagnostics() => "";
        public void RefreshSurfaces() { }
        public bool TryTrackSurface(string id, out DesktopSurface surface)
        {
            for (int i = 0; i < Surfaces.Count; i++)
                if (Surfaces[i].Id == id) { surface = Surfaces[i]; return true; }
            surface = null;
            return false;
        }
        public void MoveResizeToVirtualDesktop() { }
        public void SetClickThrough(bool enabled) { }
        public void SetTopmost(bool enabled) { }
        public void SetInteractive(bool enabled) { }
        public void SetLaunchAtLogin(bool enabled, string executablePath) { }
        public void SetMenuLabels(Dictionary<string, string> labels) { }
        public IntPtr GetForegroundWindow() => IntPtr.Zero;
        public bool RestoreForegroundWindow(IntPtr hwnd) => false;
        public void Dispose() { }
    }
}
