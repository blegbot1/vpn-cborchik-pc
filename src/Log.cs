using System;
using System.IO;
using System.Text;

namespace Cborchik
{
    internal static class Log
    {
        private static readonly object Gate = new object();
        private const long MaxBytes = 512 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private static FileStream _fs;
        private static long _size;

        public static string FilePath()
        {
            return Path.Combine(Store.Root(), "app.log");
        }

        private static void Close()
        {
            try { if (_fs != null) _fs.Dispose(); } catch (Exception) { }
            _fs = null;
            _size = 0;
        }

        private static bool Open()
        {
            if (_fs != null) return true;
            FileStream fs = new FileStream(FilePath(), FileMode.Append, FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete);
            _fs = fs;
            _size = fs.Length;
            return true;
        }

        private static void Rollover()
        {
            string p = FilePath();
            Close();
            try
            {
                string old = p + ".1";
                if (File.Exists(p)) File.Copy(p, old, true);
            }
            catch (Exception) { }
            try
            {
                using (new FileStream(p, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { }
            }
            catch (Exception) { }
        }

        public static void Write(string msg)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg;
            lock (Gate)
            {
                try
                {
                    if (Open() && _size > MaxBytes) Rollover();
                    if (Open())
                    {
                        byte[] b = Utf8.GetBytes(line + Environment.NewLine);
                        _fs.Write(b, 0, b.Length);
                        _fs.Flush();
                        _size += b.Length;
                    }
                }
                catch (Exception) { Close(); }
            }
            try { Telemetry.OnLine(msg); }
            catch (Exception) { }
        }

        public static void Clear()
        {
            lock (Gate)
            {
                try
                {
                    Close();
                    File.WriteAllText(FilePath(), "", Utf8);
                }
                catch (Exception) { }
            }
        }

        public static string Tail(int lines)
        {
            if (lines <= 0) return "";
            lock (Gate)
            {
                try
                {
                    string p = FilePath();
                    if (!File.Exists(p)) return "";
                    using (FileStream fs = new FileStream(p, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete))
                    {
                        long len = fs.Length;
                        if (len <= 0) return "";
                        const int Block = 8192;
                        byte[] buf = new byte[Block];
                        long pos = len;
                        long start = len;
                        int newlines = 0;
                        bool done = false;
                        while (pos > 0 && !done)
                        {
                            int n = (int)Math.Min(Block, pos);
                            pos -= n;
                            fs.Position = pos;
                            int got = 0;
                            while (got < n)
                            {
                                int r = fs.Read(buf, got, n - got);
                                if (r <= 0) break;
                                got += r;
                            }
                            start = pos;
                            for (int i = got - 1; i >= 0; i--)
                            {
                                if (buf[i] == (byte)'\n')
                                {
                                    newlines++;
                                    if (newlines > lines)
                                    {
                                        start = pos + i + 1;
                                        done = true;
                                        break;
                                    }
                                }
                            }
                        }
                        int size = (int)(len - start);
                        if (size <= 0) return "";
                        byte[] tail = new byte[size];
                        fs.Position = start;
                        int off = 0;
                        while (off < size)
                        {
                            int r = fs.Read(tail, off, size - off);
                            if (r <= 0) break;
                            off += r;
                        }
                        return Utf8.GetString(tail, 0, off);
                    }
                }
                catch (Exception ex) { return "лог недоступен: " + ex.Message; }
            }
        }
    }
}
