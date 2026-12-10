using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Cborchik
{
    internal static class C
    {
        public static readonly Color Bg = Color.FromArgb(6, 8, 13);
        public static readonly Color Panel = Color.FromArgb(11, 17, 25);
        public static readonly Color Card = Color.FromArgb(14, 22, 32);
        public static readonly Color Neon = Color.FromArgb(34, 230, 255);
        public static readonly Color NeonDark = Color.FromArgb(16, 92, 108);
        public static readonly Color Magenta = Color.FromArgb(255, 43, 214);
        public static readonly Color Text = Color.FromArgb(215, 247, 255);
        public static readonly Color Dim = Color.FromArgb(110, 140, 153);
        public static readonly Color Red = Color.FromArgb(255, 86, 110);
    }

    internal sealed class RoundButton : Control
    {
        public bool Connected;
        public bool Busy;
        public string Main = "подключить";
        public string Sub = "";
        private bool _hover;
        private float _pulse;

        public RoundButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            BackColor = C.Panel;
        }

        public void Pulse()
        {
            _pulse += 0.15f;
            if (_pulse > 6.28f) _pulse = 0f;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        private static int Clamp(int v)
        {
            if (v < 0) return 0;
            if (v > 255) return 255;
            return v;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);

            int size = Math.Min(Width, Height) - 26;
            if (size < 40) return;
            Rectangle r = new Rectangle((Width - size) / 2, (Height - size) / 2, size, size);

            Color glow = Connected ? C.Neon : (Busy ? C.Magenta : C.NeonDark);
            if (_hover) glow = Connected ? C.Neon : C.Neon;

            float wob = (float)((Math.Sin(_pulse) + 1.0) / 2.0);
            for (int i = 8; i >= 1; i--)
            {
                int alpha = (int)(8 + i * 2 + (Busy || Connected ? wob * 26 : 0));
                using (Pen p = new Pen(Color.FromArgb(Clamp(alpha), glow), 1.6f))
                {
                    Rectangle rr = r;
                    rr.Inflate(i * 3, i * 3);
                    g.DrawEllipse(p, rr);
                }
            }

            using (LinearGradientBrush lg = new LinearGradientBrush(r, Color.FromArgb(18, 46, 58), Color.FromArgb(7, 11, 16), 90f))
                g.FillEllipse(lg, r);
            using (SolidBrush shadow = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
                g.FillEllipse(shadow, new Rectangle(r.X + 3, r.Y + 5, r.Width, r.Height));
            using (LinearGradientBrush lg = new LinearGradientBrush(r, Color.FromArgb(16, 40, 52), Color.FromArgb(8, 13, 19), 90f))
                g.FillEllipse(lg, r);
            using (Pen p = new Pen(glow, 3f)) g.DrawEllipse(p, r);

            StringFormat sf = new StringFormat();
            sf.Alignment = StringAlignment.Center;
            sf.LineAlignment = StringAlignment.Center;

            Font f1 = new Font("Segoe UI Semibold", 11.5f, FontStyle.Bold);
            Font f2 = new Font("Segoe UI", 7.5f, FontStyle.Regular);
            Rectangle txt = new Rectangle(r.X, r.Y - 12, r.Width, r.Height);
            using (SolidBrush b = new SolidBrush(Connected ? C.Neon : C.Text))
                g.DrawString(Main.ToUpper(), f1, b, txt, sf);
            if (Sub.Length > 0)
            {
                Rectangle sub = new Rectangle(r.X, r.Y + 36, r.Width, 40);
                using (SolidBrush b = new SolidBrush(C.Dim)) g.DrawString(Sub, f2, b, sub, sf);
            }
            f1.Dispose();
            f2.Dispose();
            sf.Dispose();
        }
    }

    internal sealed class MainForm : Form
    {
        private enum St { Idle, Busy, Up }

        private St _state = St.Idle;
        private string _upName = "";
        private string _upConf = "";
        private string _msg = "не подключено";

        private readonly Panel[] _panels = new Panel[4];
        private readonly Button[] _nav = new Button[4];
        private RoundButton _big;
        private Label _lblState;
        private Label _lblConf;
        private Label _lblStats;
        private Label _lblTotal;
        private ComboBox _cmb;
        private ListBox _lst;
        private TextBox _log;
        private CheckBox _chkAuto;
        private Label _lblVer;
        private NotifyIcon _tray;
        private System.Windows.Forms.Timer _ui;
        private System.Windows.Forms.Timer _anim;
        private int _tick;
        private int _ping = -1;
        private int _pingBusy;

        private long _prevRx;
        private long _prevTx;
        private DateTime _prevTs = DateTime.Now;
        private double _down;
        private double _up;

        public MainForm()
        {
            Text = "vpn-cborchik";
            ClientSize = new Size(980, 660);
            BackColor = C.Bg;
            ForeColor = C.Text;
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Icon = MakeIcon();
            BuildUi();
            EnsureTray();

            Store.EnsureSeedConfig();
            RefreshConfigs();
            SelectLastConf();
            UpdateUi();

            _anim = new System.Windows.Forms.Timer();
            _anim.Interval = 60;
            _anim.Tick += delegate { if (_state != St.Idle) _big.Pulse(); };
            _anim.Start();

            _ui = new System.Windows.Forms.Timer();
            _ui.Interval = 1000;
            _ui.Tick += delegate { OnTick(); };
            _ui.Start();

            Log.Write("--- старт ui, версия " + Program.Version() + ", движок=" + (Engine.Present() ? "ok" : "нет"));
            Load += delegate { AutoCheckUpdate(false); };
        }

        private Icon MakeIcon()
        {
            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(6, 8, 13))) g.FillEllipse(b, 0, 0, 31, 31);
                using (Pen p = new Pen(C.Neon, 3f)) g.DrawEllipse(p, 2, 2, 27, 27);
                using (Pen p = new Pen(C.Neon, 2f)) g.DrawArc(p, 8, 8, 15, 15, -50, 280);
            }
            IntPtr h = bmp.GetHicon();
            bmp.Dispose();
            return Icon.FromHandle(h);
        }

        private Button NavButton(string text, int x, int w)
        {
            Button b = new Button();
            b.Text = text;
            b.SetBounds(x, 0, w, 34);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = C.Panel;
            b.ForeColor = C.Dim;
            b.Font = new Font("Segoe UI Semibold", 9f);
            b.Cursor = Cursors.Hand;
            b.TabStop = false;
            return b;
        }

        private Button Btn(string text, int x, int y, int w, int h)
        {
            Button b = new Button();
            b.Text = text;
            b.SetBounds(x, y, w, h);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = C.NeonDark;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(20, 40, 50);
            b.BackColor = C.Card;
            b.ForeColor = C.Text;
            b.Font = new Font("Segoe UI", 8.5f);
            b.Cursor = Cursors.Hand;
            return b;
        }

        private void BuildUi()
        {
            Panel head = new Panel();
            head.SetBounds(0, 0, ClientSize.Width, 58);
            head.BackColor = C.Bg;
            Controls.Add(head);

            Label title = new Label();
            title.Text = "VPN-CBORCHIK";
            title.Font = new Font("Segoe UI Semibold", 17f, FontStyle.Bold);
            title.ForeColor = C.Neon;
            title.SetBounds(18, 12, 320, 34);
            head.Controls.Add(title);

            Label sub = new Label();
            sub.Text = "pc edition";
            sub.Font = new Font("Consolas", 8f);
            sub.ForeColor = C.NeonDark;
            sub.SetBounds(212, 26, 160, 18);
            head.Controls.Add(sub);

            Label ver = new Label();
            ver.Text = "v" + Program.Version();
            ver.Font = new Font("Consolas", 9f);
            ver.ForeColor = C.Dim;
            ver.TextAlign = ContentAlignment.MiddleRight;
            ver.SetBounds(ClientSize.Width - 120, 18, 100, 22);
            head.Controls.Add(ver);

            Panel nav = new Panel();
            nav.SetBounds(0, 58, ClientSize.Width, 36);
            nav.BackColor = C.Panel;
            Controls.Add(nav);

            string[] names = new string[] { "VPN", "КОНФИГИ", "ЛОГ", "НАСТРОЙКИ" };
            int navW = ClientSize.Width / 4;
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                _nav[i] = NavButton(names[i], i * navW, navW);
                _nav[i].Click += delegate { ShowPanel(idx); };
                nav.Controls.Add(_nav[i]);
            }
            Label line = new Label();
            line.SetBounds(0, 34, ClientSize.Width, 2);
            line.BackColor = C.Card;
            nav.Controls.Add(line);

            Panel content = new Panel();
            content.SetBounds(0, 94, ClientSize.Width, ClientSize.Height - 94);
            content.BackColor = C.Bg;
            Controls.Add(content);

            for (int i = 0; i < 4; i++)
            {
                Panel p = new Panel();
                p.SetBounds(0, 0, content.Width, content.Height);
                p.BackColor = C.Bg;
                p.Visible = false;
                content.Controls.Add(p);
                _panels[i] = p;
            }

            BuildVpn(_panels[0]);
            BuildConfigs(_panels[1]);
            BuildLog(_panels[2]);
            BuildSettings(_panels[3]);
            ShowPanel(0);
        }

        private void ShowPanel(int i)
        {
            for (int k = 0; k < 4; k++)
            {
                _panels[k].Visible = k == i;
                _nav[k].ForeColor = k == i ? C.Neon : C.Dim;
                _nav[k].BackColor = k == i ? C.Card : C.Panel;
            }
            if (i == 2) RefreshLog();
        }

        private void BuildVpn(Panel p)
        {
            _big = new RoundButton();
            _big.SetBounds(p.Width / 2 - 115, 18, 230, 230);
            _big.Click += delegate { Toggle(); };
            p.Controls.Add(_big);

            _lblState = new Label();
            _lblState.Text = "не подключено";
            _lblState.Font = new Font("Segoe UI", 11f);
            _lblState.ForeColor = C.Dim;
            _lblState.TextAlign = ContentAlignment.MiddleCenter;
            _lblState.SetBounds(0, 254, p.Width, 24);
            p.Controls.Add(_lblState);

            _cmb = new ComboBox();
            _cmb.SetBounds(p.Width / 2 - 170, 292, 260, 26);
            _cmb.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmb.FlatStyle = FlatStyle.Flat;
            _cmb.BackColor = C.Card;
            _cmb.ForeColor = C.Text;
            _cmb.Font = new Font("Consolas", 9.5f);
            _cmb.SelectedIndexChanged += delegate { Store.Set("config", SelName()); UpdateUi(); };
            p.Controls.Add(_cmb);

            Button re = Btn("ОБНОВИТЬ", p.Width / 2 + 96, 292, 78, 26);
            re.Font = new Font("Segoe UI", 7.5f);
            re.Click += delegate { RefreshConfigs(); };
            p.Controls.Add(re);

            _lblConf = new Label();
            _lblConf.Text = "конфиг";
            _lblConf.Font = new Font("Consolas", 8f);
            _lblConf.ForeColor = C.NeonDark;
            _lblConf.TextAlign = ContentAlignment.MiddleCenter;
            _lblConf.SetBounds(0, 272, p.Width, 16);
            p.Controls.Add(_lblConf);

            _lblStats = new Label();
            _lblStats.Text = "пинг —    ↓ 0    ↑ 0";
            _lblStats.Font = new Font("Consolas", 13f);
            _lblStats.ForeColor = C.Neon;
            _lblStats.TextAlign = ContentAlignment.MiddleCenter;
            _lblStats.SetBounds(0, 340, p.Width, 30);
            p.Controls.Add(_lblStats);

            _lblTotal = new Label();
            _lblTotal.Text = "получено 0 · отправлено 0";
            _lblTotal.Font = new Font("Consolas", 8.5f);
            _lblTotal.ForeColor = C.Dim;
            _lblTotal.TextAlign = ContentAlignment.MiddleCenter;
            _lblTotal.SetBounds(0, 372, p.Width, 20);
            p.Controls.Add(_lblTotal);

            Label hint = new Label();
            hint.Text = "warp · amneziawg · wintun   |   конфиги: " + Store.ConfigsDir();
            hint.Font = new Font("Consolas", 7.5f);
            hint.ForeColor = C.NeonDark;
            hint.TextAlign = ContentAlignment.MiddleCenter;
            hint.SetBounds(0, p.Height - 34, p.Width, 18);
            p.Controls.Add(hint);
        }

        private void BuildConfigs(Panel p)
        {
            _lst = new ListBox();
            _lst.SetBounds(16, 16, p.Width - 260, p.Height - 40);
            _lst.BackColor = C.Card;
            _lst.ForeColor = C.Text;
            _lst.BorderStyle = BorderStyle.None;
            _lst.Font = new Font("Consolas", 10f);
            _lst.ItemHeight = 22;
            _lst.IntegralHeight = false;
            _lst.DoubleClick += delegate { Toggle(); };
            p.Controls.Add(_lst);

            int x = p.Width - 228;
            int y = 16;
            Button imp = Btn("ИМПОРТ .CONF", x, y, 210, 30); y += 38;
            imp.Click += delegate { ImportConf(); };
            p.Controls.Add(imp);

            Button paste = Btn("ВСТАВИТЬ ИЗ БУФЕРА", x, y, 210, 30); y += 38;
            paste.Click += delegate { PasteConf(); };
            p.Controls.Add(paste);

            Button gen = Btn("СОЗДАТЬ WARP", x, y, 210, 30); y += 38;
            gen.Click += delegate { GenerateWarp(); };
            p.Controls.Add(gen);

            Button show = Btn("ПОКАЗАТЬ", x, y, 210, 30); y += 38;
            show.Click += delegate { ShowConf(); };
            p.Controls.Add(show);

            Button del = Btn("УДАЛИТЬ", x, y, 210, 30); y += 38;
            del.Click += delegate { DeleteConf(); };
            p.Controls.Add(del);

            Button open = Btn("ОТКРЫТЬ ПАПКУ", x, y, 210, 30); y += 38;
            open.Click += delegate { try { Process.Start("explorer.exe", Store.ConfigsDir()); } catch (Exception) { } };
            p.Controls.Add(open);
        }

        private void BuildLog(Panel p)
        {
            _log = new TextBox();
            _log.SetBounds(16, 16, p.Width - 32, p.Height - 76);
            _log.Multiline = true;
            _log.ReadOnly = true;
            _log.ScrollBars = ScrollBars.Both;
            _log.WordWrap = false;
            _log.BackColor = C.Card;
            _log.ForeColor = C.Text;
            _log.BorderStyle = BorderStyle.None;
            _log.Font = new Font("Consolas", 8.5f);
            p.Controls.Add(_log);

            Button r = Btn("ОБНОВИТЬ", 16, p.Height - 50, 120, 30);
            r.Click += delegate { RefreshLog(); };
            p.Controls.Add(r);

            Button o = Btn("ОТКРЫТЬ ФАЙЛ", 144, p.Height - 50, 140, 30);
            o.Click += delegate { try { Process.Start("notepad.exe", Log.FilePath()); } catch (Exception) { } };
            p.Controls.Add(o);

            Button c = Btn("КОПИРОВАТЬ", 292, p.Height - 50, 140, 30);
            c.Click += delegate
            {
                try { Clipboard.SetText(_log.Text); Toast("лог в буфере"); }
                catch (Exception ex) { Toast(ex.Message); }
            };
            p.Controls.Add(c);

            Label path = new Label();
            path.Text = Log.FilePath();
            path.Font = new Font("Consolas", 7.5f);
            path.ForeColor = C.NeonDark;
            path.SetBounds(444, p.Height - 44, p.Width - 460, 18);
            p.Controls.Add(path);
        }

        private void BuildSettings(Panel p)
        {
            _chkAuto = new CheckBox();
            _chkAuto.Text = "автообновление с github";
            _chkAuto.SetBounds(24, 24, 300, 24);
            _chkAuto.ForeColor = C.Text;
            _chkAuto.BackColor = C.Bg;
            _chkAuto.FlatStyle = FlatStyle.Flat;
            _chkAuto.Checked = Store.Get("autoupdate", "1") == "1";
            _chkAuto.CheckedChanged += delegate { Store.Set("autoupdate", _chkAuto.Checked ? "1" : "0"); };
            p.Controls.Add(_chkAuto);

            Button u = Btn("ПРОВЕРИТЬ ОБНОВЛЕНИЯ", 24, 56, 220, 32);
            u.Click += delegate { AutoCheckUpdate(true); };
            p.Controls.Add(u);

            Label repo = new Label();
            repo.Text = "репозиторий: " + Updater.Repo;
            repo.Font = new Font("Consolas", 8.5f);
            repo.ForeColor = C.Dim;
            repo.SetBounds(24, 104, 500, 20);
            p.Controls.Add(repo);

            _lblVer = new Label();
            _lblVer.Text = "";
            _lblVer.Font = new Font("Consolas", 8.5f);
            _lblVer.ForeColor = C.NeonDark;
            _lblVer.SetBounds(24, 128, 700, 20);
            p.Controls.Add(_lblVer);

            Label eng = new Label();
            eng.Text = "движок: amneziawg (в комплекте)   |   режим: wintun tun   |   профили: warp / wireguard / amneziawg";
            eng.Font = new Font("Consolas", 8.5f);
            eng.ForeColor = C.Dim;
            eng.SetBounds(24, 152, 900, 20);
            p.Controls.Add(eng);

            Label cut = new Label();
            cut.SetBounds(24, p.Height - 96, 900, 1);
            cut.BackColor = C.Card;
            p.Controls.Add(cut);

            Label author = new Label();
            author.Text = "vpn-cborchik // автор: vpn-ot-cvetika";
            author.Font = new Font("Segoe UI Semibold", 10f);
            author.ForeColor = C.Neon;
            author.SetBounds(24, p.Height - 78, 700, 24);
            p.Controls.Add(author);

            Label note = new Label();
            note.Text = "запуск требует прав администратора: служба туннеля ставится системная.";
            note.Font = new Font("Consolas", 8f);
            note.ForeColor = C.Dim;
            note.SetBounds(24, p.Height - 50, 800, 20);
            p.Controls.Add(note);
        }

        private void EnsureTray()
        {
            _tray = new NotifyIcon();
            _tray.Icon = Icon;
            _tray.Text = "vpn-cborchik";
            _tray.Visible = true;
            ContextMenuStrip m = new ContextMenuStrip();
            m.Items.Add("показать", null, delegate { Show(); WindowState = FormWindowState.Normal; Activate(); });
            m.Items.Add("подключить / отключить", null, delegate { Toggle(); });
            m.Items.Add("выход", null, delegate { CloseApp(); });
            _tray.ContextMenuStrip = m;
            _tray.DoubleClick += delegate { Show(); WindowState = FormWindowState.Normal; Activate(); };
        }

        private void Toast(string s)
        {
            _msg = s;
            Log.Write("ui: " + s);
            if (_tray != null)
            {
                _tray.BalloonTipTitle = "vpn-cborchik";
                _tray.BalloonTipText = s;
                _tray.ShowBalloonTip(2500);
            }
        }

        private string SelName()
        {
            return _cmb.SelectedItem == null ? "" : _cmb.SelectedItem.ToString();
        }

        private string SelPath()
        {
            string[] paths = Store.Configs();
            string name = SelName();
            for (int i = 0; i < paths.Length; i++)
                if (string.Equals(Path.GetFileNameWithoutExtension(paths[i]), name, StringComparison.OrdinalIgnoreCase)) return paths[i];
            return paths.Length > 0 ? paths[0] : null;
        }

        private void SelectLastConf()
        {
            string last = Store.Get("config", "");
            if (last.Length > 0 && _cmb.Items.Contains(last)) { _cmb.SelectedItem = last; return; }
            if (_cmb.Items.Count > 0) _cmb.SelectedIndex = 0;
        }

        private void RefreshConfigs()
        {
            string sel = SelName();
            _cmb.Items.Clear();
            _lst.Items.Clear();
            string[] paths = Store.Configs();
            for (int i = 0; i < paths.Length; i++)
            {
                string name = Path.GetFileNameWithoutExtension(paths[i]);
                _cmb.Items.Add(name);
                _lst.Items.Add(name);
            }
            if (sel.Length > 0 && _cmb.Items.Contains(sel)) _cmb.SelectedItem = sel;
            else if (_cmb.Items.Count > 0) _cmb.SelectedIndex = 0;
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
                    RefreshConfigs();
                    _cmb.SelectedItem = Path.GetFileNameWithoutExtension(path);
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
                RefreshConfigs();
                _cmb.SelectedItem = Path.GetFileNameWithoutExtension(path);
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
                    BeginInvoke((MethodInvoker)delegate
                    {
                        RefreshConfigs();
                        _cmb.SelectedItem = Path.GetFileNameWithoutExtension(path);
                        Toast("warp создан: " + Path.GetFileName(path));
                    });
                }
                catch (Exception ex)
                {
                    BeginInvoke((MethodInvoker)delegate { Toast("warp: " + ex.Message); });
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void ShowConf()
        {
            string path = SelPath();
            if (path == null) { Toast("нет конфигов"); return; }
            Form f = new Form();
            f.Text = Path.GetFileName(path);
            f.ClientSize = new Size(640, 520);
            f.BackColor = C.Card;
            f.ForeColor = C.Text;
            f.StartPosition = FormStartPosition.CenterParent;
            f.Font = new Font("Segoe UI", 9f);
            TextBox tb = new TextBox();
            tb.Multiline = true;
            tb.ReadOnly = true;
            tb.ScrollBars = ScrollBars.Both;
            tb.WordWrap = false;
            tb.Dock = DockStyle.Fill;
            tb.BackColor = C.Card;
            tb.ForeColor = C.Text;
            tb.BorderStyle = BorderStyle.None;
            tb.Font = new Font("Consolas", 8.5f);
            tb.Text = File.ReadAllText(path);
            f.Controls.Add(tb);
            f.ShowDialog(this);
        }

        private void DeleteConf()
        {
            string path = SelPath();
            if (path == null) return;
            if (MessageBox.Show(this, "удалить " + Path.GetFileName(path) + "?", "vpn-cborchik",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            if (Engine.ServiceExists(Path.GetFileNameWithoutExtension(path)))
            {
                Tunnel.Stop(Path.GetFileNameWithoutExtension(path));
                _state = St.Idle;
            }
            Store.Delete(path);
            RefreshConfigs();
            UpdateUi();
            Toast("удалено");
        }

        private void Toggle()
        {
            if (_state == St.Up) { StopAsync(); return; }
            if (_state == St.Busy) return;

            string path = SelPath();
            if (path == null) { Toast("нет конфигов: импортируй или создай warp"); return; }
            if (!Engine.Present()) { Toast("движок не найден: " + Engine.Dir()); return; }

            _state = St.Busy;
            _upConf = path;
            _msg = "подключение...";
            UpdateUi();

            Thread t = new Thread(delegate()
            {
                string err;
                string tun = Tunnel.Start(path, out err);
                BeginInvoke((MethodInvoker)delegate
                {
                    if (tun == null)
                    {
                        _state = St.Idle;
                        _msg = err;
                        Toast("не подключилось: " + err);
                        UpdateUi();
                        return;
                    }
                    _upName = tun;
                    _state = St.Up;
                    _msg = "подключено";
                    _prevRx = 0;
                    _prevTx = 0;
                    _prevTs = DateTime.Now;
                    _down = 0;
                    _up = 0;
                    Engine.FlushDns();
                    Store.Set("config", Path.GetFileNameWithoutExtension(path));
                    UpdateUi();
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void StopAsync()
        {
            if (_state == St.Busy) return;
            _state = St.Busy;
            _msg = "отключение...";
            UpdateUi();
            string tun = _upName;
            Thread t = new Thread(delegate()
            {
                Tunnel.Stop(tun);
                BeginInvoke((MethodInvoker)delegate
                {
                    _upName = "";
                    _state = St.Idle;
                    _msg = "не подключено";
                    _down = 0;
                    _up = 0;
                    UpdateUi();
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void OnTick()
        {
            _tick++;
            Heartbeat();
            if (_state == St.Up)
            {
                NetStats st = Engine.ReadStats(_upName);
                DateTime now = DateTime.Now;
                double sec = (now - _prevTs).TotalSeconds;
                if (sec < 0.2) sec = 1;
                _down = (st.Rx - _prevRx) * 8 / 1000000.0 / sec;
                _up = (st.Tx - _prevTx) * 8 / 1000000.0 / sec;
                _prevRx = st.Rx;
                _prevTx = st.Tx;
                _prevTs = now;
                if (!st.Up) { _down = 0; _up = 0; }

                if (_tick % 3 == 0 && Interlocked.CompareExchange(ref _pingBusy, 1, 0) == 0)
                {
                    ThreadPool.QueueUserWorkItem(delegate(object o)
                    {
                        try { _ping = Engine.PingTcp("1.1.1.1", 443, 2500); }
                        finally { Interlocked.Exchange(ref _pingBusy, 0); }
                    });
                }
                if (_tick % 5 == 0)
                {
                    string r = Engine.RunState(_upName);
                    if (r != "running")
                    {
                        Log.Write("сторож: туннель " + _upName + " состояние " + r);
                        _state = St.Idle;
                        _upName = "";
                        _msg = "туннель упал";
                        Toast("туннель отвалился");
                        UpdateUi();
                        return;
                    }
                }
                UpdateStats(st, _down, _up);
            }
            else if (_state == St.Busy)
            {
                _big.Sub = "";
            }
        }

        private void Heartbeat()
        {
            try
            {
                string root = Store.Root();
                File.WriteAllText(Path.Combine(root, "alive.txt"), DateTime.Now.Ticks.ToString());
                string flag = Path.Combine(root, "show.flag");
                if (File.Exists(flag))
                {
                    try { File.Delete(flag); } catch (Exception) { }
                    Show();
                    if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                    Activate();
                }
            }
            catch (Exception) { }
        }

        private static string FmtBytes(long b)
        {
            if (b < 1024) return b + " б";
            if (b < 1024L * 1024) return (b / 1024.0).ToString("0.0") + " кб";
            if (b < 1024L * 1024 * 1024) return (b / 1024.0 / 1024.0).ToString("0.0") + " мб";
            return (b / 1024.0 / 1024.0 / 1024.0).ToString("0.00") + " гб";
        }

        private void UpdateStats(NetStats st, double down, double up)
        {
            string ping = _ping < 0 ? "—" : _ping + " мс";
            _lblStats.Text = "пинг " + ping + "    ↓ " + down.ToString("0.0") + "    ↑ " + up.ToString("0.0") + " мбит/с";
            _lblTotal.Text = "получено " + FmtBytes(st.Rx) + " · отправлено " + FmtBytes(st.Tx);
        }

        private void UpdateUi()
        {
            if (_big == null) return;
            _big.Connected = _state == St.Up;
            _big.Busy = _state == St.Busy;
            if (_state == St.Up) { _big.Main = "отключить"; _big.Sub = _upName; }
            else if (_state == St.Busy) { _big.Main = "стоп"; _big.Sub = ""; }
            else { _big.Main = "подключить"; _big.Sub = ""; }
            _big.Invalidate();

            if (_state == St.Up) _lblState.Text = "подключено · " + _upName;
            else _lblState.Text = _msg;
            _lblState.ForeColor = _state == St.Up ? C.Neon : (_state == St.Busy ? C.Magenta : C.Dim);

            if (_state != St.Up)
            {
                _lblStats.Text = "пинг —    ↓ 0    ↑ 0";
                _lblTotal.Text = "получено 0 · отправлено 0";
            }

            if (_tray != null) _tray.Text = _state == St.Up ? "vpn-cborchik · подключено" : "vpn-cborchik · выкл";
            if (_lblVer != null) _lblVer.Text = "версия " + Program.Version() + "   |   движок: " + (Engine.Present() ? "найден" : "нет");
        }

        private void RefreshLog()
        {
            if (_log == null) return;
            _log.Text = Log.Tail(400);
            _log.SelectionStart = _log.TextLength;
            _log.ScrollToCaret();
        }

        private void AutoCheckUpdate(bool manual)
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
                        if (manual) BeginInvoke((MethodInvoker)delegate { Toast("последняя версия " + info.Tag); });
                        Log.Write("обновление: актуально, последняя " + info.Tag);
                        return;
                    }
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
                        if (Store.Get("update_cached_tag", "") == info.Tag) return;
                    }
                    string zip = Updater.Download(info);
                    Store.Set("update_cached_tag", info.Tag);
                    Invoke((MethodInvoker)delegate
                    {
                        Updater.ApplyAndRestart(zip);
                        CloseApp();
                    });
                }
                catch (Exception ex)
                {
                    Log.Write("обновление: " + ex.Message);
                    if (manual) BeginInvoke((MethodInvoker)delegate { Toast("обновление: " + ex.Message); });
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void CloseApp()
        {
            try
            {
                if (_state == St.Up) Tunnel.Stop(_upName);
            }
            catch (Exception) { }
            try { File.Delete(Path.Combine(Store.Root(), "alive.txt")); } catch (Exception) { }
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
            Application.Exit();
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
    }
}
