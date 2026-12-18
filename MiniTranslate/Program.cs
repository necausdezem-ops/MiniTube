using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using WFTimer = System.Windows.Forms.Timer;

namespace MiniTranslate
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, "MiniTranslate_SingleInstance_Neon", out created))
            {
                if (!created) return;
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
        }
    }

    class Lang { public string Code, Name; public Lang(string c, string n) { Code = c; Name = n; } }

    class Btn
    {
        public Rectangle R; public string Text = ""; public float Hover; public Action Click; public int Rad = 10; public string Kind = "";
    }

    class DarkTable : ProfessionalColorTable
    {
        static readonly Color P = Color.FromArgb(12, 14, 32);
        public DarkTable() { UseSystemColors = false; }
        public override Color ToolStripDropDownBackground { get { return P; } }
        public override Color ImageMarginGradientBegin { get { return P; } }
        public override Color ImageMarginGradientMiddle { get { return P; } }
        public override Color ImageMarginGradientEnd { get { return P; } }
        public override Color MenuBorder { get { return Color.FromArgb(0, 200, 220); } }
        public override Color MenuItemBorder { get { return Color.FromArgb(0, 240, 255); } }
        public override Color MenuItemSelected { get { return Color.FromArgb(20, 60, 90); } }
        public override Color MenuItemSelectedGradientBegin { get { return Color.FromArgb(25, 70, 105); } }
        public override Color MenuItemSelectedGradientEnd { get { return Color.FromArgb(60, 25, 90); } }
        public override Color SeparatorDark { get { return Color.FromArgb(40, 44, 80); } }
    }

    class MainForm : Form
    {
        const int WH_KEYBOARD_LL = 13;
        const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
        const int VK_RCONTROL = 0xA3;
        const int WM_NCLBUTTONDOWN = 0xA1, HTCAPTION = 2;
        const int WS_EX_TOOLWINDOW = 0x80;

        delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, LowLevelProc cb, IntPtr mod, uint tid);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int n, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, int w, int l);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr h);

        static readonly Color BG = Color.FromArgb(6, 7, 18);
        static readonly Color CARD = Color.FromArgb(13, 15, 34);
        static readonly Color CYAN = Color.FromArgb(0, 240, 255);
        static readonly Color MAGENTA = Color.FromArgb(255, 0, 200);
        static readonly Color PURPLE = Color.FromArgb(130, 60, 255);
        static readonly Color TXT = Color.FromArgb(225, 240, 255);
        static readonly Color DIM = Color.FromArgb(120, 135, 175);

        const int W = 440, H = 364;

        LowLevelProc _proc; IntPtr _hook = IntPtr.Zero;
        bool _ctrlDown, _otherKey;
        TextBox input; NotifyIcon tray;
        WFTimer _anim, _deb;
        Stopwatch _sw = Stopwatch.StartNew();
        double _last; float _t;
        int _state;
        float _appear; bool _animating, _allowShow; Point _baseLoc;

        List<Lang> Langs = new List<Lang>();
        Lang src, tgt; string _detected = "en";

        List<Btn> btns = new List<Btn>();
        Btn bClose, bSrc, bTgt, bSwap, bPaste, bClear, bCopy, _hot, _down;
        float _swapAngle, _swapTarget, _focusAnim;
        bool _inFocus;

        string _outFull = "", _status = ""; float _shown; bool _loading, _error; float _sweep = -1; float _copiedUntil;
        int _ver;

        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };

        public MainForm()
        {
            Text = "MiniTranslate";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true; ShowInTaskbar = false; BackColor = BG;
            ClientSize = new Size(W, H);
            KeyPreview = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

            string[,] l = {
                {"auto","Detectar idioma"},{"pt","Português"},{"en","Inglês"},{"es","Espanhol"},{"fr","Francês"},
                {"de","Alemão"},{"it","Italiano"},{"ja","Japonês"},{"ko","Coreano"},{"zh-CN","Chinês"},
                {"ru","Russo"},{"ar","Árabe"},{"tr","Turco"},{"hi","Hindi"}
            };
            for (int i = 0; i < l.GetLength(0); i++) Langs.Add(new Lang(l[i, 0], l[i, 1]));
            src = Find("auto"); tgt = Find("pt");

            var wa = Screen.PrimaryScreen.WorkingArea;
            _baseLoc = new Point(wa.Left + (wa.Width - W) / 2, wa.Top + (int)(wa.Height * 0.2));
            Location = _baseLoc;

            BuildUI();
            BuildTray();
            InstallHook();
            CreateControl(); var hh = Handle;
            ApplyRegion();
        }

        Lang Find(string code) { foreach (var x in Langs) if (string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase)) return x; return null; }
        string NameOf(string code) { var f = Find(code); return f != null ? f.Name : code; }

        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= WS_EX_TOOLWINDOW; return cp; } }

        protected override void SetVisibleCore(bool value)
        {
            if (!_allowShow && value) value = false;
            base.SetVisibleCore(value);
        }

        Btn Add(string kind, Rectangle r, string text, Action click, int rad = 10)
        {
            var b = new Btn { Kind = kind, R = r, Text = text, Click = click, Rad = rad };
            btns.Add(b); return b;
        }

        void BuildUI()
        {
            bClose = Add("close", new Rectangle(W - 46, 9, 28, 28), "", HideOverlay, 14);
            bSrc = Add("chip", new Rectangle(20, 56, 160, 34), "", () => ShowLangMenu(true), 17);
            bSwap = Add("swap", new Rectangle(188, 56, 64, 34), "", Swap, 17);
            bTgt = Add("chip", new Rectangle(260, 56, 160, 34), "", () => ShowLangMenu(false), 17);
            bPaste = Add("small", new Rectangle(270, 186, 66, 22), "colar", PasteClip, 11);
            bClear = Add("small", new Rectangle(344, 186, 62, 22), "limpar", ClearAll, 11);
            bCopy = Add("small", new Rectangle(326, 314, 80, 22), "copiar", CopyOut, 11);

            input = new TextBox
            {
                Multiline = true, BorderStyle = BorderStyle.None, BackColor = CARD, ForeColor = TXT,
                Font = new Font("Segoe UI", 11f), Location = new Point(34, 112), Size = new Size(372, 68),
                MaxLength = 4000, ScrollBars = ScrollBars.None, AcceptsReturn = false
            };
            input.TextChanged += (s, e) => { _deb.Stop(); _deb.Start(); Invalidate(); };
            input.GotFocus += (s, e) => _inFocus = true;
            input.LostFocus += (s, e) => _inFocus = false;
            input.KeyDown += async (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; HideOverlay(); }
                else if (e.KeyCode == Keys.Enter && !e.Shift) { e.SuppressKeyPress = true; _deb.Stop(); await Translate(); }
                else if (e.Control && e.KeyCode == Keys.A) { e.SuppressKeyPress = true; input.SelectAll(); }
            };
            Controls.Add(input);

            _deb = new WFTimer { Interval = 550 };
            _deb.Tick += async (s, e) => { _deb.Stop(); await Translate(); };

            _anim = new WFTimer { Interval = 15 };
            _anim.Tick += (s, e) => Tick();
        }

        void BuildTray()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Abrir / fechar (Ctrl direito)", null, (s, e) => Toggle());
            menu.Items.Add("Sair", null, (s, e) => { tray.Visible = false; Application.Exit(); });
            tray = new NotifyIcon { Icon = MakeIcon(), Text = "MiniTranslate — Ctrl direito abre/fecha", Visible = true, ContextMenuStrip = menu };
            tray.DoubleClick += (s, e) => Toggle();
        }

        Icon MakeIcon()
        {
            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var br = new LinearGradientBrush(new Rectangle(0, 0, 32, 32), CYAN, MAGENTA, 45f)) g.FillEllipse(br, 1, 1, 30, 30);
                    using (var f = new Font("Segoe UI", 14, FontStyle.Bold)) g.DrawString("T", f, Brushes.White, 6, 4);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        void ApplyRegion()
        {
            using (var p = Round(new Rectangle(0, 0, Width, Height), 22)) Region = new Region(p);
        }

        void ShowLangMenu(bool isSrc)
        {
            var menu = new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new DarkTable()), BackColor = Color.FromArgb(12, 14, 32), ForeColor = TXT, ShowImageMargin = false, Font = new Font("Segoe UI", 10f) };
            foreach (var lg in Langs)
            {
                if (!isSrc && lg.Code == "auto") continue;
                var cur = isSrc ? src : tgt;
                var item = new ToolStripMenuItem((lg == cur ? "✓  " : "    ") + lg.Name) { ForeColor = lg == cur ? CYAN : TXT };
                var cap = lg;
                item.Click += async (s, e) => { if (isSrc) src = cap; else tgt = cap; _deb.Stop(); await Translate(); };
                menu.Items.Add(item);
            }
            var r = isSrc ? bSrc.R : bTgt.R;
            menu.Show(this, new Point(r.X, r.Bottom + 4));
        }

        async void Swap()
        {
            _swapTarget += 180f;
            string text = _outFull;
            Lang oldSrc = src;
            src = tgt;
            tgt = oldSrc.Code == "auto" ? (Find(_detected) ?? Find("en")) : oldSrc;
            if (src.Code == tgt.Code) tgt = Find(src.Code == "pt" ? "en" : "pt");
            if (!string.IsNullOrEmpty(text)) input.Text = text;
            _deb.Stop();
            await Translate();
        }

        void PasteClip()
        {
            try { if (Clipboard.ContainsText()) { string c = Clipboard.GetText(); if (c.Length > 4000) c = c.Substring(0, 4000); input.Text = c; input.Focus(); input.SelectionStart = input.TextLength; } }
            catch { }
        }

        void ClearAll()
        {
            _ver++; input.Clear(); _outFull = ""; _shown = 0; _loading = false; _status = ""; _error = false; input.Focus();
        }

        void CopyOut()
        {
            if (string.IsNullOrEmpty(_outFull)) return;
            try { Clipboard.SetText(_outFull); _copiedUntil = _t + 1.5f; } catch { }
        }

        void SetOutput(string t) { _outFull = t ?? ""; _shown = 0; _sweep = 0; _loading = false; _error = false; }

        async Task Translate()
        {
            int v = ++_ver;
            string q = input.Text.Trim();
            if (q.Length == 0) { _outFull = ""; _shown = 0; _loading = false; _status = ""; _error = false; return; }
            _loading = true; _error = false; _status = "traduzindo...";
            try
            {
                var res = await Api(q, src.Code, tgt.Code);
                if (v != _ver) return;
                _detected = res.Item2;
                SetOutput(res.Item1);
                _status = (src.Code == "auto" ? NameOf(res.Item2) : src.Name) + "  →  " + tgt.Name;
            }
            catch
            {
                if (v != _ver) return;
                _loading = false; _outFull = ""; _shown = 0; _error = true; _status = "sem conexão — tente de novo";
            }
        }

        async Task<Tuple<string, string>> Api(string q, string sl, string tl)
        {
            string url = "https://translate.googleapis.com/translate_a/single?client=gtx&dt=t&sl=" + sl + "&tl=" + tl;
            var content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("q", q) });
            var resp = await Http.PostAsync(url, content);
            resp.EnsureSuccessStatusCode();
            string json = await resp.Content.ReadAsStringAsync();
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var root = ser.DeserializeObject(json) as IList;
            var sb = new StringBuilder();
            var segs = root[0] as IList;
            if (segs != null)
                foreach (var s in segs)
                {
                    var seg = s as IList;
                    if (seg != null && seg.Count > 0 && seg[0] != null) sb.Append(seg[0].ToString());
                }
            string det = (root.Count > 2 && root[2] != null) ? root[2].ToString() : sl;
            return Tuple.Create(sb.ToString(), det);
        }

        public void Toggle() { if (_state == 0 || _state == 3) ShowOverlay(); else HideOverlay(); }

        void ShowOverlay()
        {
            _allowShow = true;
            if (_state == 0)
            {
                _appear = 0; Opacity = 0;
                _animating = true; Location = new Point(_baseLoc.X, _baseLoc.Y + 28); _animating = false;
                Show();
            }
            _state = 1;
            _last = _sw.Elapsed.TotalSeconds;
            _anim.Start();
            TopMost = true; Activate(); SetForegroundWindow(Handle); input.Focus();
        }

        void HideOverlay()
        {
            if (_state == 0 || _state == 3) return;
            _state = 3; _deb.Stop();
        }

        void FinishHide()
        {
            _state = 0; _anim.Stop(); Hide();
            GC.Collect();
            try { EmptyWorkingSet(Process.GetCurrentProcess().Handle); } catch { }
        }

        static float Ease(float x) { x = Math.Max(0, Math.Min(1, x)); float a = 1 - x; return 1 - a * a * a; }

        void Tick()
        {
            double now = _sw.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.05, now - _last); _last = now; _t += dt;

            if (_state == 1) { _appear += dt / 0.24f; if (_appear >= 1) { _appear = 1; _state = 2; } }
            else if (_state == 3) { _appear -= dt / 0.16f; if (_appear <= 0) { _appear = 0; Opacity = 0; FinishHide(); return; } }
            if (_state != 2)
            {
                float e = Ease(_appear);
                Opacity = 0.98 * e;
                _animating = true; Location = new Point(_baseLoc.X, _baseLoc.Y + (int)((1 - e) * 28)); _animating = false;
            }

            float k = Math.Min(1f, dt * 14f);
            foreach (var b in btns) b.Hover += ((b == _hot ? 1f : 0f) - b.Hover) * k;
            _focusAnim += ((_inFocus ? 1f : 0f) - _focusAnim) * k;
            _swapAngle += (_swapTarget - _swapAngle) * Math.Min(1f, dt * 9f);

            if (_shown < _outFull.Length) _shown = Math.Min(_outFull.Length, _shown + dt * Math.Max(160f, _outFull.Length * 1.8f));
            if (_sweep >= 0) { _sweep += dt / 0.8f; if (_sweep > 1) _sweep = -1; }

            bCopy.Text = _t < _copiedUntil ? "copiado ✓" : "copiar";
            Invalidate();
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (!_animating && _state == 2) _baseLoc = Location;
        }

        void InstallHook()
        {
            _proc = HookCb;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        }

        IntPtr HookCb(int n, IntPtr w, IntPtr l)
        {
            if (n >= 0)
            {
                int msg = (int)w; int vk = Marshal.ReadInt32(l);
                bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                if (vk == VK_RCONTROL)
                {
                    if (down) { if (!_ctrlDown) { _ctrlDown = true; _otherKey = false; } }
                    else if (up) { if (_ctrlDown && !_otherKey) BeginInvoke((Action)Toggle); _ctrlDown = false; }
                }
                else if (down && _ctrlDown) _otherKey = true;
            }
            return CallNextHookEx(_hook, n, w, l);
        }

        Btn HitBtn(Point p) { foreach (var b in btns) if (b.R.Contains(p)) return b; return null; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _hot = HitBtn(e.Location);
            Cursor = _hot != null ? Cursors.Hand : Cursors.Default;
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hot = null; }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _down = HitBtn(e.Location);
            if (_down == null)
            {
                if (e.Y < 46) { ReleaseCapture(); SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0); }
                else if (new Rectangle(20, 102, 400, 112).Contains(e.Location)) input.Focus();
            }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            var b = HitBtn(e.Location);
            if (_down != null && _down == b && b.Click != null) b.Click();
            _down = null;
        }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) HideOverlay(); base.OnKeyDown(e); }

        static int Cl(float v) { return (int)Math.Max(0, Math.Min(255, v)); }
        static Color A(Color c, float a) { return Color.FromArgb(Cl(a), c); }
        static Color Mix(Color a, Color b, float t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb(Cl(a.A + (b.A - a.A) * t), Cl(a.R + (b.R - a.R) * t), Cl(a.G + (b.G - a.G) * t), Cl(a.B + (b.B - a.B) * t));
        }
        static GraphicsPath Round(Rectangle r, int rad)
        {
            var p = new GraphicsPath(); int d = rad * 2;
            if (d > r.Height) d = r.Height; if (d > r.Width) d = r.Width;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }

        void Blob(Graphics g, float cx, float cy, float rad, Color c, float alpha)
        {
            using (var p = new GraphicsPath())
            {
                p.AddEllipse(cx - rad, cy - rad, rad * 2, rad * 2);
                using (var br = new PathGradientBrush(p))
                {
                    br.CenterColor = A(c, alpha);
                    br.SurroundColors = new[] { A(c, 0) };
                    g.FillPath(br, p);
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(BG);

            Blob(g, W * 0.18f + (float)Math.Sin(_t * 0.6) * 70, H * 0.12f + (float)Math.Cos(_t * 0.5) * 30, 230, CYAN, 62);
            Blob(g, W * 0.86f + (float)Math.Cos(_t * 0.45) * 60, H * 0.9f + (float)Math.Sin(_t * 0.7) * 40, 250, MAGENTA, 56);
            Blob(g, W * 0.5f + (float)Math.Sin(_t * 0.3) * 110, H * 0.5f + (float)Math.Cos(_t * 0.4) * 50, 210, PURPLE, 40);

            for (int i = 0; i < 20; i++)
            {
                float x = (i * 97 % W) + (float)Math.Sin(_t * 0.8 + i) * 10;
                float y = H - ((_t * (12 + i % 5 * 6) + i * 53) % H);
                float al = 90 * (float)Math.Sin(Math.PI * (1 - y / H));
                using (var br = new SolidBrush(A(i % 2 == 0 ? CYAN : MAGENTA, al))) g.FillEllipse(br, x, y, 2.4f, 2.4f);
            }

            var titleR = new Rectangle(20, 6, 230, 24);
            using (var f = new Font("Segoe UI Semibold", 12.5f, FontStyle.Bold))
            using (var br = new LinearGradientBrush(new Rectangle(20, 6, 210, 24), CYAN, MAGENTA, 0f))
                g.DrawString("◈ MINITRANSLATE", f, br, titleR.X, titleR.Y);
            using (var f = new Font("Segoe UI", 7.5f))
            using (var br = new SolidBrush(DIM))
                g.DrawString("toque no Ctrl direito para abrir / fechar", f, br, 22, 28);

            var inCard = new Rectangle(20, 102, 400, 112);
            var outCard = new Rectangle(20, 226, 400, 118);
            Color inBorder = Mix(A(Color.White, 40), CYAN, _focusAnim);
            DrawCard(g, inCard, inBorder, _focusAnim);
            float pulse = _loading ? (0.5f + 0.5f * (float)Math.Sin(_t * 6)) : 0f;
            Color outBorder = _error ? A(Color.FromArgb(255, 80, 110), 200) : Mix(A(Color.White, 40), MAGENTA, _loading ? pulse : (_outFull.Length > 0 ? 0.55f : 0f));
            DrawCard(g, outCard, outBorder, _loading ? pulse : 0.25f);

            using (var f = new Font("Segoe UI", 8f)) using (var br = new SolidBrush(DIM))
                g.DrawString(input.TextLength > 0 ? input.TextLength + " / 4000" : "digite ou cole um texto  ·  Enter traduz", f, br, 34, 189);

            DrawOutput(g, outCard);

            if (_sweep >= 0)
            {
                using (var path = Round(outCard, 16))
                {
                    var old = g.Clip; g.SetClip(path, CombineMode.Intersect);
                    float bx = outCard.X + (outCard.Width + 160) * _sweep - 160;
                    var band = new RectangleF(bx, outCard.Y, 160, outCard.Height);
                    using (var br = new LinearGradientBrush(band, Color.Transparent, Color.Transparent, 0f))
                    {
                        var cb = new ColorBlend(3);
                        cb.Colors = new[] { A(CYAN, 0), A(CYAN, 55), A(MAGENTA, 0) };
                        cb.Positions = new[] { 0f, 0.5f, 1f };
                        br.InterpolationColors = cb;
                        g.FillRectangle(br, band);
                    }
                    g.Clip = old;
                }
            }

            using (var f = new Font("Segoe UI", 8.5f))
            using (var br = new SolidBrush(_error ? Color.FromArgb(255, 110, 130) : DIM))
                g.DrawString(_status, f, br, new RectangleF(34, 318, 285, 18));

            foreach (var b in btns) DrawBtn(g, b);

            var full = new Rectangle(0, 0, Width, Height);
            using (var path = Round(new Rectangle(2, 2, Width - 5, Height - 5), 20))
            using (var br = new LinearGradientBrush(full, CYAN, MAGENTA, (_t * 40f) % 360f))
            {
                var cb = new ColorBlend(3);
                cb.Colors = new[] { CYAN, MAGENTA, CYAN };
                cb.Positions = new[] { 0f, 0.5f, 1f };
                br.InterpolationColors = cb;
                using (var glow = new Pen(A(CYAN, 28), 7f)) g.DrawPath(glow, path);
                using (var pen = new Pen(br, 2.2f)) g.DrawPath(pen, path);
            }
        }

        void DrawCard(Graphics g, Rectangle r, Color border, float glow)
        {
            using (var p = Round(r, 16))
            {
                using (var gl = new Pen(A(border, 40 + glow * 60), 5f)) g.DrawPath(gl, p);
                using (var br = new SolidBrush(CARD)) g.FillPath(br, p);
                using (var pen = new Pen(border, 1.3f)) g.DrawPath(pen, p);
            }
        }

        void DrawOutput(Graphics g, Rectangle card)
        {
            var area = new RectangleF(34, 236, 372, 72);
            if (_loading)
            {
                float cx = card.X + card.Width / 2f, cy = card.Y + 40;
                using (var p1 = new Pen(CYAN, 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                using (var p2 = new Pen(MAGENTA, 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawArc(p1, cx - 16, cy - 16, 32, 32, _t * 380f, 110);
                    g.DrawArc(p2, cx - 9, cy - 9, 18, 18, -_t * 520f, 90);
                }
                return;
            }
            if (_outFull.Length == 0)
            {
                if (!_error)
                    using (var f = new Font("Segoe UI", 10f, FontStyle.Italic))
                    using (var br = new SolidBrush(A(DIM, 120 + 70 * (float)Math.Sin(_t * 2))))
                        g.DrawString("a tradução aparece aqui ✦", f, br, area);
                return;
            }
            float size = _outFull.Length > 380 ? 9f : (_outFull.Length > 190 ? 10f : 11.5f);
            int n = Math.Min(_outFull.Length, (int)_shown);
            string txt = _outFull.Substring(0, n);
            if (n < _outFull.Length && ((int)(_t * 8) % 2 == 0)) txt += "▍";
            using (var f = new Font("Segoe UI", size))
            using (var br = new SolidBrush(TXT))
            using (var sf = new StringFormat(StringFormatFlags.LineLimit) { Trimming = StringTrimming.EllipsisWord })
                g.DrawString(txt, f, br, area, sf);
        }

        void DrawBtn(Graphics g, Btn b)
        {
            var r = b.R;
            if (b.Kind == "close")
            {
                using (var br = new SolidBrush(A(MAGENTA, b.Hover * 150))) g.FillEllipse(br, r);
                using (var pen = new Pen(Mix(DIM, Color.White, b.Hover), 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(pen, r.X + 9, r.Y + 9, r.Right - 9, r.Bottom - 9);
                    g.DrawLine(pen, r.Right - 9, r.Y + 9, r.X + 9, r.Bottom - 9);
                }
                return;
            }
            using (var p = Round(r, b.Rad))
            {
                if (b.Hover > 0.02f) using (var gl = new Pen(A(CYAN, b.Hover * 70), 5f)) g.DrawPath(gl, p);
                using (var br = new SolidBrush(A(CYAN, (b.Kind == "small" ? 18 : 26) + b.Hover * 60))) g.FillPath(br, p);
                using (var pen = new Pen(A(CYAN, 80 + b.Hover * 175), 1.2f)) g.DrawPath(pen, p);
            }
            string text = b.Text; Font font;
            if (b.Kind == "chip")
            {
                var lg = b == bSrc ? src : tgt;
                text = (lg.Code == "auto" ? "✦ " : "") + (lg.Code == "auto" && _detected != "" && _outFull.Length > 0 ? NameOf(_detected) + " (auto)" : lg.Name) + "  ▾";
                font = new Font("Segoe UI Semibold", 9.5f);
            }
            else if (b.Kind == "swap")
            {
                var st = g.Save();
                g.TranslateTransform(r.X + r.Width / 2f, r.Y + r.Height / 2f);
                g.RotateTransform(_swapAngle);
                using (var f = new Font("Segoe UI Symbol", 14f))
                using (var br = new SolidBrush(Mix(CYAN, MAGENTA, (float)(0.5 + 0.5 * Math.Sin(_t * 2)))))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("⇄", f, br, 0, 0, sf);
                g.Restore(st);
                return;
            }
            else font = new Font("Segoe UI", 8.5f);
            using (font)
            using (var br = new SolidBrush(Mix(Color.FromArgb(190, 230, 255), Color.White, b.Hover)))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(text, font, br, r, sf);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
            base.OnFormClosed(e);
        }
    }
}