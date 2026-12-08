// Настройки: %APPDATA%\File2Srv\config.json. Устроено как в Sticker:
// значения по умолчанию, проверка каждого ключа, атомарная запись, битый файл не трогаем.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace File2Srv
{
    // Хоткей терминала: буква → ssh host → команда на сервере.
    class HotAction
    {
        public string Key;     // одна латинская буква в нижнем регистре
        public string Host;
        public string Cmd;
        public string Title;   // необязательно
        public string Color;   // необязательно, #RRGGBB

        // Короткая подпись: title, а если его нет — последнее слово команды («ta -n agent» → «agent»).
        public string Label
        {
            get
            {
                if (!string.IsNullOrEmpty(Title)) return Title;
                var parts = Cmd.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                return parts.Length > 0 ? parts[parts.Length - 1] : Cmd;
            }
        }
    }

    // Запись строки в JSON без лишнего экранирования (JavaScriptSerializer превращает & ' < > в \u0026 и т.п.).
    static class Json
    {
        public static string Str(string v)
        {
            var sb = new StringBuilder("\"");
            foreach (var c in v ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }
    }

    class Settings
    {
        public string Hotkey = "Ctrl+F2";
        public string RemoteDir = "/up";
        public string SshConfig = @"%USERPROFILE%\.ssh\config";
        public int HideAfterUploadSec = 5;
        public int WindowOffsetPx = 50;
        public int HideAfterInactiveSec = 15;
        public string TerminalWindow = "new";   // new — каждый раз новое окно, last — вкладка в последнем окне
        public List<HotAction> Hot = new List<HotAction>();

        static readonly string[] Keys = { "hotkey", "remote_dir", "ssh_config", "hide_after_upload_sec", "window_offset_px", "hide_after_inactive_sec", "terminal_window", "hot" };

        public static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "File2Srv"); }
        }
        public static string FilePath { get { return Path.Combine(Dir, "config.json"); } }

        public string SshConfigPath { get { return Environment.ExpandEnvironmentVariables(SshConfig); } }

        public static string DefaultSshConfigPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "config"); }
        }

        public string ToJson()
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"hotkey\": ").Append(Json.Str(Hotkey)).Append(",\n");
            sb.Append("  \"remote_dir\": ").Append(Json.Str(RemoteDir)).Append(",\n");
            sb.Append("  \"ssh_config\": ").Append(Json.Str(SshConfig)).Append(",\n");
            sb.Append("  \"hide_after_upload_sec\": ").Append(HideAfterUploadSec).Append(",\n");
            sb.Append("  \"window_offset_px\": ").Append(WindowOffsetPx).Append(",\n");
            sb.Append("  \"hide_after_inactive_sec\": ").Append(HideAfterInactiveSec).Append(",\n");
            sb.Append("  \"terminal_window\": ").Append(Json.Str(TerminalWindow)).Append(",\n");
            if (Hot.Count == 0) sb.Append("  \"hot\": {}\n");
            else
            {
                sb.Append("  \"hot\": {\n");
                for (int i = 0; i < Hot.Count; i++)
                {
                    var h = Hot[i];
                    sb.Append("    ").Append(Json.Str(h.Key)).Append(": { \"host\": ").Append(Json.Str(h.Host))
                      .Append(", \"cmd\": ").Append(Json.Str(h.Cmd));
                    if (!string.IsNullOrEmpty(h.Title)) sb.Append(", \"title\": ").Append(Json.Str(h.Title));
                    if (!string.IsNullOrEmpty(h.Color)) sb.Append(", \"color\": ").Append(Json.Str(h.Color));
                    sb.Append(" }").Append(i < Hot.Count - 1 ? ",\n" : "\n");
                }
                sb.Append("  }\n");
            }
            sb.Append("}\n");
            return sb.ToString();
        }

        // Загрузка при старте: недостающие ключи берём из дефолтов, лишние выкидываем.
        // Если файл битый — работаем на дефолтах и файл не перезаписываем.
        public static Settings Load(out string warning)
        {
            warning = null;
            var s = new Settings();
            if (File.Exists(FilePath))
            {
                try
                {
                    var obj = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(FilePath, Encoding.UTF8));
                    if (obj == null) throw new Exception("пустой файл");
                    object v;
                    if (obj.TryGetValue("hotkey", out v) && v is string) s.Hotkey = (string)v;
                    if (obj.TryGetValue("remote_dir", out v) && v is string) s.RemoteDir = (string)v;
                    if (obj.TryGetValue("ssh_config", out v) && v is string) s.SshConfig = (string)v;
                    if (obj.TryGetValue("hide_after_upload_sec", out v) && v is int) s.HideAfterUploadSec = (int)v;
                    if (obj.TryGetValue("hide_after_inactive_sec", out v) && v is int) s.HideAfterInactiveSec = (int)v;
                    if (obj.TryGetValue("terminal_window", out v) && v is string) s.TerminalWindow = (string)v;
                    if (obj.TryGetValue("hot", out v))
                    {
                        var hotErrs = new List<string>();
                        var hot = ParseHot(v, hotErrs, null);
                        if (hotErrs.Count == 0) s.Hot = hot;
                        else warning = "Хоткеи терминала (hot) не загружены: " + string.Join("; ", hotErrs);
                    }
                    if (obj.TryGetValue("window_offset_px", out v) && v is int) s.WindowOffsetPx = (int)v;
                    // Конфиг первой версии: там автоскрытие было 2 сек, новое значение по умолчанию — 5.
                    else if (s.HideAfterUploadSec == 2) s.HideAfterUploadSec = 5;
                    // Значения из файла всё равно прогоняем через проверку; плохие заменяем дефолтами.
                    var errs = new List<string>();
                    Settings checkedS;
                    if (!TryParse(s.ToJson(), out checkedS, errs, false))
                    {
                        warning = "В config.json есть ошибки, использую значения по умолчанию: " + string.Join("; ", errs);
                        return new Settings();
                    }
                }
                catch (Exception e)
                {
                    warning = "config.json не читается (" + e.Message + "), работаю на значениях по умолчанию.";
                    return new Settings();
                }
            }
            try { s.Save(); } catch { }
            return s;
        }

        public void Save()
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, ToJson(), new UTF8Encoding(false));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
            else File.Move(tmp, FilePath);
        }

        // Разбор и проверка текста из окна конфига.
        public static bool TryParse(string text, out Settings result, List<string> errors, bool checkFiles = true)
        {
            result = null;
            Dictionary<string, object> obj;
            try
            {
                obj = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text);
            }
            catch (Exception e)
            {
                errors.Add("Невалидный JSON: " + e.Message);
                return false;
            }
            if (obj == null) { errors.Add("Конфиг должен быть объектом { ... }"); return false; }

            foreach (var k in obj.Keys)
                if (!Keys.Contains(k)) errors.Add("Неизвестный ключ \"" + k + "\"");
            // Отсутствующие ключи не ошибка — берутся значения по умолчанию.

            var s = new Settings();
            object v;

            if (obj.TryGetValue("hotkey", out v))
            {
                if (!(v is string)) errors.Add("\"hotkey\" должен быть строкой");
                else
                {
                    uint m; System.Windows.Forms.Keys key;
                    if (!HotkeyParser.TryParse((string)v, out m, out key))
                        errors.Add("\"hotkey\": не понял сочетание \"" + v + "\". Примеры: Ctrl+F2, Ctrl+Alt+U, Ctrl+Shift+1");
                    else s.Hotkey = HotkeyParser.Normalize((string)v);
                }
            }

            if (obj.TryGetValue("remote_dir", out v))
            {
                var d = v as string;
                if (d == null) errors.Add("\"remote_dir\" должен быть строкой");
                else if (!d.StartsWith("/")) errors.Add("\"remote_dir\": нужен абсолютный путь, например /up");
                else if (d.IndexOfAny(new[] { '\'', '\n', '\r', '\\' }) >= 0) errors.Add("\"remote_dir\": без кавычек ' и обратных слэшей");
                else s.RemoteDir = d.Length > 1 ? d.TrimEnd('/') : d;
            }

            if (obj.TryGetValue("ssh_config", out v))
            {
                var p = v as string;
                if (p == null) errors.Add("\"ssh_config\" должен быть строкой");
                else
                {
                    s.SshConfig = p;
                    if (checkFiles && !File.Exists(Environment.ExpandEnvironmentVariables(p)))
                        errors.Add("\"ssh_config\": файл не найден: " + Environment.ExpandEnvironmentVariables(p));
                }
            }

            if (obj.TryGetValue("hide_after_upload_sec", out v))
            {
                if (!(v is int)) errors.Add("\"hide_after_upload_sec\" должен быть целым числом");
                else if ((int)v < 0 || (int)v > 60) errors.Add("\"hide_after_upload_sec\" должен быть от 0 до 60 (0 — не прятать)");
                else s.HideAfterUploadSec = (int)v;
            }

            if (obj.TryGetValue("window_offset_px", out v))
            {
                if (!(v is int)) errors.Add("\"window_offset_px\" должен быть целым числом");
                else if ((int)v < 0 || (int)v > 500) errors.Add("\"window_offset_px\" должен быть от 0 до 500");
                else s.WindowOffsetPx = (int)v;
            }

            if (obj.TryGetValue("hide_after_inactive_sec", out v))
            {
                if (!(v is int)) errors.Add("\"hide_after_inactive_sec\" должен быть целым числом");
                else if ((int)v < 0 || (int)v > 600) errors.Add("\"hide_after_inactive_sec\" должен быть от 0 до 600 (0 — не прятать)");
                else s.HideAfterInactiveSec = (int)v;
            }

            if (obj.TryGetValue("terminal_window", out v))
            {
                var t = v as string;
                if (t != "new" && t != "last") errors.Add("\"terminal_window\": допустимо \"new\" (новое окно) или \"last\" (вкладка в последнем окне)");
                else s.TerminalWindow = t;
            }

            if (obj.TryGetValue("hot", out v))
            {
                HashSet<string> hosts = null;
                if (checkFiles)
                {
                    try { hosts = new HashSet<string>(SshHosts.Parse(s.SshConfigPath).Select(h => h.Name), StringComparer.OrdinalIgnoreCase); }
                    catch { }
                }
                s.Hot = ParseHot(v, errors, hosts);
            }

            if (errors.Count > 0) return false;
            result = s;
            return true;
        }

        static readonly string[] HotFields = { "host", "cmd", "title", "color" };

        static List<HotAction> ParseHot(object v, List<string> errors, HashSet<string> knownHosts)
        {
            var list = new List<HotAction>();
            var dict = v as Dictionary<string, object>;
            if (dict == null) { errors.Add("\"hot\" должен быть объектом: { \"l\": { \"host\": \"ca\", \"cmd\": \"ta -n agent\" } }"); return list; }
            var seen = new HashSet<string>();
            foreach (var kv in dict)
            {
                var k = kv.Key.ToLowerInvariant();
                var where = "hot \"" + kv.Key + "\"";
                if (k.Length != 1 || k[0] < 'a' || k[0] > 'z') { errors.Add(where + ": ключ — одна латинская буква"); continue; }
                if (!seen.Add(k)) { errors.Add(where + ": буква повторяется"); continue; }
                var o = kv.Value as Dictionary<string, object>;
                if (o == null) { errors.Add(where + ": нужен объект { \"host\": ..., \"cmd\": ... }"); continue; }
                foreach (var f in o.Keys) if (!HotFields.Contains(f)) errors.Add(where + ": неизвестное поле \"" + f + "\"");
                object x;
                var h = new HotAction { Key = k };
                h.Host = o.TryGetValue("host", out x) ? x as string : null;
                h.Cmd = o.TryGetValue("cmd", out x) ? x as string : null;
                h.Title = o.TryGetValue("title", out x) ? x as string : null;
                h.Color = o.TryGetValue("color", out x) ? x as string : null;
                if (string.IsNullOrWhiteSpace(h.Host)) { errors.Add(where + ": нет \"host\""); continue; }
                if (string.IsNullOrWhiteSpace(h.Cmd)) { errors.Add(where + ": нет \"cmd\""); continue; }
                if (o.ContainsKey("title") && h.Title == null) errors.Add(where + ": \"title\" должен быть строкой");
                if (h.Color != null && !System.Text.RegularExpressions.Regex.IsMatch(h.Color, "^#[0-9a-fA-F]{6}$"))
                    errors.Add(where + ": \"color\" — цвет вида #2E6B34");
                if (knownHosts != null && !knownHosts.Contains(h.Host))
                    errors.Add(where + ": сервера \"" + h.Host + "\" нет в ssh config");
                list.Add(h);
            }
            return list;
        }
    }
}
