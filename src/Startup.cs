using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;

namespace AudioDeviceManager
{
    enum TaskState { Missing, Disabled, Enabled, Unknown }

    sealed class Startup
    {
        public static readonly string Sid = WindowsIdentity.GetCurrent().User.Value;
        readonly dynamic service;
        readonly dynamic root;

        public Startup()
        {
            service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
            service.Connect();
            root = service.GetFolder(@"\");
        }

        static string Name(bool boot) { return (boot ? "AudioDeviceManager-Boot-" : "AudioDeviceManager-") + Sid; }
        static string Arguments(bool boot) { return boot ? "--boot" : "--worker"; }

        internal static bool Matches(bool boot, string program, string args)
        {
            return String.Equals(program, Worker.Exe, StringComparison.OrdinalIgnoreCase) && args == Arguments(boot);
        }

        dynamic Find(bool boot)
        {
            dynamic task;
            try { task = root.GetTask(Name(boot)); }
            catch (Exception e)
            {
                if (e.HResult == unchecked((int)0x80070002)) return null;
                throw;
            }
            dynamic actions = task.Definition.Actions;
            if (actions.Count != 1 || actions[1].Type != 0 ||
                !Matches(boot, (string)actions[1].Path, (string)actions[1].Arguments))
                throw new InvalidOperationException("同名任务指向其他程序或目录，请在任务计划程序中核对 " + Name(boot));
            return task;
        }

        public TaskState State(bool boot)
        {
            dynamic task = Find(boot);
            if (task == null) return TaskState.Missing;
            return task.Enabled ? TaskState.Enabled : TaskState.Disabled;
        }

        internal dynamic Definition(bool boot)
        {
            dynamic def = service.NewTask(0);
            def.RegistrationInfo.Description = boot ? "音频设备管理器 · 登录前保护壁纸音量" : "音频设备管理器 · 通话同步和壁纸音量管理";
            def.Principal.UserId = Sid;
            def.Principal.LogonType = boot ? 2 : 3; // S4U or interactive token
            def.Principal.RunLevel = 0;
            dynamic trigger = def.Triggers.Create(boot ? 8 : 9); // Boot or logon
            if (!boot) trigger.UserId = Sid;
            dynamic settings = def.Settings;
            settings.ExecutionTimeLimit = "PT0S";
            settings.DisallowStartIfOnBatteries = false;
            settings.StopIfGoingOnBatteries = false;
            settings.MultipleInstances = 2; // TASK_INSTANCES_IGNORE_NEW
            settings.StartWhenAvailable = true;
            dynamic action = def.Actions.Create(0);
            action.Path = Worker.Exe;
            action.Arguments = Arguments(boot);
            action.WorkingDirectory = Path.GetDirectoryName(Worker.Exe);
            return def;
        }

        public void Set(bool boot, bool enable)
        {
            dynamic task = Find(boot);
            if (task == null && !enable) return;
            if (!boot)
            {
                if (enable) root.RegisterTaskDefinition(Name(false), Definition(false), task == null ? 2 : 4, Sid, null, 3, null);
                else root.DeleteTask(Name(false), 0);
                return;
            }

            // Boot triggers require elevation. Only the system registration tool is
            // elevated. The project executable always runs with limited permissions.
            string xml = enable ? (string)Definition(true).XmlText : "";
            string command = BootCommand(enable, xml);
            var info = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                WorkingDirectory = Environment.SystemDirectory,
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = "-NoProfile -NonInteractive -Command \"" + command + "\""
            };
            try
            {
                using (var process = Process.Start(info))
                {
                    process.WaitForExit();
                    if (process.ExitCode != 0)
                        throw new InvalidOperationException("开机任务操作失败。请检查任务计划程序权限和当前用户的批处理登录权限。");
                }
            }
            catch (Win32Exception e)
            {
                if (e.NativeErrorCode == 1223) throw new OperationCanceledException("已取消开机任务授权。");
                throw;
            }
        }

        internal static string BootCommand(bool enable, string xml, bool validateOnly = false)
        {
            // Pass the definition as data only. Do not execute files or scripts from
            // the writable project directory in the administrator process.
            string name = validateOnly ? "AudioDeviceManager-Validate-" + Guid.NewGuid() : Name(true);
            string flags = validateOnly ? "1" : "$flags"; // TASK_VALIDATE_ONLY never registers a task
            string action = enable
                ? "$xml=[Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('" +
                    Convert.ToBase64String(Encoding.Unicode.GetBytes(xml)) + "')); " +
                    "$null=$root.RegisterTask($name,$xml," + flags + ",'" + Sid + "',$null,2,$null)"
                : "$root.DeleteTask($name,0)";
            string path = Convert.ToBase64String(Encoding.Unicode.GetBytes(Worker.Exe));
            return "$ErrorActionPreference='Stop'; $s=New-Object -ComObject Schedule.Service; $s.Connect(); " +
                "$root=$s.GetFolder('\\'); $name='" + name + "'; $flags=2; " +
                "$exe=[Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('" + path + "')); " +
                "try { $t=$root.GetTask($name) } catch { if ($_.Exception.GetBaseException().HResult -ne -2147024894) { throw } }; " +
                "if ($t) { $a=$t.Definition.Actions; if ($a.Count -ne 1 -or $a.Item(1).Type -ne 0 -or " +
                "$a.Item(1).Path -ne $exe -or $a.Item(1).Arguments -ne '--boot') { exit 3 }; $flags=4 }; " + action;
        }
    }
}
