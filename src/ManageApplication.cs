using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace AudioDeviceManager
{
    sealed partial class Menu
    {
        void ManageApplication(RuleRow row)
        {
            using (var dialog = ApplicationDialog(row))
                dialog.ShowDialog(this);
        }

        Form ApplicationDialog(RuleRow row)
        {
            var dialog = new Form
            {
                Text = "管理应用", Font = normal, ForeColor = Ink, BackColor = Color.White,
                ClientSize = new Size(456, 344), StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                AutoScaleMode = AutoScaleMode.None, ShowInTaskbar = false
            };
            var title = LabelAt(dialog, row.Key + ".exe", 18, 12, 420, 32, bold);
            title.AutoEllipsis = true;
            title.UseMnemonic = false;
            LabelAt(dialog, "当前关联的应用", 18, 50, 420, 25, normal).ForeColor = Muted;
            var members = new ListBox { Bounds = new Rectangle(21, 80, 414, 64),
                IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle, HorizontalScrollbar = true,
                SelectionMode = SelectionMode.None, ForeColor = Ink };
            dialog.Controls.Add(members);

            LabelAt(dialog, "关联到", 18, 157, 74, 30, normal);
            var choice = new ComboBox { Left = 96, Top = 159, Width = 339, DropDownStyle = ComboBoxStyle.DropDownList };
            dialog.Controls.Add(choice);
            var targets = new List<RuleRow> { null };
            choice.Items.Add("独立管理");
            int current = 0;
            foreach (RuleRow other in rows.Controls)
            {
                if (other == row) continue;
                targets.Add(other);
                int index = choice.Items.Add(other.Key + ".exe");
                if (row.Group != null && other.Group == row.Group)
                {
                    members.Items.Add(other.Key + ".exe");
                    if (current == 0) current = index;
                }
            }
            if (current == 0) members.Items.Add("暂无关联");
            choice.Enabled = targets.Count > 1;
            var preview = LabelAt(dialog, "", 18, 194, 420, 32, normal);
            preview.ForeColor = Teal;
            var note = LabelAt(dialog, "", 18, 229, 420, 46, normal);
            note.ForeColor = Muted;
            choice.SelectedIndexChanged += delegate
            {
                var target = targets[choice.SelectedIndex];
                var source = target ?? row;
                preview.Text = "记忆音量  " + source.Memory.Text + "      最高音量  " + source.Percent.Value + "%";
                note.Text = targets.Count == 1 ? "请先在主界面添加其他应用。" :
                    target != null ? "当前应用将采用所选应用的设置。调整任一成员的音量或上限，整组同步。" :
                    current == 0 ? "独立记忆音量和最高音量。" : "解除关联后保留当前音量和上限，之后可独立调整。";
            };
            choice.SelectedIndex = current;

            ButtonAt(dialog, "移除应用", 20, 289, 104, delegate
            {
                RemoveApplication(row);
                dialog.DialogResult = DialogResult.OK;
            }).ForeColor = Rust;
            dialog.CancelButton = ButtonAt(dialog, "取消", 239, 289, 92, delegate { dialog.DialogResult = DialogResult.Cancel; });
            dialog.AcceptButton = ButtonAt(dialog, "确定", 343, 289, 92, delegate
            {
                LinkApplication(row, targets[choice.SelectedIndex]);
                dialog.DialogResult = DialogResult.OK;
            }, true);
            if (scale != 1f) dialog.Scale(new SizeF(scale, scale));
            return dialog;
        }

        void Detach(RuleRow row)
        {
            if (row.Group == null) return;
            string previous = row.Group;
            row.Group = null;
            row.Manage.ForeColor = Ink;
            RuleRow remaining = null;
            foreach (RuleRow other in rows.Controls)
                if (other.Group == previous)
                {
                    if (remaining != null) return;
                    remaining = other;
                }
            if (remaining != null)
            {
                remaining.Group = null;
                remaining.Manage.ForeColor = Ink;
            }
        }

        void LinkApplication(RuleRow row, RuleRow target)
        {
            if (target == null ? row.Group == null : row.Group != null && row.Group == target.Group) return;
            Detach(row);
            if (target != null)
            {
                if (target.Group == null) target.Group = Guid.NewGuid().ToString("N");
                row.Group = target.Group;
                row.MemorySource = target.MemorySource ?? target.Key;
                row.Memory.Text = target.Memory.Text;
                row.Percent.Value = target.Percent.Value;
                row.Manage.ForeColor = target.Manage.ForeColor = Teal;
            }
            hint.Text = "关联已调整，点击「保存设置」后生效。";
        }

        void RemoveApplication(RuleRow row)
        {
            Detach(row);
            rows.Controls.Remove(row);
            row.Dispose();
            running.Clear();
            hint.Text = "已移除应用，点击「保存设置」后生效。";
        }
    }
}
