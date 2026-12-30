using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace Cborchik
{
    internal sealed class NetStats
    {
        public bool Up;
        public long Rx;
        public long Tx;
    }

    internal static class Engine
    {
        public static string Dir()
        {
            string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AmneziaWG");
            if (File.Exists(Path.Combine(installed, "amneziawg.exe"))) return installed;
            string bundled = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "engine");
            if (File.Exists(Path.Combine(bundled, "amneziawg.exe"))) return bundled;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "vpn-cborchik", "engine");
        }

        public static string WgExe()
        {
            return Path.Combine(Dir(), "amneziawg.exe");
        }

        public static string AwgExe()
        {
            return Path.Combine(Dir(), "awg.exe");
        }

        public static bool Present()
        {
            return File.Exists(WgExe()) && File.Exists(Path.Combine(Dir(), "wintun.dll"));
        }

        public static string Service(string tunnel)
        {
            return "AmneziaWGTunnel$" + tunnel;
        }

        public static int Exec(string exe, string args, int timeoutMs, out string output)
        {
            output = "";
            if (!File.Exists(exe))
            {
                output = "нет файла: " + exe;
                return -1;
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;

                StringBuilder sb = new StringBuilder();
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                    {
                        if (e.Data != null) lock (sb) sb.AppendLine(e.Data);
                    };
                    p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                    {
                        if (e.Data != null) lock (sb) sb.AppendLine(e.Data);
                    };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch (Exception) { }
                        p.WaitForExit(3000);
                        lock (sb) output = sb.ToString();
                        return -2;
                    }
                    p.WaitForExit();
                    lock (sb) output = sb.ToString();
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                output = ex.Message;
                return -1;
            }
        }

        public static int Install(string confPath, out string output)
        {
            return Exec(WgExe(), "/installtunnelservice \"" + confPath + "\"", 30000, out output);
        }

        public static int Uninstall(string tunnel, out string output)
        {
            // маршруты, добавленные вручную для Table = off, снимаем до удаления
            RemoveTunnelRoutes(tunnel);
            int rc = Exec(WgExe(), "/uninstalltunnelservice " + tunnel, 10000, out output);
            // если amneziawg.exe завис/таймаутнул, сервис и wintun-адаптер остаются
            // с маршрутом 0.0.0.0/0 — это и есть «после неудачного коннекта нет сети».
            // Добиваем сервис принудительно через sc.
            if (ServiceExists(tunnel)) ForceRemoveService(tunnel);
            return rc;
        }

        private static void ForceRemoveService(string tunnel)
        {
            string sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
            string o;
            Exec(sc, "stop \"" + Service(tunnel) + "\"", 8000, out o);
            for (int i = 0; i < 15; i++)
            {
                string st = RunState(tunnel);
                if (st == "stopped" || st == "none") break;
                System.Threading.Thread.Sleep(200);
            }
            Exec(sc, "delete \"" + Service(tunnel) + "\"", 8000, out o);
        }

        public static bool ServiceExists(string tunnel)
        {
            string o;
            string sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
            int code = Exec(sc, "query \"" + Service(tunnel) + "\"", 8000, out o);
            return code == 0;
        }

        public static string RunState(string tunnel)
        {
            string o;
            string sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
            Exec(sc, "query \"" + Service(tunnel) + "\"", 8000, out o);
            if (o.IndexOf("RUNNING", StringComparison.Ordinal) >= 0) return "running";
            if (o.IndexOf("START_PENDING", StringComparison.Ordinal) >= 0) return "starting";
            if (o.IndexOf("STOP_PENDING", StringComparison.Ordinal) >= 0) return "stopping";
            if (o.IndexOf("STOPPED", StringComparison.Ordinal) >= 0) return "stopped";
            return "none";
        }

        public static string Show(string tunnel)
        {
            string o;
            Exec(AwgExe(), "show " + tunnel, 8000, out o);
            return o;
        }

        public static bool HasHandshake(string tunnel, out string raw)
        {
            raw = Show(tunnel);
            if (raw.Length == 0) return false;
            string[] lines = raw.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i].Trim();
                if (ln.StartsWith("latest handshake", StringComparison.OrdinalIgnoreCase))
                {
                    if (ln.IndexOf("never", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                    return true;
                }
            }
            return false;
        }

        public static NetStats ReadStats(string tunnel)
        {
            NetStats st = new NetStats();
            try
            {
                NetworkInterface[] all = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < all.Length; i++)
                {
                    NetworkInterface ni = all[i];
                    bool match = string.Equals(ni.Name, tunnel, StringComparison.OrdinalIgnoreCase);
                    if (!match) continue;
                    bool up = ni.OperationalStatus == OperationalStatus.Up;
                    long rx = 0, tx = 0;
                    try
                    {
                        IPv4InterfaceStatistics s = ni.GetIPv4Statistics();
                        rx = s.BytesReceived;
                        tx = s.BytesSent;
                    }
                    catch (Exception) { }
                    if (up)
                    {
                        st.Up = true;
                        st.Rx = rx;
                        st.Tx = tx;
                        return st;
                    }
                    if (st.Rx == 0 && st.Tx == 0) { st.Rx = rx; st.Tx = tx; }
                }
            }
            catch (Exception) { }
            return st;
        }

        public static int PingTcp(string host, int port, int timeoutMs)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                int r = PingTcpOnce(host, port, timeoutMs);
                if (r >= 0) return r;
                if (attempt < 2) System.Threading.Thread.Sleep(400);
            }
            return -1;
        }

        /// <summary>серия TCP-замеров до узла: средний пинг и разброс (max-min)
        /// в ДЕСЯТЫХ долях миллисекунды. Целые мс на anycast Cloudflare всегда
        /// давали 0, и «0 мс» выглядело как сломанный пинг. Нужно для режимов
        /// «быстрее» (средний) и «надёжнее» (средний + разброс).</summary>
        public static void PingStats(string host, int timeoutMs, int samples,
            out int avg, out int jitter)
        {
            int sum = 0, ok = 0, min = int.MaxValue, max = 0;
            if (samples < 1) samples = 1;
            for (int i = 0; i < samples; i++)
            {
                int r = PingNodeOnceTenths(host, timeoutMs);
                if (r >= 0)
                {
                    sum += r;
                    ok++;
                    if (r < min) min = r;
                    if (r > max) max = r;
                }
                if (i + 1 < samples) System.Threading.Thread.Sleep(60);
            }
            if (ok == 0) { avg = -1; jitter = 0; return; }
            avg = sum / ok;
            jitter = max - min;
        }

        /// <summary>ICMP, а если сеть его режет — TCP 443/80. WARP слушает UDP
        /// 500/2408, поэтому TCP-коннект на порт из конфига всегда висел.</summary>
        private static int PingNodeOnceTenths(string host, int timeoutMs)
        {
            int r = PingIcmpOnceTenths(host, timeoutMs);
            if (r >= 0) return r;
            r = PingTcpOnceTenths(host, 443, timeoutMs);
            if (r >= 0) return r;
            return PingTcpOnceTenths(host, 80, timeoutMs);
        }

        private static int PingIcmpOnceTenths(string host, int timeoutMs)
        {
            try
            {
                using (Ping p = new Ping())
                {
                    PingReply r = p.Send(host, timeoutMs);
                    if (r == null || r.Status != IPStatus.Success) return -1;
                    long tenths = r.RoundtripTime * 10L;
                    if (tenths > int.MaxValue) tenths = int.MaxValue;
                    return (int)tenths;
                }
            }
            catch (Exception) { return -1; }
        }

        /// <summary>TCP-замер с точностью 0.1 мс: (int)ElapsedMilliseconds терял
        /// всё быстрее миллисекунды, а до ближнего anycast Cloudflare 0.2–0.8 мс.</summary>
        private static int PingTcpOnceTenths(string host, int port, int timeoutMs)
        {
            try
            {
                IPAddress[] addrs = Dns.GetHostAddresses(host);
                IPAddress ip = null;
                for (int i = 0; i < addrs.Length; i++)
                {
                    if (addrs[i].AddressFamily == AddressFamily.InterNetwork) { ip = addrs[i]; break; }
                }
                if (ip == null && addrs.Length > 0) ip = addrs[0];
                if (ip == null) return -1;

                using (TcpClient c = new TcpClient())
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    IAsyncResult ar = c.BeginConnect(ip, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return -1;
                    c.EndConnect(ar);
                    sw.Stop();
                    long tenths = sw.ElapsedTicks * 10000L / Stopwatch.Frequency;
                    if (tenths > int.MaxValue) tenths = int.MaxValue;
                    return (int)tenths;
                }
            }
            catch (Exception) { return -1; }
        }

        private static int PingTcpOnce(string host, int port, int timeoutMs)
        {
            try
            {
                IPAddress[] addrs = Dns.GetHostAddresses(host);
                IPAddress ip = null;
                for (int i = 0; i < addrs.Length; i++)
                {
                    if (addrs[i].AddressFamily == AddressFamily.InterNetwork) { ip = addrs[i]; break; }
                }
                if (ip == null && addrs.Length > 0) ip = addrs[0];
                if (ip == null) return -1;

                using (TcpClient c = new TcpClient())
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    IAsyncResult ar = c.BeginConnect(ip, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return -1;
                    c.EndConnect(ar);
                    sw.Stop();
                    return (int)sw.ElapsedMilliseconds;
                }
            }
            catch (Exception) { return -1; }
        }

        /// <summary>реально ли проходит интернет (не только handshake). Три TCP-коннекта
        /// к IP-литералам идут ПАРАЛЛЕЛЬНО с общим лимитом: раньше они шли по очереди,
        /// и мёртвый туннель стоил 3×timeout на каждую проверку — из-за этого
        /// перебор портов WARP занимал десятки секунд.</summary>
        public static bool NetOk(int timeoutMs)
        {
            int t = timeoutMs <= 0 ? 1500 : timeoutMs;
            if (t > 2500) t = 2500;
            string[] hosts = new string[] { "1.1.1.1", "8.8.8.8", "9.9.9.9" };
            int[] ports = new int[] { 443, 53, 443 };
            TcpClient[] clients = new TcpClient[hosts.Length];
            IAsyncResult[] conns = new IAsyncResult[hosts.Length];
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                for (int i = 0; i < hosts.Length; i++)
                {
                    IPAddress ip;
                    if (!IPAddress.TryParse(hosts[i], out ip)) continue;
                    try
                    {
                        clients[i] = new TcpClient();
                        conns[i] = clients[i].BeginConnect(ip, ports[i], null, null);
                    }
                    catch (Exception) { conns[i] = null; }
                }
                while (sw.ElapsedMilliseconds < t)
                {
                    for (int i = 0; i < conns.Length; i++)
                    {
                        if (conns[i] == null || !conns[i].IsCompleted) continue;
                        try
                        {
                            clients[i].EndConnect(conns[i]);
                            return true;
                        }
                        catch (Exception) { conns[i] = null; }
                    }
                    System.Threading.Thread.Sleep(15);
                }
                return false;
            }
            finally
            {
                for (int i = 0; i < clients.Length; i++)
                {
                    try { if (clients[i] != null) clients[i].Close(); } catch (Exception) { }
                }
                sw.Stop();
            }
        }

        public static void FlushDns()
        {
            try
            {
                string ipconfig = Path.Combine(Environment.SystemDirectory, "ipconfig.exe");
                string o;
                Exec(ipconfig, "/flushdns", 8000, out o);
            }
            catch (Exception) { }
        }

        public static string[] ListTunnels()
        {
            // sc.exe "query type= service state= all" на этой машине идёт до 15 секунд
            // и тормозил каждый сброс сети. список служб читается из реестра мгновенно.
            System.Collections.Generic.List<string> list = new System.Collections.Generic.List<string>();
            const string mark = "AmneziaWGTunnel$";
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Services"))
                {
                    if (k != null)
                    {
                        string[] names = k.GetSubKeyNames();
                        for (int i = 0; i < names.Length; i++)
                        {
                            if (!names[i].StartsWith(mark, StringComparison.OrdinalIgnoreCase)) continue;
                            string name = names[i].Substring(mark.Length);
                            if (name.Length > 0 && !list.Contains(name)) list.Add(name);
                        }
                    }
                }
            }
            catch (Exception) { }
            if (list.Count > 0) return list.ToArray();
            // реестр недоступен — старый путь через sc
            string o;
            string sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
            Exec(sc, "query type= service state= all", 15000, out o);
            string[] lines = o.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                // метка SERVICE_NAME локализована (ИМЯ_СЛУЖБЫ на ru), поэтому ищем сам префикс
                string ln = lines[i];
                int at = ln.IndexOf(mark, StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                string name = ln.Substring(at + mark.Length).Trim();
                int sp = name.IndexOfAny(new char[] { ' ', '\t' });
                if (sp > 0) name = name.Substring(0, sp);
                if (name.Length > 0 && !list.Contains(name)) list.Add(name);
            }
            return list.ToArray();
        }

        private static void PowerShell(string script)
        {
            try
            {
                string ps = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                string o;
                Exec(ps, "-NoProfile -NonInteractive -WindowStyle Hidden -Command \"" + script + "\"", 30000, out o);
            }
            catch (Exception) { }
        }

        // Аварийный сброс сети: снять все туннели, убить висяковые wintun-адаптеры,
        // вернуть dns и кеш. Вызывается при старте, при сбое подключения и по кнопке.
        private static int _resetting;

        public static void ResetNetwork()
        {
            // Тот же монитор, что у Tunnel.Start/Stop: новый коннект не может
            // стартовать, пока идёт сброс сети (иначе ResetNetwork снимал уже
            // поднятый сервис нового туннеля). Monitor реентрантен — вызов из
            // StartLocked и StopAndReset на том же потоке не блокируется.
            lock (Tunnel.Gate)
            {
            // параллельные вызовы (отмена из UI + финализация в фоновом потоке +
            // сторож) раньше выстраивались в очередь: каждый ждал свой PowerShell
            // по 15 секунд, и «не подключилось» всплывало на полминуты позже.
            // один идущий сброс и так снимает всё — второй проход не нужен.
            if (System.Threading.Interlocked.CompareExchange(ref _resetting, 1, 0) != 0)
            {
                FlushDns();
                Log.Write("сброс сети уже идёт, повторный пропущен");
                return;
            }
            try
            {
                string[] tunnels = ListTunnels();
                for (int i = 0; i < tunnels.Length; i++)
                {
                    string o;
                    Uninstall(tunnels[i], out o);
                }
                // чистка через PowerShell — самая дорогая часть (до 15-30 с на этой
                // машине). запускаем её только если после снятия служб остался
                // живой (Up) wintun-адаптер с маршрутом: висячий Disconnected
                // адаптер интернет не ломает и трогать его незачем.
                bool dirty = HasVpnAdapters(tunnels);
                if (dirty) KillAdapters(tunnels);
                FlushDns();
                // контроль: если адаптер был и интернета всё ещё нет — ещё проход
                if (dirty && !NetOk(3000)) KillAdapters(tunnels);
                Log.Write("сеть сброшена: туннелей снято " + tunnels.Length + (dirty ? " · адаптеры почищены" : ""));
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _resetting, 0);
            }
            }
        }

        private static bool IsOurs(string name, string desc, string[] tunnels)
        {
            for (int i = 0; i < tunnels.Length; i++)
            {
                if (string.Equals(name, tunnels[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
            // адаптер мог остаться от уже удалённой НАШЕЙ службы: его выдаёт
            // имя — оно совпадает с одним из наших конфигов в tunnels\\.
            // по description ("Amnezia"/"WireGuard"/"Wintun") чужой клиент
            // (AmneziaVPN, INCY, ...) не наш: раньше сброс сети сносил его адаптер.
            try
            {
                if (!string.IsNullOrEmpty(name) && File.Exists(Path.Combine(Store.TunnelsDir(), name + ".conf")))
                    return true;
            }
            catch (Exception) { }
            return false;
        }

        /// <summary>есть ли ЖИВОЙ (Up) НАШ туннельный адаптер. Раньше проверялись все
        /// Wintun/WireGuard адаптеры — и сброс сети сносил чужой VPN (например INCY).</summary>
        private static bool HasVpnAdapters(string[] tunnels)
        {
            try
            {
                NetworkInterface[] all = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i].OperationalStatus != OperationalStatus.Up) continue;
                    string d = all[i].Description;
                    if (d == null) continue;
                    if (!IsOurs(all[i].Name, d, tunnels)) continue;
                    if (d.IndexOf("Wintun", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    if (d.IndexOf("WireGuard", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    if (d.IndexOf("Amnezia", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
            }
            catch (Exception) { }
            return false;
        }

        /// <summary>имена чужих активных VPN-адаптеров (Wintun/WireGuard/TAP).
        /// Два туннеля одновременно не работают: чужой клиент перехватывает DNS
        /// и default-route, наш туннель поднимается, но трафика нет.</summary>
        public static string[] ForeignVpns()
        {
            List<string> list = new List<string>();
            try
            {
                string[] ours = ListTunnels();
                NetworkInterface[] all = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i].OperationalStatus != OperationalStatus.Up) continue;
                    string d = all[i].Description;
                    if (d == null) continue;
                    bool tun = d.IndexOf("Wintun", StringComparison.OrdinalIgnoreCase) >= 0
                        || d.IndexOf("WireGuard", StringComparison.OrdinalIgnoreCase) >= 0
                        || d.IndexOf("TAP-Windows", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!tun) continue;
                    if (IsOurs(all[i].Name, d, ours)) continue;
                    list.Add(all[i].Name);
                }
            }
            catch (Exception) { }
            return list.ToArray();
        }

        private static void KillAdapters(string[] tunnels)
        {
            // фильтр только по НАШИМ именам: иначе Remove-NetAdapter сносил
            // Wintun-адаптер работающего чужого клиента и оставлял его без сети.
            // имена адаптеров = имена НАШИХ туннелей (из служб и наших конфигов):
            // чужой AmneziaVPN/INCY с другим именем не трогаем. Раньше фильтр
            // `-like '*Amnezia*'` сносил адаптер любого стороннего Amnezia-клиента.
            List<string> all = new List<string>();
            for (int i = 0; i < tunnels.Length; i++)
            {
                if (tunnels[i].Length == 0) continue;
                if (!all.Contains(tunnels[i])) all.Add(tunnels[i]);
            }
            try
            {
                string[] confs = Directory.GetFiles(Store.TunnelsDir(), "*.conf");
                for (int i = 0; i < confs.Length; i++)
                {
                    string n = Path.GetFileNameWithoutExtension(confs[i]);
                    if (n.Length > 0 && !all.Contains(n)) all.Add(n);
                }
            }
            catch (Exception) { }
            StringBuilder list = new StringBuilder();
            for (int i = 0; i < all.Count; i++)
            {
                if (list.Length > 0) list.Append(",");
                list.Append("'").Append(all[i].Replace("'", "''")).Append("'");
            }
            string names = "@(" + list + ")";
            PowerShell(
                "Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object { $_.Name -in " + names + " } | Remove-NetAdapter -Confirm:$false -ErrorAction SilentlyContinue | Out-Null; "
                + "Get-DnsClientServerAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.InterfaceAlias -in " + names + " } | ForEach-Object { Set-DnsClientServerAddress -InterfaceIndex $_.InterfaceIndex -ResetServerAddresses -ErrorAction SilentlyContinue }; "
                + "Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Where-Object { $_.InterfaceAlias -in " + names + " } | Remove-NetRoute -Confirm:$false -ErrorAction SilentlyContinue | Out-Null");
        }

        /// <summary>MTU туннельного адаптера. AmneziaWG ставит 8500 по умолчанию для
        /// Wintun — при таком MTU большие пакеты уходят в UDP и теряются:
        /// TLS-handshake проходит, а загрузка страниц виснет на ~20 с.</summary>
        public static void SetMtu(string tunnel, int mtu)
        {
            if (mtu <= 0) mtu = 1280;
            if (mtu < 576) mtu = 576;
            if (mtu > 1500) mtu = 1500; // согласовано с Warp.Opts (warp_mtu 576..1500)
            string netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
            string[] fams = new string[] { "ipv4", "ipv6" };
            for (int f = 0; f < fams.Length; f++)
            {
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    string o;
                    int rc = Exec(netsh, "interface " + fams[f] + " set subinterface \"" + tunnel
                        + "\" mtu=" + mtu.ToString() + " store=active", 5000, out o);
                    if (rc == 0) break;
                    System.Threading.Thread.Sleep(200);
                }
            }
        }

        /// <summary>приоритет DNS/маршрутов нашего адаптера. Если рядом работает
        /// чужой VPN, Windows продолжает спрашивать DNS у него и получает fake-IP:
        /// сайты не открываются, хотя наш туннель жив. metric=1 ставит наш
        /// адаптер первым при равных маршрутах.</summary>
        public static void SetMetric(string tunnel, int metric)
        {
            if (string.IsNullOrEmpty(tunnel)) return;
            string netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
            string o;
            Exec(netsh, "interface ipv4 set interface \"" + tunnel + "\" metric="
                + metric.ToString() + " store=active", 5000, out o);
        }

        /// <summary>Включает Table = off в [Interface] (замена существующего или
        /// вставка после заголовка). Нужно как обход бага WFP: транзакция из
        /// 6+ фильтров на Windows 11 26100 падает с FWP_E_IN_USE, а с Table=off
        /// движок ставит только 4 фильтра permitWireGuardService.</summary>
        public static string WithTableOff(string conf)
        {
            if (string.IsNullOrEmpty(conf)) return conf;
            string[] lines = conf.Replace("\r", "").Split('\n');
            StringBuilder sb = new StringBuilder();
            bool hasIface = false, done = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                int eq = t.IndexOf('=');
                if (!done && eq > 0 && string.Equals(t.Substring(0, eq).Trim(), "Table", StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine("Table = off");
                    done = true;
                    continue;
                }
                sb.AppendLine(lines[i]);
                if (!hasIface && string.Equals(t, "[Interface]", StringComparison.OrdinalIgnoreCase))
                {
                    hasIface = true;
                    if (!done) { sb.AppendLine("Table = off"); done = true; }
                }
            }
            return sb.ToString();
        }

        /// <summary>Маршруты AllowedIPs (0.0.0.0/0, ::/0) через туннель: движок
        /// при Table = off их не добавляет. Два /1 вместо /0, чтобы не спорить
        /// с default-маршрутом физического интерфейса.</summary>
        public static void AddTunnelRoutes(string tunnel)
        {
            if (string.IsNullOrEmpty(tunnel)) return;
            string netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
            string o;
            List<string[]> routes = TunnelRoutes(tunnel);
            for (int i = 0; i < routes.Count; i++)
            {
                string family = routes[i][0], prefix = routes[i][1], next = routes[i][2];
                Exec(netsh, "interface " + family + " add route " + prefix + " \"" + tunnel + "\""
                    + (next.Length > 0 ? " " + next : "") + " metric=1 store=active", 5000, out o);
            }
        }

        public static void RemoveTunnelRoutes(string tunnel)
        {
            if (string.IsNullOrEmpty(tunnel)) return;
            try
            {
                string netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
                string o;
                List<string[]> routes = TunnelRoutes(tunnel);
                for (int i = 0; i < routes.Count; i++)
                {
                    string family = routes[i][0], prefix = routes[i][1];
                    Exec(netsh, "interface " + family + " delete route " + prefix + " \"" + tunnel + "\" store=active", 4000, out o);
                }
            }
            catch (Exception) { }
        }

        /// <summary>Маршруты по AllowedIPs конфига для Table = off: 0.0.0.0/0 и ::/0
        /// раскладываются на две /1 (чтобы не спорить с default-маршрутом), остальные
        /// CIDR идут как есть. Раньше всегда ставились 0/0-маршруты, и не-WARP
        /// WireGuard-конфиг с узким AllowedIPs заворачивал в туннель весь трафик.</summary>
        private static List<string[]> TunnelRoutes(string tunnel)
        {
            List<string[]> list = new List<string[]>();
            string conf = "";
            try
            {
                string p = Path.Combine(Store.TunnelsDir(), tunnel + ".conf");
                if (File.Exists(p)) conf = File.ReadAllText(p);
            }
            catch (Exception) { }
            bool any = false;
            if (conf.Length > 0)
            {
                string[] lines = conf.Replace("\r", "").Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    string t = lines[i].Trim();
                    int eq = t.IndexOf('=');
                    if (eq <= 0) continue;
                    if (!string.Equals(t.Substring(0, eq).Trim(), "AllowedIPs", StringComparison.OrdinalIgnoreCase)) continue;
                    string[] parts = t.Substring(eq + 1).Split(',');
                    for (int j = 0; j < parts.Length; j++)
                    {
                        string cidr = parts[j].Trim();
                        if (cidr.Length == 0) continue;
                        if (cidr == "0.0.0.0/0")
                        {
                            list.Add(new string[] { "ipv4", "0.0.0.0/1", "0.0.0.0" });
                            list.Add(new string[] { "ipv4", "128.0.0.0/1", "0.0.0.0" });
                            any = true;
                        }
                        else if (cidr == "::/0")
                        {
                            list.Add(new string[] { "ipv6", "::/1", "" });
                            list.Add(new string[] { "ipv6", "8000::/1", "" });
                            any = true;
                        }
                        else if (IsSafeCidr(cidr))
                        {
                            bool v6 = cidr.IndexOf(':') >= 0;
                            list.Add(new string[] { v6 ? "ipv6" : "ipv4", cidr, v6 ? "" : "0.0.0.0" });
                            any = true;
                        }
                    }
                }
            }
            if (!any)
            {
                // конфига нет/AllowedIPs не распарсили — поведение по умолчанию (WARP 0/0)
                list.Add(new string[] { "ipv4", "0.0.0.0/1", "0.0.0.0" });
                list.Add(new string[] { "ipv4", "128.0.0.0/1", "0.0.0.0" });
                list.Add(new string[] { "ipv6", "::/1", "" });
                list.Add(new string[] { "ipv6", "8000::/1", "" });
            }
            return list;
        }

        private static bool IsSafeCidr(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length > 64 || s.IndexOf('/') <= 0) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')
                    || c == ':' || c == '.' || c == '/';
                if (!ok) return false;
            }
            return true;
        }

        /// <summary>MTU из конфига (или дефолт WARP 1280).</summary>
        public static int MtuOf(string conf)
        {
            if (string.IsNullOrEmpty(conf)) return 1280;
            string[] lines = conf.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                int eq = t.IndexOf('=');
                if (eq <= 0) continue;
                if (!string.Equals(t.Substring(0, eq).Trim(), "MTU", StringComparison.OrdinalIgnoreCase)) continue;
                int v;
                if (int.TryParse(t.Substring(eq + 1).Trim(), out v) && v >= 576 && v <= 1500) return v;
            }
            return 1280;
        }

    }
}
