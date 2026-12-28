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

        static Options WithApp(int percent = 10)
        {
            return new Options { Applications = { new AppRule { Name = "wallpaper", Percent = percent } } };
        }

        static float? ReadMemory() { return Options.Load().Find("wallpaper").Volume; }

        static VolumeMemory Memory(int percent)
        {
            return new VolumeMemory(percent, ReadMemory(), "wallpaper");
        }

        static SessionLevel Session(float level, bool preferred = true)
        {
            var session = new SessionLevel { Key = "wallpaper", Value = level, Active = true, Preferred = preferred };
            session.Set = value => session.Value = value;
            return session;
        }

        static void CheckMemory()
        {
            WithApp().Save();
            var speakers = Session(.08f);
            var other = Session(1f, false);
            using (var memory = Memory(10))
            {
                memory.Apply(new SessionLevel[0]);
                Assert(!ReadMemory().HasValue, "No session, no initial volume");
                memory.Apply(new[] { other, speakers });
                Assert(ReadMemory() == .08f && other.Value == .08f, "Prefer active default");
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
                Assert(ReadMemory() == .09f, "Persist settled slider");
                headset.Value = .0552f;
                memory.Apply(new[] { headset });
            }
            Assert(ReadMemory() == .0552f, "Flush on stop without rounding");
            var restarted = Session(1f);
            using (var memory = Memory(10)) memory.Apply(new[] { restarted });
            Assert(restarted.Value == .0552f, "Restore after restart");
            using (var memory = Memory(4)) memory.Apply(new[] { restarted });
            Assert(restarted.Value == .04f && ReadMemory() == .04f, "Lower ceiling");
            using (var memory = Memory(30)) memory.Apply(new[] { restarted });
            Assert(restarted.Value == .04f, "Raising ceiling must not raise volume");
            using (var memory = Memory(0)) memory.Apply(new[] { restarted });
            Assert(ReadMemory() == 0 && restarted.Value == 0, "Zero ceiling");
            restarted = Session(1f);
            using (var memory = Memory(10)) memory.Apply(new[] { restarted });
            Assert(restarted.Value == 0, "Remember silence");
            File.Delete(Options.FileName);
            WithApp().Save();
            using (var memory = Memory(10)) memory.Apply(new[] { Session(1f) });
            Assert(ReadMemory() == .10f, "New rule, initial ceiling");
            Console.WriteLine("Mixer memory and ceiling tests passed.");
        }

        static void CheckConfig()
        {
            Assert(Options.FileName == Path.Combine(TestFolder, "config.json"), "Config isolation");
            var defaults = Options.Load();
            Assert(defaults.Sync && defaults.VolumeEnabled && !defaults.AnyVolumeEnabled && defaults.Applications.Count == 0, "Defaults");
            var menu = WithApp();
            menu.Save();
            Options.Remember(.0552f, "wallpaper");
            menu.Sync = false;
            menu.Applications[0].Percent = 12;
            menu.Save();
            Assert(ReadMemory() == .0552f, "Stale menu preserves current volume");
            Options.Remember(.08f, "wallpaper");
            var actual = Options.Load();
            Assert(!actual.Sync && actual.AnyVolumeEnabled && actual.Applications[0].Percent == 12 && ReadMemory() == .08f, "Worker preserves menu settings");
            Assert(Directory.GetFiles(TestFolder).Length == 1, "Single JSON config");
            foreach (var invalid in new[] { "invalid", "{\"syncCommunicationDevice\":true}",
                "{\"syncCommunicationDevice\":true,\"applications\":[]}" })
            {
                File.WriteAllText(Options.FileName, invalid);
                try { menu.Save(); throw new Exception("Invalid config overwritten"); }
                catch (InvalidDataException) { Assert(File.ReadAllText(Options.FileName) == invalid, "Invalid config retained"); }
            }
            File.Delete(Options.FileName);
            Console.WriteLine("Portable JSON and independent settings updates passed.");
        }

        static void CheckApplications()
        {
            WithApp().Save();
            Options.Remember(.07f, "wallpaper");
            var menu = Options.Load();
            Assert(menu.AnyVolumeEnabled && menu.Find("wallpaper").Volume == .07f && menu.Applications.Count == 1, "Read saved rule");
            Assert(AppRule.ProcessName(@"C:\Music Player\App.Host.EXE") == "App.Host", "Path with dots");
            foreach (var invalid in new[] { "", "*.exe", "a/b", "a.exe.exe" })
            {
                try { AppRule.ProcessName(invalid); throw new Exception("Accepted " + invalid); }
                catch (InvalidDataException) { }
            }
            menu.Applications.Add(new AppRule { Name = "App.Host", Percent = 25 });
            menu.Applications.Add(new AppRule { Name = "Player", Percent = 60 });
            menu.Applications.Add(new AppRule { Name = "Disabled", Enabled = false });
            menu.Save();
            var wallpaper = Session(1);
            var one = Session(1);
            var two = Session(1);
            var player = Session(.42f);
            var unrelated = Session(1);
            var sessions = new[] { one, player, wallpaper, two, unrelated };
            using (var rules = new VolumeRules(Options.Load()))
            {
                Assert(rules.Match("Disabled") == null && rules.Match("PlayerPro") == null, "Only enabled exact names");
                wallpaper.Key = rules.Match("wallpaper");
                one.Key = rules.Match("app.host");
                two.Key = rules.Match("APP.HOST");
                player.Key = rules.Match("player");
                unrelated.Key = "other";
                rules.Apply(sessions);
                Assert(one.Value == .25f && two.Value == .25f && player.Value == .42f &&
                    wallpaper.Value == .07f && unrelated.Value == 1, "Distinct ceilings and first volumes");
                one.Value = .13f;
                player.Value = .51f;
                rules.Apply(sessions);
                Assert(rules.HasPendingWrite && two.Value == .13f && wallpaper.Value == .07f, "Shared by name only");
                rules.Flush();
                menu.Save();
                var config = Options.Load();
                Assert(config.Find("App.Host").Volume == .13f && config.Find("player").Volume == .51f &&
                    config.Find("wallpaper").Volume == .07f, "Stale menu preserves all slider updates");
                player.Value = .33f;
                rules.Apply(sessions);
                menu.Applications.Remove(menu.Find("Player"));
                menu.Applications.Remove(menu.Find("wallpaper"));
                menu.Save();
            }
            var latest = Options.Load();
            Assert(latest.Find("Player") == null && latest.AnyVolumeEnabled, "Pending write cannot restore deleted app");
            var restarted = new VolumeRules(latest);
            Assert(restarted.Match("wallpaper") == null && latest.Find("wallpaper") == null, "Removed rule stays absent");
            one.Value = wallpaper.Value = player.Value = 1;
            two.Value = .03f;
            restarted.Protect(sessions);
            Assert(one.Value == .13f && two.Value == .03f && wallpaper.Value == 1 && player.Value == 1,
                "Boot uses remembered level without raising quiet sessions");
            two.Established = false;
            restarted.Apply(sessions);
            Assert(two.Value == .13f, "Restore on new session");
            latest.Sync = true;
            latest.VolumeEnabled = false;
            latest.Save();
            var paused = Options.Load();
            var inactive = new VolumeRules(paused);
            one.Value = 1;
            inactive.Apply(sessions);
            inactive.Protect(sessions);
            Assert(paused.Sync && !paused.AnyVolumeEnabled && inactive.Match("app.host") == null && one.Value == 1,
                "Global volume switch disables desktop and boot limits independently of sync");
            paused.VolumeEnabled = true;
            paused.Applications.Add(new AppRule { Name = AppRule.ProcessName("wallpaper32.exe") });
            paused.Save();
            var resumed = Options.Load();
            var rulesAfterResume = new VolumeRules(resumed);
            Assert(resumed.AnyVolumeEnabled && resumed.Find("App.Host").Volume == .13f &&
                !resumed.Find("Disabled").Enabled && resumed.Find("wallpaper64") == null &&
                rulesAfterResume.Match("webwallpaper64") == null && rulesAfterResume.Match("wallpaper32") != null,
                "Restore app preferences and match only the added process");
            resumed.Applications.Clear();
            resumed.Save();
            Options.Remember(.09f, "wallpaper32");
            Assert(Options.Load().Applications.Count == 0, "No implicit rule after removing all apps");
            File.Delete(Options.FileName);
            Console.WriteLine("Per-process matching, isolation, persistence and boot limits passed.");
        }

        static void CheckLinkedApps()
        {
            var settings = WithApp();
            var a = settings.Find("wallpaper");
            var b = new AppRule { Name = "Player", Percent = 25 };
            var c = new AppRule { Name = "Game", Percent = 25, Enabled = false };
            settings.Applications.Add(b);
            settings.Applications.Add(c);
            settings.Save();
            Options.Remember(.04f, a.Name);
            Options.Remember(.12f, b.Name);
            a.Group = b.Group = c.Group = "test";
            a.MemorySource = c.MemorySource = b.Name;
            a.Percent = b.Percent;
            Options.Remember(.16f, b.Name);
            settings.Save();
            Options.Remember(.02f, a.Name); // Late flush from a previous unlinked session.
            var linked = Options.Load();
            Assert(linked.Find("wallpaper").Volume == .16f && linked.Find("Game").Volume == .16f,
                "Link uses selected app's current volume");
            var first = Session(1);
            var second = Session(1);
            var sessions = new[] { first, second };
            using (var rules = new VolumeRules(linked))
            {
                first.Key = rules.Match("wallpaper");
                second.Key = rules.Match("PLAYER");
                Assert(rules.Match("Game") == null, "Linked member can be disabled");
                rules.Protect(sessions);
                Assert(first.Value == .16f && second.Value == .16f, "Linked boot protection");
                rules.Apply(sessions);
                second.Value = .2f;
                rules.Apply(sessions);
                Assert(first.Value == .2f, "Linked slider updates wallpaper");
                first.Value = .26f;
                rules.Apply(sessions);
                Assert(first.Value == .2f, "Shared ceiling");
                first.Value = .11f;
                rules.Apply(sessions);
                Assert(second.Value == .11f, "Linked slider updates player");
            }
            linked.Save();
            var saved = Options.Load();
            Assert(saved.Applications.TrueForAll(app => app.Volume == .11f && app.Percent == 25), "Group values persisted");
            saved.Find("wallpaper").Group = null;
            saved.Save();
            Options.Remember(.09f, "wallpaper", "test");
            Options.Remember(.07f, "Player", "test");
            saved = Options.Load();
            Assert(saved.Find("wallpaper").Volume == .11f && saved.Find("Game").Volume == .07f, "Unlink isolates future writes");
            saved.Applications.Remove(saved.Find("wallpaper"));
            saved.Save();
            Assert(Options.Load().Find("Player").Volume == .07f, "Deleting former member preserves group");
            File.Delete(Options.FileName);
            Console.WriteLine("Linked app memory, ceilings, detachment and late writes passed.");
        }

        static void CheckExplicitLinks()
        {
            var settings = new Options();
            settings.Applications.Add(new AppRule { Name = "wallpaper32", Percent = 10 });
            settings.Applications.Add(new AppRule { Name = "wallpaper64", Percent = 25 });
            settings.Save();
            var main32 = Session(1f);
            var main64 = Session(1f);
            using (var rules = new VolumeRules(Options.Load()))
            {
                main32.Key = rules.Match("WALLPAPER32");
                main64.Key = rules.Match("wallpaper64");
                Assert(rules.Match("wallpaper") == null && rules.Match("webwallpaper32") == null, "No implicit aliases");
                rules.Apply(new[] { main32, main64 });
                Assert(main32.Value == .10f && main64.Value == .25f, "Independent ceilings by default");
            }
            settings.Find("wallpaper32").Group = settings.Find("wallpaper64").Group = "linked";
            settings.Find("wallpaper64").MemorySource = "wallpaper32";
            settings.Save();
            using (var rules = new VolumeRules(Options.Load()))
            {
                rules.Apply(new[] { main32, main64 });
                Assert(main64.Value == .10f, "Explicit link shares levels");
                main64.Value = .03f;
                rules.Apply(new[] { main32, main64 });
                Assert(main32.Value == .03f, "Linked slider adjustment");
            }
            Assert(Options.Load().Applications.TrueForAll(app => app.Volume == .03f), "Persistent explicit link");
            File.Delete(Options.FileName);
            Console.WriteLine("Exact process matching and explicit links passed.");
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
                CheckApplications();
                CheckLinkedApps();
                CheckExplicitLinks();
                CheckMemory();
                var quiet = Session(.02f);
                var reset = Session(1f);
                new VolumeRules(WithApp(6)).Protect(new[] { quiet, reset });
                Assert(quiet.Value == .02f && reset.Value == .06f && ReadMemory() == .1f, "Boot only lowers volume");
                var options = WithApp(7);
                options.Sync = options.VolumeEnabled = false;
                options.Save();
                Assert(Options.Load().Applications[0].Percent == 7 && Directory.GetFiles(TestFolder, "*.exe").Length == 0, "Settings without copying");
                Worker.Log("log test");
                Assert(File.ReadAllText(Path.Combine(logs, "worker.log")).Contains("log test"), "Worker log");
                string status = Path.Combine(logs, "boot-status.txt");
                options.VolumeEnabled = true;
                options.Save();
                using (var boot = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    Worker.Exe, "--boot") { UseShellExecute = false, CreateNoWindow = true }))
                {
                    for (int i = 0; i < 50 && !File.Exists(status) && !boot.HasExited; i++) Thread.Sleep(100);
                    Assert(File.Exists(status) && Worker.Protecting, "Boot session");
                    Thread.Sleep(500);
                    options.VolumeEnabled = false;
                    options.Save();
                    Worker.Start();
                    Assert(boot.WaitForExit(5000) && boot.ExitCode == 0 &&
                        File.ReadAllText(status).Contains("桌面后台已接管"), "Desktop takeover");
                }
                Worker.Start();
                Assert(Worker.Running && !Worker.Protecting, "Worker missing");
                // A synthetic process has no audio sessions. A reload still clamps its saved level.
                string probe = "ADM-test-" + Guid.NewGuid().ToString("N");
                options.Applications.Clear();
                options.Applications.Add(new AppRule { Name = probe, Percent = 50 });
                options.Save();
                Options.Remember(.50f, probe);
                options.VolumeEnabled = true;
                foreach (int cap in new[] { 12, 9 })
                {
                    options.Applications[0].Percent = cap;
                    options.Save();
                    var timeout = System.Diagnostics.Stopwatch.StartNew();
                    while (true)
                    {
                        var rule = Options.Load().Find(probe);
                        Assert(rule != null, "Missing rule during config replacement");
                        if (rule.Volume == cap / 100f) break;
                        Assert(timeout.ElapsedMilliseconds < 5000, "Running worker did not apply settings");
                        Thread.Sleep(25);
                    }
                }
                Console.WriteLine("Live settings reload passed without restarting the worker.");
                options.VolumeEnabled = false;
                options.Save();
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
                    if (options.Sync || options.AnyVolumeEnabled) return 2;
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
                using (var audio = new Audio(new VolumeRules(WithApp())))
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
