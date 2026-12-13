using System;
using System.IO;
using System.Text;

namespace Cborchik
{
    internal static class Log
    {
        private static readonly object Gate = new object();
        private const long MaxBytes = 512 * 1024;

        public static string FilePath()
        {
            return Path.Combine(Store.Root(), "app.log");
        }

        public static void Write(string msg)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg;
            lock (Gate)
            {
                try
                {
                    string p = FilePath();
                    FileInfo fi = new FileInfo(p);
                    if (fi.Exists && fi.Length > MaxBytes)
                    {
                        string old = p + ".1";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(p, old);
                    }
                    File.AppendAllText(p, line + Environment.NewLine, Encoding.UTF8);
                }
                catch (Exception) { }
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
                    if (File.Exists(FilePath())) File.WriteAllText(FilePath(), "", Encoding.UTF8);
                }
                catch (Exception) { }
            }
        }

        public static string Tail(int lines)
        {
            lock (Gate)
            {
                try
                {
                    string p = FilePath();
                    if (!File.Exists(p)) return "";
                    string[] all = File.ReadAllLines(p, Encoding.UTF8);
                    int from = all.Length - lines;
                    if (from < 0) from = 0;
                    StringBuilder sb = new StringBuilder();
                    for (int i = from; i < all.Length; i++) sb.AppendLine(all[i]);
                    return sb.ToString();
                }
                catch (Exception ex) { return "лог недоступен: " + ex.Message; }
            }
        }
    }
}
