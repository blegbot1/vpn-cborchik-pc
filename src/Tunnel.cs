using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace Cborchik
{
    internal static class Tunnel
    {
        private static readonly int[] ExtraPorts = new int[] { 500, 443, 2408, 4500, 1701, 53, 8080 };

        public static int[] Ports(string conf)
        {
            List<int> list = new List<int>();
            // сначала последний рабочий порт этого профиля — так подключение к «быстрым»
            int good = Store.GetInt("last_port", 0);
            int basePort = PortOf(conf);
            if (good > 0 && good != basePort) list.Add(good);
            if (basePort > 0) list.Add(basePort);
            for (int i = 0; i < ExtraPorts.Length; i++)
            {
                int p = ExtraPorts[i];
                if (!list.Contains(p)) list.Add(p);
            }
            return list.ToArray();
        }

        public static int PortOf(string conf)
        {
            string[] lines = conf.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i].Trim();
                if (!ln.StartsWith("Endpoint", StringComparison.OrdinalIgnoreCase)) continue;
                int eq = ln.IndexOf('=');
                if (eq < 0) continue;
                string ep = ln.Substring(eq + 1).Trim();
                int colon = ep.LastIndexOf(':');
                if (colon < 0) continue;
                int p;
                if (int.TryParse(ep.Substring(colon + 1), out p)) return p;
            }
            return 0;
        }

        public static string Start(string confPath, out string error)
        {
            error = "";
            string text;
            try { text = File.ReadAllText(confPath); }
            catch (Exception ex) { error = "не прочитал конфиг: " + ex.Message; return null; }

            if (text.IndexOf("[Interface]", StringComparison.OrdinalIgnoreCase) < 0)
            {
                error = "в конфиге нет секции [Interface]";
                return null;
            }

            string name = Store.Sanitize(Path.GetFileNameWithoutExtension(confPath));
            if (name.Length == 0) name = "vpn";
            string tunPath = Path.Combine(Store.TunnelsDir(), name + ".conf");
            UTF8Encoding utf8 = new UTF8Encoding(false);

            // если такой сервис остался от прошлой попытки — установка упадёт
            // с "Tunnel already installed and running", поэтому снимаем заранее
            string pre;
            Engine.Uninstall(name, out pre);
            for (int i = 0; i < 10; i++)
            {
                if (!Engine.ServiceExists(name)) break;
                Thread.Sleep(300);
            }

            int[] ports = Ports(text);
            for (int attempt = 0; attempt < ports.Length; attempt++)
            {
                int port = ports[attempt];
                string conf = Warp.Obfuscate(Warp.Port(text, port));
                try { File.WriteAllText(tunPath, conf, utf8); }
                catch (Exception ex) { error = "не записал конфиг: " + ex.Message; return null; }

                string outText;
                int rc = Engine.Install(tunPath, out outText);
                if (rc != 0)
                {
                    Log.Write("порт " + port + ": install rc=" + rc + " " + OneLine(outText));
                    continue;
                }

                bool ok = false;
                for (int i = 0; i < 8; i++)
                {
                    Thread.Sleep(1000);
                    string raw;
                    if (Engine.HasHandshake(name, out raw))
                    {
                        ok = true;
                        break;
                    }
                    if (!Engine.ServiceExists(name))
                    {
                        Log.Write("порт " + port + ": сервис умер, " + OneLine(raw));
                        break;
                    }
                }

                if (ok)
                {
                    Store.Set("last_port", port.ToString());
                    Log.Write("туннель поднят: " + name + ", порт " + port);
                    return name;
                }

                string o2;
                Engine.Uninstall(name, out o2);
                Log.Write("порт " + port + ": handshake нет");
                Thread.Sleep(400);
            }

            error = "handshake не получен ни на одном порту";
            Log.Write("подключение не удалось, чищу сеть");
            Engine.ResetNetwork();
            return null;
        }

        public static string Adopt()
        {
            string[] names = Engine.ListTunnels();
            for (int i = 0; i < names.Length; i++)
            {
                if (Engine.RunState(names[i]) != "running") continue;
                string raw;
                if (Engine.HasHandshake(names[i], out raw))
                {
                    Log.Write("подобрал живой туннель: " + names[i]);
                    return names[i];
                }
            }
            return null;
        }

        public static void Stop(string tunnel)
        {
            if (string.IsNullOrEmpty(tunnel)) return;
            string o;
            Engine.Uninstall(tunnel, out o);
            for (int i = 0; i < 10; i++)
            {
                if (!Engine.ServiceExists(tunnel)) break;
                Thread.Sleep(300);
            }
            Log.Write("туннель снят: " + tunnel);
        }

        public static void StopAll()
        {
            try
            {
                string[] services = Directory.GetFiles(Store.TunnelsDir(), "*.conf");
                for (int i = 0; i < services.Length; i++)
                {
                    string name = Path.GetFileNameWithoutExtension(services[i]);
                    if (Engine.ServiceExists(name)) Stop(name);
                }
            }
            catch (Exception) { }
        }

        private static string OneLine(string s)
        {
            if (s == null) return "";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            if (s.Length > 200) s = s.Substring(0, 200);
            return s;
        }
    }
}
