// File2Srv: трей + окно по хоткею для заливки файлов на серверы из ~/.ssh/config.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: System.Reflection.AssemblyTitle("File2Srv")]
[assembly: System.Reflection.AssemblyProduct("File2Srv")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]

namespace File2Srv
{
    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main()
        {
            bool created;
            var user = Environment.UserName;
            var mutex = new Mutex(true, "File2Srv.Single." + user, out created);
            var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "File2Srv.Show." + user);
            if (!created) { showEvent.Set(); return; } // уже запущен — просто показываем окно

            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new App(showEvent));
            GC.KeepAlive(mutex);
        }
    }

    class App : ApplicationContext
    {
        public Settings Settings;
        public readonly UploadManager Uploads = new UploadManager();
        public readonly Icon AppIcon;
        readonly NotifyIcon tray;
        readonly HotkeyWindow hotkey = new HotkeyWindow();
        readonly DropForm form;
        ConfigForm configForm;

        public App(EventWaitHandle showEvent)
        {
            string warning;
            Settings = Settings.Load(out warning);
            AppIcon = MakeIcon(32);

            form = new DropForm(this);
            var _ = form.Handle; // нужен для BeginInvoke из рабочих потоков

            tray = new NotifyIcon { Icon = MakeIcon(SystemInformation.SmallIconSize.Width), Text = "File2Srv", Visible = true };
            var menu = new ContextMenuStrip();
            menu.Items.Add("Показать", null, (s, e) => form.ShowNearCursor());
            menu.Items.Add("Конфиг", null, (s, e) => OpenConfig());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Выход", null, (s, e) => Quit());
            tray.ContextMenuStrip = menu;
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) form.ShowNearCursor(); };

            hotkey.Pressed += () => form.Toggle();
            if (!hotkey.Register(Settings.Hotkey))
                warning = (warning != null ? warning + "\n" : "") + "Сочетание " + Settings.Hotkey + " занято другой программой. Поменяй его в «Конфиг».";

            Uploads.Changed += (host, job) => form.BeginInvoke((Action)(() => { form.OnUploadChanged(host); UpdateTrayText(); }));
            Uploads.WaveFinished += (host, st) => form.BeginInvoke((Action)(() =>
            {
                form.OnWaveFinished(host, st);
                UpdateTrayText();
                if (st.LastError)
                    tray.ShowBalloonTip(5000, "File2Srv · " + host, st.LastText.TrimStart('✗', ' '), ToolTipIcon.Error);
                else if (!form.Visible)
                    tray.ShowBalloonTip(3000, "File2Srv · " + host, "Загружено: " + st.LastText.TrimStart('✓', ' '), ToolTipIcon.Info);
            }));

            SetAutostart();
            updateTimer.Tick += (s, e) => CheckUpdate();
            updateTimer.Start();

            var t = new Thread(() =>
            {
                while (true)
                {
                    showEvent.WaitOne();
                    try { form.BeginInvoke((Action)(() => form.ShowNearCursor())); } catch { return; }
                }
            }) { IsBackground = true };
            t.Start();

            if (warning != null) tray.ShowBalloonTip(8000, "File2Srv", warning, ToolTipIcon.Warning);
        }

        // Применить новые настройки из окна конфига. Возвращает текст ошибки или null.
        public string Apply(Settings s)
        {
            var old = Settings.Hotkey;
            if (!string.Equals(s.Hotkey, hotkey.Current, StringComparison.OrdinalIgnoreCase))
            {
                if (!hotkey.Register(s.Hotkey))
                {
                    if (old != null) hotkey.Register(old);
                    return "Сочетание " + s.Hotkey + " занято другой программой — выбери другое";
                }
            }
            Settings = s;
            try { Settings.Save(); }
            catch (Exception e) { return "Не удалось записать " + Settings.FilePath + ": " + e.Message; }
            return null;
        }

        void UpdateTrayText()
        {
            string text = "File2Srv";
            // Ищем активные загрузки и показываем общий прогресс.
            long total = 0, done = 0; int hosts = 0; string name = null;
            foreach (var h in ActiveHosts())
            {
                long t, d; DateTime st;
                if (Uploads.Get(h).Snapshot(out t, out d, out st)) { total += t; done += d; hosts++; name = h; }
            }
            if (hosts > 0)
                text = "File2Srv — " + (hosts == 1 ? name : hosts + " серв.") + " " + (total > 0 ? done * 100 / total : 0) + "%";
            tray.Text = text.Length > 63 ? text.Substring(0, 63) : text;
        }

        System.Collections.Generic.IEnumerable<string> ActiveHosts() { return Uploads.HostNames(); }

        public void OpenConfig(Rectangle? anchor = null)
        {
            if (configForm == null || configForm.IsDisposed) configForm = new ConfigForm(this);
            configForm.PlaceNear(anchor);
            configForm.Show();
            configForm.Activate();
        }

        // Самообновление: если рядом появился File2Srv.new.exe — подменяем себя и перезапускаемся.
        readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer { Interval = 3000 };

        void CheckUpdate()
        {
            var exe = Application.ExecutablePath;
            var dir = System.IO.Path.GetDirectoryName(exe);
            var name = System.IO.Path.GetFileNameWithoutExtension(exe);
            var fresh = System.IO.Path.Combine(dir, name + ".new.exe");
            if (!System.IO.File.Exists(fresh) || Uploads.AnyActive) return;
            try
            {
                // Файл ещё дописывается — подождём следующей проверки.
                using (var f = new System.IO.FileStream(fresh, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.None))
                    if (f.Length < 10000) return;
            }
            catch { return; }
            updateTimer.Stop();
            var cmd = "/c ping 127.0.0.1 -n 3 >nul & move /y \"" + fresh + "\" \"" + exe + "\" >nul & start \"\" \"" + exe + "\"";
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", cmd)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    WorkingDirectory = dir,
                });
            }
            catch { updateTimer.Start(); return; }
            hotkey.Dispose();
            tray.Visible = false;
            tray.Dispose();
            ExitThread();
        }

        void SetAutostart()
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                    k.SetValue("File2Srv", "\"" + Application.ExecutablePath + "\"");
            }
            catch { }
        }

        void Quit()
        {
            if (Uploads.AnyActive &&
                MessageBox.Show("Ещё идёт загрузка. Выйти и прервать её?", "File2Srv", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            hotkey.Dispose();
            tray.Visible = false;
            tray.Dispose();
            ExitThread();
        }

        // Иконка рисуется кодом: синий квадрат со стрелкой вверх.
        static Icon MakeIcon(int size)
        {
            using (var bmp = new Bitmap(size, size))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    float r = size * 0.22f;
                    using (var path = new GraphicsPath())
                    {
                        float w = size - 1;
                        path.AddArc(0, 0, r * 2, r * 2, 180, 90);
                        path.AddArc(w - r * 2, 0, r * 2, r * 2, 270, 90);
                        path.AddArc(w - r * 2, w - r * 2, r * 2, r * 2, 0, 90);
                        path.AddArc(0, w - r * 2, r * 2, r * 2, 90, 90);
                        path.CloseFigure();
                        using (var b = new SolidBrush(Color.FromArgb(58, 110, 165))) g.FillPath(b, path);
                    }
                    float c = size / 2f;
                    using (var b = new SolidBrush(Color.White))
                    {
                        g.FillPolygon(b, new[]
                        {
                            new PointF(c, size * 0.16f),
                            new PointF(size * 0.80f, size * 0.50f),
                            new PointF(size * 0.60f, size * 0.50f),
                            new PointF(size * 0.60f, size * 0.70f),
                            new PointF(size * 0.40f, size * 0.70f),
                            new PointF(size * 0.40f, size * 0.50f),
                            new PointF(size * 0.20f, size * 0.50f),
                        });
                        g.FillRectangle(b, size * 0.22f, size * 0.77f, size * 0.56f, size * 0.08f);
                    }
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }
    }
}
