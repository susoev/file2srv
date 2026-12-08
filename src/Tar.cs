// Пишем tar-поток (ustar + pax для длинных и не-ASCII имён) прямо в stdin ssh.
// На сервере его распаковывает обычный `tar -x`. Так мы сами считаем отправленные байты — отсюда прогресс.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace File2Srv
{
    class TarItem
    {
        public string FullPath;
        public string Name;      // путь внутри архива, через /
        public bool IsDir;
        public long Size;
        public DateTime MTimeUtc;
    }

    static class TarPlan
    {
        public static List<TarItem> Build(IEnumerable<string> paths)
        {
            var items = new List<TarItem>();
            foreach (var p0 in paths)
            {
                var p = p0.TrimEnd('\\', '/');
                if (Directory.Exists(p))
                {
                    var d = new DirectoryInfo(p);
                    if (d.Parent == null) throw new Exception("Корень диска отправлять нельзя: " + p0);
                    AddDir(items, d, d.Name, 0);
                }
                else if (File.Exists(p))
                {
                    var f = new FileInfo(p);
                    items.Add(new TarItem { FullPath = f.FullName, Name = f.Name, Size = f.Length, MTimeUtc = f.LastWriteTimeUtc });
                }
                else throw new FileNotFoundException("Не найден: " + p0);
            }
            return items;
        }

        static void AddDir(List<TarItem> items, DirectoryInfo d, string name, int depth)
        {
            if (depth > 64) throw new Exception("Слишком глубокая вложенность папок: " + d.FullName);
            items.Add(new TarItem { FullPath = d.FullName, Name = name + "/", IsDir = true, MTimeUtc = d.LastWriteTimeUtc });
            foreach (var e in d.EnumerateFileSystemInfos())
            {
                var sub = e as DirectoryInfo;
                if (sub != null) AddDir(items, sub, name + "/" + sub.Name, depth + 1);
                else
                {
                    var f = (FileInfo)e;
                    items.Add(new TarItem { FullPath = f.FullName, Name = name + "/" + f.Name, Size = f.Length, MTimeUtc = f.LastWriteTimeUtc });
                }
            }
        }
    }

    class TarWriter
    {
        const long MaxOctalSize = 8589934591L; // 077777777777
        readonly Stream o;
        readonly byte[] buf = new byte[256 * 1024];
        readonly Action<long> progress;
        public Func<bool> Cancelled = () => false;

        public TarWriter(Stream output, Action<long> onBytes)
        {
            o = output;
            progress = onBytes ?? (n => { });
        }

        public void Write(TarItem it)
        {
            if (it.IsDir) { WriteHeader(it.Name, '5', 0, it.MTimeUtc, 0x1ED); return; } // 0755

            using (var fs = new FileStream(it.FullPath, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
            {
                long size = fs.Length;
                WriteHeader(it.Name, '0', size, it.MTimeUtc, 0x1A4); // 0644
                long left = size;
                while (left > 0)
                {
                    if (Cancelled()) throw new OperationCanceledException();
                    int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                    if (n <= 0) break;
                    o.Write(buf, 0, n);
                    left -= n;
                    progress(n);
                }
                // Файл усох, пока читали: добиваем нулями, чтобы архив не сломался.
                if (left > 0)
                {
                    Array.Clear(buf, 0, buf.Length);
                    while (left > 0)
                    {
                        int n = (int)Math.Min(buf.Length, left);
                        o.Write(buf, 0, n);
                        left -= n;
                        progress(n);
                    }
                }
                Pad(size);
            }
        }

        public void Finish()
        {
            o.Write(new byte[1024], 0, 1024);
            o.Flush();
        }

        void Pad(long size)
        {
            int rem = (int)(size % 512);
            if (rem != 0) o.Write(new byte[512 - rem], 0, 512 - rem);
        }

        void WriteHeader(string name, char type, long size, DateTime mtimeUtc, int mode)
        {
            var nameBytes = Encoding.UTF8.GetBytes(name);
            bool nonAscii = nameBytes.Length != name.Length;
            bool big = size > MaxOctalSize;
            string shortName = name;

            if (nonAscii || nameBytes.Length > 99 || big)
            {
                var recs = new MemoryStream();
                AddPaxRecord(recs, "path", name);
                if (big) AddPaxRecord(recs, "size", size.ToString());
                var data = recs.ToArray();
                shortName = AsciiSafe(name, 99);
                RawHeader("PaxHeader/" + AsciiSafe(name, 80), 'x', data.Length, mtimeUtc, 0x1A4);
                o.Write(data, 0, data.Length);
                Pad(data.Length);
            }
            RawHeader(shortName, type, big ? 0 : size, mtimeUtc, mode);
        }

        static void AddPaxRecord(Stream s, string key, string value)
        {
            // Формат записи: "<длина> key=value\n", где длина включает саму себя.
            int body = Encoding.UTF8.GetByteCount(" " + key + "=" + value + "\n");
            int len = body + 1;
            while (len.ToString().Length + body != len) len = len.ToString().Length + body;
            var b = Encoding.UTF8.GetBytes(len + " " + key + "=" + value + "\n");
            s.Write(b, 0, b.Length);
        }

        static string AsciiSafe(string s, int max)
        {
            var sb = new StringBuilder();
            foreach (var c in s) sb.Append(c >= 32 && c < 127 ? c : '_');
            var r = sb.ToString();
            if (r.Length > max)
            {
                bool slash = r.EndsWith("/");
                r = r.Substring(r.Length - max);
                if (slash && !r.EndsWith("/")) r = r.Substring(0, r.Length - 1) + "/";
            }
            return r;
        }

        void RawHeader(string name, char type, long size, DateTime mtimeUtc, int mode)
        {
            var h = new byte[512];
            Put(h, 0, 100, Encoding.ASCII.GetBytes(name));
            PutOctal(h, 100, 8, mode);
            PutOctal(h, 108, 8, 0);
            PutOctal(h, 116, 8, 0);
            PutOctal(h, 124, 12, size);
            long mt = (long)(mtimeUtc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            PutOctal(h, 136, 12, Math.Max(0, mt));
            for (int i = 148; i < 156; i++) h[i] = (byte)' ';
            h[156] = (byte)type;
            Put(h, 257, 6, Encoding.ASCII.GetBytes("ustar\0"));
            Put(h, 263, 2, Encoding.ASCII.GetBytes("00"));
            long sum = 0;
            foreach (var b in h) sum += b;
            var cs = Encoding.ASCII.GetBytes(Convert.ToString(sum, 8).PadLeft(6, '0') + "\0 ");
            Put(h, 148, 8, cs);
            o.Write(h, 0, 512);
        }

        static void Put(byte[] h, int off, int len, byte[] v)
        {
            Array.Copy(v, 0, h, off, Math.Min(len, v.Length));
        }

        static void PutOctal(byte[] h, int off, int len, long v)
        {
            Put(h, off, len, Encoding.ASCII.GetBytes(Convert.ToString(v, 8).PadLeft(len - 1, '0') + "\0"));
        }
    }
}
