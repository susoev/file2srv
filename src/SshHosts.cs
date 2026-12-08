// Список серверов из ~/.ssh/config. Нужны только имена (+ User/HostName для подписи).
// Комментарии НЕ читаем: в них бывают пароли и ключи.
//
// остальное (пользователь, адрес, ключ) ssh.exe прочитает сам.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace File2Srv
{
    class SshHost
    {
        public string Name;
        public string User;
        public string HostName;
        public string Address
        {
            get
            {
                var h = HostName ?? Name;
                return User != null ? User + "@" + h : h;
            }
        }
    }

    static class SshHosts
    {
        public static List<SshHost> Parse(string path)
        {
            var list = new List<SshHost>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<SshHost> group = null;

            foreach (var raw in ReadLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;

                string kw, val;
                SplitKeyword(line, out kw, out val);
                switch (kw)
                {
                    case "host":
                        group = new List<SshHost>();
                        foreach (var name in val.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            var n = name.Trim('"');
                            if (n.IndexOfAny(new[] { '*', '?' }) >= 0 || n.StartsWith("!")) continue;
                            if (!seen.Add(n)) continue;
                            var h = new SshHost { Name = n };
                            list.Add(h);
                            group.Add(h);
                        }
                        break;
                    case "match":
                        group = null;
                        break;
                    case "hostname":
                        if (group != null) foreach (var h in group) if (h.HostName == null) h.HostName = val.Trim('"');
                        break;
                    case "user":
                        if (group != null) foreach (var h in group) if (h.User == null) h.User = val.Trim('"');
                        break;
                }
            }
            return list;
        }

        static void SplitKeyword(string line, out string kw, out string val)
        {
            int i = 0;
            while (i < line.Length && !char.IsWhiteSpace(line[i]) && line[i] != '=') i++;
            kw = line.Substring(0, i).ToLowerInvariant();
            val = line.Substring(i).TrimStart(' ', '\t', '=').Trim();
        }

        // Конфиг обычно в UTF-8, но если там кириллица в cp1251 — не падаем.
        static string[] ReadLines(string path)
        {
            var bytes = File.ReadAllBytes(path);
            string text;
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException) { text = Encoding.Default.GetString(bytes); }
            if (text.Length > 0 && text[0] == '﻿') text = text.Substring(1);
            return text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        }
    }
}
