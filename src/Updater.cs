using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace Cborchik
{
    internal sealed class UpdateInfo
    {
        public string Tag = "";
        public string Url = "";
        public string AssetName = "";
    }

    internal static class Updater
    {
        public const string Repo = "blegbot1/vpn-cborchik-pc";

        public static UpdateInfo Latest()
        {
            string json;
            using (WebClientEx wc = new WebClientEx())
            {
                wc.Headers["User-Agent"] = "vpn-cborchik";
                wc.Headers["Accept"] = "application/vnd.github+json";
                json = wc.GetText("https://api.github.com/repos/" + Repo + "/releases/latest");
            }
            if (string.IsNullOrEmpty(json)) throw new Exception("пустой ответ сервера обновлений");

            JavaScriptSerializer js = new JavaScriptSerializer();
            IDictionary<string, object> root = js.DeserializeObject(json) as IDictionary<string, object>;
            if (root == null) throw new Exception("не разобрал ответ сервера обновлений");

            UpdateInfo info = new UpdateInfo();
            object tag;
            if (root.TryGetValue("tag_name", out tag) && tag != null) info.Tag = Convert.ToString(tag);

            object assetsRaw;
            object[] assets = root.TryGetValue("assets", out assetsRaw) ? assetsRaw as object[] : null;
            if (assets != null)
            {
                for (int i = 0; i < assets.Length; i++)
                {
                    IDictionary<string, object> a = assets[i] as IDictionary<string, object>;
                    if (a == null) continue;
                    object nObj, uObj;
                    if (!a.TryGetValue("name", out nObj) || !a.TryGetValue("browser_download_url", out uObj)) continue;
                    string name = Convert.ToString(nObj);
                    string url = Convert.ToString(uObj);
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) continue;
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        // качаем только ассет этого репозитория по https: API GitHub
                        // не должен увести загрузчик на посторонний хост
                        string prefix = "https://github.com/" + Repo + "/releases/download/";
                        if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                        if (name.IndexOfAny(new char[] { '/', '\\', '\r', '\n' }) >= 0) continue;
                        info.AssetName = name;
                        info.Url = url;
                        break;
                    }
                }
            }
            if (info.Tag.Length == 0) throw new Exception("в релизе нет tag_name");
            return info;
        }

        public static bool IsNewer(string tag, string current)
        {
            int[] a = Parts(tag);
            int[] b = Parts(current);
            int n = Math.Max(a.Length, b.Length);
            for (int i = 0; i < n; i++)
            {
                int x = i < a.Length ? a[i] : 0;
                int y = i < b.Length ? b[i] : 0;
                if (x > y) return true;
                if (x < y) return false;
            }
            return false;
        }

        private static int[] Parts(string v)
        {
            string s = v.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase) || s.StartsWith("pc-", StringComparison.OrdinalIgnoreCase))
            {
                int i = s.IndexOfAny(new char[] { '0', '1', '2', '3', '4', '5', '6', '7', '8', '9' });
                if (i > 0) s = s.Substring(i);
            }
            string[] raw = s.Split('.');
            int[] res = new int[raw.Length];
            for (int i = 0; i < raw.Length; i++)
            {
                int n;
                string p = raw[i];
                StringBuilder digits = new StringBuilder();
                for (int j = 0; j < p.Length; j++) if (char.IsDigit(p[j])) digits.Append(p[j]);
                if (!int.TryParse(digits.ToString(), out n)) n = 0;
                res[i] = n;
            }
            return res;
        }

        public static string Download(UpdateInfo info)
        {
            string prefix = "https://github.com/" + Repo + "/releases/download/";
            if (info == null || string.IsNullOrEmpty(info.Url)
                || !info.Url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new Exception("подозрительная ссылка на обновление");
            string dir = Path.Combine(Path.GetTempPath(), "vpn-cborchik-upd");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            string zip = Path.Combine(dir, "update.zip");
            using (WebClientEx wc = new WebClientEx())
            {
                wc.Headers["User-Agent"] = "vpn-cborchik";
                wc.DownloadFile(info.Url, zip);
            }
            long len = new FileInfo(zip).Length;
            if (len <= 0) throw new Exception("скачался пустой архив обновления");
            Log.Write("обновление скачано: " + zip + " (" + len + " байт)");
            return zip;
        }

        public static void ApplyAndRestart(string zipPath)
        {
            string dir = Path.Combine(Path.GetTempPath(), "vpn-cborchik-upd");
            string payload = Path.Combine(dir, "payload");
            if (Directory.Exists(payload)) Directory.Delete(payload, true);
            Directory.CreateDirectory(payload);
            // ручная распаковка: штатный ExtractToDirectory в .NET Framework
            // не защищён от zip-slip (..\ и абсолютные пути в именах записей)
            string root = Path.GetFullPath(payload).TrimEnd('\\') + "\\";
            using (ZipArchive za = ZipFile.OpenRead(zipPath))
            {
                foreach (ZipArchiveEntry e in za.Entries)
                {
                    string rel = e.FullName.Replace('/', '\\');
                    if (string.IsNullOrEmpty(rel) || rel.EndsWith("\\")) continue;
                    string full = Path.GetFullPath(Path.Combine(payload, rel));
                    if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new Exception("недопустимый путь в архиве обновления: " + e.FullName);
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    e.ExtractToFile(full, true);
                }
            }
            File.Delete(zipPath);
            if (!File.Exists(Path.Combine(payload, "vpn-cborchik.exe")))
            {
                Directory.Delete(payload, true);
                throw new Exception("в архиве обновления нет vpn-cborchik.exe");
            }

            string appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            if (appDir.IndexOfAny(new char[] { '"', '\r', '\n', '%' }) >= 0)
            {
                Directory.Delete(payload, true);
                throw new Exception("путь установки содержит недопустимые символы: " + appDir);
            }
            string bat = Path.Combine(dir, "apply.bat");
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("cd /d \"%~dp0\"");
            sb.AppendLine("set /a n=0");
            sb.AppendLine(":wait");
            // ждём не бесконечно: если рядом висит вторая копия, обновление всё
            // равно применится через минуту, а не зависнет навсегда
            sb.AppendLine("set /a n+=1");
            sb.AppendLine("if %n% gtr 60 goto apply");
            sb.AppendLine("tasklist /fi \"imagename eq vpn-cborchik.exe\" 2>nul | find /i \"vpn-cborchik.exe\" >nul");
            // ping вместо timeout: timeout падает без консоли/при перенаправленном вводе
            // и цикл мгновенно доходил до xcopy по занятому exe
            sb.AppendLine("if not errorlevel 1 ( ping -n 2 127.0.0.1 >nul & goto wait )");
            sb.AppendLine(":apply");
            sb.AppendLine("if not exist \"" + appDir + "\" mkdir \"" + appDir + "\"");
            sb.AppendLine("xcopy \"%~dp0payload\\*\" \"" + appDir + "\" /E /Y /I /H >nul");
            sb.AppendLine("cd /d \"" + appDir + "\"");
            sb.AppendLine("start \"\" \"" + appDir + "\\vpn-cborchik.exe\"");
            sb.AppendLine("del \"%~f0\"");
            File.WriteAllText(bat, sb.ToString(), Encoding.Default);
            Log.Write("обновление: применяю через " + bat + " -> " + appDir);

            ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c \"" + bat + "\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            Process.Start(psi);
        }
    }
}
