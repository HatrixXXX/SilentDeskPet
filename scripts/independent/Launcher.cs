using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using SilentDeskPet.Presentation;

namespace SilentDeskPet.Independent
{
    internal static class PortableLayout
    {
        internal static string Player(string root)
        {
            root = Path.GetFullPath(root);
            string runtime = Path.Combine(root, "Runtime");
            string executable = Path.Combine(runtime, "SilentDeskPet.exe");
            if (!File.Exists(Path.Combine(root, ".silentdeskpet-portable")))
                throw new FileNotFoundException(Localization.Get("launcher.extract"));
            using (var reader = new StreamReader(typeof(PortableLayout).Assembly.GetManifestResourceStream("player-files.txt")))
            {
                string relative;
                while ((relative = reader.ReadLine()) != null)
                {
                    var file = new FileInfo(Path.Combine(runtime, relative));
                    if (!file.Exists || file.Length == 0)
                        throw new FileNotFoundException(Localization.Get("launcher.extract") + Environment.NewLine + relative);
                }
            }
            return executable;
        }

        internal static string Quote(string value)
        {
            var result = new StringBuilder("\"");
            int slashes = 0;
            foreach (char character in value)
            {
                if (character == '\\') { slashes++; continue; }
                result.Append('\\', character == '"' ? slashes * 2 + 1 : slashes);
                slashes = 0; result.Append(character);
            }
            result.Append('\\', slashes * 2); return result.Append('"').ToString();
        }

