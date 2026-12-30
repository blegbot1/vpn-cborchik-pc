using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace Cborchik
{
    /// <summary>
    /// Логи в Telegram: старт программы, ошибки из Log и падения.
    /// Очередь лежит в tg_queue.txt и не теряется без сети: сообщение уйдёт
    /// при следующем запуске или после подключения туннеля.
    /// Ключи WARP/WireGuard перед отправкой маскируются.
    /// </summary>
    internal static class Telemetry
    {
        private const int GapMs = 1200;
        private const int MaxQueue = 40;
        private const int RetryMs = 20000;
        private const int ErrorCooldownSec = 20;

        private static readonly LinkedList<string> Pending = new LinkedList<string>();
        private static readonly object Gate = new object();
        private static readonly object CounterGate = new object();
        private static volatile bool _started;
        private static volatile bool _posted;
        private static volatile bool _missingLogged;
        private static int _fails;
        private static DateTime _lastError = DateTime.MinValue;
        private static string _name = "гость";

        private static string QueuePath()
        {
            return Path.Combine(Store.Root(), "tg_queue.txt");
        }

        public static void Init()
        {
            if (_started) return;
            if (!Secrets.Available())
            {
                if (!_missingLogged)
                {
                    _missingLogged = true;
                    Log.Write("телеграм: секрет не вшит — логи выключены");
                }
                return;
            }
            _started = true;
            StatsBeacon.Start();
            string n = Store.Get("user_name", "");
            if (!string.IsNullOrWhiteSpace(n)) _name = n.Trim();
            lock (Gate) LoadQueue();
            Thread t = new Thread(Loop);
            t.IsBackground = true;
            t.Name = "tg-logs";
            t.Start();
        }

        public static bool HasName()
        {
            return !string.IsNullOrWhiteSpace(Store.Get("user_name", ""));
        }

        public static void SetName(string n)
        {
            if (string.IsNullOrWhiteSpace(n)) n = "гость";
            n = n.Trim();
            if (n.Length > 40) n = n.Substring(0, 40);
            _name = n;
            Store.Set("user_name", n);
        }

        /// <summary>первый запуск: спрашиваем имя для пометки логов.</summary>
        public static void EnsureName()
        {
            if (HasName())
            {
                string n = Store.Get("user_name", "гость");
                if (!string.IsNullOrWhiteSpace(n)) _name = n.Trim();
                return;
            }
            SetName(AskName());
        }

        private static string AskName()
        {
            try
            {
                using (Form f = new Form())
                {
                    f.Text = "vpn-cborchik";
                    f.FormBorderStyle = FormBorderStyle.FixedDialog;
                    f.MaximizeBox = false;
                    f.MinimizeBox = false;
                    f.StartPosition = FormStartPosition.CenterScreen;
                    f.ClientSize = new Size(380, 148);
                    f.TopMost = true;

                    Label l = new Label();
                    l.Text = "как тебя зовут?";
                    l.SetBounds(14, 12, 352, 42);
                    f.Controls.Add(l);

                    TextBox tb = new TextBox();
                    tb.SetBounds(14, 58, 352, 24);
                    f.Controls.Add(tb);

                    Button ok = new Button();
                    ok.Text = "ок";
                    ok.DialogResult = DialogResult.OK;
                    ok.SetBounds(206, 100, 76, 30);
                    f.Controls.Add(ok);

                    Button guest = new Button();
                    guest.Text = "гость";
                    guest.DialogResult = DialogResult.Cancel;
                    guest.SetBounds(290, 100, 76, 30);
                    f.Controls.Add(guest);

                    f.AcceptButton = ok;
                    f.CancelButton = guest;
                    f.ActiveControl = tb;
                    DialogResult r = f.ShowDialog();
                    if (r == DialogResult.OK) return tb.Text;
                }
            }
            catch (Exception)
            {
            }
            return "гость";
        }

        internal static string InstallId()
        {
            string id = Store.Get("install_id", "");
            if (string.IsNullOrWhiteSpace(id))
            {
                id = Guid.NewGuid().ToString("N");
                if (id.Length > 8) id = id.Substring(0, 8);
                Store.Set("install_id", id);
            }
            return id;
        }

        internal static string CurrentName()
        {
            return string.IsNullOrEmpty(_name) ? "гость" : _name;
        }

        private static void Bump(string key)
        {
            try
            {
                lock (CounterGate)
                {
                    int v = Store.GetInt(key, 0) + 1;
                    Store.Set(key, v.ToString());
                }
            }
            catch (Exception) { }
        }

        /// <summary>туннель поднят: счётчик подключений + свежий бекон статистики.</summary>
        public static void Connected()
        {
            if (!_started) return;
            Bump("stat_conns");
            StatsBeacon.Notify();
        }

        public static string Header()
        {
            return "💻 ПК · v" + Program.Version() + " · Windows " + Environment.OSVersion.Version
                + " · id " + InstallId();
        }

        /// <summary>отчёт при каждом запуске программы.</summary>
        public static void AppStart()
        {
            Bump("stat_runs");
            Send("🚀 " + _name + " · " + Header() + "\nзапуск " + DateTime.Now.ToString("dd.MM HH:mm:ss"));
            StatsBeacon.Notify();
        }

        /// <summary>хук из Log: ошибка уходит вместе с последними строками лога.</summary>
        public static void OnLine(string msg)
        {
            if (!_started || string.IsNullOrEmpty(msg)) return;
            string low = msg.ToLowerInvariant();
            bool bad = low.Contains("ошибк") || low.Contains("не удалось")
                || low.Contains("исключение") || low.Contains("exception")
                || low.Contains("fail") || low.Contains("timeout")
                || low.Contains("таймаут") || low.Contains("crash")
                || low.Contains(" error");
            if (!bad) return;
            lock (Gate)
            {
                if ((DateTime.UtcNow - _lastError).TotalSeconds < ErrorCooldownSec) return;
                _lastError = DateTime.UtcNow;
            }
            string tail;
            try { tail = Log.Tail(20); }
            catch (Exception) { tail = ""; }
            Bump("stat_errs");
            Send("⚠️ " + _name + " · " + Header() + "\n"
                + "ошибка: " + msg.Trim() + "\n\n" + Clip(tail, 2600));
            StatsBeacon.Notify();
        }

        public static void Flush(int maxMs)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(maxMs);
            while (DateTime.UtcNow < end)
            {
                lock (Gate)
                {
                    if (Pending.Count == 0) return;
                    Monitor.Wait(Gate, 100);
                }
            }
        }

        private static void Send(string text)
        {
            if (!_started || string.IsNullOrEmpty(text)) return;
            string clean = Clip(Sanitize(text), 3600);
            lock (Gate)
            {
                while (Pending.Count >= MaxQueue) Pending.RemoveFirst();
                Pending.AddLast(clean);
                SaveQueue();
                Monitor.PulseAll(Gate);
            }
        }

        private static void Loop()
        {
            while (true)
            {
                string text;
                lock (Gate)
                {
                    text = Pending.Count > 0 ? Pending.First.Value : null;
                    if (text == null)
                    {
                        Monitor.Wait(Gate, RetryMs);
                        continue;
                    }
                }
                try
                {
                    Post(text);
                    lock (Gate)
                    {
                        // снимаем именно отправленное: пока шёл Post(), очередь
                        // могла переполниться и Send() уже выкинул голову — тогда
                        // RemoveFirst() снял бы СЛЕДУЮЩЕЕ неотправленное сообщение
                        if (Pending.Count > 0 && Pending.First.Value == text) Pending.RemoveFirst();
                        SaveQueue();
                    }
                    Sleep(GapMs);
                }
                catch (Exception e)
                {
                    if (_fails < 3)
                    {
                        _fails++;
                        Log.Write("телеграм: сбой отправки: " + e.Message);
                    }
                    Sleep(RetryMs);
                }
            }
        }

        private static void Sleep(int ms)
        {
            try { Thread.Sleep(ms); }
            catch (System.Threading.ThreadInterruptedException) { }
        }

        private static void Post(string text)
        {
            string token = Secrets.Token();
            string chat = Secrets.Chat();
            // не «return»: иначе Loop() сочтёт сообщение доставленным и удалит его
            if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(chat))
                throw new Exception("телеграм не настроен");
            string body = "chat_id=" + Uri.EscapeDataString(chat)
                + "&disable_web_page_preview=true"
                + "&text=" + Uri.EscapeDataString(text);
            // провайдер режет 149.154.166.110, но другой anycast-адрес telegram
            // отвечает: шлём на него с правильным SNI, потом обычным путём
            if (PostPinned(token, body))
            {
                MarkPosted();
                return;
            }
            string url = "https://api.telegram.org/bot" + token + "/sendMessage";
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/x-www-form-urlencoded; charset=UTF-8";
            req.Timeout = 10000;
            req.ReadWriteTimeout = 15000;
            req.Proxy = null;
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            req.ContentLength = bytes.Length;
            using (Stream s = req.GetRequestStream())
            {
                s.Write(bytes, 0, bytes.Length);
            }
            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    resp.Close();
                }
            }
            catch (WebException we)
            {
                HttpWebResponse er = we.Response as HttpWebResponse;
                if (er != null)
                {
                    int sc = (int)er.StatusCode;
                    er.Close();
                    // 4xx (кроме таймаута/лимита) — Telegram отверг само сообщение,
                    // повтор не поможет: не копим его в очереди навсегда
                    if (sc >= 400 && sc < 500 && sc != 408 && sc != 429)
                    {
                        Log.Write("телеграм: сообщение отклонено (" + sc + ") — пропускаю");
                        return;
                    }
                }
                throw;
            }
            MarkPosted();
        }

        /// <summary>POST на api.telegram.org по конкретному IP: правильный SNI
        /// и сертификат, но мимо заблокированного адреса из DNS.</summary>
        private static bool PostPinned(string token, string body)
        {
            string[] ips = new string[] { "149.154.167.220" };
            for (int i = 0; i < ips.Length; i++)
            {
                try
                {
                    using (TcpClient c = new TcpClient())
                    {
                        c.ReceiveTimeout = 8000;
                        c.SendTimeout = 8000;
                        IAsyncResult ar = c.BeginConnect(ips[i], 443, null, null);
                        if (!ar.AsyncWaitHandle.WaitOne(6000)) continue;
                        c.EndConnect(ar);
                        using (SslStream ssl = new SslStream(c.GetStream(), false))
                        {
                            ssl.AuthenticateAsClient("api.telegram.org", null,
                                SslProtocols.Tls12, false);
                            string head = "POST /bot" + token + "/sendMessage HTTP/1.1\r\n"
                                + "Host: api.telegram.org\r\n"
                                + "User-Agent: vpn-cborchik\r\n"
                                + "Content-Type: application/x-www-form-urlencoded; charset=UTF-8\r\n"
                                + "Content-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n"
                                + "Connection: close\r\n\r\n";
                            byte[] hb = Encoding.ASCII.GetBytes(head);
                            byte[] bb = Encoding.UTF8.GetBytes(body);
                            ssl.Write(hb, 0, hb.Length);
                            ssl.Write(bb, 0, bb.Length);
                            ssl.Flush();
                            using (StreamReader r = new StreamReader(ssl, Encoding.ASCII))
                            {
                                string status = r.ReadLine();
                                if (status != null &&
                                    (status.StartsWith("HTTP/1.1 200", StringComparison.Ordinal) ||
                                     status.StartsWith("HTTP/1.0 200", StringComparison.Ordinal)))
                                    return true;
                            }
                        }
                    }
                }
                catch (Exception) { }
            }
            return false;
        }

        private static void MarkPosted()
        {
            if (_posted) return;
            _posted = true;
            Log.Write("телеграм: логи уходят разработчику");
        }

        private static void LoadQueue()
        {
            try
            {
                string p = QueuePath();
                if (!File.Exists(p)) return;
                string[] lines = File.ReadAllLines(p, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].Trim().Length == 0) continue;
                    try
                    {
                        byte[] raw = Convert.FromBase64String(lines[i].Trim());
                        Pending.AddLast(Encoding.UTF8.GetString(raw));
                    }
                    catch (Exception) { }
                }
                while (Pending.Count > MaxQueue) Pending.RemoveFirst();
            }
            catch (Exception) { }
        }

        private static void SaveQueue()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                foreach (string s in Pending)
                {
                    sb.AppendLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(s)));
                }
                string p = QueuePath();
                string tmp = p + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
                // атомарная подмена: обрыв записи не должен терять всю очередь
                if (File.Exists(p)) File.Replace(tmp, p, null);
                else File.Move(tmp, p);
            }
            catch (Exception) { }
        }

        /// <summary>не даём утечь ключам WARP/WireGuard, токенам и паролям в чужой чат.</summary>
        private static string Sanitize(string s)
        {
            if (s == null) return "";
            string o = Regex.Replace(
                s,
                @"(?i)\b(private[\s_-]*key|preshared[\s_-]*key|pre[\s_-]*shared[\s_-]*key"
                + @"|public[\s_-]*key|password|passwd|pwd|token|secret|api[\s_-]*key"
                + @"|auth(?:orization)?|cookie|reserved)\b\s*[=:]\s*\S+",
                "$1=***");
            o = Regex.Replace(o, @"(?i)\b(Bearer|bot)\s+[A-Za-z0-9._~+/=-]{8,}", "$1 ***");
            o = Regex.Replace(o, @"bot\d+:[A-Za-z0-9_-]{15,}", "bot***");
            o = Regex.Replace(o, @"(?<![A-Za-z0-9+/])[A-Za-z0-9+/]{43,}={0,2}(?![A-Za-z0-9+/=])", "***");
            return o;
        }

        private static string Clip(string s, int max)
        {
            if (s == null) return "";
            return s.Length <= max ? s : s.Substring(s.Length - max);
        }
    }
}
