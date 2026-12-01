using System;
using System.Collections.Generic;

namespace SilentDeskPet.Core
{
    public static class SettingsValidation
    {
        public const int DocumentVersion = 2;
        public const double IdleDelaySeconds = 300;
        public const double CloneIntervalSeconds = 10;
        public const double RetireDelaySeconds = 1;
        public const double RetireIntervalSeconds = 1;
        private static readonly string[] Languages = { "zh", "zh-TW", "en", "ja", "ko", "de", "fr", "es", "ru", "uk", "pl", "tr", "kk" };

        public static AppSettings Normalize(AppSettings settings)
        {
            if (settings == null) settings = new AppSettings();
            if (settings.Version > DocumentVersion) throw new NotSupportedException("Settings were saved by a newer version.");
            if (settings.Version < DocumentVersion) { settings.MovementEnabled = true; settings.GazeEnabled = true; }
            settings.Version = DocumentVersion;
            settings.AlwaysOnTop = true;
            settings.SizeDip = (float)Range(settings.SizeDip, 120, 600, 240);
            settings.AudioSensitivity = (float)Range(settings.AudioSensitivity, 0.1, 5, 1);
            settings.CloneLimit = Math.Max(1, Math.Min(6, settings.CloneLimit));
            // These timings are product behaviour, not advanced user controls.
            settings.IdleDelaySeconds = IdleDelaySeconds;
            settings.CloneIntervalSeconds = CloneIntervalSeconds;
            settings.RetireDelaySeconds = RetireDelaySeconds;
            settings.RetireIntervalSeconds = RetireIntervalSeconds;
            if (settings.FrameRate != 15 && settings.FrameRate != 30 && settings.FrameRate != 60) settings.FrameRate = 30;
            string requestedLanguage = (settings.LanguageCode ?? "").Trim().Replace('_', '-');
            if (string.Equals(requestedLanguage, "zh-CN", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(requestedLanguage, "zh-Hans", StringComparison.OrdinalIgnoreCase)) requestedLanguage = "zh";
            if (string.Equals(requestedLanguage, "zh-Hant", StringComparison.OrdinalIgnoreCase)) requestedLanguage = "zh-TW";
            string language = Array.Find(Languages, code => string.Equals(code, requestedLanguage, StringComparison.OrdinalIgnoreCase));
            settings.LanguageCode = language ?? (requestedLanguage.Length == 0 ? "zh" : "en");
            if (settings.DisabledActionIds == null) settings.DisabledActionIds = new List<string>();
            settings.DisabledActionIds = new List<string>(new HashSet<string>(settings.DisabledActionIds.FindAll(id => ActionCatalog.Find(id) != null), StringComparer.Ordinal));
            return settings;
        }

        private static double Range(double value, double minimum, double maximum, double fallback)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return fallback;
            return Math.Max(minimum, Math.Min(maximum, value));
        }
    }
}
