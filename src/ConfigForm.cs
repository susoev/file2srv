// Окно «Конфиг» — как в Sticker: JSON в редакторе, проверка, ошибки списком, Ctrl+S / Esc.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace File2Srv
{
    class ConfigForm : Form
    {
        readonly App app;
        readonly TextBox area;
        readonly Label errors;
        readonly Label status;

        public ConfigForm(App app)
        {
            this.app = app;
            float s;
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            Func<int, int> px = v => (int)Math.Round(v * s);

            Text = "File2Srv — конфиг";
            Icon = app.AppIcon;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(px(520), px(340));
            MinimumSize = new Size(px(360), px(240));
            TopMost = true;
            KeyPreview = true;
            BackColor = Color.FromArgb(243, 243, 243);
            Font = new Font("Segoe UI", 9.5f);
            Padding = new Padding(px(14));

            area = new TextBox
            {
                Multiline = true, WordWrap = false, ScrollBars = ScrollBars.Both,
                Dock = DockStyle.Fill, AcceptsReturn = true,
                Font = new Font(FontExists("Cascadia Mono") ? "Cascadia Mono" : "Consolas", 10f),
                BorderStyle = BorderStyle.FixedSingle,
            };
            errors = new Label
            {
                Dock = DockStyle.Bottom, AutoSize = false, Visible = false,
                BackColor = Color.FromArgb(253, 236, 234), ForeColor = Color.FromArgb(138, 28, 17),
                Padding = new Padding(px(8)),
            };
            var bar = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom, Height = px(44), FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, px(10), 0, 0), WrapContents = false,
            };
            var close = new Button { Text = "Закрыть", AutoSize = true, MinimumSize = new Size(px(96), 0) };
            var save = new Button
            {
                Text = "Сохранить", AutoSize = true, MinimumSize = new Size(px(96), 0),
                BackColor = Color.FromArgb(58, 110, 165), ForeColor = Color.White, FlatStyle = FlatStyle.Flat,
            };
            save.FlatAppearance.BorderColor = Color.FromArgb(47, 90, 136);
            status = new Label { AutoSize = true, ForeColor = Color.FromArgb(46, 107, 52), Margin = new Padding(0, px(6), px(10), 0) };
            bar.Controls.Add(close);
            bar.Controls.Add(save);
            bar.Controls.Add(status);
            var hint = new Label
            {
                Dock = DockStyle.Top, Height = px(22), ForeColor = Color.Gray,
                Text = "Ctrl+S — сохранить · Esc — закрыть · файл: " + Settings.FilePath,
                AutoEllipsis = true,
            };

            Controls.Add(area);
            Controls.Add(hint);
            Controls.Add(errors);
            Controls.Add(bar);

            save.Click += (o, e) => Save();
            close.Click += (o, e) => Close();
            area.TextChanged += (o, e) => status.Text = "";
            area.Text = app.Settings.ToJson().Replace("\n", "\r\n");
            area.SelectionStart = 0;
        }

        // Ставим окно вплотную к окну File2Srv: справа, а если не влезает — слева.
        // Без якоря (открыли из трея) — рядом с курсором.
        public void PlaceNear(Rectangle? anchor)
        {
            var a = anchor ?? new Rectangle(Cursor.Position, Size.Empty);
            var wa = Screen.FromRectangle(a).WorkingArea;
            int x, y;
            if (anchor.HasValue)
            {
                x = a.Right;
                if (x + Width > wa.Right) x = a.Left - Width;
                y = a.Top;
            }
            else
            {
                x = a.X - Width / 2;
                y = a.Y - Height - 20;
            }
            x = Math.Max(wa.Left, Math.Min(x, wa.Right - Width));
            y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - Height));
            Location = new Point(x, y);
        }

        static bool FontExists(string name)
        {
            using (var f = new Font(name, 10f)) return string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.S)) { Save(); return true; }
            if (keyData == Keys.Escape) { Close(); return true; }
            if (keyData == Keys.Tab && area.Focused) { area.SelectedText = "  "; return true; }
            if (keyData == (Keys.Control | Keys.A) && area.Focused) { area.SelectAll(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void Save()
        {
            status.Text = "";
            var errs = new List<string>();
            Settings s;
            if (Settings.TryParse(area.Text, out s, errs))
            {
                string err = app.Apply(s);
                if (err != null) errs.Add(err);
            }
            if (errs.Count > 0)
            {
                errors.Text = "• " + string.Join("\n• ", errs);
                using (var g = CreateGraphics())
                    errors.Height = (int)g.MeasureString(errors.Text, errors.Font, errors.Width - errors.Padding.Horizontal).Height + errors.Padding.Vertical + 4;
                errors.Visible = true;
                return;
            }
            errors.Visible = false;
            Close();   // сохранилось без ошибок — закрываем окно
        }
    }
}
