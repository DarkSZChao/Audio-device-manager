using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;

namespace AudioDeviceManager
{
    [DataContract]
    sealed class Options
    {
        [DataMember(Name = "syncCommunicationDevice", Order = 1, IsRequired = true)]
        public bool Sync = true;
        [DataMember(Name = "limitWallpaperVolume", Order = 2, IsRequired = true)]
        public bool Limit = true;
        [DataMember(Name = "maxVolumePercent", Order = 3, IsRequired = true)]
        public int Percent = 10;
        [DataMember(Name = "rememberedVolumePercent", Order = 4)]
        decimal? volumePercent;

        public float? Volume { get { return (float?)(volumePercent / 100m); } }
        internal static readonly string FileName = Path.Combine(Worker.ProjectFolder, "config.json");

        public static Options Load()
        {
            if (!File.Exists(FileName)) return new Options();
            try
            {
                using (var input = new FileStream(FileName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = new StreamReader(input))
                using (var json = new MemoryStream(Encoding.UTF8.GetBytes(reader.ReadToEnd())))
                {
                    var result = (Options)new DataContractJsonSerializer(typeof(Options)).ReadObject(json);
                    if (result == null || result.Percent < 0 || result.Percent > 100 ||
                        result.volumePercent < 0 || result.volumePercent > 100)
                        throw new InvalidDataException("请检查 config.json，音量百分比应在 0 到 100 之间。");
                    return result;
                }
            }
            catch (SerializationException e)
            {
                throw new InvalidDataException("无法读取 config.json，请检查文件格式和设置字段。", e);
            }
        }

        // The menu and the worker each own different fields. Merge under one
        // interprocess lock, then publish the complete file in a single operation.
        static void Update(Action<Options> change)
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
                    Options latest = Load();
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
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        public void Save()
        {
            Update(value =>
            {
                value.Sync = Sync;
                value.Limit = Limit;
                value.Percent = Percent;
            });
            Worker.Reload();
        }

        public static void Remember(float volume)
        {
            Update(value => value.volumePercent = (decimal)volume * 100m);
        }
    }
}
