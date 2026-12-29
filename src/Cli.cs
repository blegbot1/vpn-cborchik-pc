using System;
using System.IO;
using System.Text;
using System.Threading;

namespace Cborchik
{
    internal static class Cli
    {
        private static string OutFile(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "/out" && i + 1 < args.Length) return args[i + 1];
            }
            return Path.Combine(Path.GetTempPath(), "cborchik-cli.txt");
        }

        public static void Run(string[] args)
        {
            string outFile = OutFile(args);
            StringBuilder sb = new StringBuilder();
            try
            {
                string cmd = args[0];
                if (cmd == "/connect")
                {
                    string sel = args.Length > 1 && !args[1].StartsWith("/") ? args[1] : null;
                    string conf = sel == null ? PickConf() : FindConf(sel);
                    if (conf == null) sb.AppendLine("нет такого конфига: " + (sel == null ? "(пусто)" : sel));
                    else
                    {
                        sb.AppendLine("коннект: " + conf);
                        string err;
                        string tun = Tunnel.Start(conf, out err);
                        if (tun == null) sb.AppendLine("ПРОВАЛ: " + err);
                        else
                        {
                            Engine.FlushDns();
                            Thread.Sleep(2000);
                            NetStats st = Engine.ReadStats(tun);
                            string raw;
                            bool hs = Engine.HasHandshake(tun, out raw);
                            int ping = Engine.PingTcp("1.1.1.1", 443, 3000);
                            sb.AppendLine("OK туннель=" + tun + " handshake=" + hs + " up=" + st.Up + " rx=" + st.Rx + " tx=" + st.Tx + " ping=" + ping);
                            sb.AppendLine(raw);
                        }
                    }
                }
                else if (cmd == "/disconnect")
                {
                    Tunnel.StopAll();
                    sb.AppendLine("OK отключено");
                }
                else if (cmd == "/status")
                {
                    string[] confs = Store.Configs();
                    sb.AppendLine("конфигов: " + confs.Length);
                    for (int i = 0; i < confs.Length; i++)
                    {
                        string name = Path.GetFileNameWithoutExtension(confs[i]);
                        sb.AppendLine("  " + name + " service=" + Engine.RunState(name));
                    }
                    sb.AppendLine("ping=" + Engine.PingTcp("1.1.1.1", 443, 3000));
                }
                else if (cmd == "/log")
                {
                    sb.AppendLine(Log.Tail(80));
                }
                else if (cmd == "/warp")
                {
                    WarpAccount a;
                    try { a = Warp.Register(1, 5000); }
                    catch (Exception)
                    {
                        // API режется по SNI — берём встроенный ключ, а не падаем
                        a = Warp.FromTemplate();
                    }
                    string conf = Warp.BuildConf(a);
                    string path = Store.AddFromText("warp-" + DateTime.Now.ToString("HHmmss"), conf);
                    sb.AppendLine("OK " + path);
                }
                else
                {
                    sb.AppendLine("команды: /connect [имя] /disconnect /status /log /warp /selftest");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("ОШИБКА: " + ex);
            }
            try { File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(false)); }
            catch (Exception) { }
        }

        private static string PickConf()
        {
            string[] confs = Store.Configs();
            if (confs.Length == 0) return null;
            string last = Store.Get("config", "");
            for (int i = 0; i < confs.Length; i++)
            {
                if (string.Equals(Path.GetFileNameWithoutExtension(confs[i]), last, StringComparison.OrdinalIgnoreCase)) return confs[i];
            }
            return confs[0];
        }

        private static string FindConf(string name)
        {
            string[] confs = Store.Configs();
            for (int i = 0; i < confs.Length; i++)
            {
                if (string.Equals(Path.GetFileNameWithoutExtension(confs[i]), name, StringComparison.OrdinalIgnoreCase)) return confs[i];
            }
            return null;
        }
    }
}
