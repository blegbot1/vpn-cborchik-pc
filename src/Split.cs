using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Cborchik
{
    /// <summary>
    /// Умный туннель: через VPN только то, что с российского IP обычно не открывается.
    /// </summary>
    internal static class Split
    {
        public static bool On()
        {
            return Store.Get("split_tunnel", "1") == "1";
        }

        public static bool Toggle()
        {
            bool next = !On();
            Store.Set("split_tunnel", next ? "1" : "0");
            return next;
        }

        private static readonly string[] Cidrs = new string[]
        {
            // WARP отдаёт DNS-ответы как 198.18.0.0/15 (виртуальные IP).
            // без этого префикса сайты резолвятся, но соединение уходит
            // мимо туннеля в никуда — YouTube/Instagram «висят» на 12 с.
            "198.18.0.0/15",
            "1.1.1.1/32", "1.0.0.1/32",
            "8.8.8.8/32", "8.8.4.4/32",
            "8.34.208.0/20", "8.35.192.0/20",
            "64.233.160.0/19", "66.102.0.0/20", "66.249.64.0/19",
            "72.14.192.0/18", "74.125.0.0/16",
            "108.177.0.0/17", "142.250.0.0/15",
            "172.217.0.0/16", "173.194.0.0/16",
            "209.85.128.0/17", "216.58.192.0/19",
            "216.239.32.0/19",
            "31.13.24.0/21", "31.13.64.0/18",
            "66.220.144.0/20", "69.63.176.0/20", "69.171.224.0/19",
            "157.240.0.0/16", "173.252.64.0/18",
            "179.60.192.0/22", "185.60.216.0/22", "204.15.20.0/22",
            "104.244.40.0/21", "192.133.76.0/22",
            "199.16.156.0/22", "199.59.148.0/22",
            "66.22.192.0/18", "35.207.0.0/16", "35.215.0.0/16",
            "162.159.128.0/18", "162.159.200.0/21",
            "104.18.32.0/20", "172.64.144.0/20",
            "20.97.188.0/24", "13.107.246.0/24",
            "52.223.192.0/18", "99.181.64.0/18", "185.42.204.0/22",
            "151.101.0.0/16", "199.232.0.0/16",
            "13.107.42.0/24", "108.174.0.0/16",
            "13.51.0.0/16", "76.223.92.0/24",
            "47.246.0.0/16", "110.76.21.0/24",
            "212.58.224.0/19",
            // GitHub (в РФ режут периодически), Spotify, Medium
            "140.82.112.0/20", "192.30.252.0/22", "185.199.108.0/22",
            "35.186.224.0/19", "78.46.48.0/20",
            "104.16.0.0/12", "172.64.0.0/13",
            // IPv6 тех же сервисов: иначе браузер уходит по AAAA мимо VPN
            "2001:4860::/32", "2a00:1450::/29", "2a03:2880::/32",
            "2606:4700::/32", "2a06:98c0::/29"
        };

        public static string Apply(string conf)
        {
            if (!On() || string.IsNullOrEmpty(conf)) return conf;
            // если endpoint попадёт в AllowedIPs, WireGuard начнёт гнать
            // собственный UDP внутрь себя — handshake есть, трафика нет.
            // резолвим имя ДО установки туннеля, пока системный DNS жив.
            List<string> eps = Endpoints(Warp.HostOf(conf));
            StringBuilder csv = new StringBuilder();
            for (int i = 0; i < Cidrs.Length; i++)
            {
                if (CoversAny(Cidrs[i], eps)) continue;
                if (csv.Length > 0) csv.Append(", ");
                csv.Append(Cidrs[i]);
            }
            return SetAllowed(conf, csv.ToString());
        }

        private static List<string> Endpoints(string host)
        {
            List<string> list = new List<string>();
            if (string.IsNullOrEmpty(host)) return list;
            IPAddress lit;
            if (IPAddress.TryParse(host, out lit)) { list.Add(host); return list; }
            try
            {
                IPAddress[] addrs = Dns.GetHostAddresses(host);
                for (int i = 0; i < addrs.Length; i++)
                {
                    string s = addrs[i].ToString();
                    if (!list.Contains(s)) list.Add(s);
                }
            }
            catch (Exception) { }
            return list;
        }

        private static bool CoversAny(string cidr, List<string> ips)
        {
            for (int i = 0; i < ips.Count; i++)
            {
                if (Covers(cidr, ips[i])) return true;
            }
            return false;
        }

        private static string SetAllowed(string conf, string val)
        {
            StringBuilder sb = new StringBuilder();
            bool done = false;
            string[] lines = conf.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                int eq = t.IndexOf('=');
                string k = eq > 0 ? t.Substring(0, eq).Trim() : "";
                if (string.Equals(k, "AllowedIPs", StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine("AllowedIPs = " + val);
                    done = true;
                }
                else sb.AppendLine(lines[i]);
            }
            if (!done) return conf;
            return sb.ToString();
        }

        private static bool Covers(string cidr, string ip)
        {
            if (string.IsNullOrEmpty(ip)) return false;
            int slash = cidr.IndexOf('/');
            if (slash < 0) return false;
            IPAddress net;
            IPAddress host;
            int prefix;
            if (!IPAddress.TryParse(cidr.Substring(0, slash), out net)) return false;
            if (!IPAddress.TryParse(ip, out host)) return false;
            if (net.AddressFamily != host.AddressFamily) return false;
            if (!int.TryParse(cidr.Substring(slash + 1), out prefix)) return false;
            byte[] n = net.GetAddressBytes();
            byte[] h = host.GetAddressBytes();
            int bits = n.Length * 8;
            if (prefix < 0) prefix = 0;
            if (prefix > bits) prefix = bits;
            int full = prefix / 8;
            for (int i = 0; i < full; i++)
            {
                if (n[i] != h[i]) return false;
            }
            int rest = prefix % 8;
            if (rest == 0) return true;
            int mask = 0xFF << (8 - rest) & 0xFF;
            return (n[full] & mask) == (h[full] & mask);
        }
    }
}
