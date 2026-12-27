using System;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyProduct("AudioDeviceManager")]
[assembly: AssemblyTitle("音频设备管理器")]
[assembly: AssemblyVersion("1.3.1.0")]

namespace AudioDeviceManager
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 1 && (args[0] == "--worker" || args[0] == "--boot"))
            {
                int result = 0;
                var thread = new System.Threading.Thread(delegate()
                {
                    try { if (args[0] == "--boot") Worker.RunBoot(Worker.Protect); else Worker.Run(); }
                    catch (Exception e) { Worker.Log(e.ToString()); result = 1; }
                });
                thread.SetApartmentState(System.Threading.ApartmentState.MTA);
                thread.Start();
                thread.Join();
                return result;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                if (args.Length != 0) return 2;
                Application.Run(new Menu());
                return 0;
            }
            catch (Exception e) { Menu.Error(e); return 1; }
        }
    }

    sealed class Menu : Form
    {
        const string Title = "音频设备管理器";
        static readonly Color Ink = Color.FromArgb(26, 43, 62), Muted = Color.FromArgb(80, 99, 118),
            Teal = Color.FromArgb(0, 106, 99), Light = Color.FromArgb(231, 240, 244),
            Rust = Color.FromArgb(155, 64, 35);
        readonly Font normal = new Font("Microsoft YaHei UI", 10);
        readonly Font bold = new Font("Microsoft YaHei UI", 11, FontStyle.Bold);
        readonly Label status, hint, autoState, playback, communication, memory;
        readonly Timer deviceTimer = new Timer { Interval = 1500 };
        readonly System.Threading.AutoResetEvent devicesChanged = new System.Threading.AutoResetEvent(false);
        Audio deviceMonitor;
        DateTime lastConfigWrite, nextDeviceCheck;
        readonly CheckBox sync, limit;
        readonly NumericUpDown percent;
        readonly Button run, add, remove;

        public Menu()
        {
            Text = Title;
            BackColor = Color.FromArgb(241, 245, 248);
            ForeColor = Ink;
            Font = normal;
            MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(616, 448);
            LabelAt(this, Title, 22, 11, 326, 43, new Font("Microsoft YaHei UI", 17, FontStyle.Bold));
            status = LabelAt(this, "", 316, 17, 276, 34, normal);
            status.TextAlign = ContentAlignment.MiddleRight;

            LabelAt(this, "播放", 24, 55, 48, 23, normal).ForeColor = Muted;
            LabelAt(this, "通话", 24, 81, 48, 23, normal).ForeColor = Muted;
            playback = LabelAt(this, "", 82, 55, 507, 23, normal);
            communication = LabelAt(this, "", 82, 81, 507, 23, normal);
            playback.AutoEllipsis = communication.AutoEllipsis = true;
            playback.UseMnemonic = communication.UseMnemonic = false;
            Panel audio = Card(118, 131);
            LabelAt(audio, "播放设置", 18, 13, 240, 30, bold);
            ButtonAt(audio, "保存设置", 454, 12, 102, Save);
            Options options;
            try { options = Options.Load(); }
            catch (Exception e) { Error(e); options = new Options(); }
            sync = CheckAt(audio, "默认通话设备跟随系统播放设备", 48, options.Sync);
            limit = CheckAt(audio, "记住并限制 Wallpaper Engine 音量", 84, options.Limit);
            limit.Width = 254;
            memory = LabelAt(audio, "", 275, 84, 102, 30, normal);
            memory.TextAlign = ContentAlignment.MiddleRight;
            memory.ForeColor = Teal;
            LabelAt(audio, "最高音量", 391, 85, 72, 28, normal);
            percent = new NumericUpDown { Minimum = 0, Maximum = 100, Value = options.Percent,
                Location = new Point(464, 86), Width = 63, Enabled = limit.Checked, TextAlign = HorizontalAlignment.Center };
            audio.Controls.Add(percent);
            LabelAt(audio, "%", 532, 83, 30, 30, normal);
            limit.CheckedChanged += delegate { percent.Enabled = memory.Visible = limit.Checked; };

            Panel background = Card(261, 138);
            LabelAt(background, "启动管理", 18, 13, 139, 30, bold);
            run = ButtonAt(background, "", 18, 59, 139, ToggleWorker, true);
            var scheduler = new GroupBox
            {
                Text = "任务计划程序", ForeColor = Ink, Bounds = new Rectangle(179, 17, 378, 102)
            };
            background.Controls.Add(scheduler);
            autoState = LabelAt(scheduler, "", 14, 42, 178, 35, normal);
            add = ButtonAt(scheduler, "添加", 194, 42, 79, AddTasks);
            remove = ButtonAt(scheduler, "移除", 284, 42, 79, RemoveTasks);
            remove.ForeColor = Rust;
            hint = LabelAt(this, "手动启停不改变计划任务，关闭菜单不影响后台。", 23, 406, 484, 33, normal);
            hint.ForeColor = Muted;
            ButtonAt(this, "刷新", 516, 406, 76, delegate { UpdateDevices(true); hint.Text = "已刷新后台和自启状态。"; });
            using (Graphics g = CreateGraphics())
            {
                float scale = g.DpiX / 96f;
                if (scale != 1f) Scale(new SizeF(scale, scale));
            }
            AutoScroll = true;
            if (Height > Screen.FromControl(this).WorkingArea.Height)
                Height = Screen.FromControl(this).WorkingArea.Height - 12;
            RefreshState();
            UpdateDevices(true);
            deviceTimer.Tick += delegate { UpdateDevices(false); UpdateWorker(); };
            Shown += delegate { deviceTimer.Start(); };
            Resize += delegate { deviceTimer.Enabled = Visible && WindowState != FormWindowState.Minimized; };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                deviceTimer.Dispose();
                if (deviceMonitor != null) { deviceMonitor.Dispose(); deviceMonitor = null; }
                devicesChanged.Dispose();
            }
            base.Dispose(disposing);
        }

        void UpdateDevices(bool force)
        {
            try
            {
                DateTime modified = System.IO.File.GetLastWriteTimeUtc(Options.FileName);
                if (force || modified != lastConfigWrite)
                {
                    float? level = VolumeMemory.Read();
                    memory.Text = level.HasValue ? "已记住 " + (level.Value * 100).ToString("0.##") + "%" : "尚未记录";
                    memory.Visible = limit.Checked;
                    lastConfigWrite = modified;
                }
            }
            catch (System.IO.IOException) { }
            catch (UnauthorizedAccessException) { }
            if (!force && !devicesChanged.WaitOne(0) && DateTime.UtcNow < nextDeviceCheck) return;
            try
            {
                if (deviceMonitor == null)
                {
                    deviceMonitor = new Audio();
                    try { deviceMonitor.Listen(devicesChanged); }
                    catch (Exception) { /* Fall back to the regular timer. */ }
                }
                playback.Text = deviceMonitor.DeviceName(false);
                communication.Text = deviceMonitor.DeviceName(true);
                nextDeviceCheck = DateTime.UtcNow.AddSeconds(deviceMonitor.Listening ? 15 : 1);
            }
            catch (Exception)
            {
                if (deviceMonitor != null) { deviceMonitor.Dispose(); deviceMonitor = null; }
                playback.Text = communication.Text = "暂时无法读取设备";
                nextDeviceCheck = DateTime.MinValue;
            }
        }

        Panel Card(int top, int height)
        {
            var p = new Panel { BackColor = Color.White, Bounds = new Rectangle(20, top, 576, height) };
            Controls.Add(p);
            return p;
        }

        Label LabelAt(Control parent, string text, int x, int y, int width, int height, Font font)
        {
            var label = new Label { Text = text, Font = font, TextAlign = ContentAlignment.MiddleLeft,
                Bounds = new Rectangle(x, y, width, height) };
            parent.Controls.Add(label);
            return label;
        }

        CheckBox CheckAt(Control parent, string text, int top, bool value)
        {
            var check = new CheckBox { Text = text, Checked = value, Bounds = new Rectangle(20, top, 335, 30) };
            parent.Controls.Add(check);
            return check;
        }

        Button ButtonAt(Control parent, string text, int x, int y, int width, Action action, bool primary = false)
        {
            var button = new Button { Text = text, Bounds = new Rectangle(x, y, width, 35), FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Teal : Light, ForeColor = primary ? Color.White : Ink, Cursor = Cursors.Hand };
            button.FlatAppearance.BorderSize = 0;
            button.Click += delegate
            {
                try { action(); }
                catch (Exception e) { hint.Text = "操作未完成，请核对后台和自启状态。"; Error(e); }
                finally { RefreshState(); }
            };
            parent.Controls.Add(button);
            return button;
        }

        internal static void Error(Exception e)
        {
            MessageBox.Show(e.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        bool Confirm(string message)
        {
            return MessageBox.Show(this, message, Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        static TaskState ReadState(bool boot)
        {
            try { return new Startup().State(boot); }
            catch (Exception) { return TaskState.Unknown; }
        }

        void UpdateWorker()
        {
            bool running = Worker.Running, protecting = Worker.Protecting;
            status.Text = running ? "●  后台运行中" : protecting ? "●  开机保护中" : "后台未运行";
            status.ForeColor = running || protecting ? Teal : Muted;
            run.Text = running || protecting ? "手动停止" : "手动启动";
        }

        internal static string AutoStartStatus(TaskState boot, TaskState login)
        {
            if (boot == TaskState.Unknown || login == TaskState.Unknown) return "请核对";
            if (boot == TaskState.Enabled && login == TaskState.Enabled) return "已启用";
            if (boot == TaskState.Enabled) return "仅开机保护";
            if (login == TaskState.Enabled) return "仅登录时";
            return boot == TaskState.Missing && login == TaskState.Missing ? "未添加" : "已禁用";
        }

        void RefreshState()
        {
            UpdateWorker();
            TaskState boot = ReadState(true), login = ReadState(false);
            autoState.Text = "开机自启  ·  " + AutoStartStatus(boot, login);
            bool known = boot != TaskState.Unknown && login != TaskState.Unknown;
            bool enabled = boot == TaskState.Enabled && login == TaskState.Enabled;
            autoState.ForeColor = enabled ? Teal : Muted;
            add.Enabled = known && !enabled;
            remove.Enabled = known && (boot != TaskState.Missing || login != TaskState.Missing);
            if (!known) hint.Text = "请在任务计划程序中核对同名任务的路径和权限。";
            foreach (Button button in new[] { add, remove })
                button.BackColor = button.Enabled ? Light : Color.FromArgb(246, 247, 248);
        }

        Options Values()
        {
            return new Options { Sync = sync.Checked, Limit = limit.Checked, Percent = (int)percent.Value };
        }

        void Save()
        {
            Values().Save();
            hint.Text = Worker.Running ? "已保存，后台将立即应用设置。" : "已保存，后台启动后生效。";
        }

        void AddTasks()
        {
            var tasks = new Startup();
            Values().Save();
            if (tasks.State(false) != TaskState.Enabled) tasks.Set(false, true);
            try
            {
                if (tasks.State(true) != TaskState.Enabled) tasks.Set(true, true);
            }
            catch (OperationCanceledException) { hint.Text = "已保留登录任务，开机保护未启用。"; return; }
            hint.Text = Worker.Running ? "计划任务已添加，后台继续运行。" : "已添加任务。需要立即运行时，请点「手动启动」。";
        }

        void ToggleWorker()
        {
            if (Worker.Running || Worker.Protecting) { Worker.Stop(); hint.Text = "已停止后台，计划任务保持不变。"; }
            else { Values().Save(); Worker.Start(); hint.Text = "已保存并启动后台。"; }
        }

        void RemoveTasks()
        {
            if (!Confirm("从任务计划程序中移除开机和登录任务？\n\n保留设置和音量记忆，不主动停止当前后台。")) return;
            var tasks = new Startup();
            tasks.Set(true, false);
            tasks.Set(false, false);
            hint.Text = "已移除计划任务。";
        }
    }
}
