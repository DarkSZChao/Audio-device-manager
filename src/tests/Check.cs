using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace AudioDeviceManager
{
    static class Check
    {
        public static readonly string TestFolder = Application.ExecutablePath + ".data";

        static WallpaperLevel Session(float level, bool preferred = true)
        {
            var session = new WallpaperLevel { Value = level, Active = true, Preferred = preferred };
            session.Set = value => session.Value = value;
            return session;
        }

        static void CheckMemory()
        {
            var speakers = Session(.08f);
            var other = Session(1f, false);
            using (var memory = new VolumeMemory(10, VolumeMemory.Read()))
            {
                memory.Apply(new WallpaperLevel[0]);
                Assert(!VolumeMemory.Read().HasValue, "No session, no initial volume");
                memory.Apply(new[] { other, speakers });
                Assert(VolumeMemory.Read() == .08f && other.Value == .08f, "Prefer active default");
                speakers.Value = .06f;
                memory.Apply(new[] { other, speakers });
                Assert(other.Value == .06f, "External mixer adjustment");
                speakers.Value = 1;
                memory.Apply(new[] { speakers, other });
                Assert(speakers.Value == .06f, "Full-volume reset");
                speakers.Value = .12f;
                memory.Apply(new[] { speakers, other });
                Assert(speakers.Value == .06f, "Ignore above-ceiling changes");
                var headset = Session(.03f);
                memory.Apply(new[] { headset });
                Assert(headset.Value == .06f, "Restore on device change");
                headset.Value = .09f;
                memory.Apply(new[] { headset });
                Thread.Sleep(380);
                memory.Apply(new[] { headset });
                Assert(VolumeMemory.Read() == .09f, "Persist settled slider");
                headset.Value = .0552f;
                memory.Apply(new[] { headset });
            }
            Assert(VolumeMemory.Read() == .0552f, "Flush on stop without rounding");
            var restarted = Session(1f);
            using (var memory = new VolumeMemory(10, VolumeMemory.Read())) memory.Apply(new[] { restarted });
            Assert(restarted.Value == .0552f, "Restore after restart");
            using (var memory = new VolumeMemory(4, VolumeMemory.Read())) memory.Apply(new[] { restarted });
            Assert(restarted.Value == .04f && VolumeMemory.Read() == .04f, "Lower ceiling");
            using (var memory = new VolumeMemory(30, VolumeMemory.Read())) memory.Apply(new[] { restarted });
            Assert(restarted.Value == .04f, "Raising ceiling must not raise volume");
            using (var memory = new VolumeMemory(0, VolumeMemory.Read())) memory.Apply(new[] { restarted });
            Assert(VolumeMemory.Read() == 0 && restarted.Value == 0, "Zero ceiling");
            restarted = Session(1f);
            using (var memory = new VolumeMemory(10, VolumeMemory.Read())) memory.Apply(new[] { restarted });
            Assert(restarted.Value == 0, "Remember silence");
            File.Delete(Options.FileName);
            using (var memory = new VolumeMemory(10, VolumeMemory.Read())) memory.Apply(new[] { Session(1f) });
            Assert(VolumeMemory.Read() == .10f, "Missing config, initial ceiling");
            Console.WriteLine("Mixer memory and ceiling tests passed.");
        }

        static void CheckConfig()
        {
            Assert(Options.FileName == Path.Combine(TestFolder, "config.json"), "Config isolation");
            var menu = Options.Load();
            Assert(menu.Sync && menu.Limit && menu.Percent == 10 && menu.Volume == null, "Defaults");
            Options.Remember(.0552f);
            menu.Sync = false;
            menu.Percent = 12;
            menu.Save();
            Assert(Options.Load().Volume == .0552f, "Stale menu preserves current volume");
            Options.Remember(.08f);
            var actual = Options.Load();
            Assert(!actual.Sync && actual.Limit && actual.Percent == 12 && actual.Volume == .08f, "Worker preserves menu settings");
            Assert(Directory.GetFiles(TestFolder).Length == 1, "Single JSON config");
            File.WriteAllText(Options.FileName, "invalid");
            try { menu.Save(); throw new Exception("Invalid JSON overwritten"); }
            catch (InvalidDataException) { Assert(File.ReadAllText(Options.FileName) == "invalid", "Invalid JSON retained"); }
            File.Delete(Options.FileName);
            Console.WriteLine("Portable JSON and independent settings updates passed.");
        }

        static void CheckWallpaperVariants()
        {
            foreach (string name in new[] { "wallpaper", "wallpaper32.exe", "Wallpaper64", "wallpaper_x64",
                "Wallpaper Engine", "wallpaperui", "webwallpaper32", "webwallpaper64.exe", "EDGEWALLPAPER64.exe",
                "edgewallpaper-arm64" })
                Assert(Audio.IsWallpaper(name), "Wallpaper host: " + name);
            foreach (string name in new[] { "discord", "wallpaperservice32", "BingWallpaper", "WallpaperChanger" })
                Assert(!Audio.IsWallpaper(name), "Unrelated process: " + name);

            string marker = Path.Combine(TestFolder, "wallpaper32.exe");
            string variant = Path.Combine(TestFolder, "bin", "wallpaper_next.exe");
            Assert(!Audio.IsWallpaper("wallpaper_next", () => variant), "Unverified directory");
            File.WriteAllBytes(marker, new byte[0]);
            try
            {
                Assert(Audio.IsWallpaper("wallpaper_next", () => variant), "New bin host");
                Assert(Audio.IsWallpaper("wallpaper_beta", () => Path.Combine(TestFolder, "wallpaper_beta.exe")), "New root host");
                Assert(!Audio.IsWallpaper("other", () => variant), "Unrelated sibling");
            }
            finally { File.Delete(marker); }

            var main32 = Session(1f);
            var web = Session(1f);
            var main64 = Session(1f);
            using (var memory = new VolumeMemory(10, VolumeMemory.Read()))
            {
                memory.Apply(new[] { main32, web });
                web.Value = .06f;
                memory.Apply(new[] { main32, web });
                Assert(main32.Value == .06f, "Web host updates main host");
                memory.Apply(new[] { main64, web });
                Assert(main64.Value == .06f, "New 64-bit host inherits shared volume");
                main64.Value = .03f;
                memory.Apply(new[] { main64, web });
                Assert(web.Value == .03f, "64-bit host updates web host");
            }
            Assert(VolumeMemory.Read() == .03f, "One persistent value for all variants");
            File.Delete(Options.FileName);
            Console.WriteLine("Wallpaper variants and shared volume passed.");
        }

        static void CheckNotifications()
        {
            using (var wake = new AutoResetEvent(false))
            using (var slider = new AutoResetEvent(false))
            {
                var events = new SessionChanges { Wake = wake, VolumeWake = slider };
                IntPtr context = Marshal.AllocHGlobal(16);
                try
                {
                    Marshal.StructureToPtr(SessionChanges.OwnWrite, context, false);
                    events.OnSimpleVolumeChanged(.1f, 0, context);
                    Assert(!wake.WaitOne(0) && !slider.WaitOne(0), "Ignore own writes");
                    events.OnSimpleVolumeChanged(.08f, 0, IntPtr.Zero);
                    Assert(slider.WaitOne(0) && !wake.WaitOne(0), "Mixer change avoids a device scan");
                    events.OnSessionCreated(IntPtr.Zero);
                    Assert(wake.WaitOne(0) && !slider.WaitOne(0), "New session triggers scan");
                }
                finally { Marshal.FreeHGlobal(context); }
            }
        }

        static void CheckWorker()
        {
            Assert(!Directory.Exists(TestFolder) && Worker.ProjectFolder == TestFolder, "Test isolation");
            string logs = Path.Combine(TestFolder, ".build");
            Assert(Worker.LogFolder == logs, "Project-local logs");
            try
            {
                Directory.CreateDirectory(TestFolder);
                Assert(Worker.Exe == Application.ExecutablePath, "Run the project executable in place");
                CheckConfig();
                CheckWallpaperVariants();
                CheckMemory();
                var quiet = Session(.02f);
                var reset = Session(1f);
                Worker.Protect(new[] { quiet, reset }, .06f);
                Assert(quiet.Value == .02f && reset.Value == .06f && VolumeMemory.Read() == .1f, "Boot only lowers volume");
                var options = new Options { Sync = false, Limit = false, Percent = 7 };
                options.Save();
                Assert(Options.Load().Percent == 7 && Directory.GetFiles(TestFolder, "*.exe").Length == 0, "Settings without copying");
                Worker.Log("log test");
                Assert(File.ReadAllText(Path.Combine(logs, "worker.log")).Contains("log test"), "Worker log");
                string status = Path.Combine(logs, "boot-status.txt");
                options.Limit = true;
                options.Save();
                using (var boot = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    Worker.Exe, "--boot") { UseShellExecute = false, CreateNoWindow = true }))
                {
                    for (int i = 0; i < 50 && !File.Exists(status) && !boot.HasExited; i++) Thread.Sleep(100);
                    Assert(File.Exists(status) && Worker.Protecting, "Boot session");
                    Thread.Sleep(500);
                    options.Limit = false;
                    options.Save();
                    Worker.Start();
                    Assert(boot.WaitForExit(5000) && boot.ExitCode == 0 &&
                        File.ReadAllText(status).Contains("桌面后台已接管"), "Desktop takeover");
                }
                Worker.Start();
                Assert(Worker.Running && !Worker.Protecting, "Worker missing");
                options.Percent = 12;
                options.Save();
                Assert(Options.Load().Percent == 12, "Settings update");
                Worker.Stop();
                Assert(!Worker.Running && File.Exists(Worker.Exe), "Stop leaves project executable intact");
                Worker.Start();
                Worker.Stop();
                Assert(!Worker.Running, "Stop");
            }
            finally
            {
                Worker.Stop();
                File.Delete(Options.FileName);
                File.Delete(Path.Combine(logs, "boot-status.txt"));
                File.Delete(Path.Combine(logs, "worker.log"));
                if (Directory.Exists(logs)) Directory.Delete(logs);
                if (Directory.Exists(TestFolder)) Directory.Delete(TestFolder);
            }
        }

        static void CreateHandles(Control control)
        {
            IntPtr handle = control.Handle;
            foreach (Control child in control.Controls) CreateHandles(child);
        }

        static void Assert(bool value, string message)
        {
            if (!value) throw new Exception(message);
        }

        [MTAThread]
        static int Main(string[] args)
        {
            try
            {
                if (args.Length == 1 && args[0] == "--boot")
                {
                    Worker.RunBoot(delegate { }); // read-only sample in the isolated test process
                    return 0;
                }
                if (args.Length == 1 && args[0] == "--worker")
                {
                    var options = Options.Load();
                    if (options.Sync || options.Limit) return 2;
                    Worker.Run();
                    return 0;
                }
                Assert(Audio.NeedsSync("A", "B") && Audio.NeedsSync("A", null), "Mismatch");
                Assert(Menu.AutoStartStatus(TaskState.Enabled, TaskState.Enabled) == "已启用" &&
                    Menu.AutoStartStatus(TaskState.Missing, TaskState.Missing) == "未添加" &&
                    Menu.AutoStartStatus(TaskState.Disabled, TaskState.Disabled) == "已禁用" &&
                    Menu.AutoStartStatus(TaskState.Missing, TaskState.Enabled) == "仅登录时" &&
                    Menu.AutoStartStatus(TaskState.Enabled, TaskState.Missing) == "仅开机保护" &&
                    Menu.AutoStartStatus(TaskState.Unknown, TaskState.Enabled) == "请核对", "Combined startup status");
                Assert(!Audio.NeedsSync("A", "a") && !Audio.NeedsSync(null, "B"), "Matching/unplugged");
                Assert(!Startup.Matches(false, "another.exe", "--worker"), "Unrelated action");
                Assert(!Startup.Matches(true, Worker.Exe, "--worker"), "Different arguments");
                var tasks = new Startup();
                foreach (bool boot in new[] { true, false })
                {
                    dynamic def = tasks.Definition(boot);
                    Assert(def.Triggers.Count == 1 && def.Triggers[1].Type == (boot ? 8 : 9) &&
                        def.Principal.LogonType == (boot ? 2 : 3) && def.Principal.RunLevel == 0, "Trigger and principal");
                    Assert(def.Actions.Count == 1 && Startup.Matches(boot, def.Actions[1].Path, def.Actions[1].Arguments) &&
                        def.Actions[1].WorkingDirectory == Application.StartupPath, "Action");
                    Assert(def.Settings.ExecutionTimeLimit == "PT0S" && !def.Settings.DisallowStartIfOnBatteries &&
                        !def.Settings.StopIfGoingOnBatteries, "Task constraints");
                    if (boot)
                    {
                        string command = Startup.BootCommand(true, (string)def.XmlText, true);
                        Assert(command.Contains("RegisterTask($name,$xml,1,") && !command.Contains("DeleteTask"), "Validation only");
                        var check = new System.Diagnostics.ProcessStartInfo(
                            Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                            "-NoProfile -NonInteractive -Command \"" + command + "\"") { UseShellExecute = false };
                        using (var process = System.Diagnostics.Process.Start(check))
                        {
                            process.WaitForExit();
                            Assert(process.ExitCode == 0, "Windows task XML validation");
                        }
                    }
                    Console.WriteLine((boot ? "Boot" : "Logon") + " definition passed.");
                }
                using (var wake = new AutoResetEvent(false))
                using (var audio = new Audio())
                {
                    audio.Listen(wake);
                    Console.WriteLine("Output: " + audio.DeviceName(false) + ", calls: " + audio.DeviceName(true));
                    Console.WriteLine(audio.Sync(true));
                    for (int i = 0; i < 3; i++)
                    {
                        foreach (var level in audio.ReadVolumes(wake, message => { throw new Exception(message); }))
                            Console.WriteLine("Read-only wallpaper session: " + level.Value.ToString("P1"));
                        audio.ReadTrackedVolumes();
                    }
                }
                Application.EnableVisualStyles();
                string projectConfig = Path.Combine(Directory.GetParent(Application.StartupPath).FullName, "config.json");
                Assert(!Directory.Exists(TestFolder) && Options.FileName == Path.Combine(TestFolder, "config.json"), "Preview isolation");
                Directory.CreateDirectory(TestFolder);
                try
                {
                    if (File.Exists(projectConfig)) File.Copy(projectConfig, Options.FileName);
                    Options.Load();
                    using (var menu = new Menu())
                    using (var image = new System.Drawing.Bitmap(menu.Width, menu.Height))
                    {
                        CreateHandles(menu);
                        menu.DrawToBitmap(image, new System.Drawing.Rectangle(0, 0, menu.Width, menu.Height));
                        if (args.Length == 1) image.Save(args[0]);
                    }
                }
                finally { File.Delete(Options.FileName); Directory.Delete(TestFolder); }
                Console.WriteLine("Read-only checks passed.");
                CheckNotifications();
                CheckWorker();
                Console.WriteLine("Isolated worker checks passed.");
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
