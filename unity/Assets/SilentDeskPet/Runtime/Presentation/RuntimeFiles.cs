using System;
using System.IO;
using System.Text;
using SilentDeskPet.Core;
using UnityEngine;

namespace SilentDeskPet.Presentation
{
    public sealed class UnityTextSerializer : ITextSerializer
    {
        public string Serialize<T>(T value) => JsonUtility.ToJson(value, true);
        public T Deserialize<T>(string value) => JsonUtility.FromJson<T>(value);
    }

    internal static class RuntimeFiles
    {
        private static readonly object Gate = new object();
        private static string logPath;
        public static string DataDirectory
        {
            get
            {
                string[] args = Environment.GetCommandLineArgs();
                for (int i = 0; i + 1 < args.Length; i++)
                    if (args[i] == "--datadir") return Path.GetFullPath(args[i + 1]);
#if UNITY_EDITOR
                return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "UserData"));
#else
                return Path.Combine(PortableRoot, "UserData");
#endif
            }
        }
        public static string PortableRoot
        {
            get
            {
                string runtime = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                string parent = Path.GetDirectoryName(runtime);
                return parent != null && File.Exists(Path.Combine(parent, ".silentdeskpet-portable")) ? parent : runtime;
            }
        }
        public static string StartupExecutable
        {
            get
            {
                string launcher = Path.Combine(PortableRoot, "启动桌宠.exe");
                return File.Exists(launcher) ? launcher : System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
            }
        }
        [Serializable]
        private sealed class InstallPointer
        {
            public string launcher, portableRoot, pipe, version;
        }
        public static void RegisterInstallation()
        {
            try
            {
                string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SilentDeskPet");
                Directory.CreateDirectory(directory);
                var pointer = new InstallPointer
                {
                    launcher = StartupExecutable,
                    portableRoot = PortableRoot,
                    pipe = SilentDeskPet.Platform.BridgeServer.DefaultPipeName,
                    version = "1.0.10"
                };
                File.WriteAllText(Path.Combine(directory, "install.json"), JsonUtility.ToJson(pointer), new UTF8Encoding(false));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
        }
        public static void StartLogging()
        {
            string temporary = Path.Combine(DataDirectory, "Temp"); Directory.CreateDirectory(temporary);
            Environment.SetEnvironmentVariable("TEMP", temporary); Environment.SetEnvironmentVariable("TMP", temporary);
            var logs = Path.Combine(DataDirectory, "Logs");
            Directory.CreateDirectory(logs);
            logPath = Path.Combine(logs, "runtime.log");
            if (File.Exists(logPath) && new FileInfo(logPath).Length > 2 * 1024 * 1024)
                File.Copy(logPath, Path.Combine(logs, "runtime.previous.log"), true);
            File.WriteAllText(logPath, DateTimeOffset.Now.ToString("O") + " SilentDeskPet started\n", Encoding.UTF8);
            Application.logMessageReceivedThreaded += WriteLog;
        }
        public static void StopLogging() { Application.logMessageReceivedThreaded -= WriteLog; }
        private static void WriteLog(string text, string stack, LogType type)
        {
            if (logPath == null) return;
            lock (Gate)
            {
                try
                {
                    File.AppendAllText(logPath, DateTimeOffset.Now.ToString("O") + " [" + type + "] " + text +
                        (type == LogType.Error || type == LogType.Exception ? "\n" + stack : "") + "\n", Encoding.UTF8);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
