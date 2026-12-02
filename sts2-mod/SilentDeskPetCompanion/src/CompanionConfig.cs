using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace SilentDeskPetCompanion;

public sealed class CompanionConfig
{
    public const string DefaultPipeName = "SilentDeskPet.Bridge.v1";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public bool AutoLaunch { get; set; } = true;
    public bool AutoCloseWhenLaunchedByMod { get; set; } = true;
    public bool EnableEventReactions { get; set; } = true;
    public string CustomLauncherPath { get; set; } = "";

    private static string ConfigDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SilentDeskPet");

    public static CompanionConfig LoadOrCreate()
    {
        try
        {
            string path = Path.Combine(ConfigDirectory, "sts2-companion.json");
            if (File.Exists(path))
                return JsonSerializer.Deserialize<CompanionConfig>(File.ReadAllText(path), JsonOptions)
                    ?? new CompanionConfig();

            var config = new CompanionConfig();
            Directory.CreateDirectory(ConfigDirectory);
            File.WriteAllText(path, JsonSerializer.Serialize(config, JsonOptions), new UTF8Encoding(false));
            return config;
        }
        catch (Exception)
        {
            // A broken or read-only config must never prevent the game from starting.
            return new CompanionConfig();
        }
    }

    public static InstallPointer? ReadInstallPointer()
    {
        try
        {
            string path = Path.Combine(ConfigDirectory, "install.json");
            return File.Exists(path)
                ? JsonSerializer.Deserialize<InstallPointer>(File.ReadAllText(path), JsonOptions)
                : null;
        }
        catch (Exception) { return null; }
    }

    public string? ResolveLauncherPath(out string pipeName)
    {
        pipeName = DefaultPipeName;
        try
        {
            InstallPointer? pointer = ReadInstallPointer();
            // Accept both the install pointer's bare name and a local Windows pipe path.
            string candidate = pointer?.Pipe?.Trim() ?? "";
            const string prefix = @"\\.\pipe\";
            if (candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                candidate = candidate.Substring(prefix.Length);
            if (!string.IsNullOrWhiteSpace(candidate) && candidate.IndexOfAny(new[] { '\\', '/', ':' }) < 0)
                pipeName = candidate;

            if (!string.IsNullOrWhiteSpace(CustomLauncherPath) && File.Exists(CustomLauncherPath))
                return Path.GetFullPath(CustomLauncherPath);
            if (!string.IsNullOrWhiteSpace(pointer?.Launcher) && File.Exists(pointer.Launcher))
                return Path.GetFullPath(pointer.Launcher);
        }
        catch (Exception) { }
        return null;
    }

    public sealed class InstallPointer
    {
        public string? Launcher { get; set; }
        public string? PortableRoot { get; set; }
        public string? Pipe { get; set; }
        public string? Version { get; set; }
    }
}
