using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace Cborchik
{
    internal sealed class WarpAccount
    {
        public string PrivateKey;
        public string PublicKey;
        public string Endpoint;
        public string V4;
        public string V6;
        public string AccountId;
        public string License;
    }

    internal static class Warp
    {
        private static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
        private static readonly BigInteger A24 = 121665;

        private static BigInteger FromLe(byte[] b)
        {
            byte[] t = new byte[b.Length + 1];
            Array.Copy(b, t, b.Length);
            return new BigInteger(t);
        }

        private static byte[] ToLe32(BigInteger v)
        {
            byte[] raw = v.ToByteArray();
            byte[] r = new byte[32];
            int n = raw.Length < 32 ? raw.Length : 32;
            Array.Copy(raw, r, n);
            return r;
        }

        private static BigInteger Mod(BigInteger v)
        {
            BigInteger r = v % P;
            if (r.Sign < 0) r += P;
            return r;
        }

        public static byte[] X25519(byte[] k, byte[] u)
        {
            byte[] kk = new byte[32];
            Array.Copy(k, kk, 32);
            kk[0] &= 248;
            kk[31] &= 127;
            kk[31] |= 64;

            BigInteger kInt = FromLe(kk);
            BigInteger x1 = FromLe(u) & ((BigInteger.One << 255) - 1);
            BigInteger x2 = BigInteger.One, z2 = BigInteger.Zero;
            BigInteger x3 = x1, z3 = BigInteger.One;
            int swap = 0;

            for (int t = 254; t >= 0; t--)
            {
                int kt = (int)((kInt >> t) & BigInteger.One);
                swap ^= kt;
                if (swap != 0)
                {
                    BigInteger tmp = x2; x2 = x3; x3 = tmp;
                    tmp = z2; z2 = z3; z3 = tmp;
                }
                swap = kt;

                BigInteger a = Mod(x2 + z2);
                BigInteger aa = Mod(a * a);
                BigInteger b = Mod(x2 - z2);
                BigInteger bb = Mod(b * b);
                BigInteger e = Mod(aa - bb);
                BigInteger c = Mod(x3 + z3);
                BigInteger d = Mod(x3 - z3);
                BigInteger da = Mod(d * a);
                BigInteger cb = Mod(c * b);
                BigInteger da2 = Mod(da + cb);
                BigInteger dc2 = Mod(da - cb);
                x3 = Mod(da2 * da2);
                z3 = Mod(x1 * Mod(dc2 * dc2));
                x2 = Mod(aa * bb);
                z2 = Mod(e * (aa + Mod(A24 * e)));
            }
            if (swap != 0)
            {
                BigInteger tmp = x2; x2 = x3; x3 = tmp;
                tmp = z2; z2 = z3; z3 = tmp;
            }
            BigInteger res = Mod(x2 * BigInteger.ModPow(z2, P - 2, P));
            return ToLe32(res);
        }

        public static byte[] BasePoint()
        {
            byte[] b = new byte[32];
            b[0] = 9;
            return b;
        }

        private static object J(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object v;
            if (d.TryGetValue(key, out v)) return v;
            return null;
        }

        private static Dictionary<string, object> JDict(object o)
        {
            return o as Dictionary<string, object>;
        }

        private static List<object> JList(object o)
        {
            object[] arr = o as object[];
            if (arr == null) return new List<object>();
            return new List<object>(arr);
        }

        private static string JStr(Dictionary<string, object> d, string key)
        {
            object v = J(d, key);
            return v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        public static WarpAccount Register()
        {
            byte[] priv = new byte[32];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(priv);
            byte[] pub = X25519(priv, BasePoint());

            string body = "{"
                + "\"key\":\"" + Convert.ToBase64String(pub) + "\","
                + "\"install_id\":\"\","
                + "\"fcm_token\":\"\","
                + "\"tos\":\"2023-01-01T00:00:00.000Z\","
                + "\"model\":\"PC\","
                + "\"serial_number\":\"\","
                + "\"locale\":\"en_US\"}";

            string resp;
            using (WebClientEx wc = new WebClientEx())
            {
                wc.Headers["User-Agent"] = "okhttp/3.12.1";
                wc.Headers["CF-Client-Version"] = "a-6.30-3596";
                wc.Headers["Content-Type"] = "application/json";
                wc.Headers["Accept"] = "application/json";
                resp = wc.UploadJson("https://api.cloudflareclient.com/v0a2158/reg", body);
            }
            if (string.IsNullOrEmpty(resp)) throw new Exception("пустой ответ cloudflare");

            JavaScriptSerializer js = new JavaScriptSerializer();
            Dictionary<string, object> root = JDict(js.DeserializeObject(resp));
            if (root == null) throw new Exception("не разобрал ответ cloudflare");

            Dictionary<string, object> cfg = JDict(J(root, "config"));
            Dictionary<string, object> iface = JDict(J(cfg, "interface"));
            Dictionary<string, object> addrs = JDict(J(iface, "addresses"));
            List<object> peers = JList(J(cfg, "peers"));
            Dictionary<string, object> peer = peers.Count > 0 ? JDict(peers[0]) : null;
            Dictionary<string, object> ep = JDict(J(peer, "endpoint"));
            Dictionary<string, object> acc = JDict(J(root, "account"));

            WarpAccount a = new WarpAccount();
            a.PrivateKey = Convert.ToBase64String(priv);
            a.PublicKey = JStr(peer, "public_key");
            a.Endpoint = JStr(ep, "host");
            a.V4 = JStr(addrs, "v4");
            a.V6 = JStr(addrs, "v6");
            a.AccountId = JStr(acc, "id");
            a.License = JStr(acc, "license");

            if (a.PublicKey.Length == 0) throw new Exception("в ответе нет публичного ключа пира");
            if (a.V4.Length == 0) throw new Exception("в ответе нет адреса");
            return a;
        }

        public static string BuildConf(WarpAccount a)
        {
            string tpl = Store.DefaultConfText();
            if (tpl == null) throw new Exception("нет встроенного шаблона конфига");

            string addr = a.V4 + "/32";
            if (!string.IsNullOrEmpty(a.V6)) addr += ", " + a.V6 + "/128";

            StringBuilder sb = new StringBuilder();
            string[] lines = tpl.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i];
                string trimmed = ln.Trim();
                if (trimmed.StartsWith("PrivateKey", StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine("PrivateKey = " + a.PrivateKey);
                }
                else if (trimmed.StartsWith("Address", StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine("Address = " + addr);
                }
                else if (trimmed.StartsWith("PublicKey", StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine("PublicKey = " + a.PublicKey);
                }
                else
                {
                    sb.AppendLine(ln);
                }
            }
            return Obfuscate(sb.ToString());
        }

        private static Random Rng()
        {
            byte[] b = new byte[4];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            int seed = BitConverter.ToInt32(b, 0);
            if (seed == int.MinValue) seed = 1;
            return new Random(seed < 0 ? -seed : seed);
        }

        private static string SetKey(string text, string key, string val)
        {
            StringBuilder sb = new StringBuilder();
            bool done = false;
            string[] lines = text.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i];
                string trimmed = ln.Trim();
                int eq = trimmed.IndexOf('=');
                string k = eq > 0 ? trimmed.Substring(0, eq).Trim() : "";
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine(key + " = " + val);
                    done = true;
                }
                else
                {
                    sb.AppendLine(ln);
                }
            }
            if (!done) return text;
            return sb.ToString();
        }

        public static string Obfuscate(string conf)
        {
            Random r = Rng();
            int jmin = r.Next(40, 120);
            int jmax = jmin + r.Next(200, 500);
            int jc = r.Next(3, 12);

            string s = conf;
            s = SetKey(s, "Jc", jc.ToString(CultureInfo.InvariantCulture));
            s = SetKey(s, "Jmin", jmin.ToString(CultureInfo.InvariantCulture));
            s = SetKey(s, "Jmax", jmax.ToString(CultureInfo.InvariantCulture));
            s = SetKey(s, "I3", "<r " + r.Next(4, 13) + ">");
            s = SetKey(s, "I5", "<r " + r.Next(4, 17) + ">");
            return s;
        }

        public static string Port(string conf, int port)
        {
            string tpl = null;
            string[] lines = conf.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.StartsWith("Endpoint", StringComparison.OrdinalIgnoreCase))
                {
                    int eq = trimmed.IndexOf('=');
                    if (eq > 0)
                    {
                        tpl = trimmed.Substring(eq + 1).Trim();
                        break;
                    }
                }
            }
            if (tpl == null) return conf;
            int colon = tpl.LastIndexOf(':');
            string host = tpl;
            if (colon > 0 && tpl.IndexOf(']') < colon) host = tpl.Substring(0, colon);
            return SetKey(conf, "Endpoint", host + ":" + port.ToString(CultureInfo.InvariantCulture));
        }
    }

    internal sealed class WebClientEx : WebClient
    {
        protected override WebRequest GetWebRequest(Uri address)
        {
            WebRequest r = base.GetWebRequest(address);
            HttpWebRequest h = r as HttpWebRequest;
            if (h != null) h.Timeout = 25000;
            return r;
        }

        public string UploadJson(string url, string body)
        {
            byte[] raw = Encoding.UTF8.GetBytes(body);
            byte[] res = UploadData(url, "POST", raw);
            return Encoding.UTF8.GetString(res);
        }

        public string GetText(string url)
        {
            byte[] res = DownloadData(url);
            return Encoding.UTF8.GetString(res);
        }
    }
}
