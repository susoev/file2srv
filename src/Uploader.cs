// Загрузка: tar-поток → stdin системного ssh.exe → `tar -x` в remote_dir на сервере.
// Ключи, пользователей, адреса и known_hosts целиком берёт на себя ssh.exe.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace File2Srv
{
    class UploadJob
    {
        public string Host;
        public List<string> Paths;
        public bool IsClear;   // не загрузка, а очистка папки на сервере
        public long Total, Done;
        public int FileCount;
        public bool Finished, Started;
        public string Error, ErrorDetail;
        public DateTime StartedAt = DateTime.Now;
        volatile bool cancelled;
        Process proc;

        public event Action<UploadJob> Changed;
        DateTime lastNotify;

        public void Cancel()
        {
            cancelled = true;
            try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { }
        }

        public void Start(string remoteDir, string sshConfigPath)
        {
            var t = new Thread(() => Run(remoteDir, sshConfigPath)) { IsBackground = true, Name = "upload " + Host };
            t.Start();
        }

        void Notify(bool force)
        {
            var now = DateTime.Now;
            if (!force && (now - lastNotify).TotalMilliseconds < 100) return;
            lastNotify = now;
            var c = Changed;
            if (c != null) c(this);
        }

        void Run(string remoteDir, string sshConfigPath)
        {
            var err = new StringBuilder();
            Exception local = null;
            try
            {
                var items = IsClear ? new List<TarItem>() : TarPlan.Build(Paths);
                Total = items.Where(i => !i.IsDir).Sum(i => i.Size);
                FileCount = items.Count(i => !i.IsDir);
                Started = true;
                Notify(true);

                var psi = new ProcessStartInfo(FindSsh())
                {
                    Arguments = SshArgs(Host, IsClear ? ClearCommand(remoteDir) : RemoteCommand(remoteDir), sshConfigPath),
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardErrorEncoding = Encoding.UTF8,
                    StandardOutputEncoding = Encoding.UTF8,
                };
                proc = Process.Start(psi);
                DataReceivedEventHandler collect = (s, e) => { if (e.Data != null) lock (err) err.AppendLine(e.Data); };
                proc.ErrorDataReceived += collect;
                proc.OutputDataReceived += collect;
                proc.BeginErrorReadLine();
                proc.BeginOutputReadLine();

                try
                {
                    if (!IsClear)
                    {
                        var tw = new TarWriter(proc.StandardInput.BaseStream, n => { Done += n; Notify(false); });
                        tw.Cancelled = () => cancelled;
                        foreach (var it in items)
                        {
                            if (cancelled) throw new OperationCanceledException();
                            tw.Write(it);
                        }
                        tw.Finish();
                    }
                    proc.StandardInput.Close();
                }
                catch (Exception e)
                {
                    local = e;
                    try { if (!proc.HasExited) proc.Kill(); } catch { }
                }

                if (!proc.WaitForExit(60000)) { try { proc.Kill(); } catch { } }
                proc.WaitForExit();

                if (cancelled) Error = "Отменено";
                else if (proc.ExitCode != 0 || local != null)
                {
                    string e;
                    lock (err) e = err.ToString().Trim();
                    // Если ssh сам что-то сказал — это причина. Иначе ошибка на нашей стороне (файл занят и т.п.).
                    if (e.Length > 0 && !(local != null && !(local is IOException && IsPipeError((IOException)local))))
                    {
                        Error = Explain(e, proc.ExitCode);
                        ErrorDetail = e;
                    }
                    else if (local != null)
                    {
                        Error = local.Message;
                        ErrorDetail = local.ToString();
                    }
                    else
                    {
                        Error = "ssh завершился с кодом " + proc.ExitCode;
                    }
                }
            }
            catch (Exception e)
            {
                Error = cancelled ? "Отменено" : e.Message;
                ErrorDetail = e.ToString();
            }
            finally
            {
                Finished = true;
                Notify(true);
            }
        }

        static bool IsPipeError(IOException e)
        {
            // ERROR_BROKEN_PIPE / ERROR_NO_DATA — ssh закрыл канал, причина в его stderr.
            int code = System.Runtime.InteropServices.Marshal.GetHRForException(e) & 0xFFFF;
            return code == 109 || code == 232 || e.Message.IndexOf("pipe", StringComparison.OrdinalIgnoreCase) >= 0
                   || e.Message.IndexOf("канал", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string RemoteCommand(string dir)
        {
            var q = "'" + dir + "'";
            // Папки нет или в неё нельзя писать → создаём (сначала сами, потом через sudo -n) и отдаём себе.
            return "if ! [ -d " + q + " -a -w " + q + " ]; then " +
                   "mkdir -p " + q + " 2>/dev/null || sudo -n mkdir -p " + q + " || exit 97; " +
                   "[ -w " + q + " ] || sudo -n chown $(id -un) " + q + " || exit 98; " +
                   "fi; exec tar -x -o -f - -C " + q;
        }

        // Очистка: удаляем всё внутри папки (включая скрытые файлы), саму папку оставляем.
        // Если папки нет — делать нечего. cd обязателен: без него rm пошёл бы по домашней папке.
        public static string ClearCommand(string dir)
        {
            if (dir.Trim('/').Length == 0) throw new Exception("Отказываюсь чистить корень /");
            var q = "'" + dir + "'";
            const string all = "* .[!.]* ..?*";
            return "cd " + q + " 2>/dev/null || exit 0; " +
                   "rm -rf -- " + all + " 2>/dev/null || sudo -n rm -rf -- " + all + " || exit 99";
        }

        public static string SshArgs(string host, string remoteCommand, string sshConfigPath)
        {
            var a = "-T -o BatchMode=yes -o StrictHostKeyChecking=accept-new -o ConnectTimeout=15 -o ServerAliveInterval=15 ";
            if (!string.Equals(Path.GetFullPath(sshConfigPath), Path.GetFullPath(Settings.DefaultSshConfigPath), StringComparison.OrdinalIgnoreCase))
                a += "-F " + Q(sshConfigPath) + " ";
            return a + Q(host) + " " + Q(remoteCommand);
        }

        static string Explain(string stderr, int code)
        {
            var s = stderr;
            if (code == 97) return "Не удалось создать папку на сервере (нужен sudo без пароля)";
            if (code == 99) return "Не удалось очистить папку (нет прав, нужен sudo без пароля)";
            if (code == 98) return "Нет прав на запись в папку на сервере (нужен sudo без пароля)";
            if (s.Contains("Permission denied (publickey")) return "Сервер не принял ключ";
            if (s.Contains("Could not resolve hostname")) return "Не найден адрес сервера";
            if (s.Contains("timed out")) return "Сервер не отвечает (таймаут)";
            if (s.Contains("Connection refused")) return "Соединение отклонено";
            if (s.Contains("REMOTE HOST IDENTIFICATION HAS CHANGED") || s.Contains("Host key verification failed"))
                return "Ключ сервера изменился — проверь known_hosts";
            if (s.Contains("No space left")) return "На сервере кончилось место";
            if (s.Contains("tar: command not found") || s.Contains("tar: not found")) return "На сервере нет tar";
            if (s.Contains("Cannot open: Permission denied") || s.Contains("Permission denied"))
                return "Нет прав на запись на сервере";
            var last = s.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
            return last ?? ("ssh завершился с кодом " + code);
        }

        static string sshPath;
        public static string FindSsh()
        {
            if (sshPath != null) return sshPath;
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var candidates = new List<string>
            {
                Path.Combine(win, "System32", "OpenSSH", "ssh.exe"),
                Path.Combine(win, "Sysnative", "OpenSSH", "ssh.exe"),
            };
            var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var d in pathVar.Split(';'))
                if (d.Trim().Length > 0) candidates.Add(Path.Combine(d.Trim(), "ssh.exe"));
            foreach (var c in candidates)
            {
                try { if (File.Exists(c)) return sshPath = c; } catch { }
            }
            throw new Exception("Не найден ssh.exe. Включи «Клиент OpenSSH» в Параметры → Система → Дополнительные компоненты.");
        }

        // Экранирование аргумента командной строки Windows (правила CommandLineToArgvW).
        public static string Q(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
            var sb = new StringBuilder("\"");
            int bs = 0;
            foreach (var c in a)
            {
                if (c == '\\') { bs++; continue; }
                if (c == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); }
                else { sb.Append('\\', bs); sb.Append(c); }
                bs = 0;
            }
            sb.Append('\\', bs * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }

    // Последние 10 загрузок по каждому серверу, хранится в %APPDATA%\File2Srv\history.json.
    class History
    {
        const int Max = 10;
        readonly Dictionary<string, List<string>> data = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        static string FilePath { get { return Path.Combine(Settings.Dir, "history.json"); } }

        public History()
        {
            try
            {
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(FilePath, Encoding.UTF8));
                if (d != null) foreach (var kv in d) if (kv.Value != null) data[kv.Key] = kv.Value.Take(Max).ToList();
            }
            catch { }
        }

        // lines — в порядке загрузки; сверху списка будет самое свежее.
        public void Add(string host, List<string> lines)
        {
            if (lines.Count == 0) return;
            lock (data)
            {
                List<string> l;
                if (!data.TryGetValue(host, out l)) data[host] = l = new List<string>();
                for (int i = 0; i < lines.Count; i++) l.Insert(0, lines[i]);
                if (l.Count > Max) l.RemoveRange(Max, l.Count - Max);
                Save();
            }
        }

        public List<string> Get(string host)
        {
            lock (data)
            {
                List<string> l;
                return data.TryGetValue(host, out l) ? l.ToList() : new List<string>();
            }
        }

        void Save()
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(data), new UTF8Encoding(false));
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
            }
            catch { }
        }
    }

    // Состояние по каждому серверу: текущие загрузки и итог последней «волны».
    class HostState
    {
        public string Host;
        public List<UploadJob> Wave = new List<UploadJob>();
        public string LastText;
        public string LastDetail;
        public bool LastError;

        public bool Active { get { lock (this) return Wave.Any(j => !j.Finished); } }

        // Снимок для отрисовки: всё под одной блокировкой, чтобы волна не очистилась посередине.
        public bool Snapshot(out long total, out long done, out DateTime started)
        {
            lock (this)
            {
                total = Wave.Sum(j => j.Total);
                done = Wave.Sum(j => j.Done);
                started = Wave.Count > 0 ? Wave.Min(j => j.StartedAt) : DateTime.Now;
                return Wave.Any(j => !j.Finished);
            }
        }
    }

    class UploadManager
    {
        public readonly History History = new History();
        readonly Dictionary<string, HostState> states = new Dictionary<string, HostState>(StringComparer.OrdinalIgnoreCase);
        // Вызывается из рабочих потоков; подписчик сам переходит в UI-поток.
        public event Action<string, UploadJob> Changed;
        // Волна загрузок на сервер закончилась (все задания завершены).
        public event Action<string, HostState> WaveFinished;

        public HostState Get(string host)
        {
            lock (states)
            {
                HostState s;
                if (!states.TryGetValue(host, out s)) states[host] = s = new HostState { Host = host };
                return s;
            }
        }

        public List<string> HostNames()
        {
            lock (states) return states.Keys.ToList();
        }

        public bool AnyActive
        {
            get { lock (states) return states.Values.Any(s => s.Active); }
        }

        public void Upload(string host, IEnumerable<string> paths, Settings settings)
        {
            Run(new UploadJob { Host = host, Paths = paths.ToList() }, settings);
        }

        public void Clear(string host, Settings settings)
        {
            Run(new UploadJob { Host = host, Paths = new List<string>(), IsClear = true }, settings);
        }

        void Run(UploadJob job, Settings settings)
        {
            var host = job.Host;
            var st = Get(host);
            lock (st) st.Wave.Add(job);
            job.Changed += j =>
            {
                if (j.Finished)
                {
                    bool done;
                    lock (st)
                    {
                        done = !st.Active;
                        if (done) Summarize(st);
                    }
                    var c = Changed; if (c != null) c(host, j);
                    if (done) { var w = WaveFinished; if (w != null) w(host, st); }
                }
                else { var c = Changed; if (c != null) c(host, j); }
            };
            job.Start(settings.RemoteDir, settings.SshConfigPath);
        }

        static string DisplayName(string p)
        {
            var t = p.TrimEnd('\\', '/');
            var name = Path.GetFileName(t);
            if (name.Length == 0) name = t;
            return Directory.Exists(t) ? name + "/" : name;
        }

        public void CancelAll(string host)
        {
            var st = Get(host);
            List<UploadJob> jobs;
            lock (st) jobs = st.Wave.ToList();
            foreach (var j in jobs) if (!j.Finished) j.Cancel();
        }

        void Summarize(HostState st)
        {
            var failed = st.Wave.Where(j => j.Error != null).ToList();
            int files = st.Wave.Where(j => j.Error == null).Sum(j => j.FileCount);
            if (failed.Count > 0)
            {
                st.LastError = true;
                st.LastText = "✗ " + failed[0].Error;
                st.LastDetail = string.Join("\n\n", failed.Select(j => j.Error + (j.ErrorDetail != null ? "\n" + j.ErrorDetail : "")));
            }
            else
            {
                st.LastError = false;
                bool onlyClear = st.Wave.All(j => j.IsClear);
                st.LastText = (onlyClear ? "✓ очищено" : "✓ " + files + " " + Fmt.Plural(files, "файл", "файла", "файлов")) +
                              " · " + DateTime.Now.ToString("HH:mm");
                st.LastDetail = null;
                var lines = new List<string>();
                var stamp = DateTime.Now.ToString("dd.MM.yy  HH:mm") + "  ";
                foreach (var j in st.Wave)
                {
                    if (j.IsClear) lines.Add(stamp + "— папка очищена —");
                    else foreach (var p in j.Paths) lines.Add(stamp + DisplayName(p));
                }
                History.Add(st.Host, lines);
            }
            st.Wave.Clear();
        }
    }

    static class Fmt
    {
        public static string Plural(int n, string one, string few, string many)
        {
            int m10 = n % 10, m100 = n % 100;
            if (m10 == 1 && m100 != 11) return one;
            if (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) return few;
            return many;
        }

        public static string Size(double b)
        {
            if (b < 1024) return b.ToString("0") + " Б";
            if (b < 1024 * 1024) return (b / 1024).ToString("0.#") + " КБ";
            if (b < 1024.0 * 1024 * 1024) return (b / 1024 / 1024).ToString("0.#") + " МБ";
            return (b / 1024 / 1024 / 1024).ToString("0.##") + " ГБ";
        }
    }
}
