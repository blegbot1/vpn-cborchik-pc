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
        /// <summary>sha256:&lt;hex&gt; из GitHub API (поле asset.digest), если есть.</summary>
        public string Digest = "";
    }

    internal static class Updater
    {
        public const string Repo = "blegbot1/vpn-cborchik-pc";
        /// <summary>путь репозитория обновлений внутри github.com (lowercase)</summary>
        private const string RepoKey = "blegbot1/vpn-cborchik-pc/";
        /// <summary>верхняя граница JSON-ответа GitHub API</summary>
        private const long MaxApiBytes = 4L * 1024 * 1024;
        /// <summary>верхняя граница размера архива обновления</summary>
        private const long MaxZipBytes = 100L * 1024 * 1024;

        public static UpdateInfo Latest()
        {
            string json;
            using (WebClientEx wc = new WebClientEx())
            {
                // API GitHub - облачный адрес, редиректы не ожидаются: не даём
                // увести запрос (и заголовки) на чужой/локальный хост
                wc.AllowRedirects = false;
                wc.MaxResponseBytes = (int)MaxApiBytes;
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
                        if (!IsRepoDownload(url)) continue;
                        if (name.IndexOfAny(new char[] { '/', '\\', '\r', '\n' }) >= 0) continue;
                        info.AssetName = name;
                        info.Url = url;
                        object dObj;
                        info.Digest = a.TryGetValue("digest", out dObj) && dObj != null
                            ? Convert.ToString(dObj) : "";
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
            if (info == null || string.IsNullOrEmpty(info.Url) || !IsRepoDownload(info.Url))
                throw new Exception("подозрительная ссылка на обновление");
            string dir = Path.Combine(Path.GetTempPath(), "vpn-cborchik-upd");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            string zip = Path.Combine(dir, "update.zip");
            using (WebClientEx wc = new WebClientEx())
            {
                wc.Headers["User-Agent"] = "vpn-cborchik";
                // архив обновления ~4 МБ; 100 МБ - потолок от подмены ответа.
                // Redirect на github.com->objects.githubusercontent.com разрешён
                // только если конечный хост остался на инфраструктуре GitHub.
                wc.AllowedRedirect = delegate(Uri from, Uri to)
                {
                    if (to == null || !string.Equals(to.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return false;
                    string th = to.Host.ToLowerInvariant();
                    return th == "github.com" || th.EndsWith(".github.com")
                        || th == "githubusercontent.com" || th.EndsWith(".githubusercontent.com");
                };
                wc.DownloadToFile(info.Url, zip, MaxZipBytes);
            }
            long len = new FileInfo(zip).Length;
            if (len <= 0) throw new Exception("скачался пустой архив обновления");
            // сверяем sha256 с digest из GitHub API: подмена ассета/ответа API
            // не пройдёт, даже если TLS где-то вскрыли
            string want = NormalizeDigest(info.Digest);
            if (want.Length > 0)
            {
                string got = Sha256File(zip);
                if (!string.Equals(want, got, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(zip); } catch (Exception) { }
                    throw new Exception("sha256 архива обновления не совпал с релизом");
                }
            }
            else
            {
                Log.Write("обновление: в ответе GitHub нет digest, хэш не сверен");
            }
            Log.Write("обновление скачано: " + zip + " (" + len + " байт)"
                + (want.Length > 0 ? ", sha256 ok" : ""));
            return zip;
        }

        /// <summary>ссылка на ассет именно нашего репозитория: https, без userinfo,
        /// без порта и query, путь строго /blegbot1/vpn-cborchik-pc/releases/download/...</summary>
        private static bool IsRepoDownload(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
            if (!string.Equals(u.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(u.UserInfo)) return false;
            if (!u.IsDefaultPort) return false;
            if (!string.Equals(u.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(u.Query) || !string.IsNullOrEmpty(u.Fragment)) return false;
            string path = u.AbsolutePath.ToLowerInvariant();
            if (!path.StartsWith("/" + RepoKey + "releases/download/", StringComparison.Ordinal)) return false;
            // в пути не должно быть %2e%2e / .. после декодирования
            string decoded = Uri.UnescapeDataString(u.AbsolutePath);
            if (decoded.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
            return true;
        }

        /// <summary>"sha256:&lt;hex&gt;" -&gt; "&lt;hex&gt;"; иное/пустое -&gt; "".</summary>
        private static string NormalizeDigest(string digest)
        {
            if (string.IsNullOrEmpty(digest)) return "";
            string d = digest.Trim();
            if (!d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return "";
            string hex = d.Substring(7).Trim();
            if (hex.Length != 64) return "";
            for (int i = 0; i < hex.Length; i++)
            {
                char c = hex[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok) return "";
            }
            return hex;
        }

        private static string Sha256File(string path)
        {
            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
            using (FileStream fs = File.OpenRead(path))
            {
                byte[] h = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(h.Length * 2);
                for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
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
