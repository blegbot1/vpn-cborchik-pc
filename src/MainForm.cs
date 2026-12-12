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
        private string _ipText = "—";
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
        // подпись узла: "WARP · 162.159.192.1:2408 · amneziawg" — читается один
        // раз при RefreshConfs, чтобы не дёргать диск на каждый кадр
        private readonly Dictionary<string, string> _nodeMeta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private int _pingAllBusy;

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

            fBrand = new Font("Consolas", 14.25f, FontStyle.Bold);
            fChip = new Font("Consolas", 8f, FontStyle.Bold);
            fInstr = new Font("Consolas", 9.75f, FontStyle.Bold);
            fNode = new Font("Consolas", 8.25f, FontStyle.Regular);
            fTraffic = new Font("Consolas", 9.4f, FontStyle.Bold);
            fLabel = new Font("Consolas", 6.9f, FontStyle.Regular);
            fValue = new Font("Consolas", 7.6f, FontStyle.Bold);
            fTitle = new Font("Consolas", 13.5f, FontStyle.Bold);
            fSub = new Font("Consolas", 7f, FontStyle.Regular);
            fBtn = new Font("Consolas", 7.6f, FontStyle.Bold);
            fNav = new Font("Consolas", 7f, FontStyle.Bold);
            fMono = new Font("Consolas", 7f, FontStyle.Regular);
            fMicro = new Font("Consolas", 6.2f, FontStyle.Regular);
            fFooter = new Font("Consolas", 8.25f, FontStyle.Bold);
            fRow = new Font("Consolas", 9f, FontStyle.Bold);

            _icon = MakeIcon();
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
            RefreshConfs();
            string last = Store.Get("config", "");
            if (last.Length > 0) _sel = last;
            if (_sel.Length == 0 && _confNames.Length > 0) _sel = _confNames[0];
            string srv = Store.Get("server", "auto");
            // вкладки «СЕРВЕРЫ» на ПК больше нет: страны БС не применяются (нет
            // x64-движка), а сохранённый DE7 давал «WARP · Германия» в статусе.
            if (!Servers.IsMode(srv)) { srv = "auto"; Store.Set("server", "auto"); }
            _server = srv.Length > 0 ? srv : "auto";

            // подбор живого туннеля и сброс сети — в фоне: awg.exe show/sc/powershell
            // на UI-потоке давали стартовый фриз на десятки секунд
            Thread at = new Thread(delegate()
            {
                string live = null;
                try { live = Tunnel.Adopt(); } catch (Exception) { }
                if (live == null)
                {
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
            AutoUpdate(false);
            RefreshSelCache();
        }

        private Icon MakeIcon()
        {
            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (SolidBrush b = new SolidBrush(C.BgBottom)) g.FillEllipse(b, 0, 0, 31, 31);
                using (Pen p = new Pen(C.Neon, 3f)) g.DrawEllipse(p, 2, 2, 27, 27);
                using (Pen p = new Pen(C.Neon, 2f)) g.DrawArc(p, 8, 8, 15, 15, -60, 300);
            }
            IntPtr h = bmp.GetHicon();
            bmp.Dispose();
            return Icon.FromHandle(h);
        }

        /// <summary>Ярлыки в меню Пуск/на рабочем столе всегда указывают на текущий exe.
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
                // рабочий стол не навязываем: правим ярлык только если он уже был
                if (File.Exists(desk)) MakeLnk(desk, exe, work);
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
            if (id.StartsWith("tab:"))
            {
                _tab = int.Parse(id.Substring(4));
                if (_tab == 2) RefreshLog();
                return;
            }
            if (id.StartsWith("mode:"))
            {
                SelectServer(id.Substring(5));
                return;
            }
            if (id.StartsWith("wp"))
            {
                WarpParam(id);
                return;
            }
            if (id.StartsWith("srv:"))
            {
                SelectServer(id.Substring(4));
                return;
            }
            if (id == "rndsrv")
            {
                SelectServer(Servers.RandomTag(new Random()));
                return;
            }
            if (id.StartsWith("conf:"))
            {
                string name = id.Substring(5);
                _sel = name;
                Store.Set("config", _sel);
                RefreshSelCache();
                if (_state == St.Up)
                {
                    if (_upName == name) Toast("этот профиль уже подключён");
                    else Toast("отключись, чтобы сменить профиль на " + name);
                }
                else Toggle();
                return;
            }
            switch (id)
            {
                case "power": Toggle(); break;
                case "pick": _tab = 1; break;
                case "connect": Toggle(); break;
                case "import": ImportConf(); break;
                case "paste": PasteConf(); break;
                case "warp": GenerateWarp(); break;
                case "show": ShowConf(); break;
                case "delete": DeleteConf(); break;
                case "refresh": RefreshConfs(); break;
                case "folder": OpenFolder(); break;
                case "reset": ResetNet(); break;
                case "ip": CheckIp(); break;
                case "update": AutoUpdate(true); break;
                case "logfile": OpenLog(); break;
                case "logcopy": CopyLog(); break;
                case "logclear": ClearLog(); break;
                case "pingall": PingAll(); break;
                case "params": ShowParams(); break;
                case "autoupdate": Store.Set("autoupdate", Store.Get("autoupdate", "1") == "1" ? "0" : "1"); break;
                case "mask": Store.Set("warp_mask", Store.Get("warp_mask", "1") == "1" ? "0" : "1"); break;
                case "split":
                    Split.Toggle();
                    if (_state == St.Up) Toast("умный туннель сменится после переподключения");
                    else Toast(Split.On() ? "умный туннель: VPN только для заблокированных" : "полный туннель: весь трафик");
                    break;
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
            string id = HitAt(x, y);
            if (id != _hover)
            {
                _hover = id == null ? "" : id;
                Cursor = id == null ? Cursors.Default : Cursors.Hand;
            }
        }

        public void PointerWheel(int delta)
        {
            if (_tab == 0) return;
            int view = Height - NavH;
            int max = Math.Max(0, _contentH[_tab] - view);
            _scroll[_tab] -= delta / 120 * 44;
            _scroll[_tab] = U.Clamp(_scroll[_tab], 0, max);
        }

        public void PointerLeave()
        {
            if (_hover != "") { _hover = ""; Cursor = Cursors.Default; }
        }

        private string HitAt(int x, int y)
        {
            int py = y;
            if (_tab != 0 && y < Height - NavH) py = y + _scroll[_tab];
            for (int i = _hits.Count - 1; i >= 0; i--)
                if (_hits[i].R.Contains(x, py)) return _hits[i].Id;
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
            Heartbeat();
            if (_tab == 2 && _tick % 2 == 0) RefreshLog();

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
                        if (int.TryParse(File.ReadAllText(tabf).Trim(), out n) && n >= 0 && n < 3)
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
                            int view = Height - NavH;
                            int max = Math.Max(0, _contentH[_tab] - view);
                            _scroll[_tab] = U.Clamp(n, 0, max);
                            _canvas.Invalidate();
                        }
                        File.Delete(scf);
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
            _nodeMeta.Clear();
            for (int i = 0; i < names.Length; i++)
            {
                if (names[i].IndexOf("warp", StringComparison.OrdinalIgnoreCase) < 0) continue;
                try
                {
                    string t = File.ReadAllText(Path.Combine(Store.ConfigsDir(), names[i] + ".conf"));
                    string ep = Warp.EndpointOf(t);
                    bool awg = t.IndexOf("Jc =", StringComparison.OrdinalIgnoreCase) >= 0
                        || t.IndexOf("Jc=", StringComparison.OrdinalIgnoreCase) >= 0;
                    _nodeMeta[names[i]] = (ep.Length > 0 ? ep : "endpoint?") + (awg ? " · amneziawg" : " · wireguard");
                }
                catch (Exception) { }
            }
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
                    try { if (!string.IsNullOrEmpty(tun)) Tunnel.Stop(tun); }
                    finally { Engine.ResetNetwork(); }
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

        private void SelectServer(string code)
        {
            if (string.IsNullOrEmpty(code)) return;
            _server = code;
            Store.Set("server", code);
            _canvas.Invalidate();
            string title = Servers.Label(code);
            Log.Write("выбран сервер: " + title + " (" + code + ")");
            if (_state == St.Up)
            {
                bool warp = _upName.StartsWith("warp", StringComparison.OrdinalIgnoreCase);
                Toast("выбрано: " + title + " · канал не менялся (" + (warp ? "WARP" : "WG") + ")");
            }
            else if (_state == St.Busy) Toast("выбрано: " + title + " · идёт подключение");
            else Toast("выбрано: " + title + " · подключение — круглой кнопкой");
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
            
            _state = St.Busy;
            _busySince = DateTime.MinValue;
            _pendingName = "";
            _canvas.Invalidate();
            string tun = _upName;
            Thread t = new Thread(delegate()
            {
                try { Tunnel.Stop(tun); }
                finally
                {
                    // после снятия туннеля гарантированно возвращаем маршруты и dns,
                    // иначе «отключился — а интернета нет» до перезагрузки
                    Engine.ResetNetwork();
                }
                Ui(delegate
                {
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
                    Toast("в буфере нет конфига ([Interface])");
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

        private void GenerateWarp()
        {
            Toast("регистрирую warp-ключ...");
            Thread t = new Thread(delegate()
            {
                try
                {
                    WarpAccount a = Warp.Register();
                    string conf = Warp.BuildConf(a);
                    string path = Store.AddFromText("warp-" + DateTime.Now.ToString("HHmmss"), conf);
                    Ui(delegate
                    {
                        RefreshConfs();
                        _sel = Path.GetFileNameWithoutExtension(path);
                        Store.Set("config", _sel);
                        RefreshSelCache();
                        Toast("warp создан: " + Path.GetFileName(path));
                    });
                }
                catch (Exception ex)
                {
                    Ui(delegate { Toast("warp: " + ex.Message); });
                }
            });
            t.IsBackground = true;
            t.Start();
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
            Toast("пингую профили...");
            Thread t = new Thread(delegate()
            {
                try
                {
                    string[] paths = Store.Configs();
                    for (int i = 0; i < paths.Length; i++)
                    {
                        string name = Path.GetFileNameWithoutExtension(paths[i]);
                        int port;
                        string host = EndpointOf(paths[i], out port);
                        long ms = host == null ? -1 : Engine.PingTcp(host, port, 1800);
                        _confPing[name] = ms;
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _pingAllBusy, 0);
                    Ui(delegate { Toast("пинг готов"); });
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

        private void CheckIp()
        {
            if (_state != St.Up) { Toast("сначала подключись"); return; }
            _ipText = "проверяю...";
            Thread t = new Thread(delegate()
            {
                string res = "—";
                try
                {
                    string trace;
                    using (WebClientEx wc = new WebClientEx())
                    {
                        wc.Headers["User-Agent"] = "vpn-cborchik";
                        trace = wc.GetText("https://www.cloudflare.com/cdn-cgi/trace");
                    }
                    string ip = "";
                    bool warp = false;
                    string[] lines = trace.Replace("\r", "").Split('\n');
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (lines[i].StartsWith("ip=")) ip = lines[i].Substring(3).Trim();
                        if (lines[i].StartsWith("warp=") && lines[i].IndexOf("on", StringComparison.OrdinalIgnoreCase) > 0) warp = true;
                    }
                    res = ip.Length > 0 ? ip + (warp ? " · warp" : "") : "нет ответа";
                }
                catch (Exception ex) { res = "ошибка: " + ex.Message; }
                Ui(delegate { _ipText = res; });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void AutoUpdate(bool manual)
        {
            if (!manual && Store.Get("autoupdate", "1") != "1") return;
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

            if (_tab != 0)
            {
                int view = h - NavH;
                int max = Math.Max(0, _contentH[_tab] - view);
                if (_scroll[_tab] > max) _scroll[_tab] = max;
                g.SetClip(new Rectangle(0, 0, w, view));
                g.TranslateTransform(0, -_scroll[_tab]);
            }

            if (_tab == 0) PaintVpn(g, w, h);
            else if (_tab == 1) PaintWarp(g, w, h);
            else PaintSettings(g, w, h);

            if (_tab != 0)
            {
                g.ResetTransform();
                g.ResetClip();
                PaintScrollbar(g, w, h);
            }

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

            _mcols = Math.Max(8, w / 17);
            _mx = new float[_mcols];
            _my = new float[_mcols];
            _mspd = new float[_mcols];
            for (int i = 0; i < _mcols; i++)
            {
                _mx[i] = i * 17 + 4;
                _my[i] = _rnd.Next(-h, h);
                _mspd[i] = 1.4f + (float)_rnd.NextDouble() * 3.4f;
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
                int a = 40 + (int)(tw * 170);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(a, 190, 240, 255)))
                    g.FillEllipse(b, _sx[i], _sy[i], _sr[i], _sr[i]);
            }

            using (Font mf = new Font("Consolas", 9f))
            {
                for (int i = 0; i < _mcols; i++)
                {
                    _my[i] += _mspd[i];
                    if (_my[i] > h + 60) { _my[i] = _rnd.Next(-260, -20); _mspd[i] = 1.4f + (float)_rnd.NextDouble() * 3.4f; }

                    float head = _my[i];
                    int len = 7;
                    StringBuilder tail = new StringBuilder();
                    for (int k = 1; k <= len; k++) tail.Append(Glyphs[_rnd.Next(Glyphs.Length)]);
                    using (SolidBrush tb = new SolidBrush(U.A(C.Hot, 34)))
                        g.DrawString(tail.ToString(), mf, tb, _mx[i], head - len * 11);

                    char ch = Glyphs[_rnd.Next(Glyphs.Length)];
                    using (SolidBrush hb = new SolidBrush(U.A(C.Hot, 130)))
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
            using (GraphicsPath p = U.Round(r, 9))
            {
                Color top = accent ? U.A(C.Neon, hover ? 60 : 38) : U.A(C.Card, hover ? 245 : 210);
                Color bot = accent ? U.A(C.Neon, hover ? 30 : 16) : U.A(C.Card, hover ? 235 : 190);
                using (LinearGradientBrush b = new LinearGradientBrush(r, top, bot, 90f)) g.FillPath(b, p);
                Color edge = accent ? U.A(C.Neon, hover ? 255 : 200) : (hover ? C.Neon : C.Edge);
                using (Pen pen = new Pen(edge, 1f)) g.DrawPath(pen, p);
            }
            Txt(g, text, fBtn, accent ? C.Hot : (hover ? C.Text : C.Dim), r, StringAlignment.Center);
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

        // ---------- ВПН ----------

        private void PaintVpn(Graphics g, int w, int h)
        {
            int cx = w / 2;
            Rectangle card = new Rectangle(16, 10, w - 32, 562);
            Color edge = _state == St.Up ? U.A(C.Hot, 120) : U.A(C.Neon, 70);
            Card(g, card, edge, 216);

            // шапка карточки
            Glow(g, "vpn-cborchik", fBrand, C.Text, 30, 20);

            string status;
            Color chipEdge, chipText;
            if (_state == St.Up) { status = "Подключено"; chipEdge = C.Hot; chipText = C.Bright; }
            else if (_state == St.Busy) { status = "Подключение…"; chipEdge = C.Amber; chipText = C.Bright; }
            else { status = "Отключено"; chipEdge = U.A(C.Neon, 120); chipText = C.Text; }
            Rectangle chip = new Rectangle(card.Right - 14 - 92, 21, 92, 24);
            using (GraphicsPath p = U.Round(chip, 12))
            {
                using (SolidBrush b = new SolidBrush(U.A(chipEdge, 22))) g.FillPath(b, p);
                using (Pen pen = new Pen(U.A(chipEdge, 200), 1f)) g.DrawPath(pen, p);
            }
            Txt(g, status, fChip, chipText, chip, StringAlignment.Center);

            // круглая кнопка
            PaintDial(g, cx, 154, 100);

            string instr;
            if (_state == St.Up) instr = "Нажмите для отключения";
            else if (_state == St.Busy) instr = "устанавливаю защищённый канал...";
            else instr = "нажми кнопку, чтобы подключиться";
            Txt(g, instr, fInstr, C.Text, new Rectangle(16, 258, w - 32, 18), StringAlignment.Center);

            string node;
            {
                // на ПК канал всегда WARP (или свой WG-профиль). страну БС не
                // показываем: «WARP · Германия» звучало так, будто трафик идёт
                // через Германию, хотя это обычный anycast Cloudflare.
                string chan = _state == St.Busy ? _pendingName : (_state == St.Up ? _upName : "");
                bool warpChan;
                if (chan.Length > 0) warpChan = chan.StartsWith("warp", StringComparison.OrdinalIgnoreCase);
                else
                {
                    string p = SelPath();
                    warpChan = p != null && Tunnel.Name(p).StartsWith("warp", StringComparison.OrdinalIgnoreCase);
                }
                if (warpChan) node = _state == St.Busy ? "WARP · подключаюсь" : "WARP";
                else if (_state == St.Up) node = "WG · " + _upName;
                else if (_state == St.Busy) node = "WG · " + _pendingName;
                else
                {
                    string p = SelPath();
                    node = p == null ? "профиль не выбран" : "WG · " + Tunnel.Name(p);
                }
            }
            Hot("pick", new Rectangle(16, 276, w - 32, 20));
            Txt(g, node, fNode, C.Neon, new Rectangle(16, 278, w - 32, 18), StringAlignment.Center);

            // трафик
            string l1, l2;
            if (_state == St.Up)
            {
                l1 = "↓ " + U.Rate(_down) + "   ↑ " + U.Rate(_up) + (_ping >= 0 ? "   пинг " + _ping + " мс" : "");
                l2 = "всего ↓ " + U.Size(_rx) + "   ↑ " + U.Size(_tx);
            }
            else { l1 = "—"; l2 = "всего ↓ —   ↑ —"; }
            Txt(g, l1, fTraffic, C.Hot, new Rectangle(16, 300, w - 32, 19), StringAlignment.Center);
            Txt(g, l2, fNode, C.GreenDim, new Rectangle(16, 319, w - 32, 18), StringAlignment.Center);

            PaintGraph(g, new Rectangle(30, 342, w - 60, 46));

            using (Pen p = new Pen(Color.FromArgb(51, 34, 255, 208), 1f))
                g.DrawLine(p, 30, 400, w - 30, 400);

            // сессия
            Txt(g, "СЕССИЯ", fLabel, Color.FromArgb(255, 106, 114, 120), new Rectangle(30, 407, 150, 16), StringAlignment.Near);
            string sstate = _state == St.Up ? "ONLINE" : (_state == St.Busy ? "LINK…" : "OFFLINE");
            Color ssc = _state == St.Up ? C.Hot : (_state == St.Busy ? C.Amber : Color.FromArgb(255, 106, 114, 120));
            Txt(g, sstate, fLabel, ssc, new Rectangle(w - 130, 407, 100, 16), StringAlignment.Far);

            long upSec = _state == St.Up ? (long)(DateTime.Now - _upSince).TotalSeconds : 0;
            string uptime = _state == St.Up ? U.Uptime(DateTime.Now - _upSince) : "—";
            string channel = _state == St.Up
                ? (_upName.StartsWith("warp", StringComparison.OrdinalIgnoreCase) ? "WARP" : "WG")
                : "—";
            string avg = "—";
            if (_state == St.Up && upSec >= 2)
                avg = "↓ " + U.Rate(_rx / upSec) + "  ↑ " + U.Rate(_tx / upSec);
            string peak = _state == St.Up ? "↓ " + U.Rate(_peakDown) + "  ↑ " + U.Rate(_peakUp) : "—";
            string rx = _state == St.Up ? U.Size(_rx) : "—";
            string tx = _state == St.Up ? U.Size(_tx) : "—";
            string peer = _state == St.Up ? _peerText : "—";

            int lx = 30, lw = 150, rxc = 210, rw = w - 240;
            SessionRow(g, lx, 427, lw, "ВРЕМЯ", uptime, C.Hot);
            SessionRow(g, lx, 447, lw, "КАНАЛ", channel, C.GreenDim);
            SessionRow(g, lx, 467, lw, "СРЕДНЯЯ", avg, C.GreenDim);
            SessionRow(g, rxc, 427, rw, "ПРИНЯТО", rx, C.Hot);
            SessionRow(g, rxc, 447, rw, "ОТПРАВЛЕНО", tx, C.Purple);
            SessionRow(g, rxc, 467, rw, "ПИК", peak, C.GreenDim);

            Txt(g, "ПИР", fLabel, C.Faint, new Rectangle(30, 489, 60, 14), StringAlignment.Near);
            Txt(g, peer, fLabel, C.GreenDim, new Rectangle(90, 489, w - 120, 14), StringAlignment.Far);

            ToggleRow(g, "split", Split.On()
                    ? "УМНЫЙ ТУННЕЛЬ · ЗАБЛОКИРОВАННЫЕ"
                    : "ПОЛНЫЙ ТУННЕЛЬ · ВЕСЬ ТРАФИК",
                Split.On(), new Rectangle(24, 508, w - 48, 36));

            Rectangle ipr = new Rectangle(30, 548, w - 60, 16);
            Hot("ip", ipr);
            Txt(g, "проверка ip: " + _ipText, fMicro, _hover == "ip" ? C.Neon : C.Faint, ipr, StringAlignment.Center);
        }

        private void SessionRow(Graphics g, int x, int y, int w, string label, string val, Color vc)
        {
            Txt(g, label, fLabel, C.Faint, new Rectangle(x, y, w / 2, 15), StringAlignment.Near);
            Txt(g, val, fValue, val == "—" ? C.Faint : vc, new Rectangle(x + w / 2, y, w - w / 2, 15), StringAlignment.Far);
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
            int ri = r + 18;
            for (int i = 12; i >= 1; i--)
            {
                int a = (int)(baseA * (i / 12f) + (hover ? 16 : 0));
                using (Pen p = new Pen(U.A(glow, a), 1.3f))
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

        // ---------- СЕРВЕРЫ ----------

        private void PaintServers(Graphics g, int w, int h)
        {
            SectionTitle(g, "СЕРВЕРЫ", 20, 16);
            Txt(g, "выбери страну · на ПК туннель WARP", fSub, C.Neon, new Rectangle(20, 44, w - 40, 14), StringAlignment.Near);

            // режимы как в телефоне
            int chipY = 66;
            int gap = 6;
            int[] cw = new int[4];
            string[] titles = Servers.ModeTitles;
            int avail = w - 32 - gap * 3;
            int baseW = avail / 4;
            for (int i = 0; i < 4; i++)
            {
                cw[i] = baseW;
                if (i == 3) cw[i] = avail - baseW * 3;
            }
            int cx = 16;
            for (int i = 0; i < 4; i++)
            {
                Rectangle r = new Rectangle(cx, chipY, cw[i], 26);
                bool on = string.Equals(_server, Servers.Modes[i], StringComparison.OrdinalIgnoreCase);
                bool hov = _hover == "mode:" + Servers.Modes[i];
                Hot("mode:" + Servers.Modes[i], r);
                using (GraphicsPath p = U.Round(r, 13))
                {
                    using (SolidBrush b = new SolidBrush(on ? U.A(C.Neon, 36) : U.A(C.Card, 200))) g.FillPath(b, p);
                    using (Pen pen = new Pen(on ? C.Neon : U.A(C.Edge, 160), 1f)) g.DrawPath(pen, p);
                }
                Txt(g, titles[i], fMicro, on ? C.Bright : (hov ? C.Text : C.Faint), r, StringAlignment.Center);
                cx += cw[i] + gap;
            }

            // выбранный сервер
            Rectangle selBox = new Rectangle(16, 102, w - 32, 52);
            Box(g, selBox, false, 12);
            Txt(g, "ВЫБРАНО", fMicro, C.Faint, new Rectangle(selBox.X + 12, selBox.Y + 5, 120, 12), StringAlignment.Near);
            Txt(g, Servers.Label(_server), fRow, C.Bright, new Rectangle(selBox.X + 12, selBox.Y + 20, selBox.Width - 96, 22), StringAlignment.Near);
            string chan = _state != St.Up ? "OFF"
                : (_upName.StartsWith("warp", StringComparison.OrdinalIgnoreCase) ? "WARP ON" : "WG ON");
            Txt(g, chan, fMicro, _state == St.Up ? C.Hot : C.Faint,
                new Rectangle(selBox.Right - 78, selBox.Y + 18, 66, 16), StringAlignment.Far);
            Txt(g, Servers.All.Length + " серверов", fMicro, C.Faint,
                new Rectangle(selBox.Right - 100, selBox.Y + 5, 88, 12), StringAlignment.Far);

            Button(g, "rndsrv", "СЛУЧАЙНЫЙ СЕРВЕР", new Rectangle(16, 162, w - 32, 32), false);

            Txt(g, "СТРАНЫ", fBtn, C.Text, new Rectangle(20, 202, 160, 22), StringAlignment.Near);
            Txt(g, "тап — только выбрать · ПК соединяется через WARP", fMicro, C.Faint, new Rectangle(20, 222, w - 40, 12), StringAlignment.Near);

            int listY = 240;
            int rowH = 48;
            int count = Servers.All.Length;
            Rectangle listRect = new Rectangle(16, listY, w - 32, count * rowH + 8);
            using (GraphicsPath p = U.Round(listRect, 12))
            {
                using (SolidBrush b = new SolidBrush(U.A(C.Card, 238))) g.FillPath(b, p);
                using (Pen pen = new Pen(U.A(C.Edge, 140), 1f)) g.DrawPath(pen, p);
            }

            for (int i = 0; i < count; i++)
            {
                Servers.Srv s = Servers.All[i];
                int y = listY + 4 + i * rowH;
                Rectangle row = new Rectangle(listRect.X + 6, y, listRect.Width - 12, rowH - 6);
                bool sel = string.Equals(_server, s.Tag, StringComparison.OrdinalIgnoreCase);
                bool hov = _hover == "srv:" + s.Tag;
                Hot("srv:" + s.Tag, row);

                if (sel || hov)
                {
                    using (SolidBrush b = new SolidBrush(sel ? U.A(C.Neon, 28) : U.A(C.Neon, 12))) g.FillRectangle(b, row);
                    using (SolidBrush b = new SolidBrush(sel ? C.Neon : U.A(C.Neon, 90))) g.FillRectangle(b, row.X, row.Y + 6, 2, row.Height - 12);
                }

                FlagBox(g, new Rectangle(row.X + 12, row.Y + 10, 32, 22), s.Base);
                Txt(g, s.Title, fRow, sel ? C.Bright : C.Text, new Rectangle(row.X + 54, row.Y + 5, row.Width - 128, 20), StringAlignment.Near);
                string sub = "бс · " + s.Tag.ToLowerInvariant();
                Txt(g, sub, fMicro, sel ? C.Neon : C.Faint, new Rectangle(row.X + 54, row.Y + 24, row.Width - 128, 12), StringAlignment.Near);
            }

            _contentH[1] = listY + count * rowH + 24;
        }

        /// <summary>квадратик с кодом страны вместо эмодзи (GDI+ цветные флаги не рисует)</summary>
        private void FlagBox(Graphics g, Rectangle r, string code)
        {
            int hash = 0;
            for (int i = 0; i < code.Length; i++) hash = hash * 31 + code[i];
            int h = Math.Abs(hash);
            Color a = Color.FromArgb(255, 40 + h % 80, 90 + (h / 7) % 90, 110 + (h / 13) % 90);
            Color b = Color.FromArgb(255, 12 + h % 30, 26 + (h / 5) % 30, 38 + (h / 11) % 40);
            using (GraphicsPath p = U.Round(r, 6))
            {
                using (LinearGradientBrush br = new LinearGradientBrush(r, U.A(a, 210), U.A(b, 220), 45f))
                    g.FillPath(br, p);
                using (Pen pen = new Pen(U.A(C.Neon, 70), 1f)) g.DrawPath(pen, p);
            }
            using (Font f = new Font("Consolas", 7.5f, FontStyle.Bold))
                Txt(g, code, f, Color.FromArgb(235, 236, 255, 255), r, StringAlignment.Center);
        }

        // ---------- WARP ----------

        private void PaintWarp(Graphics g, int w, int h)
        {
            if (_warpPage == 1)
            {
                PaintWarpParams(g, w, h);
                return;
            }
            SectionTitle(g, "WARP // AMNEZIAWG", 20, 16);
            Txt(g, "сгенерируй новый бесплатный WARP-ключ Cloudflare", fSub, C.Faint, new Rectangle(20, 44, w - 40, 14), StringAlignment.Near);
            Txt(g, "и подключайся в один тап", fSub, C.Faint, new Rectangle(20, 58, w - 40, 14), StringAlignment.Near);

            int mtu = _pMtu, port = _pPort;
            string dns = _pDns;

            Rectangle pr = new Rectangle(16, 80, w - 32, 30);
            Box(g, pr, false, 10);
            Txt(g, "параметры: MTU " + mtu + " · порт " + port + " · DNS " + dns, fMicro, C.GreenDim,
                new Rectangle(pr.X + 10, pr.Y, pr.Width - 20, pr.Height), StringAlignment.Center);

            Button(g, "warp", "⚡ СГЕНЕРИРОВАТЬ WARP", new Rectangle(16, 118, 224, 42), true);
            Button(g, "params", "ПАРАМЕТРЫ", new Rectangle(248, 118, w - 264, 42), false);

            string status;
            if (_state == St.Up) status = "подключено · " + ConnName();
            else if (_sel.Length > 0) status = "профиль: " + (_sel.StartsWith("warp", StringComparison.OrdinalIgnoreCase) ? "WARP" : _sel);
            else status = "ключ не сгенерирован";
            Txt(g, status, fMicro, _state == St.Up ? C.Hot : C.Dim, new Rectangle(20, 166, w - 40, 16), StringAlignment.Near);

            Txt(g, "КОНФИГ", fMicro, C.Faint, new Rectangle(20, 188, 120, 12), StringAlignment.Near);
            string preview = _preview;
            using (GraphicsPath p = U.Round(new Rectangle(16, 204, w - 32, 92), 12))
            {
                using (SolidBrush b = new SolidBrush(U.A(C.Card, 238))) g.FillPath(b, p);
                using (Pen pen = new Pen(U.A(C.Edge, 170), 1f)) g.DrawPath(pen, p);
            }
            TextWrap(g, preview, fMicro, C.GreenDim, new Rectangle(26, 212, w - 52, 80), StringAlignment.Near);

            bool up = _state == St.Up;
            Button(g, "connect", up ? "ОТКЛЮЧИТЬСЯ ОТ WARP" : "ПОДКЛЮЧИТЬСЯ К WARP", new Rectangle(16, 304, w - 32, 42), true);

            using (Pen p = new Pen(U.A(C.Edge, 170), 1f))
                g.DrawLine(p, 20, 360, w - 20, 360);

            Txt(g, "свой AmneziaWG / WireGuard конфиг — только из файла", fMicro, C.Dim,
                new Rectangle(20, 368, w - 40, 14), StringAlignment.Center);
            Button(g, "import", "ЗАГРУЗИТЬ КОНФИГ ИЗ ФАЙЛА", new Rectangle(16, 388, w - 32, 38), false);
            Button(g, "paste", "ВСТАВИТЬ ИЗ БУФЕРА", new Rectangle(16, 432, w - 32, 34), false);

            Txt(g, "МОИ WARP", fBtn, C.Text, new Rectangle(20, 478, 150, 20), StringAlignment.Near);
            Txt(g, "тап — подключить · правый клик — удалить", fMicro, C.Faint,
                new Rectangle(20, 496, w - 40, 12), StringAlignment.Near);

            string[] warps = WarpNames();
            int listY = 514;
            int rowH = 52;
            int count = Math.Max(1, warps.Length);
            Rectangle listRect = new Rectangle(16, listY, w - 32, count * rowH + 8);
            using (GraphicsPath p = U.Round(listRect, 12))
            {
                using (SolidBrush b = new SolidBrush(U.A(C.Card, 238))) g.FillPath(b, p);
                using (Pen pen = new Pen(U.A(C.Edge, 140), 1f)) g.DrawPath(pen, p);
            }
            if (warps.Length == 0)
            {
                Txt(g, "ключей нет · сгенерируй выше", fMicro, C.Faint,
                    new Rectangle(listRect.X, listRect.Y + 20, listRect.Width, 16), StringAlignment.Center);
            }
            for (int i = 0; i < warps.Length; i++)
            {
                int y = listY + 4 + i * rowH;
                Rectangle row = new Rectangle(listRect.X + 6, y, listRect.Width - 12, rowH - 6);
                bool sel = warps[i] == _sel;
                bool hov = _hover == "conf:" + warps[i];
                Hot("conf:" + warps[i], row);
                if (sel || hov)
                {
                    using (SolidBrush b = new SolidBrush(sel ? U.A(C.Neon, 28) : U.A(C.Neon, 12))) g.FillRectangle(b, row);
                    using (SolidBrush b = new SolidBrush(sel ? C.Neon : U.A(C.Neon, 90))) g.FillRectangle(b, row.X, row.Y + 6, 2, row.Height - 12);
                }
                bool live = _state == St.Up && _upName == warps[i];
                string meta;
                if (!_nodeMeta.TryGetValue(warps[i], out meta)) meta = "warp / amneziawg";
                string title = warps[i].StartsWith("warp", StringComparison.OrdinalIgnoreCase) ? "WARP" : warps[i];
                Txt(g, title, fRow, sel ? C.Bright : C.Text, new Rectangle(row.X + 14, row.Y + 6, row.Width - 100, 20), StringAlignment.Near);
                Txt(g, live ? "ONLINE" : meta, fMicro, live ? C.Hot : C.Faint,
                    new Rectangle(row.X + 14, row.Y + 25, row.Width - 100, 12), StringAlignment.Near);
                Txt(g, live ? "ON" : "OFF", fMicro, live ? C.Hot : C.Faint,
                    new Rectangle(row.Right - 56, row.Y + 14, 42, 14), StringAlignment.Far);
            }

            int by = listY + count * rowH + 12;
            Button(g, "show", "ПОКАЗАТЬ", new Rectangle(16, by, 112, 34), false);
            Button(g, "delete", "УДАЛИТЬ", new Rectangle(136, by, 112, 34), false);
            Button(g, "folder", "ПАПКА", new Rectangle(256, by, w - 272, 34), false);

            _contentH[1] = by + 34 + 16;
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

            _contentH[1] = y + 16;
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

        private string[] WarpNames()
        {
            List<string> l = new List<string>();
            for (int i = 0; i < _confNames.Length; i++)
            {
                string n = _confNames[i].ToLowerInvariant();
                if (n.IndexOf("warp", StringComparison.Ordinal) >= 0 || n.IndexOf("awg", StringComparison.Ordinal) >= 0)
                    l.Add(_confNames[i]);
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
                for (int i = 0; i < lines.Length && shown < 6; i++)
                {
                    string ln = lines[i];
                    if (ln.Trim().Length == 0) continue;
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
            SectionTitle(g, "НАСТРОЙКИ // СИСТЕМА", 20, 16);
            Txt(g, "диагностика ядра · свои серверы — во вкладке WARP", fSub, C.Faint,
                new Rectangle(20, 44, w - 40, 14), StringAlignment.Near);

            Rectangle core = new Rectangle(16, 66, w - 32, 88);
            Box(g, core, false, 12);
            Txt(g, "CORE  AMNEZIAWG " + (Engine.Present() ? "· найден" : "· нет"), fMicro, C.GreenDim,
                new Rectangle(core.X + 12, core.Y + 10, core.Width - 24, 16), StringAlignment.Near);
            Txt(g, "TUN   WINTUN → WARP / WIREGUARD", fMicro, C.GreenDim,
                new Rectangle(core.X + 12, core.Y + 32, core.Width - 24, 16), StringAlignment.Near);
            Txt(g, "UI    vpn-cborchik " + Program.Version() + " · pc edition", fMicro, C.GreenDim,
                new Rectangle(core.X + 12, core.Y + 54, core.Width - 24, 16), StringAlignment.Near);

            Button(g, "update", "ПРОВЕРИТЬ", new Rectangle(16, 166, 224, 40), true);
            Txt(g, _updStatus, fMicro, C.Faint,
                new Rectangle(248, 166, w - 264, 40), StringAlignment.Near);

            ToggleRow(g, "autoupdate", "АВТООБНОВЛЕНИЕ", Store.Get("autoupdate", "1") == "1", new Rectangle(16, 216, w - 32, 42));
            ToggleRow(g, "mask", "DPI-МАСКИРОВКА (AMNEZIAWG)", Store.Get("warp_mask", "1") == "1", new Rectangle(16, 264, w - 32, 42));
            ToggleRow(g, "split", "УМНЫЙ ТУННЕЛЬ (VPN ТОЛЬКО ГДЕ РЕЖУТ)", Split.On(), new Rectangle(16, 312, w - 32, 42));

            Button(g, "logcopy", "СКОПИРОВАТЬ ЛОГ", new Rectangle(16, 364, 176, 36), false);
            Button(g, "logclear", "ОЧИСТИТЬ", new Rectangle(208, 364, w - 224, 36), false);
            Button(g, "logfile", "ОТКРЫТЬ ФАЙЛ ЛОГА", new Rectangle(16, 406, w - 32, 34), false);

            Rectangle logr = new Rectangle(16, 448, w - 32, 190);
            using (GraphicsPath p = U.Round(logr, 12))
            {
                using (SolidBrush b = new SolidBrush(U.A(C.Card, 238))) g.FillPath(b, p);
                using (Pen pen = new Pen(U.A(C.Edge, 170), 1f)) g.DrawPath(pen, p);
            }
            string[] lines = _logText.Replace("\r", "").Split('\n');
            using (Font lf = new Font("Consolas", 6.3f))
            {
                int maxLines = (logr.Height - 16) / 12;
                int start = lines.Length - maxLines;
                if (start < 0) start = 0;
                int y = logr.Y + 8;
                for (int i = start; i < lines.Length && y < logr.Bottom - 12; i++)
                {
                    if (lines[i].Length == 0) { y += 12; continue; }
                    using (SolidBrush b = new SolidBrush(C.Dim))
                        g.DrawString(lines[i].Length > 60 ? lines[i].Substring(0, 60) : lines[i], lf, b, logr.X + 9, y);
                    y += 12;
                }
            }

            int y2 = 648;
            Txt(g, "движок: " + Engine.Dir(), fMicro, C.Faint, new Rectangle(20, y2, w - 40, 14), StringAlignment.Near);
            Txt(g, "репозиторий: " + Updater.Repo, fMicro, C.Faint, new Rectangle(20, y2 + 16, w - 40, 14), StringAlignment.Near);
            Txt(g, "лог: " + Log.FilePath(), fMicro, C.Faint, new Rectangle(20, y2 + 32, w - 40, 14), StringAlignment.Near);

            ToggleRow(g, "netwatch", "СТОРОЖ ИНТЕРНЕТА · АВТО-ОТКАТ", Store.Get("netwatch", "1") == "1", new Rectangle(16, 704, w - 32, 42));

            Button(g, "reset", "СБРОСИТЬ СЕТЬ", new Rectangle(16, 742, w - 32, 36), false);

            Txt(g, "vpn-cborchik  //  автор: vpn-ot-cvetika", fFooter, U.A(C.Neon, 220),
                new Rectangle(0, 792, w, 22), StringAlignment.Center);

            _contentH[2] = 828;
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
            using (SolidBrush b = new SolidBrush(U.A(C.Neon, 90)))
                g.FillRectangle(b, w - 4, barY, 2, barH);
        }

        private void PaintNav(Graphics g, int w, int h)
        {
            int y = h - NavH;
            using (SolidBrush b = new SolidBrush(U.A(C.BgTop, 245)))
                g.FillRectangle(b, 0, y, w, NavH);
            using (Pen p = new Pen(U.A(C.Neon, 40), 1f))
                g.DrawLine(p, 0, y, w, y);

            // страны БС на ПК не используются (нет x64-движка): вкладка «СЕРВЕРЫ»
            // только путала — выбираешь Германию, а подключение всё равно WARP.
            string[] labels = new string[] { "ВПН", "WARP", "НАСТРОЙКИ" };
            int n = labels.Length;
            int cw = w / n;
            for (int i = 0; i < n; i++)
            {
                Rectangle r = new Rectangle(i * cw, y, cw, NavH);
                bool active = _tab == i;
                bool hover = _hover == "tab:" + i;
                Hot("tab:" + i, r);

                if (active || hover)
                {
                    using (SolidBrush b = new SolidBrush(active ? U.A(C.Neon, 24) : U.A(C.Neon, 10)))
                        g.FillRectangle(b, r);
                }
                if (active)
                {
                    using (SolidBrush b = new SolidBrush(C.Neon))
                        g.FillRectangle(b, r.X + cw / 2 - 16, y, 32, 2);
                }

                Color c = active ? C.Neon : (hover ? U.A(C.Neon, 190) : Color.FromArgb(255, 138, 160, 176));
                DrawNavIcon(g, i, r.X + cw / 2, y + 17, c);
                Txt(g, labels[i], fNav, c, new Rectangle(r.X, y + 28, cw, 16), StringAlignment.Center);
            }
        }

        private void DrawNavIcon(Graphics g, int kind, int cx, int cy, Color c)
        {
            using (Pen p = new Pen(c, 1.5f))
            {
                if (kind == 0)
                {
                    g.DrawArc(p, cx - 7, cy - 7, 14, 14, -55, 290);
                    g.DrawLine(p, cx, cy - 10, cx, cy - 3);
                }
                else if (kind == 1)
                {
                    g.DrawLine(p, cx - 2, cy - 9, cx - 6, cy + 1);
                    g.DrawLine(p, cx - 6, cy + 1, cx - 1, cy + 1);
                    g.DrawLine(p, cx - 1, cy + 1, cx - 4, cy + 9);
                    g.DrawLine(p, cx + 2, cy - 9, cx - 2, cy + 1);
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
