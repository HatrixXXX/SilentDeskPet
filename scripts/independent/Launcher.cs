using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
                    if (!acquired) { MessageBox.Show(Localization.Get("launcher.running"), Localization.Get("app.name"), MessageBoxButtons.OK, MessageBoxIcon.Information); return 0; }
                    try
                    {
                        string program = PortableLayout.Player(root);
                        string data = Path.Combine(root, "UserData");
                        string temp = Path.Combine(data, "Temp");
                        string log = Path.Combine(data, "Logs", "Player.log");
                        Directory.CreateDirectory(temp); Directory.CreateDirectory(Path.GetDirectoryName(log));
                        bool openSettings = Array.IndexOf(args, "--open-settings") >= 0;
                        var start = new ProcessStartInfo(program) { WorkingDirectory = Path.GetDirectoryName(program), UseShellExecute = false };
                        start.Arguments = "--datadir " + PortableLayout.Quote(data) + " -logFile " + PortableLayout.Quote(log) +
                            (openSettings ? " --open-settings" : "");
                        start.EnvironmentVariables["TEMP"] = temp; start.EnvironmentVariables["TMP"] = temp;
                        using (var process = Process.Start(start))
                        {
                            if (process == null) throw new InvalidOperationException(Localization.Get("launcher.failed"));
                            Environment.SetEnvironmentVariable("SDP_CAPTURE_SETTINGS", null);
                            process.WaitForExit();
                            if (process.ExitCode != 0)
                            {
                                MessageBox.Show(Localization.Format("launcher.exitCode", process.ExitCode) + "\r\n\r\n" +
                                    Localization.Format("launcher.log", log), Localization.Get("app.name"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                            }
                            return process.ExitCode;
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
    }
}
