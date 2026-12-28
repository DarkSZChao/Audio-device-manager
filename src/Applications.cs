using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace AudioDeviceManager
{
    sealed partial class Menu
    {
        sealed class RuleRow : Panel
        {
            public string Key, Group, MemorySource;
            public CheckBox Enable;
            public Label Memory;
            public NumericUpDown Percent;
            public Button Manage;
        }

        readonly FlowLayoutPanel rows = new FlowLayoutPanel
        {
            Bounds = new Rectangle(18, 116, 540, 126), AutoScroll = true
        };
        readonly ComboBox processName = new ComboBox
        {
            Location = new Point(104, 254), Width = 244, MaxDropDownItems = 12,
            DropDownStyle = ComboBoxStyle.DropDown
        };
        CheckBox volumeEnabled;
        Button addProcess;
        float scale = 1f;
        readonly SortedSet<string> running = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        bool filtering, updatingPercent;

        void BuildApplications(Panel audio, Options options)
        {
            volumeEnabled = CheckAt(audio, "应用音量记忆与限制", 82, options.VolumeEnabled);
            volumeEnabled.Width = 224;
            LabelAt(audio, "记忆音量", 258, 82, 100, 30, normal).TextAlign = ContentAlignment.MiddleCenter;
            LabelAt(audio, "最高音量", 364, 82, 90, 30, normal).TextAlign = ContentAlignment.MiddleCenter;
            audio.Controls.Add(rows);
            foreach (var app in options.Applications) AddRow(app.Name, app.Enabled, app.Percent, app.Group);

            var label = LabelAt(audio, "进程名", 40, 251, 60, 32, normal);
            audio.Controls.Add(processName);
            processName.DropDown += delegate { if (!filtering) ListProcesses(); };
            processName.TextUpdate += delegate
            {
                if (filtering) return;
                if (running.Count == 0) ReadProcesses();
                FilterProcesses(true);
            };
            processName.Leave += delegate { running.Clear(); };
            processName.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter || processName.DroppedDown) return;
                e.SuppressKeyPress = true;
                addProcess.PerformClick();
            };
            var browse = ButtonAt(audio, "浏览…", 358, 249, 81, Browse);
            addProcess = ButtonAt(audio, "添加进程", 449, 249, 107, AddProcess);
            Action update = delegate
            {
                rows.Enabled = label.Enabled = processName.Enabled = browse.Enabled = addProcess.Enabled = volumeEnabled.Checked;
            };
            volumeEnabled.CheckedChanged += delegate { update(); };
            update();
        }

        void ListProcesses()
        {
            ReadProcesses();
            FilterProcesses(false);
        }

        void ReadProcesses()
        {
            running.Clear();
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (RuleRow row in rows.Controls) existing.Add(AppRule.GroupKey(row.Key));
            foreach (var process in Process.GetProcesses())
                using (process)
                {
                    try
                    {
                        string name = process.ProcessName;
                        if (process.Id > 4 && !existing.Contains(AppRule.GroupKey(name))) running.Add(name + ".exe");
                    }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
        }

        void FilterProcesses(bool typing)
        {
            string typed = processName.Text;
            int caret = processName.SelectionStart;
            string[] words = typed.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            filtering = true;
            processName.BeginUpdate();
            try
            {
                processName.Items.Clear();
                foreach (string name in running)
                    if (Array.TrueForAll(words, word => name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0))
                        processName.Items.Add(name);
                if (typing && processName.Focused)
                    processName.DroppedDown = processName.Items.Count != 0;
                processName.SelectedIndex = -1;
                processName.Text = typed;
                processName.Select(caret, 0);
            }
            finally { processName.EndUpdate(); filtering = false; }
        }

        void Browse()
        {
            using (var dialog = new OpenFileDialog { Title = "选择应用程序", Filter = "应用程序 (*.exe)|*.exe", RestoreDirectory = true })
                if (dialog.ShowDialog(this) == DialogResult.OK) processName.Text = dialog.SafeFileName;
        }

        void AddProcess()
        {
            string name = AppRule.ProcessName(processName.Text);
            string group = AppRule.GroupKey(name);
            foreach (RuleRow row in rows.Controls)
                if (String.Equals(AppRule.GroupKey(row.Key), group, StringComparison.OrdinalIgnoreCase))
                {
                    rows.ScrollControlIntoView(row);
                    hint.Text = "该进程已经在列表中。";
                    return;
                }
            var added = AddRow(name, true, 10);
            running.Clear();
            rows.ScrollControlIntoView(added);
            processName.Text = "";
            hint.Text = "已添加进程，请设置最高音量并点击「保存设置」。";
        }

        RuleRow AddRow(string key, bool enabled, int percent, string group = null)
        {
            var row = new RuleRow { Key = key, Group = group, Size = new Size(517, 42), Margin = Padding.Empty };
            row.Enable = CheckAt(row, key + ".exe", 5, enabled);
            row.Enable.Left = 24;
            row.Enable.Width = 212;
            row.Enable.AutoEllipsis = true;
            row.Enable.UseMnemonic = false;
            row.Memory = LabelAt(row, "尚未记录", 240, 5, 100, 30, normal);
            row.Memory.TextAlign = ContentAlignment.MiddleCenter;
            row.Memory.ForeColor = Teal;
            row.Percent = new NumericUpDown { Minimum = 0, Maximum = 100, Value = percent,
                Location = new Point(350, 7), Width = 63, Enabled = enabled, TextAlign = HorizontalAlignment.Center };
            row.Controls.Add(row.Percent);
            LabelAt(row, "%", 415, 5, 28, 30, normal);
            row.Enable.CheckedChanged += delegate { row.Percent.Enabled = row.Enable.Checked; };
            row.Percent.ValueChanged += delegate
            {
                if (updatingPercent || row.Group == null) return;
                updatingPercent = true;
                try
                {
                    foreach (RuleRow other in rows.Controls)
                        if (other.Group == row.Group) other.Percent.Value = row.Percent.Value;
                }
                finally { updatingPercent = false; }
            };
            row.Manage = ButtonAt(row, "管理", 449, 3, 68, delegate { ManageApplication(row); });
            row.Manage.ForeColor = group == null ? Ink : Teal;
            rows.Controls.Add(row);
            if (scale != 1f) row.Scale(new SizeF(scale, scale));
            return row;
        }

        void UpdateMemories(Options options)
        {
            foreach (RuleRow row in rows.Controls)
            {
                var app = options.Find(row.MemorySource ?? row.Key);
                float? level = app == null ? null : app.Volume;
                row.Memory.Text = level.HasValue ? (level.Value * 100).ToString("0.##") + "%" : "尚未记录";
            }
        }

        Options Values()
        {
            var settings = new Options { Sync = sync.Checked, VolumeEnabled = volumeEnabled.Checked };
            foreach (RuleRow row in rows.Controls)
            {
                settings.Applications.Add(new AppRule
                {
                    Name = row.Key, Enabled = row.Enable.Checked, Percent = (int)row.Percent.Value,
                    Group = row.Group, MemorySource = row.MemorySource
                });
            }
            return settings;
        }

        void SaveSettings()
        {
            var settings = Values();
            settings.Save();
            foreach (RuleRow row in rows.Controls) row.MemorySource = null;
            UpdateMemories(settings);
        }
    }
}
