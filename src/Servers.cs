using System;

namespace Cborchik
{
    /// <summary>
    /// Серверы БС — ровно тот список, что показывает телефон:
    /// gfvpn.server.selection.json → backendGroups, названия стран по-русски + номер группы.
    /// (RU0 → «Россия N», HK0 → «Гонконг N» и т.д.)
    /// </summary>
    internal static class Servers
    {
        public sealed class Srv
        {
            public readonly string Tag;
            public readonly string Base;
            public readonly string Title;
            public readonly int Num;

            public Srv(string tag, string baseCode, string title, int num)
            {
                Tag = tag;
                Base = baseCode;
                Title = title;
                Num = num;
            }
        }

        // режимы выбора сервера, как в телефоне
        public static readonly string[] Modes = new string[] { "auto", "performance", "reliability", "whitelist-ru" };
        public static readonly string[] ModeTitles = new string[] { "АВТО", "БЫСТРЕЕ", "НАДЁЖНО", "БЕЛЫЙ СПИСОК" };

        public static readonly Srv[] All = new Srv[]
        {
            new Srv("BR1", "BR", "Бразилия 1", 1),
            new Srv("GB1", "GB", "Великобритания 1", 1),
            new Srv("DE7", "DE", "Германия 1", 1),
            new Srv("HK03", "HK", "Гонконг 1", 1),
            new Srv("HK04", "HK", "Гонконг 2", 2),
            new Srv("HK05", "HK", "Гонконг 3", 3),
            new Srv("DK2", "DK", "Дания 1", 1),
            new Srv("IN1", "IN", "Индия 1", 1),
            new Srv("LU1", "LU", "Люксембург 1", 1),
            new Srv("NL3", "NL", "Нидерланды 1", 1),
            new Srv("NL4", "NL", "Нидерланды 2", 2),
            new Srv("NL5", "NL", "Нидерланды 3", 3),
            new Srv("NL6", "NL", "Нидерланды 4", 4),
            new Srv("NL7", "NL", "Нидерланды 5", 5),
            new Srv("NL8", "NL", "Нидерланды 6", 6),
            new Srv("PL1", "PL", "Польша 1", 1),
            new Srv("RU1", "RU", "Россия 1", 1),
            new Srv("RU02", "RU", "Россия 2", 2),
            new Srv("RU03", "RU", "Россия 3", 3),
            new Srv("RU05", "RU", "Россия 4", 4),
            new Srv("RU010", "RU", "Россия 5", 5),
            new Srv("RU011", "RU", "Россия 6", 6),
            new Srv("RU012", "RU", "Россия 7", 7),
            new Srv("RU013", "RU", "Россия 8", 8),
            new Srv("RU015", "RU", "Россия 9", 9),
            new Srv("RU016", "RU", "Россия 10", 10),
            new Srv("RU017", "RU", "Россия 11", 11),
            new Srv("RU018", "RU", "Россия 12", 12),
            new Srv("RU019", "RU", "Россия 13", 13),
            new Srv("RU020", "RU", "Россия 14", 14),
            new Srv("RO1", "RO", "Румыния 1", 1),
            new Srv("SG01", "SG", "Сингапур 1", 1),
            new Srv("SG02", "SG", "Сингапур 2", 2),
            new Srv("SG03", "SG", "Сингапур 3", 3),
            new Srv("SG5", "SG", "Сингапур 4", 4),
            new Srv("SG6", "SG", "Сингапур 5", 5),
            new Srv("SG8", "SG", "Сингапур 6", 6),
            new Srv("SG9", "SG", "Сингапур 7", 7),
            new Srv("SG10", "SG", "Сингапур 8", 8),
            new Srv("SG11", "SG", "Сингапур 9", 9),
            new Srv("SG12", "SG", "Сингапур 10", 10),
            new Srv("US3", "US", "США 1", 1),
            new Srv("US4", "US", "США 2", 2),
            new Srv("FI1", "FI", "Финляндия 1", 1),
            new Srv("FI2", "FI", "Финляндия 2", 2),
            new Srv("FI3", "FI", "Финляндия 3", 3),
            new Srv("FR4", "FR", "Франция 1", 1),
            new Srv("FR6", "FR", "Франция 2", 2),
            new Srv("CH1", "CH", "Швейцария 1", 1),
            new Srv("CH2", "CH", "Швейцария 2", 2),
            new Srv("CH3", "CH", "Швейцария 3", 3),
            new Srv("EE1", "EE", "Эстония 1", 1),
            new Srv("EE2", "EE", "Эстония 2", 2),
            new Srv("JP7", "JP", "Япония 1", 1),
            new Srv("JP14", "JP", "Япония 2", 2),
            new Srv("JP15", "JP", "Япония 3", 3),
            new Srv("JP17", "JP", "Япония 4", 4)
        };

        public static Srv Find(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return null;
            for (int i = 0; i < All.Length; i++)
                if (string.Equals(All[i].Tag, tag, StringComparison.OrdinalIgnoreCase)) return All[i];
            return null;
        }

        public static int IndexOf(string tag)
        {
            for (int i = 0; i < All.Length; i++)
                if (string.Equals(All[i].Tag, tag, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        public static string TitleOf(string tag)
        {
            Srv s = Find(tag);
            return s != null ? s.Title : tag;
        }

        public static bool IsMode(string code)
        {
            for (int i = 0; i < Modes.Length; i++)
                if (string.Equals(Modes[i], code, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static string ModeTitle(string code)
        {
            for (int i = 0; i < Modes.Length; i++)
                if (string.Equals(Modes[i], code, StringComparison.OrdinalIgnoreCase)) return ModeTitles[i];
            return null;
        }

        /// <summary>подпись выбранного: режим или сервер</summary>
        public static string Label(string code)
        {
            string m = ModeTitle(code);
            if (m != null) return m;
            Srv s = Find(code);
            return s != null ? s.Title : "Автоматически";
        }

        public static string RandomTag(Random rnd)
        {
            return All[rnd.Next(All.Length)].Tag;
        }
    }
}
