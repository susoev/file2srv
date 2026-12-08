// Окно со списком серверов: бросаешь файлы на строку — они уезжают в remote_dir.
// Если в буфере обмена есть файлы — цифра сервера (или клик) отправляет их.
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace File2Srv
{
    class DropForm : Form
    {
        readonly App app;
        readonly Label banner;
        readonly Label footer;
        readonly Panel list;
        readonly ToolTip tip = new ToolTip { InitialDelay = 400, AutoPopDelay = 30000 };
        readonly Timer hideTimer = new Timer();
        readonly List<ServerRow> rows = new List<ServerRow>();
        List<string> clipFiles;
        public readonly float S;
        readonly Panel header;

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ReleaseCapture();
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        // Тень у окна без рамки.
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; }
        }

        Label HeaderButton(string text, string hint)
        {
            var b = new Label
            {
                Text = text, Width = Px(32), TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand,
                Font = new Font("Segoe UI Symbol", 10f), ForeColor = Color.FromArgb(100, 100, 100),
            };
            b.MouseEnter += (o, e) => { b.BackColor = Color.FromArgb(225, 225, 225); b.ForeColor = Color.FromArgb(30, 30, 30); };
            b.MouseLeave += (o, e) => { b.BackColor = Color.Transparent; b.ForeColor = Color.FromArgb(100, 100, 100); };
            tip.SetToolTip(b, hint);
            return b;
        }

        public DropForm(App app)
        {
            this.app = app;
            using (var g = CreateGraphics()) S = g.DpiX / 96f;

            Text = "File2Srv";
            Icon = app.AppIcon;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            BackColor = Color.FromArgb(200, 200, 200);   // цвет тонкой рамки (через Padding = 1)
            Padding = new Padding(1);
            Font = new Font("Segoe UI", 9f);
            ClientSize = new Size(Px(380), Px(200));

            // Своя шапка: ⚙ · File2Srv · ✕. За неё окно можно таскать.
            header = new Panel { Dock = DockStyle.Top, Height = Px(28), BackColor = Color.FromArgb(243, 243, 243) };
            var gear = HeaderButton("⚙", "Конфиг");
            gear.Dock = DockStyle.Left;
            gear.Click += (o, e) => { var b = Bounds; Hide(); app.OpenConfig(b); };
            var close = HeaderButton("✕", "Скрыть (Esc)");
            close.Dock = DockStyle.Right;
            close.Click += (o, e) => Hide();
            var title = new Label
            {
                Text = "File2Srv", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Color.FromArgb(60, 60, 60), Font = new Font("Segoe UI Semibold", 9f),
            };
            MouseEventHandler drag = (o, e) => { if (e.Button == MouseButtons.Left) { ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); } };
            title.MouseDown += drag;
            header.MouseDown += drag;
            header.Controls.Add(title);
            header.Controls.Add(gear);
            header.Controls.Add(close);

            banner = new Label
            {
                Dock = DockStyle.Top, AutoSize = false, Height = Px(40),
                Padding = new Padding(Px(10), Px(4), Px(10), Px(4)),
                BackColor = Color.FromArgb(255, 244, 200), ForeColor = Color.FromArgb(70, 55, 0),
                TextAlign = ContentAlignment.MiddleLeft, Visible = false,
            };
            footer = new Label
            {
                Dock = DockStyle.Bottom, AutoSize = false, Height = Px(24),
                Padding = new Padding(Px(10), 0, Px(10), 0),
                ForeColor = Color.Gray, TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.FromArgb(243, 243, 243),
                Text = FooterText,
            };
            list = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.White };
            Controls.Add(list);
            Controls.Add(banner);
            Controls.Add(footer);
            Controls.Add(header);

            typedTimer.Tick += (s, e) => SetTyped("");
            poll.Tick += (s, e) => Poll();
            hideTimer.Tick += (s, e) =>
            {
                hideTimer.Stop();
                // Не прячем, пока что-то грузится или открыт диалог подтверждения.
                if (app.Uploads.AnyActive || DialogOpen) return;
                Hide();
            };
        }

        public int Px(float v) { return (int)Math.Round(v * S); }

        protected override bool ShowWithoutActivation { get { return false; } }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
            base.OnFormClosing(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            Poke();
            if (e.KeyCode == Keys.Escape)
            {
                if (Typed.Length > 0) SetTyped(""); else Hide();
                e.Handled = true; return;
            }
            if (e.KeyCode == Keys.Back && Typed.Length > 0) { SetTyped(Typed.Substring(0, Typed.Length - 1)); e.Handled = true; return; }
            int d = -1;
            if (e.KeyCode >= Keys.D0 && e.KeyCode <= Keys.D9) d = e.KeyCode - Keys.D0;
            if (e.KeyCode >= Keys.NumPad0 && e.KeyCode <= Keys.NumPad9) d = e.KeyCode - Keys.NumPad0;
            if (d >= 0 && clipFiles != null)
            {
                e.Handled = true;
                var t = Typed + d;
                if (t.Length < Digits) { SetTyped(t); return; }
                SetTyped("");
                int n = int.Parse(t) - 1;
                if (n >= 0 && n < rows.Count) SendClipboard(rows[n]);
                return;
            }
            // Буква — запуск терминала из "hot" (по физической клавише, раскладка не важна).
            if (!e.Control && !e.Alt && e.KeyCode >= Keys.A && e.KeyCode <= Keys.Z)
            {
                var letter = ((char)('a' + (e.KeyCode - Keys.A))).ToString();
                var hot = app.Settings.Hot.FirstOrDefault(x => x.Key == letter);
                if (hot != null)
                {
                    e.Handled = true; e.SuppressKeyPress = true;
                    LaunchTerminal(hot);
                    return;
                }
            }
            base.OnKeyDown(e);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
        bool skipRestore;

        void LaunchTerminal(HotAction hot)
        {
            try
            {
                AllowSetForegroundWindow(-1); // пусть окно терминала спокойно выйдет на передний план
                Terminal.Launch(hot, app.Settings);
                skipRestore = true;
                Hide();
            }
            catch (Exception ex)
            {
                DialogOpen = true;
                try { MessageBox.Show(this, "Не удалось открыть терминал: " + ex.Message, "File2Srv", MessageBoxButtons.OK, MessageBoxIcon.Error); }
                finally { DialogOpen = false; }
            }
        }

        // «A agent · B backup» — для строки сервера, только если у него есть хоткеи.
        public string HotHint(string host)
        {
            var list = app.Settings.Hot.Where(x => string.Equals(x.Host, host, StringComparison.OrdinalIgnoreCase)).ToList();
            if (list.Count == 0) return null;
            return string.Join("   ", list.Select(x => x.Key.ToUpperInvariant() + " " + x.Label));
        }

        // Набор двузначного номера: первая цифра ждёт вторую 2 секунды.
        // Строка под курсором и «активность» считаем по реальной позиции мыши (опрос раз в 150 мс):
        // события MouseEnter/Leave теряются при перетаскивании и всплывающих подсказках.
        public ServerRow HotRow;
        readonly Timer poll = new Timer { Interval = 150 };
        DateTime lastActivity = DateTime.Now;
        Point lastCursor;

        public void Poke() { lastActivity = DateTime.Now; }

        void Poll()
        {
            var c = Cursor.Position;
            ServerRow hot = null;
            foreach (var r in rows)
                if (r.RectangleToScreen(r.ClientRectangle).Contains(c)) { hot = r; break; }
            if (hot != HotRow)
            {
                var old = HotRow;
                HotRow = hot;
                if (old != null && !old.IsDisposed) { old.HoverLink = false; old.Invalidate(); }
                if (hot != null) hot.Invalidate();
            }
            if (Bounds.Contains(c) || c != lastCursor && Bounds.Contains(lastCursor) || app.Uploads.AnyActive || DialogOpen) Poke();
            lastCursor = c;

            int idle = app.Settings.HideAfterInactiveSec;
            if (idle > 0 && (DateTime.Now - lastActivity).TotalSeconds >= idle) Hide();
        }

        // Окно, которое было активным до нас. При скрытии возвращаем фокус ему (или рабочему столу),
        // иначе Windows оставляет «активной» спрятанную File2Srv и Alt+F4 уходит в пустоту.
        IntPtr prevForeground;
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetShellWindow();

        void RememberForeground()
        {
            var h = GetForegroundWindow();
            if (h != IntPtr.Zero && h != Handle) prevForeground = h;
        }

        void RestoreForeground()
        {
            var h = prevForeground;
            prevForeground = IntPtr.Zero;
            if (h == IntPtr.Zero || !IsWindow(h) || !IsWindowVisible(h)) h = GetShellWindow();
            if (h != IntPtr.Zero) SetForegroundWindow(h);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) { Poke(); lastCursor = Cursor.Position; poll.Start(); }
            else
            {
                poll.Stop(); HotRow = null;
                // Отдаём фокус, только если он сейчас у нас (не перехватываем у того, куда пользователь уже ушёл).
                var fg = GetForegroundWindow();
                if (skipRestore) { skipRestore = false; prevForeground = IntPtr.Zero; }
                else if (fg == Handle || fg == IntPtr.Zero) RestoreForeground();
                else prevForeground = IntPtr.Zero;
            }
        }

        public string Typed = "";
        public bool DialogOpen;
        int Digits { get { return rows.Count > 9 ? 2 : 1; } }

        public string NumberLabel(int index)
        {
            return Digits == 2 ? (index + 1).ToString("00") : (index + 1).ToString();
        }

        void SetTyped(string t)
        {
            Typed = t;
            typedTimer.Stop();
            if (t.Length > 0) typedTimer.Start();
            footer.Text = t.Length > 0 ? "Набрано: " + t + "_  · Backspace — стереть" : FooterText;
            foreach (var r in rows) r.Invalidate();
        }

        const string FooterText = "Перетащи файлы или папки на сервер · Esc — скрыть";
        readonly Timer typedTimer = new Timer { Interval = 2000 };

        public void Toggle()
        {
            if (Visible && Form.ActiveForm == this) Hide();
            else ShowNearCursor();
        }

        public void ShowNearCursor()
        {
            hideTimer.Stop();
            if (!Visible) RememberForeground();
            Reload();
            SetTyped("");
            var c = Cursor.Position;
            var wa = Screen.FromPoint(c).WorkingArea;
            // Окно сбоку от курсора, чтобы не закрывать файл: справа, а если не влезает — слева.
            int off = app.Settings.WindowOffsetPx;
            int x = c.X + off;
            if (x + Width > wa.Right) x = c.X - off - Width;
            x = Math.Max(wa.Left, Math.Min(x, wa.Right - Width));
            int y = Math.Max(wa.Top, Math.Min(c.Y - Px(30), wa.Bottom - Height));
            Location = new Point(x, y);
            Show();
            Activate();
            BringToFront();
        }

        // Перечитываем ssh config и буфер обмена при каждом показе.
        void Reload()
        {
            list.SuspendLayout();
            foreach (var r in rows) r.Dispose();
            rows.Clear();
            list.Controls.Clear();

            List<SshHost> hosts;
            string error = null;
            try { hosts = SshHosts.Parse(app.Settings.SshConfigPath); }
            catch (Exception e) { hosts = new List<SshHost>(); error = "Не читается ssh config: " + e.Message; }
            if (error == null && hosts.Count == 0) error = "В " + app.Settings.SshConfigPath + " нет ни одного Host";

            for (int i = 0; i < hosts.Count; i++)
            {
                var row = new ServerRow(this, hosts[i], i);
                rows.Add(row);
                UpdateTip(row);
            }
            // Dock=Top складывает снизу вверх, поэтому добавляем в обратном порядке.
            for (int i = rows.Count - 1; i >= 0; i--) list.Controls.Add(rows[i]);
            if (error != null)
                list.Controls.Add(new Label { Text = error, Dock = DockStyle.Fill, ForeColor = Color.FromArgb(138, 28, 17), Padding = new Padding(Px(10)) });
            list.ResumeLayout();

            clipFiles = null;
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var l = Clipboard.GetFileDropList();
                    if (l.Count > 0) clipFiles = l.Cast<string>().ToList();
                }
            }
            catch { }
            UpdateBanner();

            int rowsH = Math.Max(1, rows.Count) * Px(ServerRow.H);
            int h = rowsH + (banner.Visible ? banner.Height : 0) + footer.Height + header.Height + Padding.Vertical;
            int maxH = (int)(Screen.FromPoint(Cursor.Position).WorkingArea.Height * 0.7);
            ClientSize = new Size(Px(380), Math.Min(h, maxH));
        }

        void UpdateBanner()
        {
            if (clipFiles == null) { banner.Visible = false; return; }
            var names = string.Join(", ", clipFiles.Take(2).Select(System.IO.Path.GetFileName));
            if (clipFiles.Count > 2) names += "…";
            banner.Text = "В буфере " + clipFiles.Count + " " + Fmt.Plural(clipFiles.Count, "файл", "файла", "файлов") +
                          " (" + names + ")\nНабери номер сервера" + (Digits == 2 ? " (две цифры: 01, 14…)" : "") + " или кликни по нему";
            banner.Visible = true;
        }

        public void SendClipboard(ServerRow row)
        {
            if (clipFiles == null) return;
            var files = clipFiles;
            clipFiles = null;
            int was = banner.Visible ? banner.Height : 0;
            UpdateBanner();
            if (was > 0) ClientSize = new Size(ClientSize.Width, ClientSize.Height - was);
            StartUpload(row, files);
        }

        public void StartUpload(ServerRow row, IEnumerable<string> paths)
        {
            Poke();
            hideTimer.Stop();
            app.Uploads.Upload(row.Host.Name, paths, app.Settings);
            row.Invalidate();
        }

        public bool HasClipboardFiles { get { return clipFiles != null; } }

        // Вызывается из App в UI-потоке.
        public void OnUploadChanged(string host)
        {
            foreach (var r in rows) if (string.Equals(r.Host.Name, host, StringComparison.OrdinalIgnoreCase)) r.Invalidate();
        }

        public void OnWaveFinished(string host, HostState st)
        {
            foreach (var r in rows)
                if (string.Equals(r.Host.Name, host, StringComparison.OrdinalIgnoreCase))
                {
                    UpdateTip(r);
                    r.Invalidate();
                }
            if (Visible && !st.LastError && app.Settings.HideAfterUploadSec > 0 && !app.Uploads.AnyActive)
            {
                hideTimer.Interval = app.Settings.HideAfterUploadSec * 1000;
                hideTimer.Start();
            }
        }

        // Подсказка при наведении: адрес, ошибка (если была) и последние 10 загрузок.
        void UpdateTip(ServerRow r)
        {
            var st = app.Uploads.Get(r.Host.Name);
            var sb = new System.Text.StringBuilder(r.Host.Address);
            if (st.LastError && st.LastDetail != null) sb.Append("\n\n").Append(Trim(st.LastDetail, 1200));
            var hist = app.Uploads.History.Get(r.Host.Name);
            if (hist.Count > 0) sb.Append("\n\n").Append(string.Join("\n", hist));
            tip.SetToolTip(r, sb.ToString());
        }

        public string ClearLabel
        {
            get
            {
                var d = app.Settings.RemoteDir.Trim('/');
                return d.Length == 0 ? null : d.Substring(d.LastIndexOf('/') + 1) + "/clear";
            }
        }

        public void ConfirmClear(ServerRow r)
        {
            hideTimer.Stop();
            DialogOpen = true;
            DialogResult res;
            try
            {
                res = MessageBox.Show(this,
                    "Удалить всё содержимое " + app.Settings.RemoteDir + " на " + r.Host.Name + "?\nОтменить это будет нельзя.",
                    "File2Srv · очистка", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            }
            finally { DialogOpen = false; }
            if (res != DialogResult.Yes) return;
            app.Uploads.Clear(r.Host.Name, app.Settings);
            r.Invalidate();
        }

        static string Trim(string s, int max) { return s.Length > max ? s.Substring(0, max) + "…" : s; }

        public HostState StateOf(string host) { return app.Uploads.Get(host); }
        public void Cancel(string host) { app.Uploads.CancelAll(host); }
    }

    class ServerRow : Control
    {
        public const int H = 46;
        public readonly SshHost Host;
        readonly DropForm owner;
        readonly int index;
        bool dragOver;
        public bool HoverLink;
        bool hover { get { return owner.HotRow == this; } }
        Rectangle linkRect;
        static readonly Font NameFont = new Font("Segoe UI Semibold", 10f);
        static readonly Font SmallFont = new Font("Segoe UI", 8.5f);
        static readonly Font HintFont = new Font("Segoe UI", 9f);
        static readonly Font LinkFontHover = new Font("Segoe UI", 8.5f, FontStyle.Underline);

        public ServerRow(DropForm owner, SshHost host, int index)
        {
            this.owner = owner;
            Host = host;
            this.index = index;
            Dock = DockStyle.Top;
            Height = owner.Px(H);
            AllowDrop = true;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }



        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool h = !linkRect.IsEmpty && linkRect.Contains(e.Location);
            if (h != HoverLink) { HoverLink = h; Invalidate(); }
            owner.Poke();
            base.OnMouseMove(e);
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effect = DragDropEffects.Copy; dragOver = true; Invalidate(); }
            else e.Effect = DragDropEffects.None;
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        protected override void OnDragLeave(EventArgs e) { dragOver = false; Invalidate(); }

        protected override void OnDragDrop(DragEventArgs e)
        {
            dragOver = false;
            Invalidate();
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length > 0) owner.StartUpload(this, files);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            var st = owner.StateOf(Host.Name);
            if (e.Button == MouseButtons.Right && st.Active)
            {
                var m = new ContextMenuStrip();
                m.Items.Add("Отменить загрузку на " + Host.Name, null, (s, a) => owner.Cancel(Host.Name));
                m.Show(this, e.Location);
                return;
            }
            if (e.Button == MouseButtons.Left && !linkRect.IsEmpty && linkRect.Contains(e.Location)) { owner.ConfirmClear(this); return; }
            if (e.Button == MouseButtons.Left) owner.SendClipboard(this);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var w = ClientSize.Width;
            var h = ClientSize.Height;
            var st = owner.StateOf(Host.Name);
            long total, done; DateTime started;
            bool active = st.Snapshot(out total, out done, out started);

            Color bg = dragOver ? Color.FromArgb(214, 232, 250) : hover ? Color.FromArgb(242, 246, 251) : Color.White;
            g.Clear(bg);
            if (dragOver)
                using (var p = new Pen(Color.FromArgb(58, 110, 165), owner.Px(2)))
                    g.DrawRectangle(p, owner.Px(1), owner.Px(1), w - owner.Px(2), h - owner.Px(2));

            int pad = owner.Px(10);
            // Номер для клавиатуры: 1..9, а если серверов больше девяти — 01..99.
            string num = owner.NumberLabel(index);
            bool typed = owner.Typed.Length > 0 && num.StartsWith(owner.Typed);
            var nr = new Rectangle(pad, owner.Px(8), owner.Px(22), owner.Px(18));
            using (var b = new SolidBrush(typed ? Color.FromArgb(58, 110, 165) : Color.FromArgb(230, 230, 230))) g.FillRectangle(b, nr);
            TextRenderer.DrawText(g, num, SmallFont, nr, typed ? Color.White : Color.FromArgb(90, 90, 90),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            int x = pad + owner.Px(30);

            // Строка 1 справа: подсказка хоткеев терминала для этого сервера (обычным шрифтом).
            var hints = owner.HotHint(Host.Name);
            int hintW = 0;
            if (hints != null)
            {
                hintW = Math.Min((w - x - pad) * 3 / 5, TextRenderer.MeasureText(g, hints, HintFont, Size.Empty, TextFormatFlags.NoPadding).Width);
                var hr = new Rectangle(w - pad - hintW, owner.Px(5), hintW, owner.Px(22));
                TextRenderer.DrawText(g, hints, HintFont, hr, Color.FromArgb(110, 110, 110),
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                hintW += owner.Px(8);
            }
            var nameRect = new Rectangle(x, owner.Px(5), w - x - pad - hintW, owner.Px(22));
            TextRenderer.DrawText(g, Host.Name, NameFont, nameRect, Color.FromArgb(26, 26, 26),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            // Строка 2 справа: при наведении — красная ссылка «up/clear», иначе статус загрузки.
            linkRect = Rectangle.Empty;
            int rightW = 0;
            var clear = owner.ClearLabel;
            if (clear != null && !active && hover)
            {
                var lf = HoverLink ? LinkFontHover : SmallFont;
                rightW = TextRenderer.MeasureText(g, clear, lf, Size.Empty, TextFormatFlags.NoPadding).Width;
                linkRect = new Rectangle(w - pad - rightW, owner.Px(25), rightW, owner.Px(16));
                TextRenderer.DrawText(g, clear, lf, linkRect, HoverLink ? Color.FromArgb(200, 0, 0) : Color.FromArgb(205, 70, 70),
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                rightW += owner.Px(10);
            }
            else
            {
                string status = null; Color statusColor = Color.Gray;
                if (active)
                {
                    double secs = Math.Max(0.5, (DateTime.Now - started).TotalSeconds);
                    status = total > 0 ? (int)(done * 100 / total) + "% · " + Fmt.Size(done / secs) + "/с" : "работаю…";
                    statusColor = Color.FromArgb(58, 110, 165);
                }
                else if (st.LastText != null)
                {
                    status = st.LastText;
                    statusColor = st.LastError ? Color.FromArgb(178, 34, 34) : Color.FromArgb(46, 107, 52);
                }
                if (status != null)
                {
                    rightW = Math.Min((w - x - pad) * 3 / 5, TextRenderer.MeasureText(g, status, SmallFont, Size.Empty, TextFormatFlags.NoPadding).Width);
                    var sr = new Rectangle(w - pad - rightW, owner.Px(25), rightW, owner.Px(16));
                    TextRenderer.DrawText(g, status, SmallFont, sr, statusColor,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                    rightW += owner.Px(10);
                }
            }

            var sub = Host.Address;
            var subRect = new Rectangle(x, owner.Px(25), w - x - pad - rightW, owner.Px(16));
            TextRenderer.DrawText(g, sub, SmallFont, subRect, Color.Gray,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            // Прогрессбар внизу строки
            if (active)
            {
                int barH = owner.Px(3);
                using (var b = new SolidBrush(Color.FromArgb(225, 232, 240))) g.FillRectangle(b, 0, h - barH - 1, w, barH);
                int fill = total > 0 ? (int)(w * Math.Min(1.0, (double)done / total)) : 0;
                using (var b = new SolidBrush(Color.FromArgb(58, 110, 165))) g.FillRectangle(b, 0, h - barH - 1, fill, barH);
            }
            using (var p = new Pen(Color.FromArgb(236, 236, 236))) g.DrawLine(p, 0, h - 1, w, h - 1);
        }
    }
}
