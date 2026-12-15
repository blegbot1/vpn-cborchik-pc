using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Cborchik
{
    internal static class Store
    {
        private static Dictionary<string, string> _set;

        public static string Root()
        {
            string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "vpn-cborchik");
            Directory.CreateDirectory(p);
            return p;
        }

        public static string ConfigsDir()
        {
            string p = Path.Combine(Root(), "configs");
            Directory.CreateDirectory(p);
            return p;
        }

        public static string TunnelsDir()
        {
            string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "vpn-cborchik", "tunnels");
            Directory.CreateDirectory(p);
            return p;
        }

        private static string SettingsFile()
        {
            return Path.Combine(Root(), "settings.ini");
        }

        private static readonly object Gate = new object();

        public static void Load()
        {
            lock (Gate)
            {
                _set = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    string f = SettingsFile();
                    if (!File.Exists(f)) return;
                    string[] lines = File.ReadAllLines(f, Encoding.UTF8);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string ln = lines[i];
                        int eq = ln.IndexOf('=');
                        if (eq <= 0) continue;
                        _set[ln.Substring(0, eq).Trim()] = ln.Substring(eq + 1).Trim();
                    }
                }
                catch (Exception ex) { Log.Write("settings load: " + ex.Message); }
            }
        }

        public static string Get(string key, string def)
        {
            lock (Gate)
            {
                if (_set == null) Load();
                string v;
                if (_set.TryGetValue(key, out v)) return v;
                return def;
            }
        }

        public static int GetInt(string key, int def)
        {
            int v;
            if (int.TryParse(Get(key, ""), out v)) return v;
            return def;
        }

        public static void Set(string key, string val)
        {
            // пишем из UI и из фоновых потоков (last_port, config) — без лока
            // Dictionary рвался с «Collection was modified» и терял настройки
            lock (Gate)
            {
                if (_set == null) Load();
                string old;
                if (_set.TryGetValue(key, out old) && old == val) return;
                _set[key] = val;
                Save();
            }
        }

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static void Save()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<string, string> kv in _set) sb.AppendLine(kv.Key + "=" + kv.Value);
                string file = SettingsFile();
                string tmp = file + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), Utf8NoBom);
                // атомарная замена: обрыв питания посреди записи не оставит
                // пустой/полузаписанный settings.ini с потерянными настройками
                if (File.Exists(file))
                {
                    try { File.Replace(tmp, file, null); }
                    catch (Exception)
                    {
                        try { File.Delete(file); } catch (Exception) { }
                        File.Move(tmp, file);
                    }
                }
                else
                {
                    File.Move(tmp, file);
                }
            }
            catch (Exception ex) { Log.Write("settings save: " + ex.Message); }
        }

        public static string Sanitize(string name)
        {
            if (string.IsNullOrEmpty(name)) name = "conf";
            char[] bad = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool ok = true;
                for (int j = 0; j < bad.Length; j++) if (bad[j] == c) { ok = false; break; }
                if (ok && c != ' ') sb.Append(c);
                else sb.Append('_');
            }
            string s = sb.ToString();
            if (s.Length > 40) s = s.Substring(0, 40);
            return s;
        }

        public static string[] Configs()
        {
            try
            {
                string[] files = Directory.GetFiles(ConfigsDir(), "*.conf");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                return files;
            }
            catch (Exception) { return new string[0]; }
        }

        public static string NameOf(string path)
        {
            return Path.GetFileNameWithoutExtension(path);
        }

        public static string AddFromText(string name, string text)
        {
            string baseName = Sanitize(name);
            if (baseName.Length == 0) baseName = "conf";
            string path = Path.Combine(ConfigsDir(), baseName + ".conf");
            int n = 2;
            while (File.Exists(path))
            {
                path = Path.Combine(ConfigsDir(), baseName + "_" + n + ".conf");
                n++;
            }
            File.WriteAllText(path, text, new UTF8Encoding(false));
            Log.Write("конфиг добавлен: " + path);
            return path;
        }

        public static string PutText(string name, string text)
        {
            string baseName = Sanitize(name);
            if (baseName.Length == 0) baseName = "conf";
            string path = Path.Combine(ConfigsDir(), baseName + ".conf");
            File.WriteAllText(path, text, new UTF8Encoding(false));
            return path;
        }

        public static void Delete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
                Log.Write("конфиг удалён: " + path);
            }
            catch (Exception ex) { Log.Write("удаление: " + ex.Message); }
        }

        public static string DefaultConfText()
        {
            try
            {
                using (Stream s = typeof(Store).Assembly.GetManifestResourceStream("default_warp.conf"))
                {
                    if (s == null) return null;
                    using (StreamReader r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
                }
            }
            catch (Exception) { return null; }
        }

        public static void EnsureSeedConfig()
        {
            if (Configs().Length > 0) return;
            string t = DefaultConfText();
            if (t == null) return;
            AddFromText("warp", t);
        }
    }
}
