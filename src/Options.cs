using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;

namespace AudioDeviceManager
{
    [DataContract]
    sealed class AppRule
    {
        [DataMember(Name = "processName", Order = 1, IsRequired = true)]
        public string Name;
        [DataMember(Name = "enabled", Order = 2, IsRequired = true)]
        public bool Enabled = true;
        [DataMember(Name = "maxVolumePercent", Order = 3, IsRequired = true)]
        public int Percent = 10;
        [DataMember(Name = "rememberedVolumePercent", Order = 4)]
        public decimal? Remembered;
        [DataMember(Name = "volumeGroup", Order = 5, EmitDefaultValue = false)]
        public string Group;
        // While editing links, read the chosen app's latest mixer value at save time.
        public string MemorySource;

        public float? Volume { get { return (float?)(Remembered / 100m); } }

        public static string ProcessName(string input)
        {
            string name = (input ?? "").Trim().Trim('"');
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name = Path.GetFileName(name.Substring(0, name.Length - 4));
            if (String.IsNullOrWhiteSpace(name) || name != name.Trim() || name.EndsWith(".") ||
                name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Length > 251)
                throw new InvalidDataException("请输入有效的进程名，例如 player.exe。");
            return name;
        }
    }

    [DataContract]
    sealed class Options
    {
        [DataMember(Name = "syncCommunicationDevice", Order = 1, IsRequired = true)]
        public bool Sync = true;
        [DataMember(Name = "volumeEnabled", Order = 2, IsRequired = true)]
        public bool VolumeEnabled = true;
        [DataMember(Name = "applications", Order = 3, IsRequired = true)]
        public List<AppRule> Applications = new List<AppRule>();

        public bool AnyVolumeEnabled { get { return VolumeEnabled && Applications.Exists(app => app.Enabled); } }
        public AppRule Find(string name)
        {
            return Applications.Find(app => String.Equals(app.Name, name, StringComparison.OrdinalIgnoreCase));
        }
        internal static readonly string FileName = Path.Combine(Worker.ProjectFolder, "config.json");

        void NormalizeGroups()
        {
            var first = new Dictionary<string, AppRule>();
            foreach (var app in Applications)
            {
                if (String.IsNullOrWhiteSpace(app.Group)) { app.Group = null; continue; }
                AppRule source;
                if (!first.TryGetValue(app.Group, out source)) first.Add(app.Group, app);
                else
                {
                    app.Percent = source.Percent;
                    app.Remembered = source.Remembered;
                }
            }
        }

        public static Options Load() { return Access(null); }

        static Options ReadConfig()
        {
            try
            {
                using (var input = new FileStream(FileName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = new StreamReader(input))
                using (var json = new MemoryStream(Encoding.UTF8.GetBytes(reader.ReadToEnd())))
                {
                    var result = (Options)new DataContractJsonSerializer(typeof(Options)).ReadObject(json);
                    if (result == null || result.Applications == null)
                        throw new InvalidDataException("config.json 缺少应用列表。");
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var app in result.Applications)
                    {
                        if (app == null || app.Percent < 0 || app.Percent > 100 || app.Remembered < 0 || app.Remembered > 100)
                            throw new InvalidDataException("请检查 config.json 中的进程和音量设置。");
                        app.Name = AppRule.ProcessName(app.Name);
                        if (!names.Add(app.Name)) throw new InvalidDataException("重复的进程名 " + app.Name);
                    }
                    result.NormalizeGroups();
                    return result;
                }
            }
            catch (FileNotFoundException) { return new Options(); }
            catch (SerializationException e)
            {
                throw new InvalidDataException("无法读取 config.json，请检查文件格式和设置字段。", e);
            }
        }

        // Readers and writers share the lock so a read during replacement
        // cannot mistake a temporarily missing file for a first run.
        static Options Access(Action<Options> change)
        {
            using (var gate = new Mutex(false, Worker.Shared + "Config"))
            {
                try
                {
                    if (!gate.WaitOne(3000)) throw new IOException("config.json 正忙，请稍后重试。");
                }
                catch (AbandonedMutexException) { } // The caller now owns the mutex.
                try
                {
                    Options latest = ReadConfig();
                    if (change == null) return latest;
                    change(latest);
                    string temp = FileName + "." + Guid.NewGuid() + ".tmp";
                    try
                    {
                        using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        using (var writer = JsonReaderWriterFactory.CreateJsonWriter(output, Encoding.UTF8, false, true, "  "))
                            new DataContractJsonSerializer(typeof(Options)).WriteObject(writer, latest);
                        if (File.Exists(FileName)) File.Replace(temp, FileName, null);
                        else File.Move(temp, FileName);
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                    return latest;
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        public void Save()
        {
            Access(value =>
            {
                value.Sync = Sync;
                value.VolumeEnabled = VolumeEnabled;
                foreach (var app in Applications)
                {
                    var existing = value.Find(app.MemorySource ?? app.Name);
                    app.Remembered = existing == null ? null : existing.Remembered;
                    app.MemorySource = null;
                }
                NormalizeGroups();
                value.Applications = Applications;
            });
            Worker.Reload();
        }

        public static void Remember(float volume, string name, string expectedGroup = null)
        {
            Access(value =>
            {
                var app = value.Find(name);
                // A worker may flush a final slider change after the menu has regrouped apps.
                if (app == null || app.Group != expectedGroup) return;
                decimal percent = (decimal)volume * 100m;
                foreach (var item in value.Applications)
                    if (item == app || (app.Group != null && item.Group == app.Group)) item.Remembered = percent;
            });
        }
    }
}
