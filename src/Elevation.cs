using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;

namespace Cborchik
{
    // Повышение прав без UAC: один раз (первый запуск) создаём задачу планировщика
    // с RunLevel=HighestAvailable и без триггеров. Дальше неадминская копия exe
    // просто дергает "schtasks /run" — новая копия стартует уже с правами админа
    // и без запроса "разрешить".
    internal static class Elevation
    {
        public const string TaskName = "vpn-cborchik";

        public static bool IsAdmin()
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

        private static string SchTasks(string args, int timeoutMs, out int code)
        {
            code = -1;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    StringBuilder ob = new StringBuilder();
                    StringBuilder eb = new StringBuilder();
                    p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (ob) ob.AppendLine(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (eb) eb.AppendLine(e.Data); };
                    p.Start();
                    // читаем пайпы асинхронно: иначе ReadToEnd съедает весь таймаут
                    // и дедлочится, когда дочерний процесс забивает stderr
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch (Exception) { }
                        try { p.WaitForExit(2000); } catch (Exception) { }
                        return "";
                    }
                    p.WaitForExit();
                    code = p.ExitCode;
                    lock (ob) lock (eb) return ob.ToString() + eb.ToString();
                }
            }
            catch (Exception ex) { return ex.Message; }
        }

        public static string RegisteredCommand()
        {
            int code;
            string xml = SchTasks("/query /tn \"" + TaskName + "\" /xml ONE", 10000, out code);
            if (code != 0 || xml.Length == 0) return null;
            int a = xml.IndexOf("<Command>", StringComparison.OrdinalIgnoreCase);
            int b = xml.IndexOf("</Command>", StringComparison.OrdinalIgnoreCase);
            if (a < 0 || b < a) return null;
            string cmd = xml.Substring(a + 9, b - a - 9).Trim();
            return cmd.Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"");
        }

        public static bool TaskExists()
        {
            return !string.IsNullOrEmpty(RegisteredCommand());
        }

        public static bool RunTask()
        {
            int code;
            string o = SchTasks("/run /tn \"" + TaskName + "\"", 15000, out code);
            if (code != 0)
            {
                Log.Write("schtasks run: rc=" + code + " " + o.Trim());
                return false;
            }
            return true;
        }

        public static bool RegisterTask()
        {
            string exe = Application.ExecutablePath;
            string user = WindowsIdentity.GetCurrent().Name;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-16\"?>");
            sb.AppendLine("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">");
            sb.AppendLine("  <RegistrationInfo>");
            sb.AppendLine("    <Description>vpn-cborchik elevation broker</Description>");
            sb.AppendLine("  </RegistrationInfo>");
            sb.AppendLine("  <Triggers />");
            sb.AppendLine("  <Principals>");
            sb.AppendLine("    <Principal id=\"Author\">");
            sb.AppendLine("      <UserId>" + Escape(user) + "</UserId>");
            sb.AppendLine("      <LogonType>InteractiveToken</LogonType>");
            sb.AppendLine("      <RunLevel>HighestAvailable</RunLevel>");
            sb.AppendLine("    </Principal>");
            sb.AppendLine("  </Principals>");
            sb.AppendLine("  <Settings>");
            sb.AppendLine("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>");
            sb.AppendLine("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
            sb.AppendLine("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
            sb.AppendLine("    <AllowHardTerminate>true</AllowHardTerminate>");
            sb.AppendLine("    <StartWhenAvailable>false</StartWhenAvailable>");
            sb.AppendLine("    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>");
            sb.AppendLine("    <AllowStartOnDemand>true</AllowStartOnDemand>");
            sb.AppendLine("    <Enabled>true</Enabled>");
            sb.AppendLine("    <Hidden>false</Hidden>");
            sb.AppendLine("    <RunOnlyIfIdle>false</RunOnlyIfIdle>");
            sb.AppendLine("    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
            sb.AppendLine("    <Priority>7</Priority>");
            sb.AppendLine("  </Settings>");
            sb.AppendLine("  <Actions Context=\"Author\">");
            sb.AppendLine("    <Exec>");
            sb.AppendLine("      <Command>" + Escape(exe) + "</Command>");
            sb.AppendLine("    </Exec>");
            sb.AppendLine("  </Actions>");
            sb.AppendLine("</Task>");

            string tmp = Path.Combine(Path.GetTempPath(), "vpn-cborchik-task.xml");
            File.WriteAllText(tmp, sb.ToString(), Encoding.Unicode);
            int code;
            string o = SchTasks("/create /tn \"" + TaskName + "\" /xml \"" + tmp + "\" /f", 20000, out code);
            try { File.Delete(tmp); } catch (Exception) { }
            if (code != 0)
            {
                Log.Write("schtasks create: rc=" + code + " " + o.Trim());
                return false;
            }
            Log.Write("задача повышения прав зарегистрирована: " + exe);
            return true;
        }

        public static bool EnsureRegistered()
        {
            string cur = Application.ExecutablePath;
            string reg = RegisteredCommand();
            if (reg != null && string.Equals(reg, cur, StringComparison.OrdinalIgnoreCase)) return true;
            return RegisterTask();
        }

        // можно ли поднять себя без UAC
        public static bool TrySilentElevate()
        {
            string cur = Application.ExecutablePath;
            string reg = RegisteredCommand();
            if (reg == null) return false;
            if (!string.Equals(reg, cur, StringComparison.OrdinalIgnoreCase)) return false;
            return RunTask();
        }

        // Защита от петли запусков: если задача vpn-cborchik по какой-то причине
        // стартует процесс БЕЗ прав администратора, неадминская копия снова зовёт
        // schtasks /run — и так до бесконечности. Метка живёт 20 с: увидели её
        // в неадминском процессе — значит попытка повышения только что была и
        // не сработала, выходим с сообщением вместо нового витка.
        private static string ElevateMarker()
        {
            return Path.Combine(Store.Root(), "elevate_try.txt");
        }

        public static bool ElevateLoopDetected()
        {
            try
            {
                string p = ElevateMarker();
                if (!File.Exists(p)) return false;
                return (DateTime.UtcNow - File.GetLastWriteTimeUtc(p)).TotalSeconds <= 20;
            }
            catch (Exception) { return false; }
        }

        public static void MarkElevateAttempt()
        {
            try { File.WriteAllText(ElevateMarker(), DateTime.UtcNow.Ticks.ToString()); }
            catch (Exception) { }
        }

        public static void ClearElevateAttempt()
        {
            try { File.Delete(ElevateMarker()); }
            catch (Exception) { }
        }

        private static string Escape(string s)
        {
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }
    }
}
