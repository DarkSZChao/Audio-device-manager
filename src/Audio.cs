using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace AudioDeviceManager
{
    // Windows Core Audio. Unused slots keep the native vtable order.
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevices
    {
        void EnumAudioEndpoints(int flow, int state, out IDevicesList devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
        void GetDevice();
        void RegisterEndpointNotificationCallback(IChanges callback);
        void UnregisterEndpointNotificationCallback(IChanges callback);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevicesList
    {
        void GetCount(out int count);
        void Item(int index, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice
    {
        void Activate(ref Guid id, int context, IntPtr args, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        void OpenPropertyStore(int mode, out IProperties properties);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IProperties
    {
        void GetCount(); void GetAt();
        void GetValue(ref PropertyKey key, out PropVariant value);
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Pointer;
    }

    [ComVisible(true), Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IChanges
    {
        void OnDeviceStateChanged(IntPtr id, int state);
        void OnDeviceAdded(IntPtr id);
        void OnDeviceRemoved(IntPtr id);
        void OnDefaultDeviceChanged(int flow, int role, IntPtr id);
        void OnPropertyValueChanged(IntPtr id, PropertyKey key);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PropertyKey { public Guid Format; public uint Index; }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class Changes : IChanges
    {
        internal AutoResetEvent Wake;
        public void OnDefaultDeviceChanged(int flow, int role, IntPtr id)
        {
            if (flow == 0) try { Wake.Set(); } catch (ObjectDisposedException) { }
        }
        public void OnDeviceStateChanged(IntPtr id, int state) { Signal(); }
        public void OnDeviceAdded(IntPtr id) { Signal(); }
        public void OnDeviceRemoved(IntPtr id) { Signal(); }
        void Signal() { try { Wake.Set(); } catch (ObjectDisposedException) { } }
        public void OnPropertyValueChanged(IntPtr id, PropertyKey key) { }
    }

    // Undocumented Windows PolicyConfig client. Only change eCommunications.
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicy
    {
        void GetMixFormat(); void GetDeviceFormat(); void ResetDeviceFormat();
        void SetDeviceFormat(); void GetProcessingPeriod(); void SetProcessingPeriod();
        void GetShareMode(); void SetShareMode(); void GetPropertyValue(); void SetPropertyValue();
        void SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISessionManager
    {
        void GetAudioSessionControl(); void GetSimpleAudioVolume();
        void GetSessionEnumerator(out ISessions sessions);
        void RegisterSessionNotification(INewSession callback);
        void UnregisterSessionNotification(INewSession callback);
    }

    [ComVisible(true), Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface INewSession
    {
        void OnSessionCreated(IntPtr session);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISessions
    {
        void GetCount(out int count);
        void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object control);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IControl
    {
        void GetState(out int state); void GetDisplayName(); void SetDisplayName();
        void GetIconPath(); void SetIconPath(); void GetGroupingParam(); void SetGroupingParam();
        void RegisterAudioSessionNotification(ISessionChanges callback);
        void UnregisterAudioSessionNotification(ISessionChanges callback);
        void GetSessionIdentifier();
        void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetProcessId(out int pid);
    }

    [ComVisible(true), Guid("24918ACC-64B3-37C1-8CA9-74A66E9957A8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ISessionChanges
    {
        void OnDisplayNameChanged(IntPtr name, IntPtr context);
        void OnIconPathChanged(IntPtr path, IntPtr context);
        void OnSimpleVolumeChanged(float value, int muted, IntPtr context);
        void OnChannelVolumeChanged(uint count, IntPtr levels, uint index, IntPtr context);
        void OnGroupingParamChanged(IntPtr group, IntPtr context);
        void OnStateChanged(int state);
        void OnSessionDisconnected(int reason);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class SessionChanges : ISessionChanges, INewSession
    {
        internal static readonly Guid OwnWrite = new Guid("22750849-5483-474C-A32C-DB54794F9A89");
        internal AutoResetEvent Wake;
        internal AutoResetEvent VolumeWake;
        void Signal() { try { Wake.Set(); } catch (ObjectDisposedException) { } }
        public void OnSimpleVolumeChanged(float value, int muted, IntPtr context)
        {
            if (context != IntPtr.Zero && (Guid)Marshal.PtrToStructure(context, typeof(Guid)) == OwnWrite) return;
            try { (VolumeWake ?? Wake).Set(); } catch (ObjectDisposedException) { }
        }
        public void OnStateChanged(int state) { Signal(); }
        public void OnSessionCreated(IntPtr session) { Signal(); }
        public void OnSessionDisconnected(int reason) { Signal(); }
        public void OnDisplayNameChanged(IntPtr name, IntPtr context) { }
        public void OnIconPathChanged(IntPtr path, IntPtr context) { }
        public void OnChannelVolumeChanged(uint count, IntPtr levels, uint index, IntPtr context) { }
        public void OnGroupingParamChanged(IntPtr group, IntPtr context) { }
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IVolume
    {
        void SetMasterVolume(float level, ref Guid context);
        void GetMasterVolume(out float level);
    }

    sealed class Audio : IDisposable
    {
        const int Render = 0, ConsoleRole = 0, Communications = 2;
        readonly IDevices devices = (IDevices)Create("BCDE0395-E52F-467C-8E3D-C4579291692E");
        Changes changes;
        internal bool Listening { get { return changes != null; } }
        internal readonly AutoResetEvent VolumeChanged = new AutoResetEvent(false);
        internal bool NotificationsReady { get; private set; }
        readonly VolumeRules rules;

        public Audio(VolumeRules rules = null)
        {
            this.rules = rules ?? new VolumeRules(new Options());
        }

        static object Create(string id) { return Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(id))); }
        static void Release(object value) { if (value != null) Marshal.ReleaseComObject(value); }

        public void Listen(AutoResetEvent wake)
        {
            var listener = new Changes { Wake = wake };
            devices.RegisterEndpointNotificationCallback(listener);
            changes = listener;
        }

        public void Dispose()
        {
            foreach (var item in watches.Values) item.Dispose();
            watches.Clear();
            foreach (var item in endpoints.Values) item.Dispose();
            endpoints.Clear();
            try { if (changes != null) devices.UnregisterEndpointNotificationCallback(changes); }
            catch (COMException) { }
            finally { Release(devices); VolumeChanged.Dispose(); }
        }

        [DllImport("ole32.dll")]
        static extern int PropVariantClear(ref PropVariant value);

        public string DeviceName(bool communication)
        {
            return Default(communication ? Communications : ConsoleRole, true) ?? "无可用设备";
        }

        string Default(int role, bool friendly = false)
        {
            IDevice device;
            int hr = devices.GetDefaultAudioEndpoint(Render, role, out device);
            if (hr == unchecked((int)0x80070490)) return null; // E_NOTFOUND: unplugged
            Marshal.ThrowExceptionForHR(hr);
            try
            {
                if (!friendly) { string id; device.GetId(out id); return id; }
                IProperties properties;
                device.OpenPropertyStore(0, out properties);
                try
                {
                    var key = new PropertyKey { Format = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Index = 14 };
                    PropVariant value;
                    properties.GetValue(ref key, out value);
                    try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : "未知设备"; }
                    finally { PropVariantClear(ref value); }
                }
                finally { Release(properties); }
            }
            finally { Release(device); }
        }

        internal static bool NeedsSync(string output, string call)
        {
            return !String.IsNullOrEmpty(output) && !String.Equals(output, call, StringComparison.OrdinalIgnoreCase);
        }

        public string Sync(bool inspect)
        {
            string output = Default(ConsoleRole), call = Default(Communications);
            bool mismatch = NeedsSync(output, call);
            if (inspect || mismatch)
            {
                var policy = (IPolicy)Create("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
                try { if (!inspect) policy.SetDefaultEndpoint(output, Communications); }
                finally { Release(policy); }
            }
            return output == null ? "无播放设备" : (mismatch ? "播放与通话设备不同" : "播放与通话设备一致");
        }

        // Known audio hosts can be matched even if Windows hides the executable path.
        static readonly Regex WallpaperHost = new Regex(
            @"^(?:web|edge)?wallpaper(?:[ ._-]?(?:engine|ui))?(?:[ ._-]?(?:32|64|x86|x64|arm64))?(?:\.exe)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static bool IsWallpaper(string name, Func<string> resolvePath = null)
        {
            if (String.IsNullOrEmpty(name) || name.IndexOf("wallpaper", StringComparison.OrdinalIgnoreCase) < 0) return false;
            if (WallpaperHost.IsMatch(name)) return true;
            string imagePath = resolvePath == null ? null : resolvePath();
            if (String.IsNullOrEmpty(imagePath)) return false;

            // Accept new variants beside the main executable or in its bin directory.
            // A substring alone would also catch unrelated wallpaper applications.
            string folder = Path.GetDirectoryName(imagePath);
            if (String.Equals(Path.GetFileName(folder), "bin", StringComparison.OrdinalIgnoreCase))
                folder = Path.GetDirectoryName(folder);
            return !String.IsNullOrEmpty(folder) &&
                (File.Exists(Path.Combine(folder, "wallpaper32.exe")) || File.Exists(Path.Combine(folder, "wallpaper64.exe")));
        }

        // Keep one COM reference per live session until it disappears. Callbacks
        // only wake the worker. Enumeration, writes and teardown stay on its thread.
        sealed class Watch : IDisposable
        {
            readonly IControl control;
            readonly IVolume volume;
            readonly SessionChanges callback;
            public readonly SessionLevel Level;
            public bool Seen;

            public bool Listening { get { return callback != null; } }

            public Watch(IControl session, AutoResetEvent wake, AutoResetEvent volumeWake, Action<string> report)
            {
                control = session;
                volume = (IVolume)session;
                Level = new SessionLevel { Set = Set };
                var sink = new SessionChanges { Wake = wake, VolumeWake = volumeWake };
                try
                {
                    control.RegisterAudioSessionNotification(sink);
                    callback = sink;
                }
                catch (COMException e) { report("会话通知不可用，改为定期检查 " + e.Message); }
            }

            public void Sample(bool active, bool preferred)
            {
                if (Level.Active != active || Level.Preferred != preferred) Level.Established = false;
                Level.Active = active;
                Level.Preferred = preferred;
                ReadVolume();
                Seen = true;
            }

            public void ReadVolume() { volume.GetMasterVolume(out Level.Value); }

            void Set(float value)
            {
                Guid context = SessionChanges.OwnWrite;
                volume.SetMasterVolume(value, ref context);
            }

            public void Dispose()
            {
                try { if (callback != null) control.UnregisterAudioSessionNotification(callback); }
                catch (COMException) { }
                finally { Release(control); }
            }
        }

        readonly Dictionary<string, Watch> watches = new Dictionary<string, Watch>();
        readonly List<SessionLevel> levels = new List<SessionLevel>();
        // Session instance IDs last for one session only, unlike reusable process IDs.
        readonly HashSet<string> unrelated = new HashSet<string>();
        readonly HashSet<string> seenUnrelated = new HashSet<string>();

        public List<SessionLevel> ReadTrackedVolumes()
        {
            foreach (var watch in watches.Values) watch.ReadVolume();
            return levels;
        }

        void Track(ref object session, bool preferred, AutoResetEvent wake, Action<string> report)
        {
            var control = (IControl)session;
            int state, pid;
            control.GetState(out state);
            if (state == 2) return;
            control.GetProcessId(out pid);
            if (pid == 0) return;
            string id;
            control.GetSessionInstanceIdentifier(out id);
            Watch watch;
            if (watches.TryGetValue(id, out watch))
            {
                watch.Sample(state == 1, preferred);
                return;
            }
            if (unrelated.Contains(id)) { seenUnrelated.Add(id); return; }
            string key;
            try
            {
                using (var process = Process.GetProcessById(pid))
                {
                    key = rules.Match(process.ProcessName, () =>
                    {
                        var module = process.MainModule;
                        return module == null ? null : module.FileName;
                    });
                    if (key == null)
                    {
                        seenUnrelated.Add(id);
                        return;
                    }
                }
            }
            catch (ArgumentException) { return; }
            catch (InvalidOperationException) { return; }
            catch (System.ComponentModel.Win32Exception) { return; }
            watch = new Watch(control, wake, VolumeChanged, report);
            watch.Level.Key = key;
            watches.Add(id, watch);
            session = null; // ownership transferred to Watch
            watch.Sample(state == 1, preferred);
        }

        sealed class Endpoint : IDisposable
        {
            public readonly ISessionManager Manager;
            readonly SessionChanges callback;
            public bool Seen;
            public bool Listening { get { return callback != null; } }

            public Endpoint(IDevice device, AutoResetEvent wake, Action<string> report)
            {
                Guid id = typeof(ISessionManager).GUID;
                object manager;
                device.Activate(ref id, 23, IntPtr.Zero, out manager);
                Manager = (ISessionManager)manager;
                var sink = new SessionChanges { Wake = wake };
                try
                {
                    Manager.RegisterSessionNotification(sink);
                    callback = sink;
                }
                catch (COMException e) { report("新会话通知不可用，改为定期检查 " + e.Message); }
            }

            public void Dispose()
            {
                try { if (callback != null) Manager.UnregisterSessionNotification(callback); }
                catch (COMException) { }
                finally { Release(Manager); }
            }
        }

        readonly Dictionary<string, Endpoint> endpoints = new Dictionary<string, Endpoint>();

        void Scan(IDevice device, string output, AutoResetEvent wake, Action<string> report)
        {
            string deviceId;
            device.GetId(out deviceId);
            Endpoint endpoint;
            if (!endpoints.TryGetValue(deviceId, out endpoint))
            {
                endpoint = new Endpoint(device, wake, report);
                endpoints.Add(deviceId, endpoint);
            }
            ISessions sessions = null;
            try
            {
                endpoint.Manager.GetSessionEnumerator(out sessions);
                int count;
                sessions.GetCount(out count);
                endpoint.Seen = true;
                for (int i = 0; i < count; i++)
                {
                    object session = null;
                    try
                    {
                        sessions.GetSession(i, out session);
                        Track(ref session, deviceId == output, wake, report);
                    }
                    catch (COMException e) { NotificationsReady = false; report(e.Message); }
                    finally { Release(session); }
                }
            }
            finally { Release(sessions); }
        }

        public List<SessionLevel> ReadVolumes(AutoResetEvent wake, Action<string> report)
        {
            NotificationsReady = changes != null;
            seenUnrelated.Clear();
            string output = Default(ConsoleRole);
            foreach (var item in watches.Values) item.Seen = false;
            foreach (var endpoint in endpoints.Values) endpoint.Seen = false;
            IDevicesList list;
            devices.EnumAudioEndpoints(Render, 1, out list);
            try
            {
                int count;
                list.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    IDevice device = null;
                    try { list.Item(i, out device); Scan(device, output, wake, report); }
                    catch (COMException e) { NotificationsReady = false; report(e.Message); }
                    finally { Release(device); }
                }
            }
            finally { Release(list); }
            unrelated.Clear();
            unrelated.UnionWith(seenUnrelated);
            levels.Clear();
            foreach (string id in new List<string>(watches.Keys))
            {
                Watch watch = watches[id];
                if (watch.Seen)
                {
                    NotificationsReady &= watch.Listening;
                    levels.Add(watch.Level);
                }
                else { watches.Remove(id); watch.Dispose(); }
            }
            foreach (string id in new List<string>(endpoints.Keys))
            {
                if (endpoints[id].Seen)
                {
                    NotificationsReady &= endpoints[id].Listening;
                    continue;
                }
                endpoints[id].Dispose();
                endpoints.Remove(id);
            }
            NotificationsReady &= endpoints.Count != 0;
            return levels;
        }
    }
}