        internal static void ReadLanguage(string root)
        {
            try
            {
                string path = Path.Combine(root, "UserData", "user-data.json");
                if (!File.Exists(path)) return;
                var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
                object settingsValue, languageValue;
                if (data != null && data.TryGetValue("Settings", out settingsValue))
                {
                    var settings = settingsValue as Dictionary<string, object>;
                    if (settings != null && settings.TryGetValue("LanguageCode", out languageValue)) Localization.SetLanguage(languageValue as string);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }
    }

    internal static class Launcher
    {
        [STAThread]
        private static int Main(string[] args)
        {
            bool launchedBySts2 = Array.IndexOf(args, "--launched-by-sts2") >= 0;
            if (TryRelaunchWithoutCompatLayer(args)) return 0;
            EnablePerMonitorV2Awareness();
            Application.EnableVisualStyles();
            string root = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
            PortableLayout.ReadLanguage(root);
            try
            {
                if (!Environment.Is64BitOperatingSystem) throw new PlatformNotSupportedException(Localization.Get("launcher.os"));
                using (var mutex = new Mutex(false, "Local\\SilentDeskPet.IndependentLauncher"))
                {
                    bool acquired;
                    try { acquired = mutex.WaitOne(0); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired)
                    {
                        if (!launchedBySts2) MessageBox.Show(Localization.Get("launcher.running"), Localization.Get("app.name"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return 0;
                    }
                    try
                    {
                        if (IsPlayerSessionRunning())
                        {
                            if (!launchedBySts2) MessageBox.Show(Localization.Get("launcher.running"), Localization.Get("app.name"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                            return 0;
                        }
                        string program = PortableLayout.Player(root);
                        WriteInstallPointer(root);
                        string data = Path.Combine(root, "UserData");
                        string temp = Path.Combine(data, "Temp");
                        string log = Path.Combine(data, "Logs", "Player.log");
                        Directory.CreateDirectory(temp); Directory.CreateDirectory(Path.GetDirectoryName(log));
                        bool openSettings = Array.IndexOf(args, "--open-settings") >= 0;
                        var start = new ProcessStartInfo(program)
                        {
                            WorkingDirectory = Path.GetDirectoryName(program),
                            UseShellExecute = false,
                            WindowStyle = ProcessWindowStyle.Hidden
                        };
                        start.EnvironmentVariables.Remove("__COMPAT_LAYER");
                        start.EnvironmentVariables.Remove("SILENTDESKPET_CLEAN_DPI");
                        start.Arguments = "-popupwindow -screen-fullscreen 0 -screen-width 32 -screen-height 32 --datadir " +
                            PortableLayout.Quote(data) + " -logFile " + PortableLayout.Quote(log) +
                            (openSettings ? " --open-settings" : "") +
                            (launchedBySts2 ? " --launched-by-sts2" : "");
                        start.EnvironmentVariables["TEMP"] = temp; start.EnvironmentVariables["TMP"] = temp;
                        IntPtr holder = CreateHiddenStartupHolder();
                        IntPtr job = IntPtr.Zero;
                        try
                        {
                            job = CreateKillOnCloseJob();
                            if (holder != IntPtr.Zero)
                                start.Arguments = "-parentHWND " + holder.ToInt64().ToString(CultureInfo.InvariantCulture) + " " + start.Arguments;
                            using (var process = Process.Start(start))
                            {
                                if (process == null) throw new InvalidOperationException(Localization.Get("launcher.failed"));
                                if (job != IntPtr.Zero && !AssignProcessToJobObject(job, process.Handle))
                                {
                                    CloseHandle(job);
                                    job = IntPtr.Zero;
                                }
                                Environment.SetEnvironmentVariable("SDP_CAPTURE_SETTINGS", null);
                                WaitForProcessWithMessagePump(process, holder);
                                if (process.ExitCode != 0)
                                {
                                    MessageBox.Show(Localization.Format("launcher.exitCode", process.ExitCode) + "\r\n\r\n" +
                                        Localization.Format("launcher.log", log), Localization.Get("app.name"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                                }
                                return process.ExitCode;
                            }
                        }
                        finally
                        {
                            if (holder != IntPtr.Zero) DestroyWindow(holder);
                            if (job != IntPtr.Zero) CloseHandle(job);
                        }
                    }
                    finally { mutex.ReleaseMutex(); }
                }
            }
            catch (UnauthorizedAccessException)
            { MessageBox.Show(Localization.Get("launcher.readOnly"), Localization.Get("app.name"), MessageBoxButtons.OK, MessageBoxIcon.Error); return 1; }
            catch (Exception error)
            { MessageBox.Show(Localization.Format("error.start", error.Message), Localization.Get("app.name"), MessageBoxButtons.OK, MessageBoxIcon.Error); return 1; }
        }

        private static bool IsPlayerSessionRunning()
        {
            Mutex existing;
            if (!Mutex.TryOpenExisting("Local\\SilentDeskPet.UserSession", out existing))
                return false;
            using (existing)
            {
                return true;
            }
        }

        private static IntPtr CreateKillOnCloseJob()
        {
            IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
            if (job == IntPtr.Zero) return IntPtr.Zero;
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = 0x00002000u /* JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE */;
            if (!SetInformationJobObject(job, 9 /* JobObjectExtendedLimitInformation */, ref info,
                (uint)Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION))))
            {
                CloseHandle(job);
                return IntPtr.Zero;
            }
            return job;
        }

        private static bool TryRelaunchWithoutCompatLayer(string[] args)
        {
            try
            {
                string compatLayer = Environment.GetEnvironmentVariable("__COMPAT_LAYER");
                string cleanDpi = Environment.GetEnvironmentVariable("SILENTDESKPET_CLEAN_DPI");
                if (string.IsNullOrWhiteSpace(compatLayer) || cleanDpi == "1") return false;
                string executable = Process.GetCurrentProcess().MainModule?.FileName;
                if (string.IsNullOrEmpty(executable)) executable = Application.ExecutablePath;
                var relaunch = new ProcessStartInfo(executable)
                {
                    Arguments = string.Join(" ", Array.ConvertAll(args, PortableLayout.Quote)),
                    UseShellExecute = false,
                    WorkingDirectory = Environment.CurrentDirectory
                };
                relaunch.EnvironmentVariables.Remove("__COMPAT_LAYER");
                relaunch.EnvironmentVariables["SILENTDESKPET_CLEAN_DPI"] = "1";
                using (var process = Process.Start(relaunch)) return process != null;
            }
            catch (Exception) { return false; }
        }

        private static void WriteInstallPointer(string root)
        {
            try
            {
                string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SilentDeskPet");
                Directory.CreateDirectory(directory);
                var pointer = new Dictionary<string, string>
                {
                    { "launcher", Path.Combine(root, "启动桌宠.exe") },
                    { "portableRoot", root },
                    { "pipe", "SilentDeskPet.Bridge.v1" },
                    { "version", "1.0.10" }
                };
                File.WriteAllText(Path.Combine(directory, "install.json"), new JavaScriptSerializer().Serialize(pointer), new UTF8Encoding(false));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
        }

        private static void EnablePerMonitorV2Awareness()
        {
            try
            {
                if (SetProcessDpiAwarenessContext(new IntPtr(-4) /* DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 */)) return;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }

            try
            {
                int result = SetProcessDpiAwareness(2 /* PROCESS_PER_MONITOR_DPI_AWARE */);
                if (result == 0 /* S_OK */ || result == unchecked((int)0x80070005) /* E_ACCESSDENIED, already set */) return;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }

            try { SetProcessDPIAware(); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        private static IntPtr CreateHiddenStartupHolder()
        {
            return CreateWindowExW(0x00000080u | 0x08000000u /* WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE */,
                "STATIC", "", 0x80000000u /* WS_POPUP, no WS_VISIBLE */, 0, 0, 32, 32,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        }

        private static void WaitForProcessWithMessagePump(Process process, IntPtr holder)
        {
            if (holder == IntPtr.Zero)
            {
                process.WaitForExit();
                return;
            }
            IntPtr[] handles = { process.Handle };
            while (!process.HasExited)
            {
                MSG message;
                while (PeekMessageW(out message, IntPtr.Zero, 0, 0, 1u /* PM_REMOVE */))
                {
                    TranslateMessage(ref message);
                    DispatchMessageW(ref message);
                }
                uint result = MsgWaitForMultipleObjects(1u, handles, false, 0xFFFFFFFFu /* INFINITE */, 0x04FFu /* QS_ALLINPUT */);
                if (result == 0u /* WAIT_OBJECT_0 */) break;
                if (result == 0xFFFFFFFFu /* WAIT_FAILED */)
                {
                    process.WaitForExit();
                    break;
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x, y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public UIntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
            public uint lPrivate;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(IntPtr job, int informationClass,
            ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION information, uint informationLength);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("shcore.dll")]
        private static extern int SetProcessDpiAwareness(int value);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PeekMessageW(out MSG message, IntPtr hwnd, uint minFilter, uint maxFilter, uint remove);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TranslateMessage(ref MSG message);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr DispatchMessageW(ref MSG message);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint MsgWaitForMultipleObjects(uint count, IntPtr[] handles,
            [MarshalAs(UnmanagedType.Bool)] bool waitAll, uint milliseconds, uint wakeMask);
    }
}
