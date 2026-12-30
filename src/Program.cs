using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;

namespace Cborchik
{
    internal static class Program
    {
        public static string Version()
        {
            return "1.25";
        }

        [STAThread]
        private static void Main(string[] args)
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch (Exception) { }
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch (Exception) { }
            Store.Load();

            if (args.Length > 0 && args[0] == "/selftest")
            {
                string outFile = args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "cborchik-selftest.txt");
                StringWriter sw = new StringWriter();
                TextWriter old = Console.Out;
                Console.SetOut(sw);
                try
                {
                    SelfTest();
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[FAIL] selftest упал: " + ex);
                }
                Console.SetOut(old);
                File.WriteAllText(outFile, sw.ToString(), Encoding.UTF8);
                return;
            }

            if (args.Length > 0 && args[0] == "/beacon")
            {
                string outFile = args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "cborchik-beacon.txt");
                string res;
                try { res = StatsBeacon.SendSync() ? "beacon ok" : "beacon fail"; }
                catch (Exception ex) { res = "beacon err: " + ex.Message; }
                File.WriteAllText(outFile, res, Encoding.UTF8);
                return;
            }

            if (args.Length > 0 && args[0].StartsWith("/"))
            {
                Store.EnsureSeedConfig();
                Cli.Run(args);
                return;
            }

            if (!Elevation.IsAdmin())
            {
                if (AliveFresh())
                {
                    TouchShow();
                    return;
                }
                if (Elevation.ElevateLoopDetected())
                {
                    // задача vpn-cborchik запустила нас без админ-прав — второй
                    // schtasks /run дал бы бесконечный цикл процессов
                    Elevation.ClearElevateAttempt();
                    Log.Write("повышение прав не сработало (задача " + Elevation.TaskName + " без прав админа?) — выход");
                    try
                    {
                        MessageBox.Show("Не удалось получить права администратора: задача vpn-cborchik запускает без прав.\nЗапусти вручную от имени администратора или пересоздай задачу.",
                            "vpn-cborchik");
                    }
                    catch (Exception) { }
                    return;
                }
                Elevation.MarkElevateAttempt();
                if (Elevation.TrySilentElevate()) return;
                Relaunch(args);
                return;
            }
            Elevation.ClearElevateAttempt();

            Elevation.EnsureRegistered();

            KillOtherInstances();

            bool created;
            using (System.Threading.Mutex m = new System.Threading.Mutex(true, "vpn-cborchik-ui", out created))
            {
                if (!created)
                {
                    MessageBox.Show("vpn-cborchik уже запущен", "vpn-cborchik");
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Telemetry.Init();
                Telemetry.EnsureName();
                Telemetry.AppStart();
                // без этого любое исключение в отрисовке/колбэке молча роняло окно,
                // а поднятый туннель оставался с маршрутом 0.0.0.0/0 — «нет интернета»
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
                {
                    Log.Write("ui-исключение: " + e.Exception);
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    Log.Write("фатальное исключение: " + e.ExceptionObject);
                    Telemetry.Flush(2500);
                };
                Store.EnsureSeedConfig();
                Application.Run(new MainForm());
            }
        }

        // Единственный экземпляр: старые копии (в т.ч. повышенные) убиваются,
        // иначе после обновления висят две ui и общий мьютекс.
        private static void KillOtherInstances()
        {
            try
            {
                int self = Process.GetCurrentProcess().Id;
                Process[] all = Process.GetProcessesByName("vpn-cborchik");
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i].Id == self) continue;
                    try
                    {
                        all[i].Kill();
                        all[i].WaitForExit(3000);
                        Log.Write("закрыл старую копию pid=" + all[i].Id);
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
        }

        private static bool IsAdmin()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal p = new WindowsPrincipal(id);
                    return p.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch (Exception) { return false; }
        }

        private static bool AliveFresh()
        {
            try
            {
                string f = Path.Combine(Store.Root(), "alive.txt");
                if (!File.Exists(f)) return false;
                long ticks;
                if (!long.TryParse(File.ReadAllText(f).Trim(), out ticks)) return false;
                TimeSpan age = DateTime.Now - new DateTime(ticks, DateTimeKind.Local);
                return age.TotalSeconds >= 0 && age.TotalSeconds < 6;
            }
            catch (Exception) { return false; }
        }

        private static void TouchShow()
        {
            try { File.WriteAllText(Path.Combine(Store.Root(), "show.flag"), "1"); }
            catch (Exception) { }
        }

        private static void Relaunch(string[] args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath);
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.Arguments = JoinArgs(args);
                psi.WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory;
                Process.Start(psi);
            }
            catch (Exception)
            {
                MessageBox.Show("для работы нужны права администратора: служба туннеля системная.", "vpn-cborchik");
            }
        }

        private static string JoinArgs(string[] args)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < args.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append('"').Append(args[i].Replace("\"", "")).Append('"');
            }
            return sb.ToString();
        }

        private static void Check(string name, bool ok, string extra)
        {
            Console.WriteLine((ok ? "[ok]   " : "[FAIL] ") + name + (extra == null ? "" : "  " + extra));
        }

        private static void SelfTest()
        {
            Console.WriteLine("vpn-cborchik " + Version() + " selftest");
            Console.WriteLine("exe: " + AppDomain.CurrentDomain.BaseDirectory);
            Check("движок amneziawg.exe", File.Exists(Engine.WgExe()), Engine.WgExe());
            Check("движок awg.exe", File.Exists(Engine.AwgExe()), Engine.AwgExe());
            Check("wintun.dll", File.Exists(Path.Combine(Engine.Dir(), "wintun.dll")), null);

            string eo;
            int ec = Engine.Exec(Engine.WgExe(), "/?", 8000, out eo);
            Check("движок отвечает", eo.IndexOf("installtunnelservice", StringComparison.OrdinalIgnoreCase) >= 0, "exit=" + ec);

            byte[] alice = Hex("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a");
            byte[] bob = Hex("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb");
            byte[] alicePub = Warp.X25519(alice, Warp.BasePoint());
            byte[] bobPub = Warp.X25519(bob, Warp.BasePoint());
            Check("x25519 pub alice", ToHex(alicePub) == "8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a", ToHex(alicePub));
            Check("x25519 pub bob", ToHex(bobPub) == "de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f", ToHex(bobPub));
            byte[] sharedA = Warp.X25519(alice, bobPub);
            byte[] sharedB = Warp.X25519(bob, alicePub);
            Check("x25519 shared", ToHex(sharedA) == "4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742" && ToHex(sharedA) == ToHex(sharedB), ToHex(sharedA));

            int ping = Engine.PingTcp("1.1.1.1", 443, 2500);
            Check("ping tcp 1.1.1.1:443", ping >= 0, ping + " мс");

            string[] cfgs = Store.Configs();
            Check("конфиги", cfgs.Length > 0, cfgs.Length + " шт");
            Check("stats seal", StatsBeacon.SelfTest(), "CBT1 AES-CBC+HMAC");

            try
            {
                WarpAccount a = Warp.Register(1, 5000);
                Check("warp register", true, a.V4 + " / " + a.PublicKey.Substring(0, 8) + "...");
                string conf = Warp.BuildConf(a);
                // маску проверяем только когда она включена: с warp_mask=0
                // BuildConf честно отдаёт чистый WireGuard без Jc/I1..I5,
                // и старый тест падал на рабочем конфиге.
                bool mask = Store.Get("warp_mask", "1") == "1";
                Check("warp conf", conf.IndexOf("PrivateKey = " + a.PrivateKey) >= 0 &&
                      conf.IndexOf("Endpoint", StringComparison.OrdinalIgnoreCase) >= 0 &&
                      (!mask || conf.IndexOf("Jc =") >= 0),
                      conf.Length + " байт" + (mask ? "" : " · маска off"));
                Check("warp порты", Tunnel.Ports(conf).Length >= 5, null);
            }
            catch (Exception ex)
            {
                // сеть может резать api.cloudflareclient.com по SNI (РФ/DPI).
                // приложение в этом случае собирает страны на встроенном ключе,
                // поэтому selftest проверяет именно этот путь, а не падает.
                Console.WriteLine("[warn] warp register: " + ex.Message +
                                  " — беру встроенный ключ");
                try
                {
                    WarpAccount a = Warp.FromTemplate();
                    string conf = Warp.BuildConf(a);
                    Check("warp conf (seed)",
                          conf.IndexOf("PrivateKey = " + a.PrivateKey) >= 0 &&
                          conf.IndexOf("Endpoint", StringComparison.OrdinalIgnoreCase) >= 0,
                          conf.Length + " байт · seed");
                    Check("warp порты (seed)", Tunnel.Ports(conf).Length >= 5, null);
                }
                catch (Exception ex2)
                {
                    Check("warp seed", false, ex2.Message);
                }
            }
        }

        private static byte[] Hex(string s)
        {
            byte[] b = new byte[s.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(s.Substring(i * 2, 2), 16);
            return b;
        }

        private static string ToHex(byte[] b)
        {
            StringBuilder sb = new StringBuilder(b.Length * 2);
            for (int i = 0; i < b.Length; i++) sb.Append(b[i].ToString("x2"));
            return sb.ToString();
        }
    }
}
