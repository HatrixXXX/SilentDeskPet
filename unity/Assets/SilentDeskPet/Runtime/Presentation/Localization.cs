using System;
using System.Collections.Generic;
using System.Globalization;

namespace SilentDeskPet.Presentation
{
    public static class Localization
    {
        private static readonly string[] codes = { "en", "ja", "ru", "es", "zh", "de", "fr", "kk", "ko", "pl", "tr", "uk", "zh-TW" };
        private static readonly string[] names = { "English", "日本語", "Русский", "Español", "简体中文", "Deutsch", "Français", "Қазақша", "한국어", "Polski", "Türkçe", "Українська", "繁體中文" };
        private static int language = 4;

        public static string CurrentLanguage { get { return codes[language]; } }
        public static IReadOnlyList<string> AvailableCodes { get { return codes; } }
        public static IReadOnlyList<string> AvailableNames { get { return names; } }
        public static IReadOnlyList<string> Keys { get { return LocalizationText.Keys; } }
        public static event Action LanguageChanged;

        public static string NormalizeLanguage(string code)
        {
            if (code != null) code = code.Trim().Replace('_', '-');
            if (string.Equals(code, "zh-CN", StringComparison.OrdinalIgnoreCase) || string.Equals(code, "zh-Hans", StringComparison.OrdinalIgnoreCase)) return "zh";
            if (string.Equals(code, "zh-Hant", StringComparison.OrdinalIgnoreCase)) return "zh-TW";
            foreach (string known in codes) if (string.Equals(known, code, StringComparison.OrdinalIgnoreCase)) return known;
            return "en";
        }

        public static void SetLanguage(string code)
        {
            string normalized = NormalizeLanguage(code);
            int next = Array.IndexOf(codes, normalized);
            if (next == language) return;
            language = next;
            LanguageChanged?.Invoke();
        }

        public static bool HasKey(string key) { return key != null && LocalizationText.Index.ContainsKey(key); }

        public static string Get(string key)
        {
            int index;
            if (key == null) return "";
            return LocalizationText.Index.TryGetValue(key, out index) ? LocalizationText.Values[language][index] : key;
        }

        public static string Get(string key, string languageCode)
        {
            int index;
            if (key == null) return "";
            if (!LocalizationText.Index.TryGetValue(key, out index)) return key;
            return LocalizationText.Values[Array.IndexOf(codes, NormalizeLanguage(languageCode))][index];
        }

        public static string Format(string key, params object[] arguments)
        {
            string text = Get(key);
            try { return string.Format(CultureInfo.CurrentCulture, text, arguments); }
            catch (FormatException) { return string.Format(CultureInfo.InvariantCulture, Get(key, "en"), arguments); }
        }

    }
}
