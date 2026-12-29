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

    internal sealed class WarpOpts
    {
        public int Mtu;
        public int Port;
        public int Keepalive;
        public int Jc;
        public int Jmin;
        public int Jmax;
        public string Dns;
        public bool Mask;
        public bool Fresh;
        public bool RandomPort;
        public bool RandomDns;
        // расширенная маскировка: состав обманок, их число, разброс J, MTU-авто,
        // ротация anycast-IP и «агрессивный» режим
        public bool FakeQuic;
        public bool FakeTls;
        public bool FakeDns;
        // дополнительные протоколы-обманки: IKE/IPsec (порт 500 — родной для WARP),
        // STUN и DTLS (голос/видео WebRTC), NTP (UDP/123) — всё то, что провайдер
        // пропускает как «обычный» трафик и режет в последнюю очередь
        public bool FakeIke;
        public bool FakeStun;
        public bool FakeDtls;
        public bool FakeNtp;
        public int Decoys;
        public int Jitter;
        public bool MtuAuto;
        public bool RotateHost;
        public bool Aggressive;
        // антибан: перемешивать порядок обманок между коннектами (первой всегда
        // летит одна и та же — это и есть фингерпринт) и подставлять в TLS-обманку
        // правдоподобный SNI, чтобы рукопожатие не выглядело «пустым»
        public bool ShuffleDecoys;
        public bool RandomSni;
    }

    internal static class WarpHosts
    {
        /// <summary>Anycast-IP Cloudflare WARP: конфиг может указывать любой из них.</summary>
        public static readonly string[] Anycast = new string[]
        {
            "162.159.192.1", "162.159.192.2", "162.159.193.1", "162.159.195.1",
            "188.114.96.1", "188.114.97.1", "188.114.98.1", "188.114.99.1"
        };
    }

    internal static class Warp
    {
        private static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
        private static readonly BigInteger A24 = 121665;

        private static int Clamp(int v, int lo, int hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        /// <summary>настройки всей WARP/AmneziaWG-маскировки — всё из settings.ini, всё в UI</summary>
        public static WarpOpts Opts()
        {
            WarpOpts o = new WarpOpts();
            o.Mtu = Clamp(Store.GetInt("warp_mtu", 1280), 576, 1500);
            o.Port = Store.GetInt("warp_port", 500);
            if (o.Port != 0) o.Port = Clamp(o.Port, 1, 65535);
            o.Keepalive = Clamp(Store.GetInt("warp_ka", 25), 0, 3600);
            o.Jc = Clamp(Store.GetInt("warp_jc", 6), 1, 64);
            o.Jmin = Clamp(Store.GetInt("warp_jmin", 50), 1, 1200);
            o.Jmax = Clamp(Store.GetInt("warp_jmax", 400), o.Jmin + 10, 1500);
            o.Dns = Store.Get("warp_dns", "1.1.1.1, 1.0.0.1");
            o.Mask = Store.Get("warp_mask", "1") == "1";
            o.Fresh = Store.Get("warp_fresh", "1") == "1";
            o.RandomPort = Store.Get("warp_rport", "1") == "1";
            o.RandomDns = Store.Get("warp_rdns", "0") == "1";
            o.FakeQuic = Store.Get("warp_fq", "1") == "1";
            o.FakeTls = Store.Get("warp_ft", "1") == "1";
            o.FakeDns = Store.Get("warp_fd", "1") == "1";
            o.FakeIke = Store.Get("warp_fike", "1") == "1";
            o.FakeStun = Store.Get("warp_fstun", "1") == "1";
            o.FakeDtls = Store.Get("warp_fdtls", "0") == "1";
            o.FakeNtp = Store.Get("warp_fntp", "0") == "1";
            o.Decoys = Clamp(Store.GetInt("warp_decoys", 5), 2, 5);
            o.Jitter = Clamp(Store.GetInt("warp_jitter", 20), 0, 100);
            o.MtuAuto = Store.Get("warp_mtuauto", "0") == "1";
            o.RotateHost = Store.Get("warp_rhost", "1") == "1";
            o.Aggressive = Store.Get("warp_aggr", "0") == "1";
            o.ShuffleDecoys = Store.Get("warp_shuf", "1") == "1";
            o.RandomSni = Store.Get("warp_sni", "1") == "1";
            return o;
        }

        private static readonly RNGCryptoServiceProvider Rng = new RNGCryptoServiceProvider();
        private static readonly object RngGate = new object();

        /// <summary>равномерное случайное [min, maxExclusive) из CSPRNG</summary>
        public static int RN(int min, int maxExclusive)
        {
            if (maxExclusive <= min) return min;
            uint span = (uint)(maxExclusive - min);
            uint limit = uint.MaxValue - (uint.MaxValue % span);
            byte[] b = new byte[4];
            uint v;
            lock (RngGate)
            {
                do
                {
                    Rng.GetBytes(b);
                    v = BitConverter.ToUInt32(b, 0);
                }
                while (v >= limit);
            }
            return min + (int)(v % span);
        }

        private static string Hex(int bytes)
        {
            if (bytes <= 0) return "";
            byte[] b = new byte[bytes];
            lock (RngGate) Rng.GetBytes(b);
            const string digits = "0123456789abcdef";
            char[] c = new char[bytes * 2];
            for (int i = 0; i < bytes; i++)
            {
                byte x = b[i];
                c[i * 2] = digits[x >> 4];
                c[i * 2 + 1] = digits[x & 15];
            }
            return new string(c);
        }

        /// <summary>QUIC Initial-подобный пакет: DPI видит чужой протокол, сервер молча игнорирует</summary>
        private static string QuicLikeInitial()
        {
            int payload = RN(400, 1100);
            StringBuilder sb = new StringBuilder();
            sb.Append((0xC0 | RN(0, 16)).ToString("x2"));
            sb.Append("00000001");
            sb.Append("08").Append(Hex(8));
            sb.Append("00");
            sb.Append("00");
            sb.Append((0x4000 | (payload & 0x3FFF)).ToString("x4"));
            sb.Append(Hex(payload));
            return "<b 0x" + sb + ">";
        }

        /// <summary>правдоподобные SNI: TLS-обманка выглядит как рукопожатие к популярному
        /// сайту, а не как «безымянный» мусор — такой трафик режут в последнюю очередь</summary>
        private static readonly string[] SniPool = new string[]
        {
            "www.microsoft.com", "update.microsoft.com", "login.live.com",
            "login.microsoftonline.com", "outlook.office365.com",
            "www.google.com", "fonts.gstatic.com", "www.bing.com",
            "i.ytimg.com", "rr1---sn.googlevideo.com",
            "cdn.jsdelivr.net", "www.cloudflare.com", "cdn.cloudflare.net",
            "static.cloudflareinsights.com", "cdnjs.cloudflare.com",
            "www.apple.com", "ocsp.apple.com", "www.icloud.com", "updates.cdn-apple.com",
            "www.amazon.com", "telemetry.mozilla.org",
            "github.com", "api.github.com", "objects.githubusercontent.com",
            "www.netflix.com", "www.instagram.com", "static.xx.fbcdn.net",
            "graph.facebook.com", "www.whatsapp.com", "v.whatsapp.net",
            "www.dropbox.com", "www.linkedin.com", "www.wikipedia.org",
            "upload.wikimedia.org", "cdn.discordapp.com", "discord.com",
            "steamcommunity.com", "store.steampowered.com",
            "api.telegram.org", "t.me", "www.tiktok.com",
            "www.speedtest.net", "yastatic.net", "mc.yandex.ru",
            "www.ozon.ru", "cdn1.ozone.ru", "www.wildberries.ru"
        };

        private static readonly string[] CipherPool = new string[]
        {
            "1301", "1302", "1303", "c02b", "c02f", "c030", "cca8", "cca9", "009c", "002f"
        };

        /// <summary>TLS ClientHello: валидный record-заголовок. Если sni — внутри
        /// собирается настоящий ClientHello с расширением server_name и живым именем;
        /// случайные session id, набор шифров и padding-расширение меняют размер
        /// и байты каждого пакета; иначе — «шумовой» вариант.</summary>
        private static string TlsLikeHello(bool sni)
        {
            if (!sni)
            {
                int bodyNo = RN(180, 400);
                StringBuilder s0 = new StringBuilder();
                s0.Append("160301");
                s0.Append(((bodyNo + 4) & 0xFFFF).ToString("x4"));
                s0.Append("01");
                s0.Append((bodyNo & 0xFFFFFF).ToString("x6"));
                s0.Append(Hex(bodyNo));
                return "<b 0x" + s0 + ">";
            }

            byte[] name = System.Text.Encoding.ASCII.GetBytes(SniPool[RN(0, SniPool.Length)]);
            int nameLen = name.Length;
            int listLen = 1 + 2 + nameLen;              // name_type + name_len + имя
            int sniExtLen = 2 + listLen;                // server_name_list (с префиксом длины)
            int sniExtBlock = 4 + sniExtLen;            // extension: type(2) + len(2) + тело
            int nCiphers = RN(1, 5);
            int cipherBytes = 2 + nCiphers * 2;         // длина списка(2) + наборы
            int sidLen = RN(0, 2) == 0 ? 0 : 32;
            int padLen = RN(0, 2) == 0 ? 0 : RN(0, 260);
            int padBlock = padLen > 0 ? 4 + padLen : 0; // padding ext: type(2)+len(2)+нули
            int extBlock = sniExtBlock + padBlock;
            // версия(2)+random(32)+sid_len(1)+sid+ciphers+comp(2)+ext_len(2)+exts
            int hsLen = 2 + 32 + 1 + sidLen + cipherBytes + 2 + 2 + extBlock;
            int recLen = hsLen + 4;

            StringBuilder sb = new StringBuilder(hsLen * 2 + 64);
            sb.Append("160301");
            sb.Append((recLen & 0xFFFF).ToString("x4"));
            sb.Append("01");
            sb.Append((hsLen & 0xFFFFFF).ToString("x6"));
            sb.Append("0303");                                  // версия клиента
            sb.Append(Hex(32));                                 // client random
            sb.Append(sidLen.ToString("x2"));
            if (sidLen > 0) sb.Append(Hex(sidLen));             // session id
            sb.Append((nCiphers * 2).ToString("x4"));
            for (int i = 0; i < nCiphers; i++) sb.Append(CipherPool[RN(0, CipherPool.Length)]);
            sb.Append("0100");                                  // compression: null
            sb.Append((extBlock & 0xFFFF).ToString("x4"));      // общая длина расширений
            sb.Append("0000");                                  // расширение server_name
            sb.Append((sniExtLen & 0xFFFF).ToString("x4"));
            sb.Append((listLen & 0xFFFF).ToString("x4"));       // server_name_list
            sb.Append("00");                                    // name_type: host_name
            sb.Append((nameLen & 0xFFFF).ToString("x4"));
            for (int i = 0; i < name.Length; i++) sb.Append(name[i].ToString("x2"));
            if (padLen > 0)
            {
                sb.Append("0015");                              // padding extension
                sb.Append((padLen & 0xFFFF).ToString("x4"));
                sb.Append('0', padLen * 2);
            }
            return "<b 0x" + sb + ">";
        }

        private static string DnsLabel(int len)
        {
            const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
            StringBuilder sb = new StringBuilder(len);
            sb.Append((char)('a' + RN(0, 26)));
            for (int i = 1; i < len; i++) sb.Append(alphabet[RN(0, alphabet.Length)]);
            return sb.ToString();
        }

        private static string AsciiHex(string s)
        {
            StringBuilder sb = new StringBuilder(s.Length * 2);
            for (int i = 0; i < s.Length; i++) sb.Append(((int)s[i]).ToString("x2"));
            return sb.ToString();
        }

        /// <summary>DNS-запрос: обычный (RD=1) или mDNS-подобный, имя из валидных LDH-символов</summary>
        private static string DnsLikeQuery()
        {
            bool mdns = RN(0, 2) == 0;
            string label = DnsLabel(RN(5, 14));
            StringBuilder sb = new StringBuilder();
            sb.Append(Hex(2));
            sb.Append(mdns ? "0000" : "0100");
            sb.Append("0001000000000000");
            sb.Append(label.Length.ToString("x2"));
            sb.Append(AsciiHex(label));
            if (mdns)
            {
                sb.Append("05");
                sb.Append(AsciiHex("local"));
            }
            sb.Append("00");
            sb.Append("0000010001");
            return "<b 0x" + sb + ">";
        }

        /// <summary>IKEv2 SA_INIT (UDP/500) — родной протокол порта WARP:
        /// DPI видит начало IPsec-сессии, а не «неизвестный UDP-мусор».</summary>
        private static string IkeLikeInit()
        {
            int body = RN(120, 500);
            StringBuilder sb = new StringBuilder();
            sb.Append(Hex(8));                     // initiator SPI
            sb.Append("0000000000000000");         // responder SPI (0)
            sb.Append("21");                       // next payload: SA
            sb.Append("20");                       // version: IKEv2
            sb.Append("22");                       // exchange: IKE_SA_INIT
            sb.Append("08");                       // flags
            sb.Append("00000000");                 // message id
            sb.Append((28 + body).ToString("x8")); // общая длина
            sb.Append(Hex(body));
            return "<b 0x" + sb + ">";
        }

        /// <summary>STUN Binding Request — трафик голосовых/видеозвонков (WebRTC)</summary>
        private static string StunLikeBind()
        {
            int attrLen = 4 * RN(2, 14);
            StringBuilder sb = new StringBuilder();
            sb.Append("0001");                     // binding request
            sb.Append((attrLen & 0xFFFF).ToString("x4"));
            sb.Append("2112a442");                 // magic cookie
            sb.Append(Hex(12));                    // transaction id
            sb.Append(Hex(attrLen));               // атрибуты-шум (кратно 4)
            return "<b 0x" + sb + ">";
        }

        /// <summary>DTLS ClientHello — медиапоток WebRTC/SRTP</summary>
        private static string DtlsLikeHello()
        {
            int body = RN(180, 480);
            StringBuilder sb = new StringBuilder();
            sb.Append("16");                       // content type: handshake
            sb.Append("fefd");                     // DTLS 1.2
            sb.Append("0000");                     // epoch
            sb.Append("000000000000");             // sequence number
            sb.Append(((body + 12) & 0xFFFF).ToString("x4"));
            sb.Append("01");                       // client_hello
            sb.Append((body & 0xFFFFFF).ToString("x6"));
            sb.Append("0000");                     // message_seq
            sb.Append("000000");                   // fragment_offset
            sb.Append((body & 0xFFFFFF).ToString("x6"));
            sb.Append(Hex(body));
            return "<b 0x" + sb + ">";
        }

        /// <summary>NTP-запрос (UDP/123): 48 байт, первый 0x23 (VN=4, Mode=3 client),
        /// нули + случайная метка времени — такой трафик режут в последнюю очередь</summary>
        private static string NtpLikeQuery()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(RN(0, 2) == 0 ? "23" : "1b"); // NTPv4/NTPv3 client
            for (int i = 1; i < 40; i++) sb.Append("00");
            sb.Append(Hex(8));                     // transmit timestamp
            return "<b 0x" + sb + ">";
        }

        /// <summary>случайная шумовая обманка цепочкой тегов amneziawg v3
        /// (b — байты, r — случайные байты, rc — буквы, rd — цифры, t — время)</summary>
        private static string NoiseDecoy()
        {
            switch (RN(0, 6))
            {
                case 0: return "<r " + RN(12, 72).ToString(CultureInfo.InvariantCulture) + ">";
                case 1: return "<b 0x" + Hex(RN(14, 48)) + "><r " + RN(4, 24).ToString(CultureInfo.InvariantCulture) + ">";
                case 2: return "<rc " + RN(10, 36).ToString(CultureInfo.InvariantCulture) + "><rd " + RN(4, 12).ToString(CultureInfo.InvariantCulture) + ">";
                case 3: return "<rd " + RN(8, 28).ToString(CultureInfo.InvariantCulture) + "><t><r " + RN(4, 20).ToString(CultureInfo.InvariantCulture) + ">";
                case 4: return "<t><b 0x" + Hex(RN(10, 40)) + ">";
                default: return "<rc " + RN(8, 24).ToString(CultureInfo.InvariantCulture) + "><b 0x" + Hex(RN(8, 32)) + "><t>";
            }
        }

        public static string ApplyMask(string conf)
        {
            WarpOpts o = Opts();
            if (!o.Mask) return StripMask(conf);
            return MaskConf(conf, o, o.Fresh);
        }

        /// <summary>снять AmneziaWG-ключи, оставив чистый WireGuard для DPI-мазохистов</summary>
        public static string StripMask(string conf)
        {
            StringBuilder sb = new StringBuilder();
            string[] lines = conf.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                if (IsMaskKey(t)) continue;
                sb.AppendLine(lines[i]);
            }
            return sb.ToString();
        }

        private static bool IsMaskKey(string line)
        {
            int eq = line.IndexOf('=');
            if (eq < 0) return false;
            string k = line.Substring(0, eq).Trim().ToUpperInvariant();
            if (k == "JC" || k == "JMIN" || k == "JMAX") return true;
            if (k.Length != 2) return false;
            char c = k[0];
            char n = k[1];
            if (n < '1' || n > '5') return false;
            return c == 'S' || c == 'H' || c == 'I';
        }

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
            return Register(1, 6000);
        }

        public static WarpAccount Register(int attempts, int timeoutMs)
        {
            if (attempts < 1) attempts = 1;
            if (timeoutMs < 2000) timeoutMs = 2000;
            // api.cloudflareclient.com режется по SNI: после недавней неудачи
            // не ждём таймаут каждый раз — сразу уходим на встроенный ключ
            long failTs;
            long.TryParse(Store.Get("warp_reg_fail_ts", "0"), out failTs);
            long nowSec = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            if (failTs > 0 && nowSec - failTs >= 0 && nowSec - failTs < 300)
                throw new Exception("api.cloudflareclient.com недавно не отвечал");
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

            string resp = null;
            Exception last = null;
            // регистрация у cloudflare периодически отваливается по таймауту
            // (в логе: «Время ожидания операции истекло»), поэтому 3 попытки
            // с коротким лимитом вместо одной на 25 секунд
            for (int attempt = 0; attempt < attempts && string.IsNullOrEmpty(resp); attempt++)
            {
                try
                {
                    using (WebClientEx wc = new WebClientEx())
                    {
                        wc.TimeoutMs = timeoutMs;
                        wc.Headers["User-Agent"] = "okhttp/3.12.1";
                        wc.Headers["CF-Client-Version"] = "a-6.30-3596";
                        wc.Headers["Content-Type"] = "application/json";
                        wc.Headers["Accept"] = "application/json";
                        resp = wc.UploadJson("https://api.cloudflareclient.com/v0a2158/reg", body);
                    }
                }
                catch (Exception ex)
                {
                    last = ex;
                    resp = null;
                    Log.Write("warp: регистрация " + (attempt + 1) + "/" + attempts + " не удалась: " + ex.Message);
                    if (attempt < attempts - 1) System.Threading.Thread.Sleep(400 + RN(0, 900));
                }
            }
            if (string.IsNullOrEmpty(resp))
            {
                Store.Set("warp_reg_fail_ts", nowSec.ToString());
                throw new Exception(last != null ? last.Message : "пустой ответ cloudflare");
            }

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

            // адрес пира из ответа надёжнее hostname: DNS в РФ отдаёт мусор,
            // а чужой VPN-клиент может подсунуть fake-IP вместо реального IP.
            string epv4 = JStr(ep, "v4");
            if (epv4.Length > 0)
            {
                int colon = epv4.LastIndexOf(':');
                a.Endpoint = colon > 0 ? epv4.Substring(0, colon) : epv4;
            }

            if (a.PublicKey.Length == 0) throw new Exception("в ответе нет публичного ключа пира");
            if (a.V4.Length == 0) throw new Exception("в ответе нет адреса");
            Store.Set("warp_reg_fail_ts", "0");
            return a;
        }

        /// <summary>аккаунт из встроенного default_warp.conf: cloudflare api
        /// заблокирован (DPI/SNI) — страны всё равно собираются на seed-ключе,
        /// человеку не нужно ждать сеть и нажимать кнопки.</summary>
        public static WarpAccount FromTemplate()
        {
            string tpl = Store.DefaultConfText();
            if (tpl == null) throw new Exception("нет встроенного шаблона конфига");
            WarpAccount a = new WarpAccount();
            string addr = "";
            string[] lines = tpl.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                int eq = t.IndexOf('=');
                if (eq <= 0) continue;
                string k = t.Substring(0, eq).Trim();
                string v = t.Substring(eq + 1).Trim();
                if (k.Equals("PrivateKey", StringComparison.OrdinalIgnoreCase)) a.PrivateKey = v;
                else if (k.Equals("PublicKey", StringComparison.OrdinalIgnoreCase)) a.PublicKey = v;
                else if (k.Equals("Address", StringComparison.OrdinalIgnoreCase)) addr = v;
            }
            string[] parts = addr.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim();
                int slash = p.IndexOf('/');
                if (slash > 0) p = p.Substring(0, slash);
                if (p.Length == 0) continue;
                if (p.IndexOf(':') >= 0) a.V6 = p;
                else if (a.V4 == null) a.V4 = p;
            }
            if (string.IsNullOrEmpty(a.PrivateKey) || string.IsNullOrEmpty(a.PublicKey) ||
                string.IsNullOrEmpty(a.V4))
                throw new Exception("во встроенном конфиге нет ключей");
            return a;
        }

        public static string BuildConf(WarpAccount a)
        {
            string tpl = Store.DefaultConfText();
            if (tpl == null) throw new Exception("нет встроенного шаблона конфига");
            WarpOpts o = Opts();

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

            string conf = sb.ToString();
            int mtu = o.Mtu;
            if (o.MtuAuto)
            {
                int[] pool = new int[] { 1280, 1360, 1420 };
                mtu = pool[RN(0, pool.Length)];
            }
            conf = SetKey(conf, "MTU", mtu.ToString(CultureInfo.InvariantCulture));
            conf = SetKey(conf, "DNS", PickDns(o));
            conf = SetKey(conf, "PersistentKeepalive", o.Keepalive.ToString(CultureInfo.InvariantCulture));
            if (o.Port > 0) conf = Port(conf, o.Port);
            return ApplyMask(conf);
        }

        public static string PickDns(WarpOpts o)
        {
            if (!o.RandomDns) return o.Dns;
            string[] pool = new string[]
            {
                "1.1.1.1, 1.0.0.1",
                "1.1.1.1, 1.0.0.1, 2606:4700:4700::1111",
                "9.9.9.9, 149.112.112.112",
                "8.8.8.8, 8.8.4.4",
                "94.140.14.14, 94.140.15.15"
            };
            return pool[RN(0, pool.Length)];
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

        /// <summary>свежая маскировка на каждый коннект: фиксированные байты = готовый фингерпринт для DPI</summary>
        public static string Obfuscate(string conf)
        {
            return ApplyMask(conf);
        }

        private static string MaskConf(string conf, WarpOpts o, bool fresh)
        {
            if (!fresh && HasMask(conf)) return conf;

            int jc = Clamp(o.Jc + RN(-1, 3), 1, 64);
            int jmin = Clamp(Spread(o.Jmin, o.Jitter, 1, 1200), 1, 1200);
            int jmax = Clamp(Spread(o.Jmax, o.Jitter, jmin + 10, 1500), jmin + 10, 1500);
            if (o.Aggressive) jc = Clamp(jc + RN(4, 12), 1, 64);

            List<string> mask = new List<string>();
            mask.Add("S1 = 0");
            mask.Add("S2 = 0");
            mask.Add("S3 = 0");
            mask.Add("S4 = 0");
            mask.Add("H1 = 1");
            mask.Add("H2 = 2");
            mask.Add("H3 = 3");
            mask.Add("H4 = 4");
            mask.Add("Jc = " + jc.ToString(CultureInfo.InvariantCulture));
            mask.Add("Jmin = " + jmin.ToString(CultureInfo.InvariantCulture));
            mask.Add("Jmax = " + jmax.ToString(CultureInfo.InvariantCulture));

            // состав обманок: под чужой протокол + чистый шум; число задаёт пользователь.
            // Ключи I1..In должны идти подряд — поэтому нумеруем по порядку.
            // amneziawg-go (send.go) шлёт ipackets[0..4] (I1..I5) ПЕРЕД Jc и самим
            // handshake, поэтому I1 — первая датаграмма после паузы. Если I1 шум
            // (<r>/<rc>/<rd>/<t>), первый байт случаен и с шансом 4/256 начинает-
            // ся с типа WireGuard 0x01..0x04 — готовая сигнатура для DPI. Поэтому
            // I1 — всегда протокольная обманка (QUIC/TLS/IKE/STUN/DTLS/DNS/NTP),
            // а I2..In уже мешаются из остатка протокольных + шума.
            List<string> proto = new List<string>();
            if (o.FakeQuic) proto.Add(QuicLikeInitial());
            if (o.FakeTls) proto.Add(TlsLikeHello(o.RandomSni));
            if (o.FakeIke) proto.Add(IkeLikeInit());
            if (o.FakeStun) proto.Add(StunLikeBind());
            if (o.FakeDtls) proto.Add(DtlsLikeHello());
            if (o.FakeDns) proto.Add(DnsLikeQuery());
            if (o.FakeNtp) proto.Add(NtpLikeQuery());
            List<string> noise = new List<string>();
            // шумовые обманки всегда в пуле: набор и порядок I1..I5 меняются
            // каждый коннект, а не повторяют один и тот же список протоколов
            for (int i = 0; i < 5; i++) noise.Add(NoiseDecoy());
            List<string> decoys = new List<string>();
            if (proto.Count > 0)
            {
                int p = RN(0, proto.Count);
                decoys.Add(proto[p]);
                proto.RemoveAt(p);
            }
            decoys.AddRange(proto);
            decoys.AddRange(noise);
            // антибан: порядок I2..In мешаем, иначе первая всегда одна и та же
            // последовательность протоколов — устойчивый фингерпринт для DPI
            if (o.ShuffleDecoys)
            {
                for (int i = decoys.Count - 1; i > 1; i--)
                {
                    int j = RN(1, i + 1);
                    string tmp = decoys[i];
                    decoys[i] = decoys[j];
                    decoys[j] = tmp;
                }
            }
            int max = decoys.Count < 5 ? decoys.Count : 5;   // AmneziaWG знает ровно I1..I5
            int n = o.Decoys + RN(-1, 2);
            if (o.Aggressive && RN(0, 2) == 0) n++;
            n = Clamp(n, 2, max);
            for (int i = 0; i < n; i++) mask.Add("I" + (i + 1) + " = " + decoys[i]);

            StringBuilder sb = new StringBuilder(conf.Length + 4096);
            string[] lines = conf.Replace("\r", "").Split('\n');
            bool injected = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i];
                string t = ln.Trim();
                if (IsMaskKey(t)) continue;
                if (IsKeepaliveKey(t)) { sb.AppendLine(JitterKeepalive(t)); continue; }
                sb.AppendLine(ln);
                if (!injected && t.StartsWith("[Interface]", StringComparison.OrdinalIgnoreCase))
                {
                    for (int k = 0; k < mask.Count; k++) sb.AppendLine(mask[k]);
                    injected = true;
                }
            }
            if (!injected)
            {
                sb.Insert(0, "[Interface]\n");
                for (int k = 0; k < mask.Count; k++) sb.Insert("[Interface]\n".Length, mask[k] + "\n");
            }
            return sb.ToString();
        }

        private static bool IsKeepaliveKey(string trimmed)
        {
            int eq = trimmed.IndexOf('=');
            if (eq <= 0) return false;
            return trimmed.Substring(0, eq).Trim().Equals("PersistentKeepalive", StringComparison.OrdinalIgnoreCase);
        }

        private static string JitterKeepalive(string trimmed)
        {
            int eq = trimmed.IndexOf('=');
            int val;
            if (eq > 0 && int.TryParse(trimmed.Substring(eq + 1).Trim(), out val) && val > 0)
                return "PersistentKeepalive = " + Clamp(val + RN(-5, 6), 10, 3600).ToString(CultureInfo.InvariantCulture);
            return trimmed;
        }

        /// <summary>base ± base*pct/100, зажатое в [lo, hi]</summary>
        private static int Spread(int baseVal, int pct, int lo, int hi)
        {
            int span = baseVal * pct / 100;
            int v = span <= 0 ? baseVal : baseVal - span + RN(0, span * 2 + 1);
            return Clamp(v, lo, hi);
        }

        private static bool HasMask(string conf)
        {
            string[] lines = conf.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                if (t.StartsWith("Jc", StringComparison.OrdinalIgnoreCase) && t.IndexOf('=') > 0) return true;
            }
            return false;
        }

        public static string Port(string conf, int port)
        {
            return Endpoint(conf, HostOf(conf), port);
        }

        /// <summary>Ставит Endpoint = host:port (host=null — оставить как есть).</summary>
        public static string Endpoint(string conf, string host, int port)
        {
            string h = string.IsNullOrEmpty(host) ? HostOf(conf) : host;
            if (string.IsNullOrEmpty(h)) return conf;
            // IPv6-литерал в WireGuard-конфиге обязан быть в скобках: [::1]:2408
            string hp = h.IndexOf(':') >= 0 && !(h.StartsWith("[") && h.EndsWith("]"))
                ? "[" + h + "]:" + port.ToString(CultureInfo.InvariantCulture)
                : h + ":" + port.ToString(CultureInfo.InvariantCulture);
            return SetKey(conf, "Endpoint", hp);
        }

        /// <summary>Endpoint строкой как в конфиге: "162.159.192.1:2408".</summary>
        public static string EndpointOf(string conf)
        {
            string[] lines = conf.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                if (!t.StartsWith("Endpoint", StringComparison.OrdinalIgnoreCase)) continue;
                int eq = t.IndexOf('=');
                if (eq < 0) continue;
                return t.Substring(eq + 1).Trim();
            }
            return "";
        }

        /// <summary>Хост из Endpoint: "1.2.3.4:2408" -> "1.2.3.4", "[::1]:500" -> "::1".</summary>
        public static string HostOf(string conf)
        {
            string[] lines = conf.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                if (!trimmed.StartsWith("Endpoint", StringComparison.OrdinalIgnoreCase)) continue;
                int eq = trimmed.IndexOf('=');
                if (eq < 0) continue;
                string v = trimmed.Substring(eq + 1).Trim();
                if (v.StartsWith("["))
                {
                    int end = v.IndexOf(']');
                    if (end > 0) return v.Substring(1, end - 1);
                }
                int colon = v.LastIndexOf(':');
                return colon > 0 ? v.Substring(0, colon) : v;
            }
            return "";
        }

        /// <summary>Настоящий Cloudflare-эндпоинт (а не чужой WG-сервер-релей).</summary>
        public static bool IsCloudflare(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string h = host.ToLowerInvariant();
            if (h.Contains("cloudflareclient.com")) return true;
            return h.StartsWith("162.159.") || h.StartsWith("188.114.");
        }

        /// <summary>
        /// Кандидаты хостов для перебора. Не Cloudflare — только исходный хост
        /// (чужой сервер слушает свой адрес, подмена сломает туннель). Cloudflare
        /// при включённой ротации — исходный + пул anycast-IP, чтобы пережить
        /// блокировку конкретного адреса.
        /// </summary>
        public static string[] Hosts(string conf)
        {
            string cur = HostOf(conf);
            List<string> list = new List<string>();
            if (!string.IsNullOrEmpty(cur)) list.Add(cur);
            if (Opts().RotateHost && IsCloudflare(cur))
            {
                List<string> rest = new List<string>();
                for (int i = 0; i < WarpHosts.Anycast.Length; i++)
                {
                    if (!list.Contains(WarpHosts.Anycast[i]) && !rest.Contains(WarpHosts.Anycast[i]))
                        rest.Add(WarpHosts.Anycast[i]);
                }
                // порядок anycast-хостов перемешиваем на каждый коннект: фиксированная
                // последовательность перебора сама по себе фингерпринт
                for (int i = rest.Count - 1; i > 0; i--)
                {
                    int j = RN(0, i + 1);
                    string tmp = rest[i];
                    rest[i] = rest[j];
                    rest[j] = tmp;
                }
                list.AddRange(rest);
            }
            return list.ToArray();
        }
    }

    internal sealed class WebClientEx : WebClient
    {
        public int TimeoutMs = 25000;
        /// <summary>предел ответа API (Cloudflare/GitHub): без него подменённый
        /// сервер/прокси может отдать гигабайты и свалить процесс по OOM.</summary>
        public int MaxResponseBytes = 4 * 1024 * 1024;
        /// <summary>false — редиректы запрещены (API GitHub редиректов не отдаёт).</summary>
        public bool AllowRedirects = true;
        /// <summary>проверка каждого прыжка редиректа: (from, to) -&gt; можно ли идти.
        /// null — стандартное поведение WebRequest.</summary>
        public Func<Uri, Uri, bool> AllowedRedirect;
        private const int MaxRedirects = 5;

        protected override WebRequest GetWebRequest(Uri address)
        {
            WebRequest r = base.GetWebRequest(address);
            HttpWebRequest h = r as HttpWebRequest;
            if (h != null)
            {
                h.Timeout = TimeoutMs;
                h.ReadWriteTimeout = TimeoutMs;
                if (!AllowRedirects || AllowedRedirect != null) h.AllowAutoRedirect = false;
            }
            return r;
        }

        /// <summary>POST с ручной проверкой редиректов: на 30x смотрим Location
        /// и уходим только на https-хост из белого списка (AllowedRedirect).</summary>
        public string UploadJson(string url, string body)
        {
            byte[] raw = Encoding.UTF8.GetBytes(body);
            Uri cur = new Uri(url);
            for (int hop = 0; ; hop++)
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(cur);
                req.Method = "POST";
                req.Timeout = TimeoutMs;
                req.ReadWriteTimeout = TimeoutMs;
                req.ContentLength = raw.Length;
                req.AllowAutoRedirect = false;
                CopyHeaders(req);
                using (Stream s = req.GetRequestStream()) s.Write(raw, 0, raw.Length);
                HttpWebResponse resp;
                try { resp = (HttpWebResponse)req.GetResponse(); }
                catch (WebException we)
                {
                    HttpWebResponse er = we.Response as HttpWebResponse;
                    if (er == null || (int)er.StatusCode < 300 || (int)er.StatusCode >= 400 || AllowedRedirect == null) throw;
                    string loc = er.Headers["Location"];
                    er.Close();
                    if (hop >= MaxRedirects) throw new WebException("слишком много редиректов");
                    if (string.IsNullOrEmpty(loc)) throw new WebException("редирект без Location");
                    Uri next;
                    if (!Uri.TryCreate(cur, loc, out next)) throw new WebException("кривой Location");
                    if (!AllowedRedirect(cur, next)) throw new WebException("редирект на недопустимый адрес: " + next.Host);
                    if (next.Scheme != Uri.UriSchemeHttps) throw new WebException("редирект не на https");
                    cur = next;
                    continue;
                }
                using (resp)
                using (Stream rs = resp.GetResponseStream())
                {
                    return Encoding.UTF8.GetString(ReadLimited(rs));
                }
            }
        }

        public string GetText(string url)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = TimeoutMs;
            req.ReadWriteTimeout = TimeoutMs;
            req.AllowAutoRedirect = false;
            CopyHeaders(req);
            using (HttpWebResponse resp = FollowGet(req))
            using (Stream rs = resp.GetResponseStream())
            {
                return Encoding.UTF8.GetString(ReadLimited(rs));
            }
        }

        /// <summary>скачать файл потоково с лимитом размера (DownloadFile лимита не имеет).</summary>
        public void DownloadToFile(string url, string path, long maxBytes)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = TimeoutMs;
            req.ReadWriteTimeout = TimeoutMs;
            req.AllowAutoRedirect = false;
            CopyHeaders(req);
            using (HttpWebResponse resp = FollowGet(req))
            using (Stream rs = resp.GetResponseStream())
            using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                if (resp.ContentLength > maxBytes)
                    throw new WebException("файл больше допустимого размера: " + resp.ContentLength);
                byte[] buf = new byte[64 * 1024];
                long total = 0;
                int n;
                while ((n = rs.Read(buf, 0, buf.Length)) > 0)
                {
                    total += n;
                    if (total > maxBytes) throw new WebException("файл больше допустимого размера");
                    fs.Write(buf, 0, n);
                }
            }
        }

        /// <summary>GET с ручными редиректами: каждый прыжок проверяется
        /// AllowedRedirect (схема/хост) или запрещается при AllowRedirects=false.</summary>
        private HttpWebResponse FollowGet(HttpWebRequest req)
        {
            Uri cur = req.RequestUri;
            for (int hop = 0; ; hop++)
            {
                HttpWebResponse resp;
                bool gotResp = false;
                try
                {
                    resp = (HttpWebResponse)req.GetResponse();
                    gotResp = true;
                }
                catch (WebException we)
                {
                    HttpWebResponse er = we.Response as HttpWebResponse;
                    if (er == null) throw;
                    resp = er;
                }
                if (resp == null) throw new WebException("пустой ответ");
                int sc = (int)resp.StatusCode;
                bool redir = sc >= 300 && sc < 400;
                if (!redir) return resp;
                if (!AllowRedirects && AllowedRedirect == null)
                {
                    resp.Close();
                    throw new WebException("редирект запрещён: " + sc);
                }
                string l = resp.Headers["Location"];
                resp.Close();
                if (hop >= MaxRedirects) throw new WebException("слишком много редиректов");
                if (l == null || l.Length == 0) throw new WebException("редирект без Location");
                Uri nx;
                if (!Uri.TryCreate(cur, l, out nx)) throw new WebException("кривой Location");
                if (AllowedRedirect != null && !AllowedRedirect(cur, nx))
                    throw new WebException("редирект на недопустимый адрес: " + nx.Host);
                if (nx.Scheme != Uri.UriSchemeHttps) throw new WebException("редирект не на https");
                cur = nx;
                req = (HttpWebRequest)WebRequest.Create(cur);
                req.Method = "GET";
                req.Timeout = TimeoutMs;
                req.ReadWriteTimeout = TimeoutMs;
                req.AllowAutoRedirect = false;
                CopyHeaders(req);
            }
        }

        private void CopyHeaders(HttpWebRequest req)
        {
            foreach (string k in Headers.AllKeys)
            {
                if (string.IsNullOrEmpty(k)) continue;
                string v = Headers[k];
                if (k.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) req.ContentType = v;
                else if (k.Equals("Accept", StringComparison.OrdinalIgnoreCase)) req.Accept = v;
                else if (k.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)) req.UserAgent = v;
                else req.Headers[k] = v;
            }
        }

        private byte[] ReadLimited(Stream s)
        {
            using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
            {
                byte[] buf = new byte[8192];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    if (ms.Length + n > MaxResponseBytes)
                        throw new WebException("ответ сервера больше " + (MaxResponseBytes / 1024) + " КБ");
                    ms.Write(buf, 0, n);
                }
                return ms.ToArray();
            }
        }
    }
}
