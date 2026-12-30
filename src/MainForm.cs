using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Cborchik
{
    internal static class C
    {
        public static readonly Color BgTop = Color.FromArgb(5, 7, 15);
        public static readonly Color BgBottom = Color.FromArgb(1, 2, 8);
        public static readonly Color Neon = Color.FromArgb(78, 205, 196);
        public static readonly Color Hot = Color.FromArgb(75, 255, 216);
        public static readonly Color Text = Color.FromArgb(191, 233, 226);
        public static readonly Color Bright = Color.FromArgb(233, 255, 251);
        public static readonly Color Dim = Color.FromArgb(138, 160, 176);
        public static readonly Color Faint = Color.FromArgb(93, 102, 107);
        public static readonly Color Card = Color.FromArgb(10, 17, 24);
        public static readonly Color Edge = Color.FromArgb(27, 58, 64);
        public static readonly Color Purple = Color.FromArgb(138, 123, 255);
        public static readonly Color GreenDim = Color.FromArgb(138, 170, 152);
        public static readonly Color Red = Color.FromArgb(255, 86, 110);
        public static readonly Color Amber = Color.FromArgb(243, 201, 105);
    }

    internal static class U
    {
        public static Color A(Color c, int alpha)
        {
            if (alpha < 0) alpha = 0;
            if (alpha > 255) alpha = 255;
            return Color.FromArgb(alpha, c.R, c.G, c.B);
        }

        public static int Clamp(int v, int lo, int hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        public static GraphicsPath Round(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            int d = rad * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d < 2) d = 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static string Rate(long bytesPerSec)
        {
            if (bytesPerSec < 0) return "—";
            if (bytesPerSec < 1024) return bytesPerSec + " Б/с";
            if (bytesPerSec < 1024 * 1024)
                return (bytesPerSec / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " КБ/с";
            return (bytesPerSec / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " МБ/с";
        }

        public static string Size(long bytes)
        {
            if (bytes < 0) return "—";
            if (bytes < 1024) return bytes + " Б";
            if (bytes < 1024L * 1024) return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " КБ";
            if (bytes < 1024L * 1024 * 1024) return (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " МБ";
            return (bytes / 1073741824.0).ToString("0.00", CultureInfo.InvariantCulture) + " ГБ";
        }

        public static string Ping(long ms)
        {
            return ms < 0 ? "—" : ms + " мс";
        }

        public static string Uptime(TimeSpan t)
        {
            if (t.TotalSeconds < 0) t = TimeSpan.Zero;
            long sec = (long)t.TotalSeconds;
            long h = sec / 3600;
            long m = (sec % 3600) / 60;
            long s = sec % 60;
            if (h > 0) return h + ":" + m.ToString("00") + ":" + s.ToString("00");
            return m.ToString("00") + ":" + s.ToString("00");
        }
    }

    internal sealed class Canvas : Control
    {
        private readonly MainForm _app;

        public Canvas(MainForm app)
        {
            _app = app;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Fill;
            BackColor = C.BgBottom;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            _app.PaintAll(e.Graphics, Width, Height);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right) _app.PointerRight(e.X, e.Y);
            else _app.PointerDown(e.X, e.Y);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _app.PointerMove(e.X, e.Y);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _app.PointerUp(e.X, e.Y);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _app.PointerWheel(e.Delta);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _app.PointerLeave();
        }
    }

    internal sealed class Hit
    {
        public Rectangle R;
        public string Id;
    }

    internal sealed class MainForm : Form
    {
        private enum St { Idle, Busy, Up }

        private const int NavH = 54;

        private St _state = St.Idle;
        private int _tab;
        private int _warpPage;
        private string _upName = "";
        private string _sel = "";
        private string _lastConnName = "";
        /// <summary>номер попытки: отмена инкрементит его, и старый поток
        /// подключения видит, что он уже не актуален (общий _cancel сбрасывался
        /// новым коннектом, и два потока ставили службу одновременно).</summary>
        private volatile int _runId;
        private volatile bool _starting;
        private string _server = "auto";
        private string _warpCountry = "random";
        /// <summary>сдвиг ленты стран WARP: как HorizontalScrollView на телефоне</summary>
        private int _warpChipX;
        private int _warpChipTotal;
        /// <summary>перетаскивание ленты стран мышью, как HorizontalScrollView</summary>
        private bool _stripDrag;
        private int _dragStartX;
        private int _dragBase;
        private string _dragChipId;
        /// <summary>генерация стран/ключа: второй поток не пишет те же файлы</summary>
        private int _genBusy;
        /// <summary>ручная проверка обновлений: без флага два клика качают два zip</summary>
        private int _updBusy;
        /// <summary>телеметрия в настройках, обновляется раз в секунду</summary>
        private long _telMb;
        private int _telThreads;
        /// <summary>результат последней проверки обновлений для вкладки НАСТРОЙКИ</summary>
        private string _updStatus = "обновления: авто";

        private long _rx, _tx, _prevRx, _prevTx;
        private DateTime _prevTs = DateTime.Now;
        private DateTime _upSince = DateTime.Now;
        private long _down, _up;
        private long _peakDown, _peakUp;
        private long _ping = -1;
        private int _pingBusy;
        private int _tick;
        private int _frame;
        /// <summary>время старта приложения для UPTIME на панели телеметрии</summary>
        private readonly DateTime _boot = DateTime.Now;

        /// <summary>флаг отмены текущего подключения (тап по кнопке в состоянии Busy)</summary>
        private volatile bool _cancel;
        /// <summary>имя сервиса, который поднимает текущая попытка (для отмены)</summary>
        private string _pendingName = "";
        /// <summary>когда началось подключение — сторож против зависшего Busy</summary>
        private DateTime _busySince = DateTime.MinValue;
        /// <summary>сторож интернета: занят ли фоновый NetOk-замер и счётчик провалов</summary>
        private int _netBusy;
        private int _netFails;

        private readonly List<Hit> _hits = new List<Hit>();
        private string _hover = "";
        private string _toast = "";
        private DateTime _toastTs = DateTime.MinValue;
        private readonly int[] _scroll = new int[4];
        private readonly int[] _contentH = new int[4];

        private Bitmap _bg;
        private Canvas _canvas;
        private System.Windows.Forms.Timer _anim, _ui;
        private NotifyIcon _tray;
        private Icon _icon;

        private string _logText = "";
        private string[] _confNames = new string[0];
        private readonly Dictionary<string, long> _confPing = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        // разброс пинга (max-min по серии замеров) — второй критерий выбора узла
        private readonly Dictionary<string, long> _confJit = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private DateTime _pingTs = DateTime.MinValue;
        // флаги стран: PNG рядом с exe, грузим один раз
        private readonly Dictionary<string, Image> _flagCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        private int _pingAllBusy;

        // режимы выбора узла на ПК: страна БС тут ни при чём, выбираем по пингу
        private static readonly string[] ModeCodes = new string[] { "auto", "performance", "reliability" };
        private static readonly string[] ModeCaptions = new string[] { "АВТО", "БЫСТРЕЕ", "НАДЁЖНО" };

        // кеш выбранного профиля (не дёргаем диск и awg на каждый кадр)
        private string _peerText = "—";
        private string _preview = "—";
        private int _pMtu = 1280, _pPort = 2408;
        private string _pDns = "1.1.1.1, 1.0.0.1";

        // график трафика
        private readonly long[] _histDown = new long[72];
        private readonly long[] _histUp = new long[72];
        private int _histPos;

        // матрица
        private float[] _mx, _my, _mspd;
        private int _mcols;
        private Random _rnd = new Random(0xC0FFEE);
        private const string Glyphs = "01ABCDEF<>{}[]#$%&*+/=ﾊﾐﾋｰｳｼﾅﾓﾆｻﾜﾂｵﾘｱﾎﾃﾏｹﾒｴｶｷﾑﾕﾗｾﾈｽﾀﾇﾍ";

        // звёзды
        private float[] _sx, _sy, _sph, _sspd;
        private int[] _sr;
        private int _scount;

        private Font fBrand, fChip, fInstr, fNode, fTraffic, fLabel, fValue, fTitle, fSub, fBtn, fNav, fMono, fMicro, fFooter, fRow;

        public MainForm()
        {
            Text = "vpn-cborchik";
            ClientSize = new Size(400, 780);
            BackColor = C.BgBottom;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            Font = new Font("Consolas", 9f);

            fBrand = new Font("Consolas", 15f, FontStyle.Bold);
            fChip = new Font("Consolas", 8f, FontStyle.Bold);
            fInstr = new Font("Consolas", 10.5f, FontStyle.Bold);
            fNode = new Font("Consolas", 8.5f, FontStyle.Regular);
            fTraffic = new Font("Consolas", 9.8f, FontStyle.Bold);
            fLabel = new Font("Consolas", 7.4f, FontStyle.Regular);
            fValue = new Font("Consolas", 8.3f, FontStyle.Bold);
            fTitle = new Font("Consolas", 12f, FontStyle.Bold);
            fSub = new Font("Consolas", 8f, FontStyle.Regular);
            fBtn = new Font("Consolas", 8.4f, FontStyle.Bold);
            fNav = new Font("Consolas", 7.5f, FontStyle.Bold);
            fMono = new Font("Consolas", 7.4f, FontStyle.Regular);
            fMicro = new Font("Consolas", 7f, FontStyle.Regular);
            fFooter = new Font("Consolas", 8.5f, FontStyle.Bold);
            fRow = new Font("Consolas", 11.5f, FontStyle.Bold);

            _icon = LoadIcon();
            Icon = _icon;

            _canvas = new Canvas(this);
            Controls.Add(_canvas);
            EnsureTray();

            _anim = new System.Windows.Forms.Timer();
            _anim.Interval = 40;
            _anim.Tick += delegate { Animate(); };
            _anim.Start();

            _ui = new System.Windows.Forms.Timer();
            _ui.Interval = 1000;
            _ui.Tick += delegate { Tick(); };
            _ui.Start();

            EnsureShortcut();
            Log.Write("--- старт ui, версия " + Program.Version() + ", движок=" + (Engine.Present() ? "ok" : "нет"));
            Load += delegate { OnLoaded(); };
        }

        private void OnLoaded()
        {
            Store.EnsureSeedConfig();
            CleanupOldProfiles();
            _warpCountry = Store.Get("warp_country", "random");
            if (_warpCountry != "random" && !CountryNames.ContainsKey(_warpCountry))
                _warpCountry = "random";
            RefreshConfs();
            string last = Store.Get("config", "");
            if (last.Length > 0) _sel = last;
            if (_sel.Length == 0 && _confNames.Length > 0) _sel = _confNames[0];
            string srv = Store.Get("server", "auto");
            // старые коды стран БС (DE7 и т.п.) больше не режимы: сбрасываем в АВТО
            if (!IsMode(srv)) { srv = "auto"; Store.Set("server", "auto"); }
            _server = srv.Length > 0 ? srv : "auto";

            // подбор живого туннеля и сброс сети — в фоне: awg.exe show/sc/powershell
            // на UI-потоке давали стартовый фриз на десятки секунд
            Thread at = new Thread(delegate()
            {
                string live = null;
                try { live = Tunnel.Adopt(); } catch (Exception) { }
                if (live == null)
                {
                    // пока шёл Adopt(), пользователь мог уже начать подключаться или
                    // подключиться: сброс сети не должен снести новый туннель
                    if (_state == St.Idle && _upName.Length == 0 && _pendingName.Length == 0 && !_starting)
                        Engine.ResetNetwork();
                    return;
                }
                // handshake — не гарантия: если трафик не идёт, снимаем туннель и возвращаем сеть
                if (!Engine.NetOk(2500))
                {
                    Log.Write("живой туннель без интернета, снимаю " + live);
                    Tunnel.Stop(live);
                    Engine.ResetNetwork();
                    Ui(delegate { Toast("туннель был без интернета — снял, сеть вернул"); });
                    return;
                }
                Ui(delegate
                {
                    // пока проверяли, пользователь мог начать своё подключение
                    if (_state != St.Idle || _upName.Length > 0) return;
                    _upName = live;
                    _state = St.Up;
                    _upSince = DateTime.Now;
                    _sel = live;
                    _canvas.Invalidate();
                });
            });
            at.IsBackground = true;
            at.Start();
            // пинг узлов сразу при старте: к моменту, когда пользователь тянется
            // к кнопке, лучший узел уже выбран, а не через 10 секунд после клика
            EnsureCountryProfiles();
            PingAll();
            AutoUpdate(false);
            RefreshSelCache();
        }

        /// <summary>Иконку берём из exe (app.ico встроен при сборке), чтобы
        /// ярлык, окно и трей выглядели одинаково. Второй вариант — на случай
        /// запуска без ресурса (selftest из исходников).</summary>
        private Icon LoadIcon()
        {
            try
            {
                Icon i = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (i != null) return i;
            }
            catch (Exception) { }
            return SystemIcons.Application;
        }

        /// <summary>Ярлыки в меню Пуск и на рабочем столе всегда указывают на текущий exe.
        /// Раньше установка оставляла ярлык на C:\Program Files\..., а после переноса/удаления
        /// он вёл в пустоту и юзер запускал старую копию из загрузок — отсюда «есть обновление,
        /// но версия та же».</summary>
        private static void EnsureShortcut()
        {
            try
            {
                string exe = Application.ExecutablePath;
                string work = Path.GetDirectoryName(exe);
                string menu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "vpn-cborchik");
                Directory.CreateDirectory(menu);
                MakeLnk(Path.Combine(menu, "vpn-cborchik.lnk"), exe, work);
                string desk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "vpn-cborchik.lnk");
                MakeLnk(desk, exe, work);
            }
            catch (Exception ex) { Log.Write("ярлык: " + ex.Message); }
        }

        private static void MakeLnk(string path, string target, string work)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            object shell = Activator.CreateInstance(shellType);
            object lnk = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
            Type lt = lnk.GetType();
            lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { target });
            lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { work });
            lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, lnk, new object[] { target });
            lt.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { "vpn-cborchik — WARP/WireGuard VPN" });
            lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
        }

        private void EnsureTray()
        {
            _tray = new NotifyIcon();
            _tray.Icon = _icon;
            _tray.Text = "vpn-cborchik";
            _tray.Visible = true;
            ContextMenuStrip m = new ContextMenuStrip();
            m.Items.Add("показать", null, delegate { ShowUp(); });
            m.Items.Add("подключить / отключить", null, delegate { Toggle(); });
            m.Items.Add("сбросить сеть", null, delegate { ResetNet(); });
            m.Items.Add("выход", null, delegate { CloseApp(); });
            _tray.ContextMenuStrip = m;
            _tray.DoubleClick += delegate { ShowUp(); };
        }

        private void ShowUp()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                if (_tray != null)
                {
                    _tray.BalloonTipTitle = "vpn-cborchik";
                    _tray.BalloonTipText = "свернул в трей, туннель живёт";
                    _tray.ShowBalloonTip(2000);
                }
                return;
            }
            base.OnFormClosing(e);
        }

        private void CloseApp()
        {
            bool dirty = _state != St.Idle || _upName.Length > 0 || _pendingName.Length > 0;
            try
            {
                // незавершённое подключение + живой туннель: снимаем оба и
                // возвращаем сеть, иначе после выхода останемся без интернета
                _cancel = true;
                if (_state == St.Busy && _pendingName.Length > 0) Tunnel.Stop(_pendingName);
                if (_upName.Length > 0) Tunnel.Stop(_upName);
            }
            catch (Exception) { }
            // полный сброс — только если что-то было поднято: иначе обычный
            // выход ждал PowerShell/NetOk несколько лишних секунд
            try { if (dirty) Engine.ResetNetwork(); else Engine.FlushDns(); } catch (Exception) { }
            try { File.Delete(Path.Combine(Store.Root(), "alive.txt")); } catch (Exception) { }
            Usage.Save(true);
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
            Application.Exit();
        }

        /// <summary>Маршалит код в UI-поток. Фоновые потоки (NetOk, обновление, пинг)
        /// могут сработать уже после закрытия окна — тогда BeginInvoke кинул бы
        /// исключение на чужом потоке и уронил процесс. Здесь молча выходим.</summary>
        private void Ui(MethodInvoker m)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(m);
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        // ---------- ввод ----------

        public void PointerDown(int x, int y)
        {
            string id = HitAt(x, y);
            if (id == null) return;
            Log.Write("ui: клик " + x + "," + y + " -> " + id);
            // лента стран: тянется мышью, клик без движения выбирает страну
            if (_tab == 2 && _warpPage == 0
                && (id == "warpstrip" || id.StartsWith("wc:", StringComparison.Ordinal)))
            {
                _stripDrag = true;
                _dragStartX = x;
                _dragBase = _warpChipX;
                _dragChipId = id == "warpstrip" ? null : id;
                return;
            }
            if (id.StartsWith("tab:"))
            {
                _tab = int.Parse(id.Substring(4));
                Log.Write("ui: вкладка " + _tab);
                // WARP всегда открывается с ленты стран, а не там, где оставили
                if (_tab == 2) { _warpPage = 0; _scroll[2] = 0; }
                if (_tab == 3) RefreshLog();
                // узлы пингуем при входе на вкладку, если данные устарели
                if (_tab == 1 && (DateTime.Now - _pingTs).TotalSeconds > 60) PingAll();
                _canvas.Invalidate();
                return;
            }
            if (id.StartsWith("mode:"))
            {
                string mode = id.Substring(5);
                if (!IsMode(mode)) return;
                _server = mode;
                Store.Set("server", mode);
                bool picked = _state != St.Up && PickBest();
                _canvas.Invalidate();
                Toast("режим: " + ModeTitle(mode) + (picked
                    ? " · лучший: " + NodeLabel(BestName()) + " · " + PingText(BestName())
                    : " · пингую узлы"));
                return;
            }
            if (id.StartsWith("wp"))
            {
                WarpParam(id);
                return;
            }
            if (id.StartsWith("conf:"))
            {
                string name = id.Substring(5);
                _sel = name;
                Store.Set("config", _sel);
                RefreshSelCache();
                if (_state == St.Up && _upName == name) Toast("этот профиль уже подключён");
                else Toast("выбрано: " + NodeLabel(name) + " · подключи круглой кнопкой");
                _canvas.Invalidate();
                return;
            }
            switch (id)
            {
                case "power": Toggle(); break;
                case "pick": _tab = 1; _canvas.Invalidate(); break;
                case "connect": Toggle(); break;
                case "import": ImportConf(); break;
                case "paste": PasteConf(); break;
                case "warp": GenerateWarp(); break;
                case "warpconn": ConnectWarp(); break;
                case "countries": GenerateCountries(); break;
                case "random": PickRandomCountry(); break;
                case "show": ShowConf(); break;
                case "delete": DeleteConf(); break;
                case "refresh": RefreshConfs(); break;
                case "folder": OpenFolder(); break;
                case "reset": ResetNet(); break;
                case "update": AutoUpdate(true); break;
                case "logfile": OpenLog(); break;
                case "logcopy": CopyLog(); break;
                case "logclear": ClearLog(); break;
                case "pingall": PingAll(); break;
                case "params": ShowParams(); break;
                case "netwatch": Store.Set("netwatch", Store.Get("netwatch", "1") == "1" ? "0" : "1"); break;
            }
        }

        public void PointerRight(int x, int y)
        {
            string id = HitAt(x, y);
            if (id != null && id.StartsWith("conf:"))
            {
                _sel = id.Substring(5);
                Store.Set("config", _sel);
                RefreshSelCache();
                DeleteConf();
            }
        }

        public void PointerMove(int x, int y)
        {
            if (_stripDrag)
            {
                Cursor = Cursors.SizeWE;
                if (Math.Abs(x - _dragStartX) > 3)
                {
                    int max = Math.Max(0, _warpChipTotal - (ClientSize.Width - 24));
                    _warpChipX = U.Clamp(_dragBase - (x - _dragStartX), 0, max);
                    _canvas.Invalidate();
                }
                return;
            }
            string id = HitAt(x, y);
            if (id != _hover)
            {
                _hover = id == null ? "" : id;
                Cursor = id == null ? Cursors.Default : Cursors.Hand;
            }
        }

        public void PointerUp(int x, int y)
        {
            if (!_stripDrag) return;
            _stripDrag = false;
            Cursor = Cursors.Default;
            // короткий клик по чипу, а не перетаскивание
            if (Math.Abs(x - _dragStartX) <= 3 && _dragChipId != null
                && _dragChipId.StartsWith("wc:", StringComparison.Ordinal))
            {
                _warpCountry = _dragChipId.Substring(3);
                Store.Set("warp_country", _warpCountry);
                _canvas.Invalidate();
            }
            _dragChipId = null;
        }

        public void PointerWheel(int delta)
        {
            // над лентой стран колесо листает её вбок, как HorizontalScrollView
            if (_tab == 2 && _warpPage == 0 && _hover.Length > 0
                && (_hover == "warpstrip" || _hover.StartsWith("wc:", StringComparison.Ordinal)))
            {
                int max = Math.Max(0, _warpChipTotal - (ClientSize.Width - 24));
                _warpChipX = U.Clamp(_warpChipX - delta / 120 * 56, 0, max);
                _canvas.Invalidate();
                return;
            }
            int view = ClientSize.Height - NavH;
            int maxY = Math.Max(0, _contentH[_tab] - view);
            _scroll[_tab] -= delta / 120 * 44;
            _scroll[_tab] = U.Clamp(_scroll[_tab], 0, maxY);
            _canvas.Invalidate();
        }

        public void PointerLeave()
        {
            if (_hover != "") { _hover = ""; Cursor = Cursors.Default; }
        }

        private string HitAt(int x, int y)
        {
            // вкладки живут в нижней полосе и НЕ скроллятся. Раньше при
            // прокрутке y+scroll мог попасть в эту полосу, и клик в середине
            // экрана открывал WARP/настройки. Разделяем два слоя.
            // Canvas = клиентская область формы. MainForm.Height включал рамку
            // окна, и верхние ~40 px полосы вкладок считались контентом: клик
            // по вкладке попадал в строку сервера под ней.
            bool nav = y >= ClientSize.Height - NavH;
            int py = nav ? y : y + _scroll[_tab];
            for (int i = _hits.Count - 1; i >= 0; i--)
            {
                Hit h = _hits[i];
                bool hNav = h.Id != null && h.Id.StartsWith("tab:");
                if (hNav != nav) continue;
                if (h.R.Contains(x, py)) return h.Id;
            }
            return null;
        }

        private void Hot(string id, Rectangle r)
        {
            Hit h = new Hit();
            h.Id = id;
            h.R = r;
            _hits.Add(h);
        }

        // ---------- таймеры ----------

        private void Animate()
        {
            _frame++;
            if (!Visible) return;
            _canvas.Invalidate();
        }

        private void Tick()
        {
            _tick++;
            // переход туннеля вверх/вниз: на остановке Usage сбрасывает накопленное
            Usage.NoteState(_state == St.Up);
            Heartbeat();
            if (_tab == 3 && _tick % 2 == 0) RefreshLog();
            if (_tick % 3 == 0)
            {
                try
                {
                    using (Process p = Process.GetCurrentProcess())
                    {
                        _telMb = p.WorkingSet64 / 1048576;
                        _telThreads = p.Threads.Count;
                    }
                }
                catch (Exception) { }
            }

            // сторож зависшего подключения: если Busy висит дольше 2 минут
            // (зависший install/uninstall), принудительно отменяем и чистим сеть
            if (_state == St.Busy && _busySince != DateTime.MinValue
                    && (DateTime.Now - _busySince).TotalSeconds > 120)
            {
                Log.Write("сторож: подключение висит >120с, отменяю");
                _cancel = true;
                string stuck = _pendingName;
                _state = St.Idle;
                _upName = "";
                _pendingName = "";
                _busySince = DateTime.MinValue;
                _down = 0;
                _up = 0;
                Toast("подключение зависло — отменил, сеть вернул");
                _canvas.Invalidate();
                ThreadPool.QueueUserWorkItem(delegate(object o)
                {
                    try { if (!string.IsNullOrEmpty(stuck)) Tunnel.Stop(stuck); }
                    finally { Engine.ResetNetwork(); }
                });
            }

            if (_state == St.Up)
            {
                NetStats st = Engine.ReadStats(_upName);
                DateTime now = DateTime.Now;
                double sec = (now - _prevTs).TotalSeconds;
                if (sec < 0.2) sec = 1;
                long dr = st.Rx - _prevRx;
                long dt = st.Tx - _prevTx;
                if (dr < 0) dr = 0;
                if (dt < 0) dt = 0;
                _down = (long)(dr / sec);
                _up = (long)(dt / sec);
                _prevRx = st.Rx;
                _prevTx = st.Tx;
                _prevTs = now;
                _rx = st.Rx;
                _tx = st.Tx;
                if (!st.Up) { _down = 0; _up = 0; }

                // копилка использования VPN: байты/секунды тика, сессия и сервер.
                // Считаем только когда туннель реально поднят (st.Up), иначе время
                // тика попало бы в «в туннеле» при мгновенном сбое статов.
                if (st.Up)
                {
                    Usage.Add(dr, dt, sec);
                    if (_tick % 5 == 0)
                        Usage.Session((DateTime.Now - _upSince).TotalSeconds, NodeLabel(_upName));
                    if (_tick % 30 == 0) Usage.Save(false);
                }

                if (_down > _peakDown) _peakDown = _down;
                if (_up > _peakUp) _peakUp = _up;
                _histDown[_histPos] = _down;
                _histUp[_histPos] = _up;
                _histPos = (_histPos + 1) % _histDown.Length;

                if (_tick % 3 == 0 && Interlocked.CompareExchange(ref _pingBusy, 1, 0) == 0)
                {
                    ThreadPool.QueueUserWorkItem(delegate(object o)
                    {
                        try { _ping = Engine.PingTcp("1.1.1.1", 443, 2500); }
                        finally { Interlocked.Exchange(ref _pingBusy, 0); }
                    });
                }
                if (_tick % 4 == 0) _peerText = PeerOf(_upName);
                if (_tick % 5 == 0)
                {
                    string r = Engine.RunState(_upName);
                    if (r != "running")
                    {
                        Log.Write("сторож: туннель " + _upName + " состояние " + r);
                        string dead = _upName;
                        _state = St.Idle;
                        _upName = "";
                        _down = 0;
                        _up = 0;
                        _ping = -1;
                        _peerText = "—";
                        Toast("туннель отвалился, сеть сброшена");
                        _canvas.Invalidate();
                        // сброс сети — в фоне, чтобы не морозить UI на PowerShell
                        ThreadPool.QueueUserWorkItem(delegate(object o)
                        {
                            Engine.ResetNetwork();
                        });
                    }
                }
                // сторож интернета: раз в ~15 с короткий HTTP-запрос. Два провала
                // подряд у живого туннеля = трафик не идёт — снимаем и возвращаем сеть
                if (Store.Get("netwatch", "1") == "1" && _tick % 15 == 0
                        && Interlocked.CompareExchange(ref _netBusy, 1, 0) == 0)
                {
                    ThreadPool.QueueUserWorkItem(delegate(object o)
                    {
                        bool ok;
                        try { ok = Engine.NetOk(6000); }
                        finally { Interlocked.Exchange(ref _netBusy, 0); }
                        if (ok) { Interlocked.Exchange(ref _netFails, 0); return; }
                        if (Interlocked.Increment(ref _netFails) < 2) return;
                        Interlocked.Exchange(ref _netFails, 0);
                        Ui(delegate
                        {
                            if (_state != St.Up) return;
                            string tn = _upName;
                            _state = St.Idle;
                            _upName = "";
                            _down = 0;
                            _up = 0;
                            _ping = -1;
                            _peerText = "—";
                            _canvas.Invalidate();
                            ThreadPool.QueueUserWorkItem(delegate
                            {
                                Tunnel.Stop(tn);
                                Engine.ResetNetwork();
                                Ui(delegate { Toast("нет интернета — туннель снят, сеть вернул"); });
                            });
                        });
                    });
                }
            }
        }

        private void Heartbeat()
        {
            try
            {
                string root = Store.Root();
                File.WriteAllText(Path.Combine(root, "alive.txt"), DateTime.Now.Ticks.ToString());
                string quit = Path.Combine(root, "quit.flag");
                if (File.Exists(quit))
                {
                    try { File.Delete(quit); } catch (Exception) { }
                    CloseApp();
                    return;
                }
                string flag = Path.Combine(root, "show.flag");
                if (File.Exists(flag))
                {
                    try { File.Delete(flag); } catch (Exception) { }
                    ShowUp();
                }
                string tabf = Path.Combine(root, "tab.flag");
                if (File.Exists(tabf))
                {
                    try
                    {
                        int n;
                        if (int.TryParse(File.ReadAllText(tabf).Trim(), out n) && n >= 0 && n < 4)
                        {
                            _tab = n;
                            if (n == 3) RefreshLog();
                            _canvas.Invalidate();
                        }
                        File.Delete(tabf);
                    }
                    catch (Exception) { }
                }
                string clk = Path.Combine(root, "click.flag");
                if (File.Exists(clk))
                {
                    try
                    {
                        string[] parts = File.ReadAllText(clk).Trim().Split(',');
                        int x, y;
                        if (parts.Length == 2 && int.TryParse(parts[0].Trim(), out x) && int.TryParse(parts[1].Trim(), out y))
                            PointerDown(x, y);
                        File.Delete(clk);
                    }
                    catch (Exception) { }
                }
                string scf = Path.Combine(root, "scroll.flag");
                if (File.Exists(scf))
                {
                    try
                    {
                        int n;
                        if (int.TryParse(File.ReadAllText(scf).Trim(), out n))
                        {
                            int view = ClientSize.Height - NavH;
                            int max = Math.Max(0, _contentH[_tab] - view);
                            _scroll[_tab] = U.Clamp(n, 0, max);
                            _canvas.Invalidate();
                        }
                        File.Delete(scf);
                    }
                    catch (Exception) { }
                }
                // отладочный снимок окна в png: скриншот экрана не берёт окно,
                // когда оно за другими, а тут рисуем UI напрямую
                string shot = Path.Combine(root, "shot.flag");
                if (File.Exists(shot))
                {
                    try
                    {
                        using (Bitmap bmp = new Bitmap(ClientSize.Width, ClientSize.Height))
                        using (Graphics g = Graphics.FromImage(bmp))
                        {
                            PaintAll(g, ClientSize.Width, ClientSize.Height);
                            bmp.Save(Path.Combine(root, "shot.png"),
                                System.Drawing.Imaging.ImageFormat.Png);
                        }
                        File.Delete(shot);
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
        }

        private void Toast(string s)
        {
            _toast = s;
            _toastTs = DateTime.Now;
            Log.Write("ui: " + s);
            if (_tray != null)
            {
                _tray.BalloonTipTitle = "vpn-cborchik";
                _tray.BalloonTipText = s;
                _tray.ShowBalloonTip(2500);
            }
            if (_canvas != null) _canvas.Invalidate();
        }

        // ---------- действия ----------

        private void RefreshConfs()
        {
            string[] paths = Store.Configs();
            string[] names = new string[paths.Length];
            for (int i = 0; i < paths.Length; i++) names[i] = Path.GetFileNameWithoutExtension(paths[i]);
            _confNames = names;
            bool found = false;
            for (int i = 0; i < names.Length; i++) if (names[i] == _sel) found = true;
            if (!found) _sel = names.Length > 0 ? names[0] : "";
            RefreshSelCache();
        }

        private void RefreshSelCache()
        {
            string path = SelPath();
            _preview = Preview(path);
            if (path != null) Params(path, out _pMtu, out _pPort, out _pDns);
            else { _pMtu = 1280; _pPort = 2408; _pDns = "1.1.1.1, 1.0.0.1"; }
        }

        private string SelPath()
        {
            string[] paths = Store.Configs();
            for (int i = 0; i < paths.Length; i++)
                if (string.Equals(Path.GetFileNameWithoutExtension(paths[i]), _sel, StringComparison.OrdinalIgnoreCase)) return paths[i];
            return paths.Length > 0 ? paths[0] : null;
        }

        private void Toggle()
        {
            // тап во время подключения = отмена: раньше Busy просто игнорировал
            // нажатие, и «Подключение…» висело, пока Tunnel.Start не дойдёт до
            // конца (десятки секунд на перебор портов) — выглядело как вечное.
            if (_state == St.Busy) {
                _cancel = true;
                _runId++;
                _starting = false;
                // снимаем именно тот сервис, который поднимает текущая попытка:
                // _upName ещё пуст, пока коннект не завершился
                string tun = _pendingName;
                _state = St.Idle;
                _upName = "";
                _pendingName = "";
                _busySince = DateTime.MinValue;
                _down = 0;
                _up = 0;
                _canvas.Invalidate();
                Toast("отмена подключения...");
                // stop + сброс сети в фоне: на UI-потоке это замораживало окно
                // на десятки секунд (sc/ipconfig/powershell), и отмена «не работала»
                Thread ct = new Thread(delegate()
                {
                    try { Tunnel.StopAndReset(tun); }
                    catch (Exception ex) { Log.Write("отмена: сброс сети: " + ex.Message); }
                });
                ct.IsBackground = true;
                ct.Start();
                return;
            }
            if (_state == St.Up) { StopAsync(); return; }
            StartSelected();
        }

        private void StartSelected()
        {
            string path = SelPath();
            if (path == null) { Toast("нет конфигов: импортируй или создай warp"); return; }
            if (!Engine.Present()) { Toast("движок не найден: " + Engine.Dir()); return; }
            // чужой TUN-VPN забирает маршруты/DNS: наш handshake проходит, а трафик
            // уходит в чужой туннель → «handshake есть, трафика нет» и 40 секунд
            // перебора портов. Лучше сразу сказать, что закрыть.
            string[] foreign = Engine.ForeignVpns();
            if (foreign.Length > 0)
            {
                Toast("закрой другой VPN: " + string.Join(", ", foreign));
                return;
            }
            if (_starting) { Toast("прошлая попытка ещё закрывается — секунду"); return; }
            _cancel = false;
            _netFails = 0;
            _pendingName = Tunnel.Name(path);
            _busySince = DateTime.Now;
            _state = St.Busy;
            _starting = true;
            _canvas.Invalidate();
            StartThread(path, ++_runId);
        }

        /// <summary>подпись активного канала: warp-профиль всегда «WARP»,
        /// свой WG-профиль — его имя. в простое — тоже имя профиля, а не
        /// выбранная страна БС: на ПК страна ни на что не влияет.</summary>
        private string ConnName()
        {
            string name = _state == St.Busy ? _pendingName : (_state == St.Up ? _upName : "");
            string res;
            if (name != null && name.StartsWith("warp", StringComparison.OrdinalIgnoreCase)) res = "WARP";
            else if (!string.IsNullOrEmpty(name)) res = name;
            else
            {
                string p = SelPath();
                if (p == null) res = "профиль не выбран";
                else if (Tunnel.Name(p).StartsWith("warp", StringComparison.OrdinalIgnoreCase)) res = "WARP";
                else res = Tunnel.Name(p);
            }
            if (res != _lastConnName)
            {
                _lastConnName = res;
                Log.Write("ui: канал = " + res + " · профиль " + (name == null || name.Length == 0 ? "—" : name));
            }
            return res;
        }

        private static bool IsMode(string code)
        {
            for (int i = 0; i < ModeCodes.Length; i++)
                if (string.Equals(ModeCodes[i], code, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string ModeTitle(string code)
        {
            for (int i = 0; i < ModeCodes.Length; i++)
                if (string.Equals(ModeCodes[i], code, StringComparison.OrdinalIgnoreCase)) return ModeCaptions[i];
            return ModeCaptions[0];
        }

        /// <summary>оценка узла под текущий режим: меньше — лучше. нет пинга — в конец.
        /// «надёжно» штрафует разброс (max-min): узел с 40±2 стабильнее 24±30.</summary>
        private long ScoreOf(string name)
        {
            long ms, jit = 0;
            if (!_confPing.TryGetValue(name, out ms) || ms < 0) return long.MaxValue;
            _confJit.TryGetValue(name, out jit);
            if (string.Equals(_server, "performance", StringComparison.OrdinalIgnoreCase)) return ms;
            if (string.Equals(_server, "reliability", StringComparison.OrdinalIgnoreCase)) return ms + jit * 2;
            return ms + jit;
        }

        private static bool IsWarpName(string name)
        {
            return name != null && name.StartsWith("warp", StringComparison.OrdinalIgnoreCase);
        }

        private string BestName()
        {
            string best = null;
            long bs = long.MaxValue;
            for (int i = 0; i < _confNames.Length; i++)
            {
                string n = _confNames[i];
                long s = ScoreOf(n);
                if (s < bs) { bs = s; best = n; }
                // равный пинг: WARP-узел приоритетнее чужого WG-профиля
                else if (s == bs && best != null && IsWarpName(n) && !IsWarpName(best)) best = n;
            }
            return best;
        }

        /// <summary>ставит лучший узел выбранным. true — если нашёлся живой.</summary>
        private bool PickBest()
        {
            string best = BestName();
            if (best == null) return false;
            if (!string.Equals(best, _sel, StringComparison.OrdinalIgnoreCase))
            {
                _sel = best;
                Store.Set("config", best);
                RefreshSelCache();
            }
            Log.Write("лучший узел (" + ModeTitle(_server) + "): " + best + " · " + PingText(best));
            return true;
        }

        private string PingText(string name)
        {
            if (string.IsNullOrEmpty(name)) return "—";
            long ms;
            if (!_confPing.TryGetValue(name, out ms)) return "…";
            // пинг хранится в десятых мс, показываем как обычно — целые
            if (ms < 0) return "таймаут";
            int whole = (int)Math.Ceiling(ms / 10.0);
            return (whole < 1 ? 1 : whole) + " мс";
        }

        /// <summary>подпись WARP-профиля: страна из имени warp-<код>.
        /// Никаких «реальных loc» — у всех стран один anycast и выходил RU.</summary>
        private string WarpTitle(string name)
        {
            string code = CountryCodeOf(name);
            return code != null ? "WARP · " + CountryNames[code] : (name ?? "WARP");
        }

        private static string CountryCodeOf(string name)
        {
            if (name == null || !name.StartsWith("warp-", StringComparison.OrdinalIgnoreCase)) return null;
            string code = name.Substring(5);
            return CountryNames.ContainsKey(code) ? code.ToLowerInvariant() : null;
        }

        /// <summary>порядок стран в интерфейсе и генерации: Россия убрана,
        /// Норвегия добавлена, чтобы стран по-прежнему было 30.</summary>
        internal static readonly string[] CountryOrder = new string[]
        {
            "de", "us", "gb", "nl", "fr", "jp", "sg", "tr", "pl",
            "fi", "se", "no", "ca", "ch", "at", "it", "es", "pt",
            "cz", "ro", "bg", "rs", "ua", "kz", "ge", "am", "ae",
            "il", "in", "kr"
        };

        internal static readonly Dictionary<string, string> CountryNames =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "de", "Германия" }, { "us", "США" }, { "gb", "Британия" },
                { "nl", "Нидерланды" }, { "fr", "Франция" }, { "jp", "Япония" },
                { "sg", "Сингапур" }, { "tr", "Турция" }, { "pl", "Польша" },
                { "fi", "Финляндия" }, { "se", "Швеция" }, { "no", "Норвегия" },
                { "ca", "Канада" }, { "ch", "Швейцария" }, { "at", "Австрия" },
                { "it", "Италия" }, { "es", "Испания" }, { "pt", "Португалия" },
                { "cz", "Чехия" }, { "ro", "Румыния" }, { "bg", "Болгария" },
                { "rs", "Сербия" }, { "ua", "Украина" }, { "kz", "Казахстан" },
                { "ge", "Грузия" }, { "am", "Армения" }, { "ae", "ОАЭ" },
                { "il", "Израиль" }, { "in", "Индия" }, { "kr", "Корея" }
            };

        private Image FlagImage(string code)
        {
            if (string.IsNullOrEmpty(code)) return null;
            Image img;
            if (_flagCache.TryGetValue(code, out img)) return img;
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "flags", code.ToLowerInvariant() + ".png");
                if (File.Exists(path))
                {
                    // Bitmap копирует пиксели: Image.FromFile держал бы файл открытым
                    using (Image src = Image.FromFile(path)) img = new Bitmap(src);
                }
            }
            catch (Exception) { }
            _flagCache[code] = img;
            return img;
        }

        private void Flag(Graphics g, string code, Rectangle box)
        {
            Image img = FlagImage(code);
            if (img == null) return;
            float k = Math.Min((float)box.Width / img.Width, (float)box.Height / img.Height);
            int w = Math.Max(1, (int)(img.Width * k));
            int h = Math.Max(1, (int)(img.Height * k));
            g.DrawImage(img, new Rectangle(box.X + (box.Width - w) / 2,
                box.Y + (box.Height - h) / 2, w, h));
        }

        /// <summary>человеческая подпись узла для тостов.</summary>
        private string NodeLabel(string name)
        {
            if (string.IsNullOrEmpty(name)) return "—";
            return IsWarpName(name) ? WarpTitle(name) : name;
        }

        private string PingSub(string name)
        {
            long ms, jit;
            if (!_confPing.TryGetValue(name, out ms) || ms < 0) return "";
            _confJit.TryGetValue(name, out jit);
            return jit >= 10 ? "±" + (int)Math.Ceiling(jit / 10.0) : "";
        }

        /// <summary>список узлов под текущий режим: лучший сверху.</summary>
        private string[] SortedNames()
        {
            string[] names = (string[])_confNames.Clone();
            if (_confPing.Count == 0) return names;
            Array.Sort(names, delegate(string a, string b)
            {
                long sa = ScoreOf(a), sb = ScoreOf(b);
                if (sa != sb) return sa < sb ? -1 : 1;
                bool wa = IsWarpName(a), wb = IsWarpName(b);
                if (wa != wb) return wa ? -1 : 1;
                return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            });
            return names;
        }

        private void StartThread(string path, int run)
        {
            Thread t = new Thread(delegate()
            {
                string err = "";
                string tun = null;
                bool reset = false;
                bool cancelled = false;
                try
                {
                    // run != _runId — попытку отменили/заменили новой, даже если
                    // общий _cancel уже сброшен новым коннектом
                    tun = Tunnel.Start(path, delegate() { return _cancel || run != _runId; }, out err);
                    cancelled = _cancel || run != _runId;
                    if (cancelled)
                    {
                        // пользователь отменил подключение: снимаем что успело подняться
                        // (сброс сети делает и Toggle, и хвост Tunnel.Start)
                        if (tun != null) Tunnel.Stop(tun);
                        tun = null;
                        err = "отменено";
                    }
                    else if (tun != null)
                    {
                        // Traffic Tunnel.Start уже проверил; здесь один быстрый
                        // повтор на случай флапа. 5×800 мс давали до +12 с к
                        // подключению, хотя туннель уже был проверен.
                        bool net = false;
                        for (int k = 0; k < 2; k++)
                        {
                            if (_cancel || run != _runId) break;
                            if (Engine.NetOk(700)) { net = true; break; }
                            if (k == 0) Thread.Sleep(300);
                        }
                        cancelled = _cancel || run != _runId;
                        if (cancelled)
                        {
                            Tunnel.Stop(tun);
                            tun = null;
                            err = "отменено";
                        }
                        else if (!net)
                        {
                            // handshake есть, но трафик не идёт: не оставляем без интернета
                            Log.Write("через туннель нет интернета, откатываю " + tun);
                            Tunnel.Stop(tun);
                            tun = null;
                            err = "трафик не проходит — откатил, интернет вернул";
                            reset = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    // любое исключение не должно оставлять Busy навсегда и мёртвый
                    // туннель с маршрутом по умолчанию
                    Log.Write("сбой подключения: " + ex.Message);
                    if (tun != null) { try { Tunnel.Stop(tun); } catch (Exception) { } }
                    tun = null;
                    err = "сбой: " + ex.Message;
                    reset = true;
                }
                // отмену уже сбрасывают Toggle и Tunnel.Start; здесь только сеть
                if (reset && !cancelled) Engine.ResetNetwork();
                _cancel = false;
                Ui(delegate
                {
                    // эту попытку уже отменили или заменили новой — её хвост
                    // не должен трогать состояние и показывать «не подключилось»
                    if (run != _runId) return;
                    _starting = false;
                    _busySince = DateTime.MinValue;
                    _pendingName = "";
                    // туннель мог быть снят сторожем/сбросом между проверкой и этим
                    // колбэком — иначе UI показывал «подключено» к уже мёртвому сервису
                    if (tun != null && !Engine.ServiceExists(tun))
                    {
                        Log.Write("туннель пропал до показа статуса: " + tun);
                        tun = null;
                        err = "туннель не удержался";
                    }
                    if (tun == null)
                    {
                        _state = St.Idle;
                        _upName = "";
                        Toast("не подключилось: " + err);
                        _canvas.Invalidate();
                        return;
                    }
                    _upName = tun;
                    _sel = Path.GetFileNameWithoutExtension(path);
                    Store.Set("config", _sel);
                    RefreshSelCache();
                    _state = St.Up;
                    Telemetry.Connected();
                    _upSince = DateTime.Now;
                    _prevRx = 0;
                    _prevTx = 0;
                    _prevTs = DateTime.Now;
                    _peakDown = 0;
                    _peakUp = 0;
                    _ping = -1;
                    for (int i = 0; i < _histDown.Length; i++) { _histDown[i] = 0; _histUp[i] = 0; }
                    Engine.FlushDns();
                    Toast("подключено · " + ConnName());
                    _canvas.Invalidate();
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void StopAsync()
        {
            // поколение: если после остановки пользователь успел отменить/подключить
            // новый туннель, хвост старого потока не должен сбрасывать UI в Idle
            int run = ++_runId;
            _state = St.Busy;
            _busySince = DateTime.MinValue;
            _pendingName = "";
            _canvas.Invalidate();
            string tun = _upName;
            Thread t = new Thread(delegate()
            {
                try { Tunnel.StopAndReset(tun); }
                catch (Exception ex) { Log.Write("остановка: сброс сети: " + ex.Message); }
                Ui(delegate
                {
                    if (run != _runId) return;
                    _upName = "";
                    _state = St.Idle;
                    _down = 0;
                    _up = 0;
                    _ping = -1;
                    _peerText = "—";
                    _canvas.Invalidate();
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void ResetNet()
        {
            Toast("сброс сети...");
            Thread t = new Thread(delegate()
            {
                Engine.ResetNetwork();
                Ui(delegate
                {
                    if (_state != St.Up) { _state = St.Idle; _upName = ""; }
                    Toast("сеть сброшена");
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void ImportConf()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Filter = "конфиги (*.conf)|*.conf|все файлы (*.*)|*.*";
                d.Title = "импорт конфига wireguard / amneziawg";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string text = File.ReadAllText(d.FileName);
                    if (text.IndexOf("[Interface]", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        Toast("в файле нет [Interface]");
                        return;
                    }
                    string path = Store.AddFromText(Path.GetFileNameWithoutExtension(d.FileName), text);
                    RefreshConfs();
                    _sel = Path.GetFileNameWithoutExtension(path);
                    Store.Set("config", _sel);
                    RefreshSelCache();
                    Toast("импортирован: " + Path.GetFileName(path));
                }
                catch (Exception ex) { Toast("импорт: " + ex.Message); }
            }
        }

        private void PasteConf()
        {
            try
            {
                string text = Clipboard.GetText();
                if (string.IsNullOrEmpty(text) || text.IndexOf("[Interface]", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    Toast("в буфере нет конфига");
                    return;
                }
                string path = Store.AddFromText("paste-" + DateTime.Now.ToString("HHmmss"), text);
                RefreshConfs();
                _sel = Path.GetFileNameWithoutExtension(path);
                Store.Set("config", _sel);
                RefreshSelCache();
                Toast("конфиг из буфера добавлен");
            }
            catch (Exception ex) { Toast("буфер: " + ex.Message); }
        }

        /// <summary>как на телефоне: выбрал страну в сетке и жмёшь генерацию.
        /// Профиль называется warp-&lt;код&gt;, поэтому страна и флаг не теряются.</summary>
        private void GenerateWarp()
        {
            string code = _warpCountry;
            if (code == "random" || !CountryNames.ContainsKey(code))
                code = CountryOrder[_rnd.Next(CountryOrder.Length)];
            GenerateWarpFor(code);
        }

        /// <summary>кнопка «ПОДКЛЮЧИТЬСЯ К WARP»: выбирает профиль выбранной
        /// страны и поднимает его. Если профиля ещё нет — сначала генерация.</summary>
        private void ConnectWarp()
        {
            string code = _warpCountry;
            if (code == "random" || !CountryNames.ContainsKey(code))
                code = CountryOrder[_rnd.Next(CountryOrder.Length)];
            string name = "warp-" + code;
            if (!HasConf(name))
            {
                Toast("ключа " + CountryNames[code] + " нет — генерирую");
                GenerateWarpFor(code);
                return;
            }
            _sel = name;
            Store.Set("config", _sel);
            RefreshSelCache();
            if (_state == St.Busy) { Toast("идёт подключение — отмени или подожди"); return; }
            if (_state == St.Up)
            {
                Toast(_upName == name ? "этот профиль уже подключён" : "сначала отключи текущий канал");
                return;
            }
            StartSelected();
        }

        /// <summary>🎲 СЛУЧАЙНЫЙ: страна из тридцати, а не «лучший по пингу».</summary>
        private void PickRandomCountry()
        {
            string[] files = Store.Configs();
            if (files.Length == 0) { Toast("профилей нет"); return; }
            string name = null;
            for (int i = 0; i < 8 && name == null; i++)
            {
                string c = CountryOrder[_rnd.Next(CountryOrder.Length)];
                if (HasConf("warp-" + c)) name = "warp-" + c;
            }
            if (name == null)
            {
                string[] all = SortedNames();
                if (all.Length == 0) { Toast("профилей нет"); return; }
                name = all[_rnd.Next(all.Length)];
            }
            _sel = name;
            Store.Set("config", _sel);
            RefreshSelCache();
            Toast("случайно: " + NodeLabel(name) + " · " + PingText(name));
            if (_state == St.Idle) StartSelected();
            _canvas.Invalidate();
        }

        private bool HasConf(string name)
        {
            for (int i = 0; i < _confNames.Length; i++)
                if (string.Equals(_confNames[i], name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private void GenerateWarpFor(string code)
        {
            if (Interlocked.CompareExchange(ref _genBusy, 1, 0) != 0)
            {
                Toast("генерация уже идёт");
                return;
            }
            Toast("регистрирую warp · " + CountryNames[code] + "...");
            Thread t = new Thread(delegate()
            {
                try
                {
                    WarpAccount a = null;
                    // одна короткая попытка: API в РФ режется, ждать 36 с нет смысла
                    try { a = Warp.Register(1, 6000); }
                    catch (Exception ex)
                    {
                        Log.Write("warp: регистрация не удалась (" + ex.Message +
                                  "), беру встроенный ключ");
                    }
                    if (a == null) a = Warp.FromTemplate();
                    string conf = Warp.BuildConf(a);
                    int port;
                    EndpointOfText(conf, out port);
                    if (port <= 0) port = 2408;
                    string host = WarpHosts.Anycast[
                        Math.Abs(Array.IndexOf(CountryOrder, code)) % WarpHosts.Anycast.Length];
                    string name = "warp-" + code;
                    Store.PutText(name, "# " + code.ToUpperInvariant() + "\n"
                        + Warp.Endpoint(conf, host, port));
                    Ui(delegate
                    {
                        RefreshConfs();
                        _sel = name;
                        Store.Set("config", _sel);
                        RefreshSelCache();
                        Toast("warp создан: " + WarpTitle(name));
                        PingAll();
                    });
                }
                catch (Exception ex)
                {
                    Ui(delegate { Toast("warp: " + ex.Message); });
                }
                finally
                {
                    Interlocked.Exchange(ref _genBusy, 0);
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>Россия и старые anycast-профили «+УЗЛЫ» больше не нужны:
        /// убираем из списка, иначе они копятся у установивших прошлые версии.</summary>
        private void CleanupOldProfiles()
        {
            string[] files = Store.Configs();
            for (int i = 0; i < files.Length; i++)
            {
                string n = Store.NameOf(files[i]);
                if (string.Equals(n, "warp-ru", StringComparison.OrdinalIgnoreCase)
                    || IsExpandedNode(n) || IsTimeStamp(n))
                {
                    try { File.Delete(files[i]); Log.Write("удалён старый профиль: " + n); }
                    catch (Exception) { }
                }
            }
        }

        private static bool IsExpandedNode(string name)
        {
            // warp-188-114-96-1 — единственный шаблон, который плодил «+УЗЛЫ»
            string[] p = (name ?? "").Split('-');
            if (p.Length != 5 || !p[0].Equals("warp", StringComparison.OrdinalIgnoreCase)) return false;
            for (int i = 1; i < p.Length; i++)
            {
                int v;
                if (!int.TryParse(p[i], out v)) return false;
            }
            return true;
        }

        private static bool IsTimeStamp(string name)
        {
            // старые генерации называли ключ warp-HHmmss: у новых есть страна
            string[] p = (name ?? "").Split('-');
            if (p.Length != 2 || !p[0].Equals("warp", StringComparison.OrdinalIgnoreCase)) return false;
            int v;
            return p[1].Length == 6 && int.TryParse(p[1], out v);
        }

        /// <summary>первый запуск у человека с гитхаба: сразу создаём 30 стран,
        /// чтобы он не искал кнопку «ВСЕ СТРАНЫ». Один раз на установку.</summary>
        private void EnsureCountryProfiles()
        {
            string[] files = Store.Configs();
            bool hasCountry = false, hasNorway = false;
            for (int i = 0; i < files.Length; i++)
            {
                string n = Store.NameOf(files[i]);
                if (!n.StartsWith("warp-") || !CountryNames.ContainsKey(n.Substring(5))) continue;
                hasCountry = true;
                if (string.Equals(n, "warp-no", StringComparison.OrdinalIgnoreCase)) hasNorway = true;
            }
            // первый запуск или миграция 1.12: Россия убрана, Норвегия добавлена
            if (Store.Get("warp_auto_gen", "") == "1" && hasCountry && hasNorway) return;
            Log.Write("первый запуск: создаю профили " + CountryOrder.Length + " стран WARP");
            GenerateCountries(true);
        }

        /// <summary>один ключ → профиль на каждую страну, как на телефоне:
        /// warp-de, warp-us, warp-gb ... тап по строке выбирает, подключение — круглой кнопкой.
        /// auto=true — не ждём cloudflare api (он в РФ режется по SNI), сразу
        /// берём встроенный ключ: страны готовы через секунду после установки.</summary>
        private void GenerateCountries(bool auto = false)
        {
            if (Interlocked.CompareExchange(ref _genBusy, 1, 0) != 0)
            {
                if (!auto) Toast("генерация уже идёт");
                return;
            }
            Toast(auto ? "создаю страны WARP..." : "регистрирую warp-ключ...");
            Thread t = new Thread(delegate()
            {
                try
                {
                    WarpAccount a = null;
                    if (!auto)
                    {
                        try
                        {
                            a = Warp.Register(1, 6000);
                        }
                        catch (Exception ex)
                        {
                            Log.Write("warp: регистрация не удалась (" + ex.Message +
                                      "), беру встроенный ключ");
                        }
                    }
                    if (a == null) a = Warp.FromTemplate();
                    string conf = Warp.BuildConf(a);
                    int port;
                    EndpointOfText(conf, out port);
                    if (port <= 0) port = 2408;
                    CleanupOldProfiles();
                    int made = 0;
                    foreach (string code in CountryOrder)
                    {
                        string host = WarpHosts.Anycast[made % WarpHosts.Anycast.Length];
                        Store.PutText("warp-" + code, "# " + code.ToUpperInvariant() + "\n"
                            + Warp.Endpoint(conf, host, port));
                        made++;
                    }
                    Ui(delegate
                    {
                        RefreshConfs();
                        // не сбрасываем выбор человека: миграция не должна
                        // переключать его на Германию
                        if (_sel.Length == 0 || !HasConf(_sel)) _sel = "warp-de";
                        Store.Set("config", _sel);
                        RefreshSelCache();
                        Toast("стран: " + made + " · пингую");
                        Log.Write("созданы профили стран: " + made);
                        Store.Set("warp_auto_gen", "1");
                        PingAll();
                    });
                }
                catch (Exception ex)
                {
                    Ui(delegate { Toast("warp: " + ex.Message); });
                }
                finally
                {
                    Interlocked.Exchange(ref _genBusy, 0);
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private string EndpointOfText(string conf, out int port)
        {
            port = 2408;
            try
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
                    if (colon > 0)
                    {
                        int p;
                        if (int.TryParse(ep.Substring(colon + 1).Trim(), out p)) port = p;
                        return ep.Substring(0, colon).Trim();
                    }
                    return ep;
                }
            }
            catch (Exception) { }
            return null;
        }

        private void ShowConf()
        {
            string path = SelPath();
            if (path == null) { Toast("нет конфигов"); return; }
            using (Form f = new Form())
            {
                f.Text = Path.GetFileName(path);
                f.ClientSize = new Size(560, 500);
                f.BackColor = C.Card;
                f.ForeColor = C.Text;
                f.StartPosition = FormStartPosition.CenterParent;
                f.Font = fMono;
                TextBox tb = new TextBox();
                tb.Multiline = true;
                tb.ReadOnly = true;
                tb.ScrollBars = ScrollBars.Both;
                tb.WordWrap = false;
                tb.Dock = DockStyle.Fill;
                tb.BackColor = C.Card;
                tb.ForeColor = C.Text;
                tb.BorderStyle = BorderStyle.None;
                tb.Font = fMono;
                tb.Text = File.ReadAllText(path);
                f.Controls.Add(tb);
                f.ShowDialog(this);
            }
        }

        private void DeleteConf()
        {
            string path = SelPath();
            if (path == null) return;
            string name = Path.GetFileNameWithoutExtension(path);
            // удаление конфига во время подключения убивало стартующий сервис:
            // amneziawg падал с "Unable to access interface: No such file or directory"
            // и оставлял недоделанный туннель — сначала отмена, потом удаление
            if (_state == St.Busy && (name == _pendingName || name == _sel))
            {
                Toast("идёт подключение — сначала отмени");
                return;
            }
            if (MessageBox.Show(this, "удалить " + Path.GetFileName(path) + "?", "vpn-cborchik",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            if (Engine.ServiceExists(name))
            {
                Tunnel.Stop(name);
                if (_upName == name) { _state = St.Idle; _upName = ""; }
            }
            Store.Delete(path);
            RefreshConfs();
            Toast("удалено");
        }

        private void ShowParams()
        {
            _warpPage = 1;
            _canvas.Invalidate();
        }

        private void WarpParam(string id)
        {
            WarpOpts o = Warp.Opts();
            switch (id)
            {
                case "wpback":
                    _warpPage = 0;
                    break;
                case "wpmtu-":
                    Store.Set("warp_mtu", Math.Max(576, o.Mtu - 40).ToString());
                    break;
                case "wpmtu+":
                    Store.Set("warp_mtu", Math.Min(1500, o.Mtu + 40).ToString());
                    break;
                case "wpport":
                {
                    int[] all = new int[] { 500, 443, 2408, 4500, 1701, 53, 0 };
                    int at = Array.IndexOf(all, o.Port);
                    int next = all[(at + 1) % all.Length];
                    Store.Set("warp_port", next.ToString());
                    break;
                }
                case "wpka-":
                    Store.Set("warp_ka", Math.Max(0, o.Keepalive - 5).ToString());
                    break;
                case "wpka+":
                    Store.Set("warp_ka", Math.Min(300, o.Keepalive + 5).ToString());
                    break;
                case "wpjc-":
                    Store.Set("warp_jc", Math.Max(1, o.Jc - 1).ToString());
                    break;
                case "wpjc+":
                    Store.Set("warp_jc", Math.Min(64, o.Jc + 1).ToString());
                    break;
                case "wpjmin-":
                    Store.Set("warp_jmin", Math.Max(1, o.Jmin - 10).ToString());
                    break;
                case "wpjmin+":
                    Store.Set("warp_jmin", Math.Min(o.Jmax - 10, o.Jmin + 10).ToString());
                    break;
                case "wpjmax-":
                    Store.Set("warp_jmax", Math.Max(o.Jmin + 10, o.Jmax - 50).ToString());
                    break;
                case "wpjmax+":
                    Store.Set("warp_jmax", Math.Min(1500, o.Jmax + 50).ToString());
                    break;
                case "wpdns":
                {
                    string[] pool = new string[]
                    {
                        "1.1.1.1, 1.0.0.1",
                        "9.9.9.9, 149.112.112.112",
                        "8.8.8.8, 8.8.4.4",
                        "94.140.14.14, 94.140.15.15",
                        "1.1.1.1, 1.0.0.1, 2606:4700:4700::1111"
                    };
                    int at = Array.IndexOf(pool, o.Dns);
                    Store.Set("warp_dns", pool[(at + 1) % pool.Length]);
                    break;
                }
                case "wpmask":
                    Store.Set("warp_mask", o.Mask ? "0" : "1");
                    break;
                case "wpfresh":
                    Store.Set("warp_fresh", o.Fresh ? "0" : "1");
                    break;
                case "wprport":
                    Store.Set("warp_rport", o.RandomPort ? "0" : "1");
                    break;
                case "wprdns":
                    Store.Set("warp_rdns", o.RandomDns ? "0" : "1");
                    break;
                case "wpmtuauto":
                    Store.Set("warp_mtuauto", o.MtuAuto ? "0" : "1");
                    break;
                case "wpfq":
                    Store.Set("warp_fq", o.FakeQuic ? "0" : "1");
                    break;
                case "wpft":
                    Store.Set("warp_ft", o.FakeTls ? "0" : "1");
                    break;
                case "wpfd":
                    Store.Set("warp_fd", o.FakeDns ? "0" : "1");
                    break;
                case "wpfike":
                    Store.Set("warp_fike", o.FakeIke ? "0" : "1");
                    break;
                case "wpfstun":
                    Store.Set("warp_fstun", o.FakeStun ? "0" : "1");
                    break;
                case "wpfdtls":
                    Store.Set("warp_fdtls", o.FakeDtls ? "0" : "1");
                    break;
                case "wpfntp":
                    Store.Set("warp_fntp", o.FakeNtp ? "0" : "1");
                    break;
                case "wpdcy-":
                    Store.Set("warp_decoys", Math.Max(2, o.Decoys - 1).ToString());
                    break;
                case "wpdcy+":
                    Store.Set("warp_decoys", Math.Min(5, o.Decoys + 1).ToString());
                    break;
                case "wpjit-":
                    Store.Set("warp_jitter", Math.Max(0, o.Jitter - 5).ToString());
                    break;
                case "wpjit+":
                    Store.Set("warp_jitter", Math.Min(100, o.Jitter + 5).ToString());
                    break;
                case "wprhost":
                    Store.Set("warp_rhost", o.RotateHost ? "0" : "1");
                    break;
                case "wpaggr":
                    Store.Set("warp_aggr", o.Aggressive ? "0" : "1");
                    break;
                case "wpshuf":
                    Store.Set("warp_shuf", o.ShuffleDecoys ? "0" : "1");
                    break;
                case "wpsni":
                    Store.Set("warp_sni", o.RandomSni ? "0" : "1");
                    break;
                default:
                    return;
            }
            _canvas.Invalidate();
        }

        private static void Params(string path, out int mtu, out int port, out string dns)
        {
            mtu = 1280;
            port = 2408;
            dns = "1.1.1.1, 1.0.0.1";
            try
            {
                string[] lines = File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i].Trim();
                    int eq = ln.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = ln.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = ln.Substring(eq + 1).Trim();
                    if (k == "mtu")
                    {
                        int t;
                        if (int.TryParse(v, out t)) mtu = t;
                    }
                    else if (k == "dns") dns = v;
                    else if (k == "endpoint")
                    {
                        int c = v.LastIndexOf(':');
                        if (c > 0)
                        {
                            int t;
                            if (int.TryParse(v.Substring(c + 1), out t)) port = t;
                        }
                    }
                }
            }
            catch (Exception) { }
        }

        private static string EndpointOf(string path, out int port)
        {
            port = 443;
            try
            {
                string[] lines = File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i].Trim();
                    if (!ln.StartsWith("endpoint", StringComparison.OrdinalIgnoreCase)) continue;
                    int eq = ln.IndexOf('=');
                    if (eq <= 0) continue;
                    string v = ln.Substring(eq + 1).Trim();
                    int c = v.LastIndexOf(':');
                    if (c > 0)
                    {
                        int t;
                        if (int.TryParse(v.Substring(c + 1), out t)) port = t;
                        return v.Substring(0, c).Trim('[', ']');
                    }
                    return v;
                }
            }
            catch (Exception) { }
            return null;
        }

        private void PingAll()
        {
            if (Interlocked.CompareExchange(ref _pingAllBusy, 1, 0) != 0) return;
            string[] paths = Store.Configs();
            if (paths.Length == 0) { Interlocked.Exchange(ref _pingAllBusy, 0); return; }
            int n = paths.Length;
            string[] names = new string[n];
            for (int i = 0; i < n; i++) names[i] = Path.GetFileNameWithoutExtension(paths[i]);
            int[] avg = new int[n];
            int[] jit = new int[n];
            if (_state != St.Up) Toast("пингую узлы...");
            Thread t = new Thread(delegate()
            {
                try
                {
                    // узлы независимы: пингуем параллельно. последовательный перебор
                    // профилей по 3 замера давал десятки секунд ожидания
                    using (CountdownEvent ev = new CountdownEvent(n))
                    {
                        for (int i = 0; i < n; i++)
                        {
                            int idx = i;
                            ThreadPool.QueueUserWorkItem(delegate
                            {
                                try
                                {
                                    int port;
                                    string host = EndpointOf(paths[idx], out port);
                                    int a = -1, j = 0;
                                    if (host != null)
                                        Engine.PingStats(host, 1200, 3, out a, out j);
                                    avg[idx] = a;
                                    jit[idx] = j;
                                }
                                catch (Exception) { avg[idx] = -1; jit[idx] = 0; }
                                finally { ev.Signal(); }
                            });
                        }
                        ev.Wait();
                    }
                }
                finally
                {
                    // словари и выбор лучшего — только в UI-потоке, иначе Paint
                    // читает Dictionary одновременно с записью из фонового потока
                    Ui(delegate
                    {
                        for (int i = 0; i < n; i++)
                        {
                            _confPing[names[i]] = avg[i];
                            _confJit[names[i]] = jit[i];
                            Log.Write("пинг " + names[i] + ": "
                                + (avg[i] < 0 ? "таймаут"
                                    : Math.Max(1, (int)Math.Ceiling(avg[i] / 10.0)) + " мс"
                                      + (jit[i] >= 10 ? " ±" + (int)Math.Ceiling(jit[i] / 10.0) : "")));
                        }
                        _pingTs = DateTime.Now;
                        if (_state != St.Up) PickBest();
                        _canvas.Invalidate();
                        string b = BestName();
                        Toast("пинг готов · лучший: " + NodeLabel(b) + " · " + PingText(b));
                        Interlocked.Exchange(ref _pingAllBusy, 0);
                    });
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void OpenFolder()
        {
            try { Process.Start("explorer.exe", Store.ConfigsDir()); } catch (Exception) { }
        }

        private void OpenLog()
        {
            try { Process.Start("notepad.exe", Log.FilePath()); } catch (Exception) { }
        }

        private void CopyLog()
        {
            try { Clipboard.SetText(Log.Tail(400)); Toast("лог в буфере"); }
            catch (Exception ex) { Toast(ex.Message); }
        }

        private void ClearLog()
        {
            Log.Clear();
            RefreshLog();
            Toast("лог очищен");
        }

        private void RefreshLog()
        {
            _logText = Log.Tail(400);
        }

        private void AutoUpdate(bool manual)
        {
            if (!manual && Store.Get("autoupdate", "1") != "1") return;
            if (Interlocked.CompareExchange(ref _updBusy, 1, 0) != 0)
            {
                if (manual) Toast("обновление уже проверяется");
                return;
            }
            Thread t = new Thread(delegate()
            {
                try
                {
                    UpdateInfo info = Updater.Latest();
                    bool newer = Updater.IsNewer(info.Tag, Program.Version());
                    if (!newer)
                    {
                        string mine = Program.Version();
                        Ui(delegate
                        {
                            _updStatus = "обновления: у тебя " + mine + ", последняя " + info.Tag;
                            if (manual) Toast("обновлений нет · у тебя " + mine + ", последняя " + info.Tag);
                        });
                        Log.Write("обновление: нет, у тебя " + mine + ", последняя " + info.Tag);
                        return;
                    }
                    Ui(delegate { _updStatus = "обновления: доступно " + info.Tag; });
                    Log.Write("обновление: доступно " + info.Tag);
                    if (manual)
                    {
                        DialogResult r = (DialogResult)Invoke((Func<DialogResult>)delegate
                        {
                            return MessageBox.Show(this, "доступна версия " + info.Tag + "\nскачать и установить?", "vpn-cborchik",
                                MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                        });
                        if (r != DialogResult.OK) return;
                    }
                    else
                    {
                        if (Store.Get("update_cached_tag", "") == info.Tag)
                        {
                            Ui(delegate { _updStatus = "обновления: " + info.Tag + " ждёт перезапуска"; });
                            return;
                        }
                    }
                    Ui(delegate { _updStatus = "обновления: качаю " + info.Tag; _canvas.Invalidate(); });
                    string zip = Updater.Download(info);
                    Invoke((MethodInvoker)delegate
                    {
                        Updater.ApplyAndRestart(zip);
                        // только после успешного запуска bat: иначе сбой копирования
                        // навсегда блокировал повторную попытку автообновления
                        Store.Set("update_cached_tag", info.Tag);
                        CloseApp();
                    });
                }
                catch (Exception ex)
                {
                    Log.Write("обновление: " + ex.Message);
                    Ui(delegate { _updStatus = "обновления: ошибка — " + ex.Message; });
                    if (manual) Ui(delegate { Toast("обновление: " + ex.Message); });
                }
                finally
                {
                    Interlocked.Exchange(ref _updBusy, 0);
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        // ---------- отрисовка ----------

        public void PaintAll(Graphics g, int w, int h)
        {
            _hits.Clear();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;

            PaintBackdrop(g, w, h);

            // скролл есть на всех вкладках: список узлов на «СЕРВЕРЫ» длиннее окна
            int view = h - NavH;
            int max = Math.Max(0, _contentH[_tab] - view);
            if (_scroll[_tab] > max) _scroll[_tab] = max;
            g.SetClip(new Rectangle(0, 0, w, view));
            g.TranslateTransform(0, -_scroll[_tab]);

            if (_tab == 0) PaintHome(g, w, h);
            else if (_tab == 1) PaintServers(g, w, h);
            else if (_tab == 2) PaintWarp(g, w, h);
            else PaintSettings(g, w, h);

            g.ResetTransform();
            g.ResetClip();
            PaintScrollbar(g, w, h);

            PaintNav(g, w, h);
            PaintToast(g, w, h);
        }

        private void EnsureBg(int w, int h)
        {
            if (_bg != null && _bg.Width == w && _bg.Height == h) return;
            if (_bg != null) _bg.Dispose();
            _bg = new Bitmap(w, h);

            using (Graphics g = Graphics.FromImage(_bg))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (LinearGradientBrush lg = new LinearGradientBrush(new Rectangle(0, 0, w, h), C.BgTop, C.BgBottom, 90f))
                    g.FillRectangle(lg, 0, 0, w, h);

                PaintNebula(g, w / 2 - 90, (int)(h * 0.18), 420, C.Purple);
                PaintNebula(g, w / 2 + 120, (int)(h * 0.55), 360, C.Neon);
                PaintNebula(g, w / 2 - 140, (int)(h * 0.82), 320, C.Neon);

                int hy = (int)(h * 0.62);
                using (Pen p = new Pen(U.A(C.Neon, 22), 1f))
                {
                    for (int i = -10; i <= 10; i++)
                    {
                        float x1 = w / 2f + i * (w / 9f);
                        g.DrawLine(p, w / 2f, hy, w / 2f + (x1 - w / 2f) * 2.6f, h + 40);
                    }
                    for (int i = 1; i <= 8; i++)
                    {
                        float t = i / 8f;
                        int y = hy + (int)(Math.Pow(t, 1.9) * (h - hy));
                        using (Pen hp = new Pen(U.A(C.Neon, 8 + (int)(t * 16)), 1f))
                            g.DrawLine(hp, 0, y, w, y);
                    }
                }

                using (Pen p = new Pen(Color.FromArgb(9, 0, 0, 0), 1f))
                    for (int y = 0; y < h; y += 3) g.DrawLine(p, 0, y, w, y);

                using (GraphicsPath vp = new GraphicsPath())
                {
                    vp.AddEllipse(-w / 3, -h / 3, w + 2 * (w / 3), h + 2 * (h / 3));
                    using (PathGradientBrush pg = new PathGradientBrush(vp))
                    {
                        pg.CenterColor = Color.FromArgb(0, 0, 0, 0);
                        pg.SurroundColors = new Color[] { Color.FromArgb(180, 0, 0, 0) };
                        g.FillRectangle(pg, 0, 0, w, h);
                    }
                }
            }

            _mcols = Math.Max(6, w / 24);
            _mx = new float[_mcols];
            _my = new float[_mcols];
            _mspd = new float[_mcols];
            for (int i = 0; i < _mcols; i++)
            {
                _mx[i] = i * 24 + 6;
                _my[i] = _rnd.Next(-h, h);
                _mspd[i] = 0.8f + (float)_rnd.NextDouble() * 2.0f;
            }

            _scount = 90;
            _sx = new float[_scount];
            _sy = new float[_scount];
            _sph = new float[_scount];
            _sspd = new float[_scount];
            _sr = new int[_scount];
            for (int i = 0; i < _scount; i++)
            {
                _sx[i] = (float)_rnd.NextDouble() * w;
                _sy[i] = (float)_rnd.NextDouble() * h;
                _sph[i] = (float)_rnd.NextDouble() * 6.28f;
                _sspd[i] = 0.02f + (float)_rnd.NextDouble() * 0.06f;
                _sr[i] = _rnd.Next(1, 3);
            }
        }

        private static void PaintNebula(Graphics g, int x, int y, int r, Color c)
        {
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(x - r / 2, y - r / 2, r, r);
                using (PathGradientBrush b = new PathGradientBrush(p))
                {
                    b.CenterColor = U.A(c, 26);
                    b.SurroundColors = new Color[] { U.A(c, 0) };
                    g.FillEllipse(b, x - r / 2, y - r / 2, r, r);
                }
            }
        }

        private void PaintBackdrop(Graphics g, int w, int h)
        {
            EnsureBg(w, h);
            g.DrawImageUnscaled(_bg, 0, 0);

            for (int i = 0; i < _scount; i++)
            {
                float tw = (float)((Math.Sin(_frame * _sspd[i] + _sph[i]) + 1) * 0.5);
                int a = 20 + (int)(tw * 90);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(a, 190, 240, 255)))
                    g.FillEllipse(b, _sx[i], _sy[i], _sr[i], _sr[i]);
            }

            using (Font mf = new Font("Consolas", 8f))
            {
                for (int i = 0; i < _mcols; i++)
                {
                    _my[i] += _mspd[i] * 0.7f;
                    if (_my[i] > h + 60) { _my[i] = _rnd.Next(-200, -20); _mspd[i] = 0.8f + (float)_rnd.NextDouble() * 2.0f; }

                    float head = _my[i];
                    int len = 5;
                    StringBuilder tail = new StringBuilder();
                    for (int k = 1; k <= len; k++) tail.Append(Glyphs[_rnd.Next(Glyphs.Length)]);
                    using (SolidBrush tb = new SolidBrush(U.A(C.Hot, 16)))
                        g.DrawString(tail.ToString(), mf, tb, _mx[i], head - len * 10);

                    char ch = Glyphs[_rnd.Next(Glyphs.Length)];
                    using (SolidBrush hb = new SolidBrush(U.A(C.Hot, 80)))
                        g.DrawString(ch.ToString(), mf, hb, _mx[i], head);
                }
            }
        }

        private void Txt(Graphics g, string s, Font f, Color c, Rectangle r, StringAlignment al)
        {
            StringFormat sf = new StringFormat();
            sf.Alignment = al;
            sf.LineAlignment = StringAlignment.Center;
            sf.Trimming = StringTrimming.EllipsisCharacter;
            sf.FormatFlags |= StringFormatFlags.NoWrap;
            using (SolidBrush b = new SolidBrush(c))
                g.DrawString(s, f, b, new RectangleF(r.X, r.Y, r.Width, r.Height), sf);
            sf.Dispose();
        }

        private void TextWrap(Graphics g, string s, Font f, Color c, Rectangle r, StringAlignment al)
        {
            StringFormat sf = new StringFormat();
            sf.Alignment = al;
            sf.LineAlignment = StringAlignment.Near;
            using (SolidBrush b = new SolidBrush(c))
                g.DrawString(s, f, b, new RectangleF(r.X, r.Y, r.Width, r.Height), sf);
            sf.Dispose();
        }

        private void Glow(Graphics g, string s, Font f, Color c, int x, int y)
        {
            using (SolidBrush b = new SolidBrush(U.A(c, 36)))
            {
                g.DrawString(s, f, b, x - 1, y);
                g.DrawString(s, f, b, x + 1, y);
            }
            using (SolidBrush b = new SolidBrush(c))
                g.DrawString(s, f, b, x, y);
        }

        private void Card(Graphics g, Rectangle r, Color edge, int fillAlpha)
        {
            using (GraphicsPath p = U.Round(r, 16))
            {
                using (LinearGradientBrush b = new LinearGradientBrush(r, Color.FromArgb(fillAlpha, 12, 22, 28), Color.FromArgb(fillAlpha, 5, 10, 14), 90f))
                    g.FillPath(b, p);
                using (Pen pen = new Pen(edge, 1.2f)) g.DrawPath(pen, p);
            }
        }

        private void Box(Graphics g, Rectangle r, bool hover, int rad)
        {
            using (GraphicsPath p = U.Round(r, rad))
            {
                using (SolidBrush b = new SolidBrush(hover ? Color.FromArgb(235, 14, 26, 32) : Color.FromArgb(200, 10, 18, 24)))
                    g.FillPath(b, p);
                using (Pen pen = new Pen(hover ? C.Neon : U.A(C.Edge, 210), 1f)) g.DrawPath(pen, p);
            }
        }

        private void Button(Graphics g, string id, string text, Rectangle r, bool accent)
        {
            bool hover = _hover == id;
            Hot(id, r);
            using (GraphicsPath p = U.Round(r, 8))
            {
                Color top = hover ? Color.FromArgb(255, 26, 46, 56) : Color.FromArgb(255, 13, 22, 28);
                Color bot = hover ? Color.FromArgb(255, 13, 22, 28) : Color.FromArgb(255, 7, 11, 15);
                using (LinearGradientBrush b = new LinearGradientBrush(r, top, bot, 90f)) g.FillPath(b, p);
                using (Pen pen = new Pen(hover ? C.Hot : Color.FromArgb(255, 47, 111, 114), hover ? 1.2f : 1f))
                    g.DrawPath(pen, p);
            }
            Color tc = hover ? C.Bright : (accent ? Color.FromArgb(255, 138, 200, 168) : Color.FromArgb(255, 138, 160, 176));
            Txt(g, text, fBtn, tc, r, StringAlignment.Center);
        }

        private void ToggleRow(Graphics g, string id, string label, bool on, Rectangle r)
        {
            bool hover = _hover == id;
            Hot(id, r);
            Box(g, r, hover, 9);
            Txt(g, label, fBtn, C.Text, new Rectangle(r.X + 12, r.Y, r.Width - 76, r.Height), StringAlignment.Near);

            Rectangle pill = new Rectangle(r.Right - 52, r.Y + r.Height / 2 - 9, 38, 18);
            using (GraphicsPath p = U.Round(pill, 9))
            {
                using (SolidBrush b = new SolidBrush(on ? U.A(C.Neon, 210) : U.A(C.Faint, 130))) g.FillPath(b, p);
            }
            int kx = on ? pill.Right - 16 : pill.X + 2;
            using (SolidBrush b = new SolidBrush(on ? C.BgBottom : C.Dim)) g.FillEllipse(b, kx, pill.Y + 2, 14, 14);
        }

        private void SectionTitle(Graphics g, string s, int x, int y)
        {
            Glow(g, s, fTitle, C.Neon, x, y);
        }

        // ---------- СЕРВЕРЫ ----------

        // ---------- ГЛАВНАЯ: большая круглая кнопка подключения ----------
        private void PaintHome(Graphics g, int w, int h)
        {
            int cx = w / 2;
            Rectangle card = new Rectangle(12, 8, w - 24, h - NavH - 16);
            Color edge = _state == St.Up ? U.A(C.Hot, 130) : U.A(C.Neon, 60);
            Card(g, card, edge, 225);

            Glow(g, "vpn-cborchik", fBrand, C.Text, 26, 18);

            string status;
            Color chipEdge, chipFill, chipText;
            if (_state == St.Up) { status = "ПОДКЛЮЧЕНО"; chipEdge = C.Hot; chipFill = Color.FromArgb(60, 17, 42, 34); chipText = C.Bright; }
            else if (_state == St.Busy) { status = "ПОДКЛЮЧЕНИЕ"; chipEdge = C.Amber; chipFill = Color.FromArgb(45, 46, 36, 16); chipText = C.Bright; }
            else { status = "ОТКЛЮЧЕНО"; chipEdge = Color.FromArgb(255, 201, 112, 112); chipFill = Color.FromArgb(80, 46, 22, 26); chipText = C.Bright; }
            Rectangle chip = new Rectangle(card.Right - 14 - 104, 19, 104, 26);
            using (GraphicsPath p = U.Round(chip, 6))
            {
                using (SolidBrush b = new SolidBrush(chipFill)) g.FillPath(b, p);
                using (Pen pen = new Pen(chipEdge, 1.2f)) g.DrawPath(pen, p);
            }
            Txt(g, status, fChip, chipText, chip, StringAlignment.Center);

            // раскладка от низа карточки вверх: панель сессии прижата к краю,
            // круг и график добирают остаток высоты
            int bottom = card.Bottom;
            int row3Y = bottom - 48;
            int row2Y = row3Y - 22;
            int row1Y = row2Y - 22;
            int sessY = row1Y - 22;
            int sepY = sessY - 12;
            const int graphH = 82;
            int graphY = sepY - 12 - graphH;
            int l2Y = graphY - 26;
            int l1Y = l2Y - 20;
            int nodeY = l1Y - 26;

            int dialCy = (card.Y + 56 + nodeY - 28) / 2;
            int dialR = Math.Min(128, Math.Max(64, (nodeY - 28 - (card.Y + 56)) / 2 - 6));
            PaintDial(g, cx, dialCy, dialR);

            string instr;
            if (_state == St.Up) instr = "нажми, чтобы отключиться";
            else if (_state == St.Busy) instr = "подключаю канал...";
            else instr = "нажми на кнопку, чтобы подключиться";
            Txt(g, instr, fInstr, Color.FromArgb(255, 223, 238, 240),
                new Rectangle(16, nodeY - 26, w - 32, 20), StringAlignment.Center);

            string node;
            {
                string chan = _state == St.Busy ? _pendingName : (_state == St.Up ? _upName : "");
                bool warpChan;
                if (chan.Length > 0) warpChan = IsWarpName(chan);
                else
                {
                    string p = SelPath();
                    warpChan = p != null && IsWarpName(Tunnel.Name(p));
                }
                if (warpChan) node = _state == St.Busy ? "WARP · подключаюсь"
                    : (_state == St.Up ? NodeLabel(_upName) : "WARP");
                else if (_state == St.Up) node = "WG · " + _upName;
                else if (_state == St.Busy) node = "WG · " + _pendingName;
                else
                {
                    string p = SelPath();
                    node = p == null ? "профиль не выбран" : "WG · " + Tunnel.Name(p);
                }
            }
            Hot("pick", new Rectangle(12, nodeY - 4, w - 24, 20));
            Txt(g, node, fNode, C.Neon, new Rectangle(16, nodeY - 2, w - 32, 18), StringAlignment.Center);

            string l1, l2;
            if (_state == St.Up)
            {
                l1 = "↓ " + U.Rate(_down) + "   ↑ " + U.Rate(_up) + (_ping >= 0 ? "   пинг " + _ping + " мс" : "");
                l2 = "всего ↓ " + U.Size(_rx) + "   ↑ " + U.Size(_tx);
            }
            else
            {
                l1 = "пинг —";
                l2 = "всего ↓ —   ↑ —";
            }
            Txt(g, l1, fTraffic, C.Hot, new Rectangle(16, l1Y, w - 32, 19), StringAlignment.Center);
            Txt(g, l2, fNode, C.GreenDim, new Rectangle(16, l2Y, w - 32, 18), StringAlignment.Center);

            PaintGraph(g, new Rectangle(26, graphY, w - 52, graphH));

            using (Pen p = new Pen(Color.FromArgb(51, 34, 255, 208), 1f))
                g.DrawLine(p, 26, sepY, w - 26, sepY);

            Txt(g, "СЕССИЯ", fLabel, Color.FromArgb(255, 106, 114, 120), new Rectangle(26, sessY, 150, 16), StringAlignment.Near);
            string sstate = _state == St.Up ? "ONLINE" : (_state == St.Busy ? "LINK" : "OFFLINE");
            Color ssc = _state == St.Up ? C.Hot : (_state == St.Busy ? C.Amber : Color.FromArgb(255, 106, 114, 120));
            Txt(g, sstate, fLabel, ssc, new Rectangle(w - 126, sessY, 100, 16), StringAlignment.Far);

            long upSec = _state == St.Up ? (long)(DateTime.Now - _upSince).TotalSeconds : 0;
            string uptime = _state == St.Up ? U.Uptime(DateTime.Now - _upSince) : "—";
            string channel = _state == St.Up
                ? (IsWarpName(_upName) ? "WARP" : "WG")
                : "—";
            string avg = "—";
            if (_state == St.Up && upSec >= 2)
                avg = "↓ " + U.Rate(_rx / upSec) + "  ↑ " + U.Rate(_tx / upSec);
            string peak = _state == St.Up ? "↓ " + U.Rate(_peakDown) + "  ↑ " + U.Rate(_peakUp) : "—";
            string rx = _state == St.Up ? U.Size(_rx) : "—";
            string tx = _state == St.Up ? U.Size(_tx) : "—";
            string peer = _state == St.Up ? _peerText : "—";

            int lx = 26, lw = 150, rxc = 210, rw = w - 236;
            SessionRow(g, lx, row1Y, lw, "ВРЕМЯ", uptime, C.Hot);
            SessionRow(g, lx, row2Y, lw, "КАНАЛ", channel, C.GreenDim);
            SessionRow(g, lx, row3Y, lw, "СРЕДНЯЯ", avg, C.GreenDim);
            SessionRow(g, rxc, row1Y, rw, "ПРИНЯТО", rx, C.Hot);
            SessionRow(g, rxc, row2Y, rw, "ОТПРАВЛЕНО", tx, C.Purple);
            SessionRow(g, rxc, row3Y, rw, "ПИК", peak, C.GreenDim);

            Txt(g, "ПИР", fLabel, C.Faint, new Rectangle(26, bottom - 24, 60, 14), StringAlignment.Near);
            Txt(g, peer, fLabel, C.GreenDim, new Rectangle(86, bottom - 24, w - 112, 14), StringAlignment.Far);

            _contentH[0] = card.Bottom + 8;
        }

        private void SessionRow(Graphics g, int x, int y, int w, string label, string val, Color vc)
        {
            Txt(g, label, fLabel, C.Faint, new Rectangle(x, y, w / 2, 15), StringAlignment.Near);
            Txt(g, val, fValue, val == "—" ? C.Faint : vc, new Rectangle(x + w / 2, y, w - w / 2, 15), StringAlignment.Far);
        }

        private void PaintServers(Graphics g, int w, int h)
        {
            bool up = _state == St.Up;
            bool busy = _state == St.Busy;
            string best = BestName();
            string shown = up ? _upName : (busy ? _pendingName : _sel);
            if (string.IsNullOrEmpty(shown)) shown = _sel;
            string shownTitle = string.IsNullOrEmpty(shown)
                ? "Автоматически"
                : (IsWarpName(shown) ? WarpTitle(shown) : shown);
            string shownCode = CountryCodeOf(shown);

            Txt(g, "СЕРВЕРЫ", fTitle, Color.FromArgb(255, 138, 160, 176),
                new Rectangle(14, 9, w - 114, 20), StringAlignment.Near);
            int tx = 14;
            if (shownCode != null)
            {
                Flag(g, shownCode, new Rectangle(tx, 35, 24, 14));
                tx += 30;
            }
            Txt(g, shownTitle, fValue, C.Hot, new Rectangle(tx, 31, w - tx - 106, 20), StringAlignment.Near);

            Rectangle pc = new Rectangle(w - 14 - 84, 12, 84, 38);
            using (GraphicsPath p = U.Round(pc, 7))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 10, 26, 24))) g.FillPath(b, p);
            string ping = up && _ping >= 0 ? _ping + " мс" : PingText(shown);
            Txt(g, ping, fValue, up ? C.Hot : C.Hot, pc, StringAlignment.Center);

            using (Pen p = new Pen(Color.FromArgb(255, 27, 42, 44), 1f))
                g.DrawLine(p, 14, 62, w - 14, 62);

            // плитки режимов 01–03, как mode_tile_bg на телефоне
            int gap = 5;
            int tileW = (w - 28 - gap * (ModeCodes.Length - 1)) / ModeCodes.Length;
            for (int i = 0; i < ModeCodes.Length; i++)
            {
                Rectangle r = new Rectangle(14 + i * (tileW + gap), 72, tileW, 58);
                bool on = string.Equals(_server, ModeCodes[i], StringComparison.OrdinalIgnoreCase);
                bool hov = _hover == "mode:" + ModeCodes[i];
                Hot("mode:" + ModeCodes[i], r);
                using (GraphicsPath p = U.Round(r, 8))
                {
                    using (SolidBrush b = new SolidBrush(on ? Color.FromArgb(255, 18, 34, 32) : Color.FromArgb(220, 10, 18, 24)))
                        g.FillPath(b, p);
                    using (Pen pen = new Pen(on ? C.Neon : (hov ? U.A(C.Neon, 180) : Color.FromArgb(255, 40, 54, 60)), on ? 1.5f : 1f))
                        g.DrawPath(pen, p);
                }
                Txt(g, "0" + (i + 1), fMicro, on ? C.Neon : Color.FromArgb(255, 122, 144, 152),
                    new Rectangle(r.X + 8, r.Y + 6, r.Width - 16, 12), StringAlignment.Near);
                Txt(g, ModeCaptions[i], fValue, on ? C.Bright : C.Text,
                    new Rectangle(r.X + 8, r.Y + 26, r.Width - 16, 20), StringAlignment.Near);
            }

            Txt(g, "ВСЕ СЕРВЕРЫ", fRow, Color.FromArgb(255, 138, 160, 176),
                new Rectangle(16, 142, 190, 22), StringAlignment.Near);
            SmallBtn(g, new Rectangle(w - 14 - 100, 137, 100, 32), "ПИНГ ВСЕХ", "pingall");
            Txt(g, "тап — выбрать · п.клик — удалить", fMicro, C.Faint,
                new Rectangle(16, 176, 224, 14), StringAlignment.Near);
            SmallBtn(g, new Rectangle(w - 14 - 122, 172, 122, 30), "СЛУЧАЙНЫЙ", "random");

            string[] nodes = SortedNames();
            int y = 212;
            int rowH = 64;
            if (nodes.Length == 0)
            {
                Box(g, new Rectangle(14, y, w - 28, 58), false, 10);
                Txt(g, "профилей нет · сгенерируй WARP", fNode, C.Faint,
                    new Rectangle(14, y, w - 28, 58), StringAlignment.Center);
                y += 64;
            }
            for (int i = 0; i < nodes.Length; i++)
            {
                string name = nodes[i];
                string title = IsWarpName(name) ? WarpTitle(name) : name;
                Rectangle row = new Rectangle(14, y, w - 28, 60);
                bool sel = string.Equals(name, _sel, StringComparison.OrdinalIgnoreCase);
                bool live = up && string.Equals(_upName, name, StringComparison.OrdinalIgnoreCase);
                bool rowBest = best != null && string.Equals(best, name, StringComparison.OrdinalIgnoreCase)
                    && _confPing.ContainsKey(name);
                bool hov = _hover == "conf:" + name;
                Hot("conf:" + name, row);

                using (GraphicsPath p = U.Round(row, 8))
                {
                    Color fill = live ? Color.FromArgb(255, 20, 44, 40)
                        : (sel ? Color.FromArgb(255, 18, 34, 32)
                        : (hov ? Color.FromArgb(255, 14, 24, 28) : Color.FromArgb(255, 8, 12, 16)));
                    using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                    Color bc = live ? U.A(C.Hot, 170) : (sel ? U.A(C.Neon, 150) : Color.FromArgb(255, 40, 54, 60));
                    using (Pen pen = new Pen(bc, 1f)) g.DrawPath(pen, p);
                }
                if (sel || live)
                    using (SolidBrush b = new SolidBrush(live ? C.Hot : C.Neon))
                        g.FillRectangle(b, row.X + 2, row.Y + 10, 2, row.Height - 20);

                string code = CountryCodeOf(name);
                int rx = row.X + 12;
                if (code != null)
                {
                    Flag(g, code, new Rectangle(rx, row.Y + 19, 34, 22));
                    rx += 44;
                }
                Txt(g, title, fRow, (sel || live) ? C.Bright : C.Text,
                    new Rectangle(rx, row.Y + 10, row.Right - rx - 92, 20), StringAlignment.Near);
                string sub = live ? "ONLINE" : (rowBest ? "ЛУЧШИЙ" : (IsWarpName(name) ? "WARP" : "WG"));
                Txt(g, sub, fMicro, live ? C.Hot : (rowBest ? C.Neon : C.Faint),
                    new Rectangle(rx, row.Y + 32, row.Right - rx - 92, 14), StringAlignment.Near);

                long ms;
                bool hasPing = _confPing.TryGetValue(name, out ms);
                Color msCol = !hasPing ? C.Faint : (ms < 0 ? C.Purple : (rowBest ? C.Neon : C.GreenDim));
                Txt(g, PingText(name), fValue, live ? C.Hot : msCol,
                    new Rectangle(row.Right - 92, row.Y + 20, 78, 20), StringAlignment.Far);

                if (i < nodes.Length - 1)
                    using (Pen p = new Pen(Color.FromArgb(255, 26, 34, 38), 1f))
                        g.DrawLine(p, row.X + 50, row.Bottom + 1, row.Right - 12, row.Bottom + 1);
                y += rowH;
            }

            _contentH[1] = Math.Max(h - NavH, y + 16);
        }

        private string PeerOf(string tunnel)
        {
            try
            {
                string raw = Engine.Show(tunnel);
                string[] lines = raw.Replace("\r", "").Split('\n');
                string hs = "";
                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i].Trim();
                    if (ln.StartsWith("endpoint:", StringComparison.OrdinalIgnoreCase))
                    {
                        string ep = ln.Substring(9).Trim();
                        int colon = ep.LastIndexOf(':');
                        if (colon > 0) return ep.Substring(0, colon);
                        return ep;
                    }
                    if (ln.StartsWith("latest handshake:", StringComparison.OrdinalIgnoreCase))
                        hs = ln.Substring(17).Trim();
                }
                if (hs.Length > 0) return hs;
            }
            catch (Exception) { }
            return "—";
        }

        private void PaintDial(Graphics g, int cx, int cy, int r)
        {
            Rectangle hit = new Rectangle(cx - r - 14, cy - r - 14, (r + 14) * 2, (r + 14) * 2);
            Hot("power", hit);
            bool hover = _hover == "power";

            float pulse = (float)((Math.Sin(_frame * 0.06) + 1) * 0.5);
            Color glow = _state == St.Up ? C.Hot : (_state == St.Busy ? C.Amber : C.Neon);
            int baseA = _state == St.Idle ? 24 : 44;
            int ri = r + 8;
            for (int i = 5; i >= 1; i--)
            {
                int a = (int)(baseA * (i / 5f) * 0.6f + (hover ? 8 : 0));
                using (Pen p = new Pen(U.A(glow, a), 1.2f))
                    g.DrawEllipse(p, cx - ri - i * 2, cy - ri - i * 2, (ri + i * 2) * 2, (ri + i * 2) * 2);
            }

            using (SolidBrush b = new SolidBrush(Color.FromArgb(210, 6, 10, 14)))
                g.FillEllipse(b, cx - r - 8, cy - r - 8, (r + 8) * 2, (r + 8) * 2);
            using (Pen p = new Pen(U.A(glow, _state == St.Idle ? 70 : 110), 1.4f))
                g.DrawEllipse(p, cx - r - 8, cy - r - 8, (r + 8) * 2, (r + 8) * 2);

            int orad = r + 16;
            for (int i = 0; i < 36; i++)
            {
                double a1 = (_frame * (_state == St.Up ? 1.8 : 0.8) + i * 10) * Math.PI / 180.0;
                double a2 = a1 + 4 * Math.PI / 180.0;
                int alpha = 30 + (int)(Math.Abs(Math.Sin(a1)) * 150);
                using (Pen p = new Pen(U.A(glow, alpha), 2f))
                    g.DrawArc(p, cx - orad, cy - orad, orad * 2, orad * 2, (float)(a1 * 180 / Math.PI), (float)((a2 - a1) * 180 / Math.PI));
            }

            if (_state == St.Busy)
            {
                using (Pen p = new Pen(U.A(C.Amber, 220), 3f))
                    g.DrawArc(p, cx - r + 6, cy - r + 6, (r - 6) * 2, (r - 6) * 2, _frame * 6f, 110);
            }
            else if (_state == St.Up)
            {
                using (Pen p = new Pen(U.A(C.Hot, 180 + (int)(pulse * 60)), 2.2f))
                    g.DrawArc(p, cx - r + 6, cy - r + 6, (r - 6) * 2, (r - 6) * 2, -90, 360);
            }

            int orr = 67;
            using (Pen p = new Pen(U.A(glow, _state == St.Idle ? 90 : 170), 1.2f))
                g.DrawEllipse(p, cx - orr, cy - orr, orr * 2, orr * 2);

            int mid = 54;
            using (Pen p = new Pen(U.A(glow, _state == St.Idle ? 100 : 180), 1f))
                g.DrawEllipse(p, cx - mid, cy - mid, mid * 2, mid * 2);

            int bodyR = 41;
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(cx - bodyR, cy - bodyR, bodyR * 2, bodyR * 2);
                using (PathGradientBrush pg = new PathGradientBrush(p))
                {
                    pg.CenterColor = Color.FromArgb(255, 13, 28, 34);
                    pg.SurroundColors = new Color[] { Color.FromArgb(255, 4, 7, 11) };
                    g.FillEllipse(pg, cx - bodyR, cy - bodyR, bodyR * 2, bodyR * 2);
                }
                using (Pen pen = new Pen(U.A(glow, _state == St.Idle ? 130 : 220), 1.6f))
                    g.DrawEllipse(pen, cx - bodyR, cy - bodyR, bodyR * 2, bodyR * 2);
            }

            int irc = 15;
            using (Pen p = new Pen(glow, 4f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawArc(p, cx - irc, cy - irc + 2, irc * 2, irc * 2, -55, 290);
            }
            using (Pen p = new Pen(glow, 4f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawLine(p, cx, cy - irc - 3, cx, cy - 4);
            }
        }

        private void PaintGraph(Graphics g, Rectangle r)
        {
            using (GraphicsPath p = U.Round(r, 8))
            {
                using (SolidBrush b = new SolidBrush(U.A(C.Card, 238))) g.FillPath(b, p);
                using (Pen pen = new Pen(U.A(C.Edge, 160), 1f)) g.DrawPath(pen, p);
            }

            for (int k = 0; k < 3; k++)
            {
                int y = r.Y + 8 + k * (r.Height - 16) / 2;
                using (Pen pen = new Pen(U.A(C.Edge, 70), 1f))
                    g.DrawLine(pen, r.X + 6, y, r.Right - 6, y);
            }

            long max = 1;
            for (int i = 0; i < _histDown.Length; i++)
            {
                if (_histDown[i] > max) max = _histDown[i];
                if (_histUp[i] > max) max = _histUp[i];
            }
            if (_peakDown > max) max = _peakDown;
            if (_peakUp > max) max = _peakUp;

            DrawSeries(g, r, _histUp, max, U.A(C.Purple, 200), false);
            DrawSeries(g, r, _histDown, max, U.A(C.Hot, 220), true);
        }

        private void DrawSeries(Graphics g, Rectangle r, long[] data, long max, Color c, bool fill)
        {
            int n = data.Length;
            PointF[] pts = new PointF[n];
            for (int i = 0; i < n; i++)
            {
                int idx = (_histPos + i) % n;
                float x = r.X + 6 + (r.Width - 12) * i / (float)(n - 1);
                float y = r.Bottom - 6 - (float)data[idx] / max * (r.Height - 14);
                pts[i] = new PointF(x, y);
            }
            if (fill)
            {
                using (GraphicsPath p = new GraphicsPath())
                {
                    p.AddLines(pts);
                    p.AddLine(r.Right - 6, r.Bottom - 6, r.X + 6, r.Bottom - 6);
                    p.CloseFigure();
                    using (LinearGradientBrush b = new LinearGradientBrush(r, U.A(c, 60), U.A(c, 0), 90f))
                        g.FillPath(b, p);
                }
            }
            using (Pen pen = new Pen(c, 1.4f)) g.DrawLines(pen, pts);
        }

        // ---------- WARP ----------

        private void PaintWarp(Graphics g, int w, int h)
        {
            if (_warpPage == 1)
            {
                PaintWarpParams(g, w, h);
                return;
            }
            Txt(g, "WARP // AMNEZIAWG", fTitle, Color.FromArgb(255, 138, 160, 176),
                new Rectangle(14, 10, w - 28, 20), StringAlignment.Near);
            Txt(g, "бесплатный ключ Cloudflare · страна в ленте", fSub, C.Faint,
                new Rectangle(14, 36, w - 28, 24), StringAlignment.Near);

            WarpStrip(g, w, 66);

            Txt(g, "параметры: MTU " + _pMtu + " · порт " + _pPort + " · DNS " + _pDns, fMicro,
                Color.FromArgb(255, 90, 106, 112), new Rectangle(14, 108, w - 28, 14), StringAlignment.Near);

            string picked = _warpCountry == "random" ? "РАЗНЫЕ"
                : (CountryNames.ContainsKey(_warpCountry) ? CountryNames[_warpCountry] : "РАЗНЫЕ");
            Button(g, "warp", "СГЕНЕРИРОВАТЬ WARP", new Rectangle(14, 128, w - 138, 46), true);
            Button(g, "params", "ПАРАМЕТРЫ", new Rectangle(w - 118, 128, 104, 46), false);
            Button(g, "countries", "WARP · ВСЕ СТРАНЫ", new Rectangle(14, 182, w - 28, 40), false);

            string status;
            if (_state == St.Up) status = "подключено · " + NodeLabel(_upName);
            else if (_state == St.Busy) status = "подключаю " + NodeLabel(_pendingName) + "...";
            else status = "выбрано: " + picked + " · жми «ПОДКЛЮЧИТЬСЯ К WARP»";
            int statusY = 230;
            Txt(g, status, fNode, _state == St.Up ? C.Hot : Color.FromArgb(255, 122, 144, 152),
                new Rectangle(14, statusY, w - 28, 16), StringAlignment.Near);

            Rectangle conf = new Rectangle(14, 252, w - 28, 102);
            using (GraphicsPath p = U.Round(conf, 12))
            {
                using (LinearGradientBrush b = new LinearGradientBrush(conf,
                    Color.FromArgb(102, 8, 16, 24), Color.FromArgb(64, 4, 6, 9), 90f)) g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(51, 75, 255, 216), 1f)) g.DrawPath(pen, p);
            }
            Txt(g, "КОНФИГ", fMicro, Color.FromArgb(255, 106, 114, 120),
                new Rectangle(conf.X + 10, conf.Y + 6, conf.Width - 20, 12), StringAlignment.Near);
            TextWrap(g, _preview, fMicro, Color.FromArgb(255, 138, 170, 152),
                new Rectangle(conf.X + 10, conf.Y + 20, conf.Width - 20, conf.Height - 24), StringAlignment.Near);

            Button(g, "warpconn", "ПОДКЛЮЧИТЬСЯ К WARP", new Rectangle(14, 366, w - 28, 46), true);

            using (Pen p = new Pen(Color.FromArgb(255, 34, 40, 44), 1f))
                g.DrawLine(p, 14, 424, w - 14, 424);
            Txt(g, "свой AmneziaWG / WireGuard конфиг — только из файла", fMicro,
                Color.FromArgb(255, 106, 114, 120), new Rectangle(14, 434, w - 28, 16), StringAlignment.Near);
            Button(g, "import", "ЗАГРУЗИТЬ КОНФИГ ИЗ ФАЙЛА", new Rectangle(14, 454, w - 28, 42), false);
            Button(g, "paste", "ВСТАВИТЬ ИЗ БУФЕРА", new Rectangle(14, 502, w - 28, 36), false);

            Txt(g, "МОИ WARP", fRow, Color.FromArgb(255, 138, 160, 176),
                new Rectangle(14, 548, 160, 20), StringAlignment.Near);
            Txt(g, "тап — выбрать · правый клик — удалить", fMicro, Color.FromArgb(255, 90, 100, 112),
                new Rectangle(150, 550, w - 164, 14), StringAlignment.Far);

            string[] warps = WarpNames();
            int y = 574;
            int rowH = 56;
            if (warps.Length == 0)
            {
                Box(g, new Rectangle(14, y, w - 28, 56), false, 12);
                Txt(g, "своих ключей нет · страны — в «СЕРВЕРЫ»", fNode, C.Faint,
                    new Rectangle(14, y, w - 28, 56), StringAlignment.Center);
                y += 64;
            }
            for (int i = 0; i < warps.Length; i++)
            {
                string name = warps[i];
                Rectangle row = new Rectangle(14, y, w - 28, rowH - 1);
                bool sel = string.Equals(name, _sel, StringComparison.OrdinalIgnoreCase);
                bool live = _state == St.Up && string.Equals(_upName, name, StringComparison.OrdinalIgnoreCase);
                bool hov = _hover == "conf:" + name;
                Hot("conf:" + name, row);
                if (sel || live || hov)
                {
                    using (SolidBrush b = new SolidBrush(live ? U.A(C.Hot, 24) : U.A(C.Neon, sel ? 26 : 10)))
                        g.FillRectangle(b, row);
                    using (SolidBrush b = new SolidBrush(live ? C.Hot : C.Neon))
                        g.FillRectangle(b, row.X, row.Y + 8, 3, row.Height - 16);
                }
                Txt(g, name, fRow, (sel || live) ? C.Bright : C.Text,
                    new Rectangle(row.X + 14, row.Y + 9, row.Width - 130, 20), StringAlignment.Near);
                Txt(g, live ? "ONLINE" : "WARP-ключ", fMicro, live ? C.Hot : C.Faint,
                    new Rectangle(row.X + 14, row.Y + 30, row.Width - 130, 12), StringAlignment.Near);
                Txt(g, PingText(name), fValue, live ? C.Hot : C.GreenDim,
                    new Rectangle(row.Right - 100, row.Y + 15, 86, 20), StringAlignment.Far);
                if (i < warps.Length - 1)
                    using (Pen p = new Pen(Color.FromArgb(255, 26, 34, 38), 1f))
                        g.DrawLine(p, row.X + 12, row.Bottom, row.Right - 12, row.Bottom);
                y += rowH;
            }

            int by = y + 10;
            Button(g, "show", "ПОКАЗАТЬ", new Rectangle(14, by, 112, 34), false);
            Button(g, "delete", "УДАЛИТЬ", new Rectangle(134, by, 112, 34), false);
            Button(g, "folder", "ПАПКА", new Rectangle(254, by, w - 268, 34), false);

            _contentH[2] = by + 34 + 16;
        }

        /// <summary>горизонтальная лента стран как HorizontalScrollView на телефоне:
        /// колесо и перетаскивание листают её вбок, клик выбирает страну.</summary>
        private void WarpStrip(Graphics g, int w, int y)
        {
            const int chipH = 36, gap = 6, pad = 12;
            Rectangle view = new Rectangle(pad, y, w - pad * 2, chipH);
            Hot("warpstrip", view);

            // ширины чипов зависят от названия страны
            int[] widths = new int[CountryOrder.Length + 1];
            int total = 0;
            for (int i = 0; i < widths.Length; i++)
            {
                string code = i == 0 ? "random" : CountryOrder[i - 1];
                string label = code == "random" ? "РАЗНЫЕ" : CountryNames[code];
                float tw = g.MeasureString(label, fChip).Width;
                widths[i] = (code == "random" ? 0 : 26) + (int)tw + 22;
                total += widths[i] + gap;
            }
            total = Math.Max(0, total - gap);
            _warpChipTotal = total;
            int max = Math.Max(0, total - view.Width);
            if (_warpChipX > max) _warpChipX = max;
            if (_warpChipX < 0) _warpChipX = 0;

            GraphicsState st = g.Save();
            g.SetClip(view);
            int x = view.X - _warpChipX;
            for (int i = 0; i < widths.Length; i++)
            {
                string code = i == 0 ? "random" : CountryOrder[i - 1];
                Rectangle r = new Rectangle(x, y, widths[i], chipH);
                if (r.Right >= view.X && r.X <= view.Right)
                {
                    bool on = string.Equals(_warpCountry, code, StringComparison.OrdinalIgnoreCase);
                    bool hov = _hover == "wc:" + code;
                    Hot("wc:" + code, r);
                    using (GraphicsPath p = U.Round(r, 12))
                    {
                        using (SolidBrush b = new SolidBrush(on ? Color.FromArgb(255, 26, 58, 54)
                            : (hov ? Color.FromArgb(255, 18, 26, 30) : Color.FromArgb(255, 10, 14, 18))))
                            g.FillPath(b, p);
                        using (Pen pen = new Pen(on ? C.Hot : Color.FromArgb(255, 42, 58, 64), 1f)) g.DrawPath(pen, p);
                    }
                    int tx = r.X + 8;
                    if (code != "random")
                    {
                        Flag(g, code, new Rectangle(tx, r.Y + 11, 22, 14));
                        tx += 26;
                    }
                    Txt(g, code == "random" ? "РАЗНЫЕ" : CountryNames[code], fChip,
                        on ? Color.FromArgb(255, 124, 255, 226) : Color.FromArgb(255, 122, 144, 152),
                        new Rectangle(tx, r.Y, r.Right - tx - 6, r.Height), StringAlignment.Center);
                }
                x += widths[i] + gap;
            }
            g.Restore(st);
        }

        private void PaintWarpParams(Graphics g, int w, int h)
        {
            SectionTitle(g, "WARP // ПАРАМЕТРЫ", 20, 16);
            Button(g, "wpback", "‹ НАЗАД", new Rectangle(w - 104, 12, 88, 28), false);
            Txt(g, "маскировка = AmneziaWG-обманки: свежие байты на каждый коннект", fSub, C.Faint,
                new Rectangle(20, 46, w - 40, 14), StringAlignment.Near);
            Txt(g, "свежие обманки ломают фингерпринт — по нему и банят", fSub, C.Faint,
                new Rectangle(20, 60, w - 40, 14), StringAlignment.Near);

            WarpOpts o = Warp.Opts();
            int y = 84;
            y = PRow(g, w, y, "MTU" + (o.MtuAuto ? " · авто" : ""), o.Mtu.ToString(), "wpmtu-", "wpmtu+");
            y = PRow(g, w, y, "ПОРТ", o.Port == 0 ? "авто" : o.Port.ToString(), null, "wpport");
            y = PRow(g, w, y, "KEEPALIVE", o.Keepalive.ToString(), "wpka-", "wpka+");
            y = PRow(g, w, y, "JC · мусорных пакетов", o.Jc.ToString(), "wpjc-", "wpjc+");
            y = PRow(g, w, y, "JMIN · байт", o.Jmin.ToString(), "wpjmin-", "wpjmin+");
            y = PRow(g, w, y, "JMAX · байт", o.Jmax.ToString(), "wpjmax-", "wpjmax+");
            y = PRow(g, w, y, "JITTER · разброс J, %", o.Jitter.ToString(), "wpjit-", "wpjit+");
            y = PRow(g, w, y, "ОБМАНОК I · штук", o.Decoys.ToString(), "wpdcy-", "wpdcy+");
            y = PRow(g, w, y, "DNS", o.Dns.Replace(" ", ""), null, "wpdns");

            y += 8;
            y = PToggle(g, w, y, "wpmask", "DPI-МАСКИРОВКА (AMNEZIAWG)", o.Mask);
            y = PToggle(g, w, y, "wpfresh", "СВЕЖИЕ ОБМАНКИ НА КАЖДЫЙ КОННЕКТ", o.Fresh);
            y = PToggle(g, w, y, "wpfq", "ОБМАНКА ПОД QUIC (I1)", o.FakeQuic);
            y = PToggle(g, w, y, "wpft", "ОБМАНКА ПОД TLS (ClientHello)", o.FakeTls);
            y = PToggle(g, w, y, "wpsni", "TLS-ОБМАНКА С ЖИВЫМ SNI (правдоподобнее)", o.RandomSni);
            y = PToggle(g, w, y, "wpshuf", "МЕШАТЬ ПОРЯДОК ОБМАНОК МЕЖДУ КОННЕКТАМИ", o.ShuffleDecoys);
            y = PToggle(g, w, y, "wpfike", "ОБМАНКА ПОД IKE / IPSEC (порт 500)", o.FakeIke);
            y = PToggle(g, w, y, "wpfstun", "ОБМАНКА ПОД STUN (звонки / WebRTC)", o.FakeStun);
            y = PToggle(g, w, y, "wpfdtls", "ОБМАНКА ПОД DTLS (медиа)", o.FakeDtls);
            y = PToggle(g, w, y, "wpfd", "ОБМАНКА ПОД DNS-ЗАПРОС", o.FakeDns);
            y = PToggle(g, w, y, "wpfntp", "ОБМАНКА ПОД NTP (порт 123)", o.FakeNtp);
            y = PToggle(g, w, y, "wpaggr", "АГРЕССИВНО (больше мусора)", o.Aggressive);
            y = PToggle(g, w, y, "wpmtuauto", "MTU АВТО (1280/1360/1420)", o.MtuAuto);
            y = PToggle(g, w, y, "wprport", "СЛУЧАЙНЫЙ ПОРЯДОК ПОРТОВ", o.RandomPort);
            y = PToggle(g, w, y, "wprdns", "СЛУЧАЙНЫЙ DNS ИЗ ПУЛА", o.RandomDns);
            y = PToggle(g, w, y, "wprhost", "РОТАЦИЯ ANYCAST-IP ПРИ БАНЕ", o.RotateHost);

            _contentH[2] = y + 16;
        }

        private int PRow(Graphics g, int w, int y, string label, string val, string minusId, string plusId)
        {
            Rectangle r = new Rectangle(16, y, w - 32, 38);
            Box(g, r, false, 10);
            Txt(g, label, fMicro, C.Faint, new Rectangle(r.X + 12, r.Y + 2, 200, 16), StringAlignment.Near);
            Txt(g, val, fNode, C.Bright, new Rectangle(r.X + 12, r.Y + 18, 220, 16), StringAlignment.Near);

            if (minusId != null)
            {
                Rectangle m = new Rectangle(r.Right - 78, r.Y + 7, 30, 24);
                Rectangle p = new Rectangle(r.Right - 42, r.Y + 7, 30, 24);
                SmallBtn(g, m, "−", minusId);
                SmallBtn(g, p, "+", plusId);
            }
            else if (plusId != null)
            {
                Rectangle c = new Rectangle(r.Right - 78, r.Y + 7, 66, 24);
                SmallBtn(g, c, "›", plusId);
            }
            return y + 42;
        }

        private int PToggle(Graphics g, int w, int y, string id, string label, bool on)
        {
            Rectangle r = new Rectangle(16, y, w - 32, 36);
            ToggleRow(g, id, label, on, r);
            return y + 40;
        }

        private void SmallBtn(Graphics g, Rectangle r, string text, string id)
        {
            Hot(id, r);
            bool hov = _hover == id;
            using (GraphicsPath p = U.Round(r, 8))
            {
                using (SolidBrush b = new SolidBrush(hov ? U.A(C.Neon, 30) : U.A(C.Card, 220))) g.FillPath(b, p);
                using (Pen pen = new Pen(hov ? C.Neon : U.A(C.Edge, 170), 1f)) g.DrawPath(pen, p);
            }
            Txt(g, text, fNode, hov ? C.Bright : C.Text, r, StringAlignment.Center);
        }

        /// <summary>свои WARP-ключи. Страновые профили живут в «СЕРВЕРЫ» и в
        /// сетке стран — иначе вкладка WARP дублировала все 30 строк.</summary>
        private string[] WarpNames()
        {
            List<string> l = new List<string>();
            for (int i = 0; i < _confNames.Length; i++)
            {
                string n = _confNames[i];
                if (CountryCodeOf(n) != null) continue;
                string low = n.ToLowerInvariant();
                if (low.IndexOf("warp", StringComparison.Ordinal) >= 0
                    || low.IndexOf("awg", StringComparison.Ordinal) >= 0)
                    l.Add(n);
            }
            return l.ToArray();
        }

        private string Preview(string path)
        {
            if (path == null) return "—";
            try
            {
                string[] lines = File.ReadAllLines(path);
                StringBuilder sb = new StringBuilder();
                int shown = 0;
                for (int i = 0; i < lines.Length && shown < 7; i++)
                {
                    string ln = lines[i];
                    string t = ln.Trim();
                    if (t.Length == 0) continue;
                    // обфускация AmneziaWG: S/H/J/I-параметры не нужны в превью
                    if (shown > 0 && (t.StartsWith("S1") || t.StartsWith("S2") || t.StartsWith("S3")
                        || t.StartsWith("S4") || t.StartsWith("H1") || t.StartsWith("H2")
                        || t.StartsWith("H3") || t.StartsWith("H4") || t.StartsWith("Jc")
                        || t.StartsWith("Jmin") || t.StartsWith("Jmax") || t.StartsWith("I1")
                        || t.StartsWith("I2") || t.StartsWith("I3") || t.StartsWith("I4")
                        || t.StartsWith("I5"))) continue;
                    int eq = ln.IndexOf('=');
                    if (eq > 0 && ln.Substring(0, eq).Trim().Equals("PrivateKey", StringComparison.OrdinalIgnoreCase))
                    {
                        string v = ln.Substring(eq + 1).Trim();
                        if (v.Length > 8) v = v.Substring(0, 6) + "…" + v.Substring(v.Length - 4, 4);
                        ln = ln.Substring(0, eq + 1) + " " + v;
                    }
                    sb.AppendLine(ln.Length > 46 ? ln.Substring(0, 46) + "…" : ln);
                    shown++;
                }
                return sb.ToString();
            }
            catch (Exception) { return "—"; }
        }

        // ---------- НАСТРОЙКИ ----------

        private void PaintSettings(Graphics g, int w, int h)
        {
            Txt(g, "НАСТРОЙКИ // СИСТЕМА", fTitle, Color.FromArgb(255, 138, 160, 176),
                new Rectangle(14, 10, w - 28, 20), StringAlignment.Near);
            Txt(g, "диагностика ядра · ручные серверы — во вкладке «СЕРВЕРЫ»", fSub, C.Faint,
                new Rectangle(14, 36, w - 28, 22), StringAlignment.Near);

            Rectangle core = new Rectangle(14, 66, w - 28, 78);
            using (GraphicsPath p = U.Round(core, 12))
            {
                using (LinearGradientBrush b = new LinearGradientBrush(core,
                    Color.FromArgb(102, 8, 16, 24), Color.FromArgb(64, 4, 6, 9), 90f)) g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(51, 75, 255, 216), 1f)) g.DrawPath(pen, p);
            }
            Txt(g, "CORE  AMNEZIAWG " + (Engine.Present() ? "· найден" : "· нет"), fNode, C.GreenDim,
                new Rectangle(core.X + 12, core.Y + 8, core.Width - 24, 16), StringAlignment.Near);
            Txt(g, "TUN   WINTUN → WARP / WIREGUARD", fNode, C.GreenDim,
                new Rectangle(core.X + 12, core.Y + 29, core.Width - 24, 16), StringAlignment.Near);
            Txt(g, "UI    vpn-cborchik " + Program.Version() + " · pc edition", fNode, C.GreenDim,
                new Rectangle(core.X + 12, core.Y + 50, core.Width - 24, 16), StringAlignment.Near);

            Button(g, "update", "ОБНОВИТЬ", new Rectangle(14, 154, 112, 38), true);
            TextWrap(g, _updStatus, fMicro, C.Faint,
                new Rectangle(134, 158, w - 148, 34), StringAlignment.Near);

            PaintTelemetry(g, new Rectangle(14, 202, w - 28, 100));

            Button(g, "logcopy", "СКОПИРОВАТЬ ЛОГ", new Rectangle(14, 312, w - 124, 40), true);
            Button(g, "logclear", "ОЧИСТИТЬ", new Rectangle(w - 104, 312, 90, 40), false);

            Rectangle logr = new Rectangle(14, 362, w - 28, 216);
            using (GraphicsPath p = U.Round(logr, 12))
            {
                using (LinearGradientBrush b = new LinearGradientBrush(logr,
                    Color.FromArgb(138, 10, 20, 32), Color.FromArgb(85, 5, 8, 12), 90f)) g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(102, 51, 214, 255), 1f)) g.DrawPath(pen, p);
            }
            string[] lines = _logText.Replace("\r", "").Split('\n');
            using (Font lf = new Font("Consolas", 7.2f))
            {
                int step = 13;
                int maxLines = (logr.Height - 16) / step;
                int start = lines.Length - maxLines;
                if (start < 0) start = 0;
                int y = logr.Y + 8;
                for (int i = start; i < lines.Length && y < logr.Bottom - 12; i++)
                {
                    if (lines[i].Length == 0) { y += step; continue; }
                    string ln = lines[i].Length > 58 ? lines[i].Substring(0, 58) : lines[i];
                    using (SolidBrush b = new SolidBrush(C.Dim))
                        g.DrawString(ln, lf, b, logr.X + 9, y);
                    y += step;
                }
            }

            ToggleRow(g, "netwatch", "СТОРОЖ ИНТЕРНЕТА · АВТО-ОТКАТ",
                Store.Get("netwatch", "1") == "1", new Rectangle(14, 588, w - 28, 38));
            Button(g, "reset", "СБРОСИТЬ СЕТЬ", new Rectangle(14, 634, w - 28, 36), false);

            Txt(g, "vpn-cborchik  //  автор: vpn-ot-cvetika", fFooter, U.A(C.Neon, 220),
                new Rectangle(0, 682, w, 20), StringAlignment.Center);

            _contentH[3] = 716;
        }

        /// <summary>живая панель как HackerTelemetryView на телефоне: радар,
        /// память, потоки и эквалайзер. Декоративная, данные настоящие.</summary>
        private void PaintTelemetry(Graphics g, Rectangle r)
        {
            using (GraphicsPath p = U.Round(r, 12))
            {
                using (LinearGradientBrush b = new LinearGradientBrush(r,
                    Color.FromArgb(240, 18, 30, 36), Color.FromArgb(240, 8, 13, 18), 90f)) g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(102, 75, 255, 216), 1f)) g.DrawPath(pen, p);
            }

            int cx = r.X + 48, cy = r.Y + r.Height / 2, rr = 30;
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(cx - rr * 2, cy - rr * 2, rr * 4, rr * 4);
                using (PathGradientBrush b = new PathGradientBrush(p))
                {
                    b.CenterColor = Color.FromArgb(85, 75, 255, 216);
                    b.SurroundColors = new Color[] { Color.FromArgb(0, 75, 255, 216) };
                    g.FillEllipse(b, cx - rr * 2, cy - rr * 2, rr * 4, rr * 4);
                }
            }
            using (SolidBrush b = new SolidBrush(Color.FromArgb(51, 11, 42, 38)))
                g.FillEllipse(b, cx - rr, cy - rr, rr * 2, rr * 2);
            using (Pen p = new Pen(Color.FromArgb(85, 80, 200, 192), 1f))
            {
                g.DrawEllipse(p, cx - rr, cy - rr, rr * 2, rr * 2);
                g.DrawEllipse(p, cx - rr * 0.62f, cy - rr * 0.62f, rr * 1.24f, rr * 1.24f);
                g.DrawEllipse(p, cx - rr * 0.28f, cy - rr * 0.28f, rr * 0.56f, rr * 0.56f);
                g.DrawLine(p, cx - rr, cy, cx + rr, cy);
                g.DrawLine(p, cx, cy - rr, cx, cy + rr);
            }
            // разворот радара и цели
            double a = _frame * 2.6 * Math.PI / 180.0;
            using (Pen p = new Pen(U.A(C.Hot, 120), 1.4f))
                g.DrawLine(p, cx, cy, cx + (float)(Math.Cos(a) * rr), cy + (float)(Math.Sin(a) * rr));
            for (int i = 0; i < 3; i++)
            {
                double ta = a * (0.7 + i * 0.2) + i * 2.1;
                float bx = cx + (float)(Math.Cos(ta) * rr * (0.42f + i * 0.16f));
                float by = cy + (float)(Math.Sin(ta) * rr * (0.42f + i * 0.16f));
                using (SolidBrush b = new SolidBrush(U.A(C.Hot, 150 + (i * 30))))
                    g.FillEllipse(b, bx - 1.5f, by - 1.5f, 3f, 3f);
            }

            int tx = r.X + 92, ty = r.Y + 10;
            Txt(g, "CORE :: ONLINE", fValue, C.Hot, new Rectangle(tx, ty, r.Width - 104, 16), StringAlignment.Near);
            Txt(g, "RAM " + _telMb + " MB   THREADS " + _telThreads, fMicro, C.GreenDim,
                new Rectangle(tx, ty + 20, r.Width - 104, 14), StringAlignment.Near);
            TimeSpan up = DateTime.Now - _boot;
            string upText = ((int)up.TotalHours).ToString("00") + ":" + up.Minutes.ToString("00") + ":" + up.Seconds.ToString("00");
            Txt(g, "UPTIME " + upText + "   ENTROPY 0.998", fMicro, C.Faint,
                new Rectangle(tx, ty + 38, r.Width - 104, 14), StringAlignment.Near);

            int eqX = tx, eqBase = r.Bottom - 9;
            for (int i = 0; i < 12; i++)
            {
                float amp = 0.35f + 0.65f * (float)((Math.Sin(_frame * 0.19 + i * 0.34) + 1) * 0.5);
                float bh = 2f + 9f * amp;
                using (SolidBrush b = new SolidBrush(U.A(C.Hot, 100 + (int)(110 * amp))))
                    g.FillRectangle(b, eqX + i * 9, eqBase - bh, 4, bh);
            }
            using (SolidBrush b = new SolidBrush(U.A(C.Hot, 60)))
                g.FillRectangle(b, r.X + 82, r.Bottom - 8, r.Width - 94, 1);
        }

        // ---------- навигация / тосты ----------

        private void PaintScrollbar(Graphics g, int w, int h)
        {
            int view = h - NavH;
            int max = _contentH[_tab] - view;
            if (max <= 0) return;
            int trackH = view - 16;
            int barH = Math.Max(28, trackH * view / _contentH[_tab]);
            int barY = 8 + (trackH - barH) * _scroll[_tab] / max;
            using (SolidBrush b = new SolidBrush(U.A(C.Neon, 120)))
                g.FillRectangle(b, w - 5, barY, 3, barH);
        }

        private void PaintNav(Graphics g, int w, int h)
        {
            int y = h - NavH;
            // как bottom_nav_bg: непрозрачная тёмная плашка, чтобы контент
            // не просвечивал сквозь вкладки
            using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(0, y, w, NavH),
                Color.FromArgb(255, 10, 20, 24), Color.FromArgb(255, 4, 6, 8), 90f))
                g.FillRectangle(b, 0, y, w, NavH);
            using (Pen p = new Pen(Color.FromArgb(150, 75, 255, 216), 1f))
                g.DrawLine(p, 0, y, w, y);
            using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(0, y + 1, w, 7),
                Color.FromArgb(34, 22, 255, 180), Color.FromArgb(0, 22, 255, 180), 90f))
                g.FillRectangle(b, 0, y + 1, w, 7);

            string[] labels = new string[] { "ВПН", "СЕРВЕРЫ", "WARP", "НАСТРОЙКИ" };
            int n = labels.Length;
            int cw = w / n;
            for (int i = 0; i < n; i++)
            {
                Rectangle r = new Rectangle(i * cw, y, cw, NavH);
                bool active = _tab == i;
                bool hover = _hover == "tab:" + i;
                Hot("tab:" + i, r);

                if (active)
                {
                    Rectangle box = new Rectangle(r.X + 6, y + 5, cw - 12, NavH - 9);
                    using (GraphicsPath p = U.Round(box, 8))
                    {
                        using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 12, 20, 22))) g.FillPath(b, p);
                        using (Pen pen = new Pen(Color.FromArgb(255, 46, 74, 74), 1f)) g.DrawPath(pen, p);
                    }
                    using (SolidBrush b = new SolidBrush(C.Hot))
                        g.FillRectangle(b, r.X + cw / 2 - 13, y, 26, 2);
                }
                else if (hover)
                {
                    using (SolidBrush b = new SolidBrush(U.A(C.Neon, 12)))
                        g.FillRectangle(b, r.X + 6, y + 5, cw - 12, NavH - 9);
                }

                Color c = active ? C.Hot : (hover ? U.A(C.Neon, 190) : Color.FromArgb(255, 138, 160, 176));
                DrawNavIcon(g, i, r.X + cw / 2, y + 20, c);
                Txt(g, labels[i], fNav, c, new Rectangle(r.X, y + 32, cw, 15), StringAlignment.Center);
            }
        }

        private void DrawNavIcon(Graphics g, int kind, int cx, int cy, Color c)
        {
            using (Pen p = new Pen(c, 1.5f))
            {
                if (kind == 0)
                {
                    // круглая кнопка питания
                    g.DrawArc(p, cx - 7, cy - 7, 14, 14, -55, 290);
                    g.DrawLine(p, cx, cy - 10, cx, cy - 3);
                }
                else if (kind == 1)
                {
                    // список узлов
                    for (int i = -1; i <= 1; i++)
                    {
                        g.DrawLine(p, cx - 8, cy + i * 6, cx - 3, cy + i * 6);
                        g.DrawLine(p, cx, cy + i * 6, cx + 8, cy + i * 6);
                    }
                }
                else if (kind == 2)
                {
                    g.DrawLine(p, cx + 2, cy - 9, cx - 2, cy + 1);
                    g.DrawLine(p, cx - 2, cy + 1, cx - 6, cy + 1);
                    g.DrawLine(p, cx - 6, cy + 1, cx - 4, cy + 9);
                }
                else
                {
                    g.DrawEllipse(p, cx - 4, cy - 4, 8, 8);
                    for (int i = 0; i < 8; i++)
                    {
                        double a = i * Math.PI / 4;
                        g.DrawLine(p, cx + (float)(Math.Cos(a) * 6), cy + (float)(Math.Sin(a) * 6),
                            cx + (float)(Math.Cos(a) * 9), cy + (float)(Math.Sin(a) * 9));
                    }
                }
            }
        }

        private void PaintToast(Graphics g, int w, int h)
        {
            if (_toast.Length == 0) return;
            double age = (DateTime.Now - _toastTs).TotalSeconds;
            if (age > 4.5) { _toast = ""; return; }
            int alpha = age > 3.5 ? (int)(255 * (4.5 - age)) : 255;

            SizeF sz = g.MeasureString(_toast, fMono);
            int tw = (int)sz.Width + 28;
            if (tw > w - 24) tw = w - 24;
            int th = 30;
            Rectangle r = new Rectangle((w - tw) / 2, 8, tw, th);
            using (GraphicsPath p = U.Round(r, 8))
            {
                using (SolidBrush b = new SolidBrush(U.A(Color.FromArgb(6, 12, 18), alpha))) g.FillPath(b, p);
                using (Pen pen = new Pen(U.A(C.Neon, alpha / 2), 1f)) g.DrawPath(pen, p);
            }
            Txt(g, _toast, fMono, U.A(C.Text, alpha), r, StringAlignment.Center);
        }
    }
}
