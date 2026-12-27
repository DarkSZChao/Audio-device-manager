using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace AudioDeviceManager
{
    static class Worker
    {
        public static readonly string Exe = Application.ExecutablePath;
#if CHECK
        public static readonly string ProjectFolder = Check.TestFolder;
        static readonly string Prefix = @"Local\" + Path.GetFileName(ProjectFolder) + ".";
        internal static readonly string Shared = @"Global\" + Path.GetFileName(ProjectFolder) + ".";
#else
        public static readonly string ProjectFolder = Application.StartupPath;
        static readonly string Prefix = @"Local\AudioDeviceManager." + Startup.Sid + ".";
        internal static readonly string Shared = @"Global\AudioDeviceManager." + Startup.Sid + ".";
#endif
        internal static readonly string LogFolder = Path.Combine(ProjectFolder, ".build");
        public static bool Running { get { return Exists(Prefix + "Stop"); } }
        public static bool Protecting { get { return Exists(Shared + "BootStop"); } }
        static bool Exists(string name)
        {
            EventWaitHandle handle;
            if (!EventWaitHandle.TryOpenExisting(name, System.Security.AccessControl.EventWaitHandleRights.Synchronize, out handle)) return false;
            handle.Dispose();
            return true;
        }
        static void Signal(string name)
        {
            EventWaitHandle handle;
            if (EventWaitHandle.TryOpenExisting(name, System.Security.AccessControl.EventWaitHandleRights.Modify, out handle))
                using (handle) handle.Set();
        }
        public static void Reload() { Signal(Prefix + "Reload"); }

        public static void Stop()
        {
            Signal(Shared + "BootStop");
            Signal(Prefix + "Stop");
            for (int i = 0; i < 50 && (Running || Protecting); i++) Thread.Sleep(100);
            if (Running || Protecting) throw new InvalidOperationException("后台未能及时退出，请稍后再试。");
        }

        public static void Start()
        {
            if (Running) return;
            using (Process p = Process.Start(new ProcessStartInfo(Exe, "--worker") { UseShellExecute = false, CreateNoWindow = true }))
            {
                for (int i = 0; i < 50 && !Running && !p.HasExited; i++) Thread.Sleep(100);
                if (!Running) throw new InvalidOperationException("启动失败，请检查 " + LogFolder + " 下的日志。");
            }
        }

        static DateTime lastLog;
        public static void Log(string message)
        {
            if ((DateTime.UtcNow - lastLog).TotalSeconds < 60) return;
            lastLog = DateTime.UtcNow;
            try
            {
                Directory.CreateDirectory(LogFolder);
                string path = Path.Combine(LogFolder, "worker.log");
                if (File.Exists(path) && new FileInfo(path).Length > 262144) File.WriteAllText(path, "");
                File.AppendAllText(path, DateTime.Now + "  " + message + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static EventWaitHandle SharedEvent(string name, out bool first)
        {
            // The S4U and desktop logons have different logon SIDs, but share the user SID.
            var security = new System.Security.AccessControl.EventWaitHandleSecurity();
            security.AddAccessRule(new System.Security.AccessControl.EventWaitHandleAccessRule(
                System.Security.Principal.WindowsIdentity.GetCurrent().User,
                System.Security.AccessControl.EventWaitHandleRights.FullControl,
                System.Security.AccessControl.AccessControlType.Allow));
            return new EventWaitHandle(false, EventResetMode.ManualReset, Shared + name, out first, security);
        }

        internal static void Protect(IEnumerable<WallpaperLevel> sessions, float maximum)
        {
            foreach (var session in sessions)
                if (session.Value > maximum)
                    try { session.Set(maximum); }
                    catch (System.Runtime.InteropServices.COMException e) { Log(e.Message); }
        }

        // Boot runs in a non-interactive session. Never learn volume changes here,
        // raise a quiet session, or change the interactive user's communications role.
        public static void RunBoot(Action<IEnumerable<WallpaperLevel>, float> protect)
        {
            bool first;
            using (var stop = SharedEvent("BootStop", out first))
            using (var change = new AutoResetEvent(false))
            {
                if (!first) return;
                var started = DateTime.Now;
                bool found = false;
                Action<string> record = message =>
                {
                    try
                    {
                        Directory.CreateDirectory(LogFolder);
                        File.WriteAllText(Path.Combine(LogFolder, "boot-status.txt"),
                            started.ToString("yyyy-MM-dd HH:mm:ss") + "  开机保护启动" + Environment.NewLine +
                            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine +
                            (found ? "检测到壁纸音频会话" : "未检测到壁纸音频会话"));
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                };
                record("正在等待壁纸音频");
                while (!stop.WaitOne(0) && !Exists(Shared + "Desktop"))
                {
                    try
                    {
                        var options = Options.Load();
                        if (!options.Limit) { record("未启用壁纸音量保护"); return; }
                        float maximum = Math.Min(options.Percent / 100f, options.Volume ?? 1f);
                        using (var audio = new Audio())
                        {
                            try { audio.Listen(change); } catch (Exception e) { Log(e.Message); }
                            var signals = new WaitHandle[] { stop, change, audio.VolumeChanged };
                            int wake = 1;
                            do
                            {
                                var sessions = wake == 2 ? audio.ReadTrackedVolumes() : audio.ReadVolumes(change, Log);
                                protect(sessions, maximum);
                                if (!found && sessions.Count > 0)
                                {
                                    found = true;
                                    record("正在保护壁纸音量");
                                }
                                int delay = !audio.NotificationsReady || wake == 1 ? 350 : 5000;
                                wake = WaitHandle.WaitAny(signals, delay);
                            } while (wake != 0 && !Exists(Shared + "Desktop"));
                        }
                    }
                    catch (Exception e)
                    {
                        Log("开机保护 " + e.Message);
                        stop.WaitOne(1000); // Audio service may not be ready yet.
                    }
                }
                record(Exists(Shared + "Desktop") ? "桌面后台已接管" : "已停止");
            }
        }

        public static void Run()
        {
            bool first;
            using (var mutex = new Mutex(false, Prefix + "Worker", out first))
            {
                if (!first) return;
                using (var desktop = SharedEvent("Desktop", out first))
                using (var stop = new EventWaitHandle(false, EventResetMode.ManualReset, Prefix + "Stop"))
                using (var reload = new EventWaitHandle(false, EventResetMode.AutoReset, Prefix + "Reload"))
                using (var change = new AutoResetEvent(false))
                {
                    Signal(Shared + "BootStop");
                    var control = new WaitHandle[] { stop, reload };
                    while (!stop.WaitOne(0))
                    {
                        try
                        {
                            var options = Options.Load();
                            if (!options.Sync && !options.Limit)
                            {
                                WaitHandle.WaitAny(control);
                                continue;
                            }
                            using (var memory = options.Limit ? new VolumeMemory(options.Percent, options.Volume) : null)
                            using (var audio = new Audio())
                            {
                                try { audio.Listen(change); }
                                catch (Exception e) { Log("切换通知不可用，将定期检查。" + e.Message); }
                                var signals = new WaitHandle[] { stop, reload, change, audio.VolumeChanged };
                                int wake = 2;
                                do
                                {
                                    // A mixer slider change needs only the existing wallpaper sessions.
                                    bool rescan = wake != 3;
                                    bool retry = !audio.Listening || wake == 2;
                                    if (options.Sync && rescan)
                                        try { audio.Sync(false); }
                                        catch (Exception e) { retry = true; Log("通话同步失败 " + e.Message); }
                                    if (memory != null)
                                        try
                                        {
                                            memory.Apply(rescan ? audio.ReadVolumes(change, Log) : audio.ReadTrackedVolumes());
                                            retry |= !audio.NotificationsReady;
                                        }
                                        catch (Exception e) { retry = true; Log("壁纸限音失败 " + e.Message); }
                                    // Flush a settled slider without forcing another device scan.
                                    if (memory != null && memory.HasPendingWrite)
                                    {
                                        wake = WaitHandle.WaitAny(signals, 350);
                                        if (wake != WaitHandle.WaitTimeout) continue;
                                        memory.Flush();
                                    }
                                    wake = WaitHandle.WaitAny(signals, retry ? 500 : 10000);
                                } while (wake != 0 && wake != 1);
                            }
                        }
                        catch (Exception e)
                        {
                            Log(e.Message);
                            WaitHandle.WaitAny(control, 5000);
                        }
                    }
                }
            }
        }
    }
}
