using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Cborchik
{
    /// <summary>
    /// Использование VPN: суммарный трафик и время в туннеле, минуты по часам
    /// суток и по дням (календарь), самая долгая сессия, последний сервер.
    /// Копится в памяти и сбрасывается в settings.ini раз в 30 с при активном
    /// туннеле, на остановке и на выходе — settings.ini переписывается целиком
    /// на каждый Set, поэтому писать его каждый тик нельзя.
    /// Поля для бекона отдаёт Fill (ключи совпадают с Android-версией).
    /// </summary>
    internal static class Usage
    {
        private sealed class Day
        {
            public int Sec;      // секунды в туннеле за день
            public long Rx, Tx;  // байты за день
        }

        private const int KeepDays = 40;
        private const int SaveGapSec = 30;

        private static readonly object Gate = new object();
        private static readonly int[] Hours = new int[24]; // секунды по часам суток
        private static readonly Dictionary<string, Day> Days = new Dictionary<string, Day>();
        private static bool loaded;
        private static bool wasUp;
        private static long totRx, totTx, totSec, bestSec;
        private static string lastSrv = "";
        private static DateTime lastSave = DateTime.MinValue;

        private static void Load()
        {
            if (loaded) return;
            loaded = true;
            totRx = ParseLong(Store.Get("use_rx", ""));
            totTx = ParseLong(Store.Get("use_tx", ""));
            totSec = ParseLong(Store.Get("use_sec", ""));
            bestSec = ParseLong(Store.Get("use_best", ""));
            lastSrv = Store.Get("use_srv", "");
            int[] h = ParseHours(Store.Get("use_hours", ""));
            for (int i = 0; i < 24 && i < h.Length; i++) Hours[i] = h[i];
            string[] parts = (Store.Get("use_days", "") ?? "").Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i];
                Day d = ParseDay(p);
                if (d != null) Days[p.Substring(0, 8)] = d;
            }
        }

        private static long ParseLong(string s)
        {
            long v;
            return long.TryParse((s ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        private static int[] ParseHours(string s)
        {
            int[] outv = new int[24];
            string[] a = (s ?? "").Split(',');
            for (int i = 0; i < 24 && i < a.Length; i++)
            {
                int v;
                if (int.TryParse(a[i], out v) && v > 0) outv[i] = v;
            }
            return outv;
        }

        private static Day ParseDay(string part)
        {
            if (string.IsNullOrEmpty(part) || part.Length < 9) return null;
            string[] a = part.Substring(9).Split(':');
            Day d = new Day();
            int sec;
            if (!int.TryParse(a[0], out sec) || sec < 0) return null;
            d.Sec = sec;
            d.Rx = a.Length > 1 ? ParseLong(a[1]) : 0;
            d.Tx = a.Length > 2 ? ParseLong(a[2]) : 0;
            return d;
        }

        private static string DayKey(DateTime t)
        {
            return t.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        }

        /// <summary>тик туннеля: дельта байтов и секунд за ~1 с (UI-поток).</summary>
        public static void Add(long rx, long tx, double sec)
        {
            if (rx < 0) rx = 0;
            if (tx < 0) tx = 0;
            if (sec < 0) sec = 0;
            if (rx == 0 && tx == 0 && sec < 0.01) return;
            lock (Gate)
            {
                Load();
                DateTime now = DateTime.Now;
                totRx += rx;
                totTx += tx;
                totSec += (long)Math.Round(sec);
                Hours[now.Hour] += (int)Math.Round(sec);
                string key = DayKey(now);
                Day d;
                if (!Days.TryGetValue(key, out d)) { d = new Day(); Days[key] = d; }
                d.Sec += (int)Math.Round(sec);
                d.Rx += rx;
                d.Tx += tx;
            }
        }

        /// <summary>продолжительность текущей сессии и имя сервера (раз в ~5 тиков).</summary>
        public static void Session(double curSec, string srv)
        {
            lock (Gate)
            {
                Load();
                if (curSec > bestSec) bestSec = (long)Math.Round(curSec);
                if (!string.IsNullOrEmpty(srv) && srv != lastSrv)
                {
                    lastSrv = srv;
                    lastSave = DateTime.MinValue; // смена сервера — сохраняем сразу
                }
            }
        }

        /// <summary>следим за переходом туннеля вверх/вниз: на остановке сохраняем.</summary>
        public static void NoteState(bool up)
        {
            lock (Gate)
            {
                if (wasUp && !up) Save(true);
                wasUp = up;
            }
        }

        /// <summary>сброс в settings.ini (не чаще SaveGapSec, кроме force).</summary>
        public static void Save(bool force)
        {
            lock (Gate)
            {
                Load();
                DateTime now = DateTime.UtcNow;
                if (!force && (now - lastSave).TotalSeconds < SaveGapSec) return;
                lastSave = now;
                Store.Set("use_rx", totRx.ToString(CultureInfo.InvariantCulture));
                Store.Set("use_tx", totTx.ToString(CultureInfo.InvariantCulture));
                Store.Set("use_sec", totSec.ToString(CultureInfo.InvariantCulture));
                Store.Set("use_best", bestSec.ToString(CultureInfo.InvariantCulture));
                Store.Set("use_srv", lastSrv ?? "");
                StringBuilder hb = new StringBuilder();
                for (int i = 0; i < 24; i++)
                {
                    if (i > 0) hb.Append(',');
                    hb.Append(Hours[i]);
                }
                Store.Set("use_hours", hb.ToString());
                List<string> keys = new List<string>(Days.Keys);
                keys.Sort();
                // старые дни выбрасываем: держим последние KeepDays дат
                int from = Math.Max(0, keys.Count - KeepDays);
                for (int i = 0; i < from; i++) Days.Remove(keys[i]);
                StringBuilder db = new StringBuilder();
                for (int i = from; i < keys.Count; i++)
                {
                    Day d = Days[keys[i]];
                    if (d.Sec <= 0 && d.Rx <= 0 && d.Tx <= 0) continue;
                    if (db.Length > 0) db.Append(';');
                    db.Append(keys[i]).Append(':').Append(d.Sec)
                      .Append(':').Append(d.Rx).Append(':').Append(d.Tx);
                }
                Store.Set("use_days", db.ToString());
            }
        }

        /// <summary>поля для бекона статистики (совместно с Android: ur/ut/us/hh/cal/ld/sv).</summary>
        public static void Fill(Dictionary<string, object> d)
        {
            lock (Gate)
            {
                Load();
                d["ur"] = totRx;
                d["ut"] = totTx;
                d["us"] = totSec;
                d["ld"] = bestSec;
                d["sv"] = lastSrv ?? "";
                StringBuilder hb = new StringBuilder();
                for (int i = 0; i < 24; i++)
                {
                    if (i > 0) hb.Append(',');
                    hb.Append(Hours[i]);
                }
                d["hh"] = hb.ToString();
                List<string> keys = new List<string>(Days.Keys);
                keys.Sort();
                StringBuilder db = new StringBuilder();
                for (int i = 0; i < keys.Count; i++)
                {
                    Day day = Days[keys[i]];
                    if (day.Sec <= 0 && day.Rx <= 0 && day.Tx <= 0) continue;
                    if (db.Length > 0) db.Append(';');
                    db.Append(keys[i]).Append(':').Append(day.Sec)
                      .Append(':').Append(day.Rx).Append(':').Append(day.Tx);
                }
                d["cal"] = db.ToString();
            }
        }
    }
}
