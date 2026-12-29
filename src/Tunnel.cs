using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace Cborchik
{
    internal static class Tunnel
    {
        // порядок = вероятность для WARP: 500/2408/4500 отвечают чаще всего.
        // 8080 для UDP-WARP бесполезен — выкинут, чтобы не тратить ~5 с на перебор.
        // 443/53 у Cloudflare WARP мертвы на всех anycast-хостах (живой замер),
        // 864/878/8854 — отвечают handshake'ом, если провайдер режет 500/2408.
        private static readonly int[] ExtraPorts = new int[] { 500, 2408, 4500, 1701, 864, 878, 8854 };
        private static readonly object Gate = new object();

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
            // случайный порядок остальных портов: одинаковая последовательность — фингерпринт
            if (Warp.Opts().RandomPort)
            {
                for (int i = list.Count - 1; i > 1; i--)
                {
                    int j = Warp.RN(1, i + 1);
                    int t = list[i];
                    list[i] = list[j];
                    list[j] = t;
                }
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

        public static string Name(string confPath)
        {
            string name = Store.Sanitize(Path.GetFileNameWithoutExtension(confPath));
            return name.Length == 0 ? "vpn" : name;
        }

        public static string Start(string confPath, out string error)
        {
            return Start(confPath, null, out error);
        }

        /// <summary>Подключение с возможностью отмены: cancelled() проверяется между
        /// попытками и во время ожидания handshake, чтобы «отмена» не ждала минуту.</summary>
        public static string Start(string confPath, Func<bool> cancelled, out string error)
        {
            // две параллельные попытки (быстрые клики cancel→connect) ставили
            // и снимали службу одновременно: в логе был шторм
            // "Tunnel already installed and running" и зависший Busy.
            lock (Gate) { return StartLocked(confPath, cancelled, out error); }
        }

        private static string StartLocked(string confPath, Func<bool> cancelled, out string error)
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

            string[] foreign = Engine.ForeignVpns();
            if (foreign.Length > 0)
                Log.Write("внимание: активен другой VPN (" + string.Join(", ", foreign) + ") — два туннеля конфликтуют");

            string name = Name(confPath);
            string tunPath = Path.Combine(Store.TunnelsDir(), name + ".conf");
            UTF8Encoding utf8 = new UTF8Encoding(false);

            // если такой сервис остался от прошлой попытки — установка упадёт
            // с "Tunnel already installed and running", поэтому снимаем заранее.
            // на чистой машине службы нет — не тратим ~1.5 с на пустой uninstall
            if (Engine.ServiceExists(name))
            {
                string pre;
                Engine.Uninstall(name, out pre);
                for (int i = 0; i < 10; i++)
                {
                    if (!Engine.ServiceExists(name)) break;
                    Thread.Sleep(300);
                }
            }

            if (IsCancelled(cancelled)) { error = "отменено"; return null; }

            int[] ports = Ports(text);
            string[] hosts = Warp.Hosts(text);
            int noTraffic = 0;
            for (int attempt = 0; attempt < ports.Length; attempt++)
            {
                if (IsCancelled(cancelled)) { error = "отменено"; break; }

                int port = ports[attempt];
                string host = hosts.Length > 0 ? hosts[attempt % hosts.Length] : null;
                string conf = Warp.Obfuscate(Warp.Endpoint(text, host, port));
                // диагностика: в лог попадает полный след попытки, чтобы разбирать сбои
                Log.Write("попытка " + (attempt + 1) + "/" + ports.Length + ": "
                    + (host == null ? "endpoint-из-конфига" : host) + ":" + port);
                try { File.WriteAllText(tunPath, conf, utf8); }
                catch (Exception ex) { error = "не записал конфиг: " + ex.Message; return null; }

                string outText;
                int rc = Engine.Install(tunPath, out outText);
                if (rc != 0)
                {
                    Log.Write("порт " + port + ": install rc=" + rc + " " + OneLine(outText));
                    // таймаут/сбой установки мог оставить службу или адаптер:
                    // на следующем порту install упал бы с "already installed and running"
                    if (Engine.ServiceExists(name))
                    {
                        string ou;
                        Engine.Uninstall(name, out ou);
                    }
                    continue;
                }
                // Wintun по умолчанию 8500: крупные пакеты теряются, страницы виснут.
                Engine.SetMtu(name, Engine.MtuOf(conf));
                Engine.SetMetric(name, 1);

                bool ok = false;
                bool userStop = false;
                // Cloudflare отвечает handshake за доли секунды: 4 с с запасом.
                // раньше ждали 8 с на каждый мёртвый порт — семь портов давали
                // до минуты «вечного подключения»
                for (int i = 0; i < 4; i++)
                {
                    // ждём секунду, но проверяем отмену каждые 200 мс — иначе тап
                    // «отменить» не срабатывает до конца секунды, а на переборе
                    // портов копится ощущение вечного подключения
                    for (int s = 0; s < 5; s++)
                    {
                        Thread.Sleep(200);
                        if (IsCancelled(cancelled)) { userStop = true; break; }
                    }
                    if (userStop) break;
                    string raw;
                    if (Engine.HasHandshake(name, out raw))
                    {
                        ok = true;
                        break;
                    }
                    // ServiceExists остаётся true у упавшей службы (она в SCM
                    // в состоянии STOPPED) — смерть ловим по RunState
                    string svcState = Engine.RunState(name);
                    if (svcState == "stopped" || svcState == "none")
                    {
                        Log.Write("порт " + port + ": сервис умер (" + svcState + "), " + OneLine(raw));
                        break;
                    }
                }

                if (ok)
                {
                    // handshake — не гарантия, что трафик идёт: адаптер Wintun
                    // поднимается и получает маршруты для AllowedIPs не мгновенно.
                    // в умном туннеле маршрутов ~60 штук, они добавляются по одному,
                    // и первая же проверка уходила мимо туннеля — RX не рос, порт
                    // помечался мёртвым, хотя через пару секунд туннель рабочий.
                    bool up = false;
                    for (int i = 0; i < 15; i++)
                    {
                        if (IsCancelled(cancelled)) { userStop = true; break; }
                        if (Engine.ReadStats(name).Up) { up = true; break; }
                        Thread.Sleep(100);
                    }
                    // требуем рост RX на нашем адаптере: NetOk видит интернет и
                    // когда трафик уходит в ЧУЖОЙ vpn (INCY и т.п.), поэтому
                    // одного NetOk мало — он тут только чтобы разбудить туннель
                    bool traffic = false;
                    for (int t = 0; t < 6 && up && !userStop; t++)
                    {
                        if (IsCancelled(cancelled)) { userStop = true; break; }
                        long before = Engine.ReadStats(name).Rx;
                        Engine.NetOk(400);
                        for (int w = 0; w < 3; w++)
                        {
                            Thread.Sleep(120);
                            if (Engine.ReadStats(name).Rx > before + 256) { traffic = true; break; }
                        }
                        if (traffic) break;
                    }
                    if (traffic)
                    {
                        Store.Set("last_port", port.ToString());
                        Log.Write("туннель поднят: " + name + ", порт " + port + ", трафик есть");
                        return name;
                    }
                    Log.Write("порт " + port + ": handshake есть, трафика нет"
                        + (up ? "" : " (адаптер не поднялся)"));
                }

                string o2;
                Engine.Uninstall(name, out o2);
                if (!ok) Log.Write("порт " + port + ": handshake нет");
                if (userStop) { error = "отменено"; break; }
                if (ok)
                {
                    // handshake без трафика на трёх портах подряд — это не сеть,
                    // а мёртвый/забаненный ключ: дальше перебирать смысла нет
                    noTraffic++;
                    if (noTraffic >= 3)
                    {
                        // при активном чужом VPN пакеты уходят в его /1-маршруты,
                        // и виноват не ключ WARP — не шлём человека генерить новый
                        error = foreign.Length > 0
                            ? "трафик перехватывает другой VPN (" + foreign[0] + ") — закрой его"
                            : "ключ WARP не пропускает трафик — сгенерируй новый";
                        break;
                    }
                }
                // антибан: пауза перед следующим портом со случайным разбросом —
                // ровный ритм перебора портов сам по себе выдаёт VPN-клиент
                Thread.Sleep(150 + Warp.RN(0, 350));
            }

            if (error.Length == 0) error = "handshake не получен ни на одном порту";
            if (error == "отменено")
            {
                Log.Write("подключение отменено, чищу сеть");
            }
            else
            {
                if (foreign.Length > 0 && error.IndexOf("закрой", StringComparison.OrdinalIgnoreCase) < 0)
                    error += " · закрой другой VPN (" + foreign[0] + ")";
                Log.Write("подключение не удалось (" + error + "), чищу сеть");
            }
            Engine.ResetNetwork();
            return null;
        }

        private static bool IsCancelled(Func<bool> cancelled)
        {
            return cancelled != null && cancelled();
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
            // uninstall с коротким таймаутом: не ждём 30 с, если amneziawg.exe завис
            bool existed = Engine.ServiceExists(tunnel);
            string o;
            Engine.Uninstall(tunnel, out o);
            if (!existed) return;
            // проверяем исчезновение сервиса быстро: 6 итераций × 200 мс = 1.2 с максимум
            for (int i = 0; i < 6; i++)
            {
                if (!Engine.ServiceExists(tunnel)) break;
                Thread.Sleep(200);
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
