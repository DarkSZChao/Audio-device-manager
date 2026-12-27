using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace AudioDeviceManager
{
    // Each instance lives only as long as one session on one endpoint.
    sealed class WallpaperLevel
    {
        public float Value;
        public bool Active, Preferred;
        public Action<float> Set;
        public bool Established;
        public int Priority { get { return (Active ? 2 : 0) + (Preferred ? 1 : 0); } }
    }

    sealed class VolumeMemory : IDisposable
    {
        readonly float ceiling;
        readonly Stopwatch pending = new Stopwatch();
        float? remembered, saved;

        public static float? Read()
        {
            try { return Options.Load().Volume; }
            catch (InvalidDataException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return null;
        }

        public VolumeMemory(int percent, float? initialVolume)
        {
            ceiling = percent / 100f;
            saved = remembered = initialVolume;
            if (remembered > ceiling) remembered = ceiling;
        }

        // Decide once per scan before writing, so an old level on a second device
        // cannot undo a slider movement observed on the first device.
        public void Apply(IEnumerable<WallpaperLevel> sessions)
        {
            WallpaperLevel source = null;
            foreach (var s in sessions)
            {
                if (remembered.HasValue)
                {
                    if (!s.Established || s.Value > ceiling || Same(s.Value, remembered.Value)) continue;
                }
                if (source == null || s.Priority > source.Priority ||
                    (s.Priority == source.Priority && s.Value < source.Value)) source = s;
            }
            if (source != null)
            {
                remembered = Math.Min(source.Value, ceiling);
                pending.Restart();
            }
            if (!remembered.HasValue) return;
            float target = remembered.Value;
            foreach (var s in sessions)
            {
                try
                {
                    if (s.Value > ceiling || !Same(s.Value, target)) s.Set(target);
                    s.Established = true;
                }
                catch (COMException e)
                {
                    s.Established = false;
                    Worker.Log("壁纸音量写入失败 " + e.Message);
                }
            }
            if (!saved.HasValue || !pending.IsRunning || pending.ElapsedMilliseconds >= 350) Flush();
        }

        static bool Same(float a, float b) { return Math.Abs(a - b) < .00001f; }

        internal bool HasPendingWrite { get { return remembered.HasValue && saved != remembered; } }

        internal void Flush()
        {
            if (!remembered.HasValue || saved == remembered) return;
            try
            {
                Options.Remember(remembered.Value);
                saved = remembered;
                pending.Reset();
            }
            catch (IOException e) { Worker.Log("保存壁纸音量失败 " + e.Message); }
            catch (InvalidDataException e) { Worker.Log(e.Message); }
            catch (UnauthorizedAccessException e) { Worker.Log("保存壁纸音量失败 " + e.Message); }
        }

        public void Dispose() { Flush(); }
    }
}
