using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace AudioDeviceManager
{
    // Each instance lives only as long as one session on one endpoint.
    sealed class SessionLevel
    {
        public string Key;
        public float Value;
        public bool Active, Preferred;
        public Action<float> Set;
        public bool Established;
        public int Priority { get { return (Active ? 2 : 0) + (Preferred ? 1 : 0); } }
    }

    // A single scan feeds all enabled rules, even when one app has several PIDs.
    sealed class VolumeRules : IDisposable
    {
        readonly Dictionary<string, VolumeMemory> groups =
            new Dictionary<string, VolumeMemory>(StringComparer.OrdinalIgnoreCase);
        readonly List<VolumeMemory> memories = new List<VolumeMemory>();

        public VolumeRules(Options options)
        {
            if (!options.VolumeEnabled) return;
            var shared = new Dictionary<string, VolumeMemory>();
            foreach (var app in options.Applications)
            {
                if (!app.Enabled) continue;
                VolumeMemory memory;
                if (app.Group == null || !shared.TryGetValue(app.Group, out memory))
                {
                    memory = new VolumeMemory(app.Percent, app.Volume, app.Name, app.Group);
                    if (app.Group != null) shared.Add(app.Group, memory);
                    memories.Add(memory);
                }
                groups.Add(AppRule.GroupKey(app.Name), memory);
            }
        }

        public string Match(string name, Func<string> path = null)
        {
            name = AppRule.GroupKey(name, path);
            return groups.ContainsKey(name) ? name : null;
        }

        public void Apply(IEnumerable<SessionLevel> sessions)
        {
            foreach (var group in memories) group.Sessions.Clear();
            foreach (var session in sessions)
            {
                VolumeMemory group;
                if (groups.TryGetValue(session.Key, out group)) group.Sessions.Add(session);
            }
            foreach (var group in memories)
                if (group.Sessions.Count != 0) group.Apply(group.Sessions);
        }

        public void Protect(IEnumerable<SessionLevel> sessions)
        {
            foreach (var session in sessions)
            {
                VolumeMemory group;
                if (!groups.TryGetValue(session.Key, out group)) continue;
                float maximum = group.Maximum;
                if (session.Value > maximum)
                    try { session.Set(maximum); }
                    catch (COMException e) { Worker.Log(e.Message); }
            }
        }

        public bool HasPendingWrite
        {
            get
            {
                foreach (var group in memories) if (group.HasPendingWrite) return true;
                return false;
            }
        }

        public void Flush() { foreach (var group in memories) group.Flush(); }
        public void Dispose() { Flush(); }
    }

    sealed class VolumeMemory : IDisposable
    {
        internal readonly List<SessionLevel> Sessions = new List<SessionLevel>();
        readonly string name, volumeGroup;
        readonly float ceiling;
        readonly Stopwatch pending = new Stopwatch();
        float? remembered, saved;

        internal float Maximum { get { return remembered ?? ceiling; } }

        public VolumeMemory(int percent, float? initialVolume, string name, string volumeGroup = null)
        {
            this.name = name;
            this.volumeGroup = volumeGroup;
            ceiling = percent / 100f;
            saved = remembered = initialVolume;
            if (remembered > ceiling) remembered = ceiling;
        }

        // Decide once per scan before writing, so an old level on a second device
        // cannot undo a slider movement observed on the first device.
        public void Apply(IEnumerable<SessionLevel> sessions)
        {
            SessionLevel source = null;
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
                    Worker.Log("应用音量写入失败 " + e.Message);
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
                Options.Remember(remembered.Value, name, volumeGroup);
                saved = remembered;
                pending.Reset();
            }
            catch (IOException e) { Worker.Log("保存应用音量失败 " + e.Message); }
            catch (InvalidDataException e) { Worker.Log(e.Message); }
            catch (UnauthorizedAccessException e) { Worker.Log("保存应用音量失败 " + e.Message); }
        }

        public void Dispose() { Flush(); }
    }
}
