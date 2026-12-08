// Открыть Windows Terminal с ssh на сервер и командой там: ssh -t host "bash -ic 'ta -n agent'".
// bash -ic нужен, потому что ta — функция из .bashrc; -t — чтобы был терминал для tmux.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace File2Srv
{
    static class Terminal
    {
        public static void Launch(HotAction hot, Settings s)
        {
            var ssh = UploadJob.FindSsh();
            var sshArgs = SshArgs(hot, s);
            var wt = FindWt();
            if (wt != null)
            {
                var a = new StringBuilder();
                a.Append(s.TerminalWindow == "last" ? "-w 0 " : "-w new ");
                a.Append("new-tab --title ").Append(UploadJob.Q(hot.Label)).Append(" --suppressApplicationTitle ");
                if (!string.IsNullOrEmpty(hot.Color)) a.Append("--tabColor ").Append(hot.Color).Append(' ');
                a.Append(UploadJob.Q(ssh));
                foreach (var x in sshArgs) a.Append(' ').Append(UploadJob.Q(x));
                // «;» для wt — разделитель команд, экранируем.
                var args = a.ToString().Replace(";", @"\;");
                Process.Start(new ProcessStartInfo(wt, args) { UseShellExecute = false });
            }
            else
            {
                // Нет Windows Terminal — обычное консольное окно с ssh.
                Process.Start(new ProcessStartInfo(ssh, string.Join(" ", sshArgs.Select(UploadJob.Q))) { UseShellExecute = true });
            }
        }

        public static List<string> SshArgs(HotAction hot, Settings s)
        {
            var list = new List<string> { "-t" };
            var cfg = s.SshConfigPath;
            if (!string.Equals(Path.GetFullPath(cfg), Path.GetFullPath(Settings.DefaultSshConfigPath), StringComparison.OrdinalIgnoreCase))
            {
                list.Add("-F");
                list.Add(cfg);
            }
            list.Add(hot.Host);
            list.Add("bash -ic " + ShQuote(hot.Cmd));
            return list;
        }

        static string ShQuote(string v) { return "'" + v.Replace("'", "'\\''") + "'"; }

        static string FindWt()
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var c = new List<string> { Path.Combine(local, "Microsoft", "WindowsApps", "wt.exe") };
            foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                if (d.Trim().Length > 0) c.Add(Path.Combine(d.Trim(), "wt.exe"));
            foreach (var p in c)
            {
                try { if (File.Exists(p)) return p; } catch { }
            }
            return null;
        }
    }
}
