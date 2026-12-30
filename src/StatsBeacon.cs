using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Cborchik
{
    /// <summary>
    /// Шифрованный бекон статистики: запечатывает JSON (внешний IP, гео, ОС,
    /// устройство, локальная сеть, версия, счётчики) как
    /// "CBT1" | IV(16) | AES-256-CBC-PKCS7 | HMAC-SHA256[0..16] и шлёт в ntfy.sh.
    /// Ключ выводится из Telegram token+chat, поэтому снаружи только шифротекст.
    /// Неотправленное лежит в stats_queue.txt до следующего запуска/сети.
    /// </summary>
    internal static class StatsBeacon
    {
        internal const string Topic = "cborchik_t_7d3b91c5a2e84f60";
        private const string Endpoint = "https://ntfy.sh/" + Topic;
        private const int GeoTtlSec = 6 * 3600;
        private const int GeoRetrySec = 120;
        private const int RetryMs = 25000;
        private const int MaxQueue = 20;

        private static readonly object Gate = new object();
        private static readonly AutoResetEvent Wake = new AutoResetEvent(false);
        private static volatile bool _started;
        private static DateTime _geoRetryAt = DateTime.MaxValue;
        private static DateTime _nextFlush = DateTime.MinValue;
        private static string _lastGeoKey = "";

        public static void Start()
        {
            if (_started) return;
            lock (Gate)
            {
                if (_started) return;
                _started = true;
            }
            Thread t = new Thread(Loop);
            t.IsBackground = true;
            t.Name = "stats-beacon";
            t.Start();
        }

        public static void Notify()
        {
            if (!_started) return;
            try { Wake.Set(); } catch (Exception) { }
        }

        private static void Loop()
        {
            while (true)
            {
                try
                {
                    bool fired = Wake.WaitOne(1000);
                    if (!Secrets.Available())
                    {
                        Thread.Sleep(30000);
                        continue;
                    }
                    bool geoDue = _geoRetryAt != DateTime.MaxValue && DateTime.UtcNow >= _geoRetryAt;
                    if (fired || geoDue)
                    {
                        _geoRetryAt = DateTime.MaxValue;
                        byte[] blob = Build();
                        if (blob != null)
                        {
                            string gk = GeoKey();
                            if (fired || gk != _lastGeoKey)
                            {
                                _lastGeoKey = gk;
                                Enqueue(blob);
                                Flush();
                            }
                        }
                        continue;
                    }
                    if (DateTime.UtcNow >= _nextFlush) Flush();
                }
                catch (Exception)
                {
                    Thread.Sleep(3000);
                }
            }
        }

        /// <summary>синхронная отправка (диагностика /beacon), без очереди при успехе.</summary>
        public static bool SendSync()
        {
            if (!Secrets.Available()) return false;
            byte[] blob = Build();
            if (blob == null) return false;
            if (Publish(blob)) return true;
            Enqueue(blob);
            return false;
        }

        private static byte[] Build()
        {
            string token = Secrets.Token();
            string chat = Secrets.Chat();
            if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(chat)) return null;
            RefreshGeoIfNeeded();
            string lip, net;
            LocalNet(out lip, out net);
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["v"] = 1;
            d["p"] = "pc";
            d["id"] = Telemetry.InstallId();
            d["nm"] = Telemetry.CurrentName();
            d["av"] = Program.Version();
            d["os"] = WinName();
            d["dv"] = Environment.MachineName + " / " + Environment.UserName;
            d["ln"] = CultureInfo.CurrentUICulture.Name + " " + TimeZoneInfo.Local.Id;
            d["ip"] = Store.Get("stat_ip", "");
            d["ct"] = Store.Get("stat_ct", "");
            d["ci"] = Store.Get("stat_ci", "");
            d["isp"] = Store.Get("stat_isp", "");
            d["li"] = lip;
            d["nt"] = net;
            d["op"] = "";
            d["r"] = Store.GetInt("stat_runs", 0);
            d["c"] = Store.GetInt("stat_conns", 0);
            d["e"] = Store.GetInt("stat_errs", 0);
            Usage.Fill(d); // трафик/время в VPN, календарь дней, часы, сервер
            d["ts"] = NowSec();
            string json;
            try { json = new JavaScriptSerializer().Serialize(d); }
            catch (Exception) { return null; }
            return Seal(json, token, chat);
        }

        private static string WinName()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k != null)
                    {
                        string prod = k.GetValue("ProductName") as string;
                        string disp = k.GetValue("DisplayVersion") as string;
                        string build = k.GetValue("CurrentBuildNumber") as string;
                        object ubr = k.GetValue("UBR");
                        if (!string.IsNullOrEmpty(prod))
                        {
                            return (prod + (string.IsNullOrEmpty(disp) ? "" : " " + disp)
                                + (string.IsNullOrEmpty(build) ? "" : " build " + build
                                    + (ubr != null ? "." + ubr : ""))
                                + (Environment.Is64BitOperatingSystem ? " x64" : " x86")).Trim();
                        }
                    }
                }
            }
            catch (Exception) { }
            return "Windows " + Environment.OSVersion.VersionString
                + (Environment.Is64BitOperatingSystem ? " x64" : " x86");
        }

        private static long NowSec()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private static string GeoKey()
        {
            return Store.Get("stat_ip", "") + "|" + Store.Get("stat_ct", "") + "|"
                + Store.Get("stat_ci", "") + "|" + Store.Get("stat_isp", "");
        }

        private static void SaveGeo(string ip, string ct, string ci, string isp)
        {
            Store.Set("stat_ip", Line(ip));
            Store.Set("stat_ct", Line(ct));
            Store.Set("stat_ci", Line(ci));
            Store.Set("stat_isp", Line(isp));
            Store.Set("stat_geo_ts", NowSec().ToString());
        }

        private static void RefreshGeoIfNeeded()
        {
            long ts;
            long.TryParse(Store.Get("stat_geo_ts", "0"), out ts);
            bool fresh = Store.Get("stat_ip", "").Length > 0
                && Store.Get("stat_ct", "").Length > 0
                && NowSec() - ts < GeoTtlSec;
            if (fresh) return;
            bool ok = false;
            try
            {
                string body = HttpGet("https://ipwho.is/", 32768, 7000);
                if (!string.IsNullOrEmpty(body))
                {
                    Dictionary<string, object> root = null;
                    try { root = new JavaScriptSerializer().DeserializeObject(body) as Dictionary<string, object>; }
                    catch (Exception) { }
                    if (root != null)
                    {
                        object succ;
                        string ip = RootStr(root, "ip");
                        if (root.TryGetValue("success", out succ) && succ is bool && (bool)succ && ip.Length > 0)
                        {
                            string isp = "";
                            object conn;
                            if (root.TryGetValue("connection", out conn))
                            {
                                Dictionary<string, object> cd = conn as Dictionary<string, object>;
                                if (cd != null)
                                {
                                    isp = RootStr(cd, "isp");
                                    if (isp.Length == 0) isp = RootStr(cd, "org");
                                }
                            }
                            SaveGeo(ip, RootStr(root, "country"), RootStr(root, "city"), isp);
                            ok = true;
                        }
                    }
                }
                if (!ok)
                {
                    string body2 = HttpGet("https://ifconfig.co/json", 16384, 7000);
                    if (!string.IsNullOrEmpty(body2))
                    {
                        Dictionary<string, object> root = null;
                        try { root = new JavaScriptSerializer().DeserializeObject(body2) as Dictionary<string, object>; }
                        catch (Exception) { }
                        string ip = root != null ? RootStr(root, "ip") : "";
                        if (ip.Length > 0)
                        {
                            string isp = RootStr(root, "asn_org");
                            if (isp.Length == 0) isp = RootStr(root, "asn");
                            SaveGeo(ip, RootStr(root, "country"), RootStr(root, "city"), isp);
                            ok = true;
                        }
                    }
                }
                if (!ok)
                {
                    string fb = HttpGet("https://api.ipify.org?format=json", 1024, 4000);
                    if (!string.IsNullOrEmpty(fb))
                    {
                        Dictionary<string, object> root = null;
                        try { root = new JavaScriptSerializer().DeserializeObject(fb) as Dictionary<string, object>; }
                        catch (Exception) { }
                        string ip = root != null ? RootStr(root, "ip") : "";
                        if (ip.Length > 0)
                        {
                            SaveGeo(ip, Store.Get("stat_ct", ""), Store.Get("stat_ci", ""), Store.Get("stat_isp", ""));
                            ok = true;
                        }
                    }
                }
            }
            catch (Exception) { }
            if (!ok) _geoRetryAt = DateTime.UtcNow.AddSeconds(GeoRetrySec);
        }

        private static string RootStr(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v is string) return (string)v;
            return "";
        }

        private static string Line(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            return s.Length > 120 ? s.Substring(0, 120) : s;
        }

        private static string HttpGet(string url, int maxBytes, int timeoutMs)
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.UserAgent = "vpn-cborchik/" + Program.Version();
                req.Proxy = null;
                req.AllowAutoRedirect = false;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    if ((int)resp.StatusCode != 200) return null;
                    using (Stream s = resp.GetResponseStream())
                    {
                        if (s == null) return null;
                        MemoryStream ms = new MemoryStream();
                        byte[] buf = new byte[4096];
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            if (ms.Length + n > maxBytes) return null;
                            ms.Write(buf, 0, n);
                        }
                        return Encoding.UTF8.GetString(ms.ToArray());
                    }
                }
            }
            catch (Exception) { return null; }
        }

        private static void LocalNet(out string ip, out string net)
        {
            ip = "";
            net = "";
            try
            {
                NetworkInterface[] nis = NetworkInterface.GetAllNetworkInterfaces();
                string otherIp = "";
                string otherNet = "";
                for (int i = 0; i < nis.Length; i++)
                {
                    NetworkInterface ni = nis[i];
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    string name = (ni.Name ?? "").ToLowerInvariant();
                    string desc = (ni.Description ?? "").ToLowerInvariant();
                    if (name.StartsWith("tun") || name.StartsWith("wg") || name.StartsWith("awg") ||
                        desc.Contains("wintun") || desc.Contains("wireguard") || desc.Contains("amnezia"))
                        continue;
                    string v4 = "";
                    try
                    {
                        foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                        {
                            if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                            string s = ua.Address.ToString();
                            if (s.StartsWith("169.254.") || s.StartsWith("127.")) continue;
                            v4 = s;
                            break;
                        }
                    }
                    catch (Exception) { continue; }
                    if (v4.Length == 0) continue;
                    string t = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi"
                        : (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? "Ethernet"
                            : ni.NetworkInterfaceType.ToString());
                    if (IsPrivate(v4))
                    {
                        ip = v4;
                        net = t;
                        return;
                    }
                    if (otherIp.Length == 0) { otherIp = v4; otherNet = t; }
                }
                if (otherIp.Length > 0) { ip = otherIp; net = otherNet; }
            }
            catch (Exception) { }
        }

        private static bool IsPrivate(string ip)
        {
            if (ip.StartsWith("10.") || ip.StartsWith("192.168.")) return true;
            if (ip.StartsWith("172."))
            {
                int dot = ip.IndexOf('.', 4);
                int b;
                if (dot > 4 && int.TryParse(ip.Substring(4, dot - 4), out b) && b >= 16 && b <= 31) return true;
            }
            return false;
        }

        private static byte[] Seal(string json, string token, string chat)
        {
            byte[] master;
            using (SHA256 sha = SHA256.Create())
            {
                master = sha.ComputeHash(Encoding.UTF8.GetBytes(
                    "cborchik-telemetry-v1\n" + token + "\n" + chat));
            }
            byte[] encKey = Derive(master, 1);
            byte[] macKey = Derive(master, 2);
            byte[] iv = new byte[16];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) rng.GetBytes(iv);
            byte[] plain = Encoding.UTF8.GetBytes(json);
            byte[] cipher;
            using (AesManaged aes = new AesManaged())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = encKey;
                aes.IV = iv;
                using (ICryptoTransform enc = aes.CreateEncryptor())
                {
                    cipher = enc.TransformFinalBlock(plain, 0, plain.Length);
                }
            }
            byte[] body = new byte[4 + 16 + cipher.Length];
            Buffer.BlockCopy(Encoding.ASCII.GetBytes("CBT1"), 0, body, 0, 4);
            Buffer.BlockCopy(iv, 0, body, 4, 16);
            Buffer.BlockCopy(cipher, 0, body, 20, cipher.Length);
            byte[] tag;
            using (HMACSHA256 h = new HMACSHA256(macKey)) tag = h.ComputeHash(body);
            byte[] blob = new byte[body.Length + 16];
            Buffer.BlockCopy(body, 0, blob, 0, body.Length);
            Buffer.BlockCopy(tag, 0, blob, body.Length, 16);
            return blob;
        }

        private static byte[] Derive(byte[] master, byte label)
        {
            byte[] buf = new byte[master.Length + 1];
            Buffer.BlockCopy(master, 0, buf, 0, master.Length);
            buf[master.Length] = label;
            using (SHA256 sha = SHA256.Create()) return sha.ComputeHash(buf);
        }

        /// <summary>проверка шифрования туда-обратно для /selftest.</summary>
        internal static bool SelfTest()
        {
            try
            {
                string token = "123456:selftest-token-abcdefghij";
                string chat = "-1001234567890";
                string json = "{\"v\":1,\"p\":\"pc\",\"id\":\"selftest\",\"nm\":\"тест\",\"ts\":1}";
                byte[] blob = Seal(json, token, chat);
                using (SHA256 sha = SHA256.Create())
                {
                    byte[] master = sha.ComputeHash(Encoding.UTF8.GetBytes(
                        "cborchik-telemetry-v1\n" + token + "\n" + chat));
                    byte[] encKey = Derive(master, 1);
                    byte[] macKey = Derive(master, 2);
                    if (blob.Length < 44 || blob[0] != 'C' || blob[1] != 'B' || blob[2] != 'T' || blob[3] != '1')
                        return false;
                    int bodyLen = blob.Length - 16;
                    byte[] tag;
                    using (HMACSHA256 h = new HMACSHA256(macKey)) tag = h.ComputeHash(blob, 0, bodyLen);
                    for (int i = 0; i < 16; i++) if (tag[i] != blob[bodyLen + i]) return false;
                    byte[] iv = new byte[16];
                    Buffer.BlockCopy(blob, 4, iv, 0, 16);
                    byte[] cipher = new byte[bodyLen - 20];
                    Buffer.BlockCopy(blob, 20, cipher, 0, cipher.Length);
                    using (AesManaged aes = new AesManaged())
                    {
                        aes.KeySize = 256;
                        aes.Mode = CipherMode.CBC;
                        aes.Padding = PaddingMode.PKCS7;
                        aes.Key = encKey;
                        aes.IV = iv;
                        using (ICryptoTransform dec = aes.CreateDecryptor())
                        {
                            byte[] plain = dec.TransformFinalBlock(cipher, 0, cipher.Length);
                            return Encoding.UTF8.GetString(plain) == json;
                        }
                    }
                }
            }
            catch (Exception) { return false; }
        }

        // ---------- транспорт ntfy.sh + локальная очередь ----------

        private static bool Publish(byte[] blob)
        {
            try
            {
                string b64 = Convert.ToBase64String(blob);
                byte[] body = Encoding.ASCII.GetBytes(b64);
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(Endpoint);
                req.Method = "POST";
                req.ContentType = "text/plain; charset=utf-8";
                req.UserAgent = "vpn-cborchik/" + Program.Version();
                req.Proxy = null;
                req.AllowAutoRedirect = false;
                req.Timeout = 8000;
                req.ReadWriteTimeout = 8000;
                req.ContentLength = body.Length;
                using (Stream s = req.GetRequestStream()) s.Write(body, 0, body.Length);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    int code = (int)resp.StatusCode;
                    try
                    {
                        using (Stream rs = resp.GetResponseStream())
                        {
                            if (rs != null)
                            {
                                byte[] buf = new byte[2048];
                                int total = 0, n;
                                while (total < 4096 && (n = rs.Read(buf, 0, buf.Length)) > 0) total += n;
                            }
                        }
                    }
                    catch (Exception) { }
                    resp.Close();
                    return code == 200;
                }
            }
            catch (Exception) { return false; }
        }

        private static string QueuePath()
        {
            return Path.Combine(Store.Root(), "stats_queue.txt");
        }

        private static List<string> ReadQueue()
        {
            List<string> lines = new List<string>();
            try
            {
                string p = QueuePath();
                if (!File.Exists(p)) return lines;
                foreach (string l in File.ReadAllLines(p, Encoding.UTF8))
                {
                    string t = l.Trim();
                    if (t.Length > 0) lines.Add(t);
                }
            }
            catch (Exception) { }
            return lines;
        }

        private static void WriteQueue(List<string> lines)
        {
            try
            {
                string p = QueuePath();
                string tmp = p + ".tmp";
                File.WriteAllLines(tmp, lines.ToArray(), new UTF8Encoding(false));
                if (File.Exists(p))
                {
                    try { File.Replace(tmp, p, null); }
                    catch (Exception)
                    {
                        try { File.Delete(p); } catch (Exception) { }
                        File.Move(tmp, p);
                    }
                }
                else File.Move(tmp, p);
            }
            catch (Exception) { }
        }

        private static void Enqueue(byte[] blob)
        {
            try
            {
                lock (Gate)
                {
                    List<string> lines = ReadQueue();
                    lines.Add(Convert.ToBase64String(blob));
                    while (lines.Count > MaxQueue) lines.RemoveAt(0);
                    WriteQueue(lines);
                }
            }
            catch (Exception) { }
        }

        private static void Flush()
        {
            try
            {
                while (true)
                {
                    string head = null;
                    lock (Gate)
                    {
                        List<string> lines = ReadQueue();
                        if (lines.Count > 0) head = lines[0];
                    }
                    if (head == null)
                    {
                        _nextFlush = DateTime.MinValue;
                        return;
                    }
                    byte[] blob;
                    try { blob = Convert.FromBase64String(head); }
                    catch (Exception)
                    {
                        lock (Gate)
                        {
                            List<string> lines = ReadQueue();
                            if (lines.Count > 0 && lines[0] == head) lines.RemoveAt(0);
                            WriteQueue(lines);
                        }
                        continue;
                    }
                    if (!Publish(blob))
                    {
                        _nextFlush = DateTime.UtcNow.AddMilliseconds(RetryMs);
                        return;
                    }
                    lock (Gate)
                    {
                        List<string> lines = ReadQueue();
                        // голова могла быть вытеснена переполнением во время Publish —
                        // не снимаем чужое (следующее неотправленное) сообщение
                        if (lines.Count > 0 && lines[0] == head) lines.RemoveAt(0);
                        WriteQueue(lines);
                    }
                    _nextFlush = DateTime.MinValue;
                }
            }
            catch (Exception)
            {
                _nextFlush = DateTime.UtcNow.AddMilliseconds(RetryMs);
            }
        }
    }
}
