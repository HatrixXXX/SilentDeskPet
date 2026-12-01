using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;

namespace SilentDeskPet.Core
{
    public sealed class AtomicDocumentStore
    {
        private readonly string directory;
        private readonly ITextSerializer serializer;
        private readonly string stagingPath;
        private readonly object sync = new object();
        public string MainPath { get; }
        public string BackupPath { get; }
        public string RecoveryNotice { get; private set; } = "";

        public AtomicDocumentStore(string directory, ITextSerializer serializer)
        {
            if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("数据目录不能为空。", nameof(directory));
            this.directory = Path.GetFullPath(directory);
            this.serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
            MainPath = Path.Combine(this.directory, "user-data.json");
            BackupPath = Path.Combine(this.directory, "user-data.backup.json");
            stagingPath = MainPath + ".pending-" + Guid.NewGuid().ToString("N");
        }

        public UserDocument Load()
        {
            lock (sync)
            {
                Directory.CreateDirectory(directory);
                RecoveryNotice = "";
                bool mainExists = File.Exists(MainPath);
                bool backupExists = File.Exists(BackupPath);
                if (!mainExists && !backupExists) return new UserDocument();
                UserDocument document;
                if (mainExists && TryRead(MainPath, out document)) return document;
                if (backupExists && TryRead(BackupPath, out document))
                {
                    string backup = ReadText(BackupPath);
                    RetrySharingViolation(() => WriteDurable(stagingPath, backup));
                    string corruptCopy = mainExists ? CorruptPath() : null;
                    RetrySharingViolation(() => {
                        if (mainExists) File.Replace(stagingPath, MainPath, corruptCopy, true);
                        else File.Move(stagingPath, MainPath);
                    });
                    RecoveryNotice = mainExists ? "已从备份恢复数据；无法读取的原文件已保留。" : "主数据文件缺失，已从备份恢复。";
                    return document;
                }
                throw new InvalidDataException("数据文件和备份均无法读取，原文件已保留，未创建空白数据覆盖。");
            }
        }

        public void Save(UserDocument document)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            lock (sync)
            {
                Normalize(document);
                string text = serializer.Serialize(document);
                if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("保存的数据为空，原文件未改动。");
                Directory.CreateDirectory(directory);
                // Keep one private staging path for this store. A persistent sharing violation
                // leaves the latest complete write available for the next save attempt.
                RetrySharingViolation(() => WriteDurable(stagingPath, text));
                RetrySharingViolation(() => {
                    if (!File.Exists(MainPath))
                    {
                        File.Move(stagingPath, MainPath);
                        return;
                    }
                    if (TryRead(MainPath, out _))
                        File.Replace(stagingPath, MainPath, BackupPath, true);
                    else
                    {
                        File.Replace(stagingPath, MainPath, CorruptPath(), true);
                        RecoveryNotice = "无法读取的原数据已另存保留；现有备份未覆盖。";
                    }
                });
            }
        }

        private bool TryRead(string path, out UserDocument document)
        {
            string text = ReadText(path);
            document = null;
            try { document = serializer.Deserialize<UserDocument>(text); }
            catch (Exception error) when (!(error is IOException) && !(error is UnauthorizedAccessException)) { return false; }
            if (document == null) return false;
            Normalize(document);
            return true;
        }

        private static void Normalize(UserDocument document)
        {
            if (document.Version > SettingsValidation.DocumentVersion) throw new NotSupportedException("数据来自更新版本，请使用对应版本打开，避免丢失内容。");
            document.Version = SettingsValidation.DocumentVersion;
            document.Settings = SettingsValidation.Normalize(document.Settings);
            if (document.Reminders == null) document.Reminders = new List<ReminderItem>();
            if (document.Pets == null) document.Pets = new List<SavedPet>();
        }

        private string CorruptPath()
        {
            string suffix = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
            return MainPath + ".corrupt-" + suffix;
        }

        private static string ReadText(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                return reader.ReadToEnd();
        }

        private static void RetrySharingViolation(Action operation)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { operation(); return; }
                catch (IOException error) when (attempt < 6 &&
                    ((error.HResult & 0xffff) == 32 || (error.HResult & 0xffff) == 33 || (error.HResult & 0xffff) == 1175))
                {
                    // Win32 ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION / ERROR_UNABLE_TO_REMOVE_REPLACED. Limit total wait to 315 ms.
                    Thread.Sleep(5 << attempt);
                }
            }
        }

        private static void WriteDurable(string path, string text)
        {
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, true))
                { writer.Write(text); writer.Flush(); }
                stream.Flush(true);
            }
        }
    }
}
