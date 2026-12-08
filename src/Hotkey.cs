// Глобальный хоткей через RegisterHotKey.
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace File2Srv
{
    static class HotkeyParser
    {
        public const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;

        public static bool TryParse(string s, out uint mods, out Keys key)
        {
            mods = 0; key = Keys.None;
            if (string.IsNullOrWhiteSpace(s)) return false;
            var parts = s.Split('+').Select(p => p.Trim()).ToArray();
            if (parts.Any(p => p.Length == 0)) return false;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                switch (parts[i].ToLowerInvariant())
                {
                    case "ctrl": case "control": mods |= MOD_CONTROL; break;
                    case "alt": mods |= MOD_ALT; break;
                    case "shift": mods |= MOD_SHIFT; break;
                    case "win": mods |= MOD_WIN; break;
                    default: return false;
                }
            }
            var k = parts[parts.Length - 1];
            if (k.Length == 1 && char.IsLetter(k[0]) && k[0] < 128) key = (Keys)char.ToUpperInvariant(k[0]);
            else if (k.Length == 1 && char.IsDigit(k[0])) key = Keys.D0 + (k[0] - '0');
            else
            {
                Keys parsed;
                if (!Enum.TryParse(k, true, out parsed)) return false;
                if (parsed == Keys.ControlKey || parsed == Keys.ShiftKey || parsed == Keys.Menu ||
                    parsed == Keys.LWin || parsed == Keys.RWin || (parsed & Keys.Modifiers) != 0) return false;
                key = parsed;
            }
            bool fkey = key >= Keys.F1 && key <= Keys.F24;
            return mods != 0 || fkey;
        }

        public static string Normalize(string s)
        {
            uint m; Keys k;
            if (!TryParse(s, out m, out k)) return s;
            var r = "";
            if ((m & MOD_CONTROL) != 0) r += "Ctrl+";
            if ((m & MOD_ALT) != 0) r += "Alt+";
            if ((m & MOD_SHIFT) != 0) r += "Shift+";
            if ((m & MOD_WIN) != 0) r += "Win+";
            if (k >= Keys.D0 && k <= Keys.D9) r += (char)('0' + (k - Keys.D0));
            else r += k.ToString();
            return r;
        }
    }

    class HotkeyWindow : NativeWindow, IDisposable
    {
        const int WM_HOTKEY = 0x0312;
        const int Id = 0xF25;
        bool registered;
        public string Current { get; private set; }
        public event Action Pressed;

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")]
        static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public HotkeyWindow() { CreateHandle(new CreateParams()); }

        public bool Register(string hotkey)
        {
            Unregister();
            uint m; Keys k;
            if (!HotkeyParser.TryParse(hotkey, out m, out k)) return false;
            registered = RegisterHotKey(Handle, Id, m | HotkeyParser.MOD_NOREPEAT, (uint)k);
            if (registered) Current = hotkey;
            return registered;
        }

        public void Unregister()
        {
            if (registered) { UnregisterHotKey(Handle, Id); registered = false; Current = null; }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && Pressed != null) Pressed();
            base.WndProc(ref m);
        }

        public void Dispose() { Unregister(); DestroyHandle(); }
    }
}
