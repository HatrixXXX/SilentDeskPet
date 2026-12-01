using System;
using System.Collections.Generic;

namespace SilentDeskPet.Core
{
    [Serializable]
    public sealed class AppSettings
    {
        public int Version = 2;
        public float SizeDip = 240;
        public bool AlwaysOnTop = true;
        public int CloneLimit = 3;
        public double IdleDelaySeconds = 300;
        public double CloneIntervalSeconds = 10;
        public double RetireDelaySeconds = 1;
        public double RetireIntervalSeconds = 1;
        public bool KeyboardEnabled = true;
        public bool AudioEnabled = true;
        public float AudioSensitivity = 1;
        public int FrameRate = 30;
        public bool DoNotDisturb;
        public bool LaunchAtLogin;
        public bool MovementEnabled = true;
        public bool GazeEnabled = true;
        public string LanguageCode = "zh";
        public List<string> DisabledActionIds = new List<string>();
    }

    public enum ReminderKind { Once, Daily, Weekly }

    [Serializable]
    public sealed class ReminderItem
    {
        public string Id = Guid.NewGuid().ToString("N");
        public string Text = "";
        public ReminderKind Kind;
        public string DateLocal = "";
        public string TimeLocal = "09:00";
        public int WeekDaysMask = 62;
        public bool Enabled = true;
        public string CreatedUtc = "";
        public string LastOccurrenceKey = "";
        public string SnoozeUntilUtc = "";
        public bool Pending;
    }

    [Serializable]
    public sealed class SavedPet
    {
        public int Id;
        public double X;
        public double Y;
        public bool IsMain;
    }

    [Serializable]
    public sealed class UserDocument
    {
        public int Version = 2;
        public AppSettings Settings = new AppSettings();
        // Preserve records from previous versions when the user saves other settings.
        public List<ReminderItem> Reminders = new List<ReminderItem>();
        public List<SavedPet> Pets = new List<SavedPet>();
    }

    public struct AudioFeatures
    {
        public float Rms;
        public float Peak;
        public float Onset;
        public float BeatConfidence;
        public float TempoBpm;
        public double Timestamp;
    }

    public struct DesktopPoint
    {
        public double X, Y;
        public DesktopPoint(double x, double y) { X = x; Y = y; }
    }

    public struct DesktopRect
    {
        public double X, Y, Width, Height;
        public DesktopRect(double x, double y, double width, double height)
        { X = x; Y = y; Width = width; Height = height; }
        public bool Contains(double x, double y)
        { return x >= X && y >= Y && x < X + Width && y < Y + Height; }
    }

    public sealed class DisplayInfo
    {
        public string Id = "";
        public DesktopRect Bounds;
        public DesktopRect WorkArea;
        public float Dpi = 96;
        public bool Primary;
    }

    public interface ITextSerializer
    {
        string Serialize<T>(T value);
        T Deserialize<T>(string json);
    }
}
