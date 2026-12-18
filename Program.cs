using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MiniTube
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, "MiniTube_SingleInstance_Neon", out created))
            {
                if (!created) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
        }
    }

    class MainForm : Form
    {
        // ---------- Win32 ----------
        const int WH_KEYBOARD_LL = 13;
        const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
        const int VK_RMENU = 0xA5;
        const int WM_NCHITTEST = 0x84, WM_NCLBUTTONDOWN = 0xA1, HTCAPTION = 2;
        const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14,
                  HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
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

        // ---------- cores neon ----------
        static readonly Color BG = Color.FromArgb(5, 6, 15);
        static readonly Color PANEL = Color.FromArgb(12, 14, 30);
        static readonly Color CYAN = Color.FromArgb(0, 240, 255);
        static readonly Color MAGENTA = Color.FromArgb(255, 0, 200);

        LowLevelProc _proc;
        IntPtr _hook = IntPtr.Zero;
        bool _altGrDown, _otherKeyWhileDown;

        WebView2 web;
        Panel bar;
        TextBox search;
        Label title, btnHide, btnHome;
        NotifyIcon tray;
        bool _suspended;
        const string HOME = "https://m.youtube.com/";
        const string MOBILE_UA = "Mozilla/5.0 (Linux; Android 13; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Mobile Safari/537.36";

        public MainForm()
        {
            Text = "MiniTube";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = BG;
            Padding = new Padding(6);
            MinimumSize = new Size(320, 220);
            DoubleBuffered = true;

            var wa = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(480, 330);
            Location = new Point(wa.Right - Width - 20, wa.Bottom - Height - 20);

            BuildUI();
            BuildTray();
            InstallHook();

            Load += async (s, e) => await InitWebAsync();
            Shown += (s, e) => { Hide(); }; // começa escondido, AltGr abre
        }

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= WS_EX_TOOLWINDOW; return cp; }
        }

        protected override bool ShowWithoutActivation { get { return false; } }

        void BuildUI()
        {
            bar = new Panel { Dock = DockStyle.Top, Height = 36, BackColor = PANEL };
            bar.MouseDown += DragStart;

            title = new Label
            {
                Text = "▶ MINITUBE", ForeColor = CYAN, AutoSize = false,
                Font = new Font("Segoe UI Semibold", 9.5f), Dock = DockStyle.Left, Width = 104,
                TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0)
            };
            title.MouseDown += DragStart;

            btnHide = MakeBtn("✕"); btnHide.Click += (s, e) => HideOverlay();
            btnHome = MakeBtn("⌂"); btnHome.Click += (s, e) => Go(HOME);

            search = new TextBox
            {
                BackColor = BG, ForeColor = CYAN, BorderStyle = BorderStyle.None,
                Font = new Font("Segoe UI", 10f), Dock = DockStyle.Fill
            };
            var searchWrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 9, 10, 6), BackColor = BG };
            searchWrap.Controls.Add(search);
            var holder = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 5, 4, 5), BackColor = PANEL };
            holder.Controls.Add(searchWrap);

            search.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Go(search.Text); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; HideOverlay(); }
            };

            bar.Controls.Add(holder);
            bar.Controls.Add(btnHome);
            bar.Controls.Add(btnHide);
            bar.Controls.Add(title);

            web = new WebView2 { Dock = DockStyle.Fill, BackColor = BG, DefaultBackgroundColor = BG };

            Controls.Add(web);
            Controls.Add(bar);
        }

        Label MakeBtn(string t)
        {
            var l = new Label
            {
                Text = t, ForeColor = MAGENTA, Dock = DockStyle.Right, Width = 34,
                TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI Symbol", 11f), Cursor = Cursors.Hand
            };
            l.MouseEnter += (s, e) => { l.ForeColor = Color.White; };
            l.MouseLeave += (s, e) => { l.ForeColor = MAGENTA; };
            return l;
        }

        void BuildTray()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Abrir / fechar (AltGr)", null, (s, e) => Toggle());
            menu.Items.Add("Sair", null, (s, e) => { tray.Visible = false; Application.Exit(); });
            tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "MiniTube — AltGr abre/fecha", Visible = true, ContextMenuStrip = menu };
            tray.DoubleClick += (s, e) => Toggle();
        }

        // ---------- WebView2 (modo econômico) ----------
        async System.Threading.Tasks.Task InitWebAsync()
        {
            try
            {
                var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MiniTube");
                var opts = new CoreWebView2EnvironmentOptions(
                    "--renderer-process-limit=1 --disable-background-networking --disable-sync " +
                    "--disable-extensions --disable-breakpad --disable-component-update " +
                    "--disable-features=Translate,msSmartScreenProtection,msEdgeSidebar " +
                    "--js-flags=--max-old-space-size=96");
                var env = await CoreWebView2Environment.CreateAsync(null, data, opts);
                await web.EnsureCoreWebView2Async(env);

                var s = web.CoreWebView2.Settings;
                s.AreDevToolsEnabled = false;
                s.AreDefaultContextMenusEnabled = false;
                s.IsStatusBarEnabled = false;
                s.IsZoomControlEnabled = false;
                s.IsPasswordAutosaveEnabled = false;
                s.IsGeneralAutofillEnabled = false;
                s.UserAgent = MOBILE_UA;

                web.CoreWebView2.NewWindowRequested += (o, a) => { a.Handled = true; web.CoreWebView2.Navigate(a.Uri); };
                web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                web.CoreWebView2.Navigate(HOME);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Precisa do WebView2 Runtime (vem com o Edge no Windows 10/11).\n\n" + ex.Message, "MiniTube");
            }
        }

        void Go(string text)
        {
            if (web.CoreWebView2 == null) return;
            text = (text ?? "").Trim();
            if (text.Length == 0) { web.CoreWebView2.Navigate(HOME); return; }
            string url;
            if (text.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = text;
            else if (text.Contains("youtube.com") || text.Contains("youtu.be")) url = "https://" + text;
            else url = "https://m.youtube.com/results?search_query=" + Uri.EscapeDataString(text);
            web.CoreWebView2.Navigate(url);
            web.Focus();
        }

        // ---------- mostrar / esconder ----------
        public void Toggle() { if (Visible) HideOverlay(); else ShowOverlay(); }

        void ShowOverlay()
        {
            TopMost = true;
            Show();
            if (_suspended && web.CoreWebView2 != null) { web.CoreWebView2.Resume(); _suspended = false; }
            Activate();
            SetForegroundWindow(Handle);
            search.Focus();
        }

        async void HideOverlay()
        {
            Hide();
            try
            {
                if (web.CoreWebView2 != null)
                {
                    _suspended = await web.CoreWebView2.TrySuspendAsync();
                }
            }
            catch { }
            GC.Collect();
            try { EmptyWorkingSet(Process.GetCurrentProcess().Handle); } catch { }
        }

        // ---------- hook do AltGr ----------
        void InstallHook()
        {
            _proc = HookCb;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        }

        IntPtr HookCb(int n, IntPtr w, IntPtr l)
        {
            if (n >= 0)
            {
                int msg = (int)w;
                int vk = Marshal.ReadInt32(l);
                bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;

                if (vk == VK_RMENU)
                {
                    if (down) { if (!_altGrDown) { _altGrDown = true; _otherKeyWhileDown = false; } }
                    else if (up)
                    {
                        if (_altGrDown && !_otherKeyWhileDown) BeginInvoke((Action)Toggle);
                        _altGrDown = false;
                    }
                }
                else if (down && _altGrDown && vk != 0xA2) _otherKeyWhileDown = true;
            }
            return CallNextHookEx(_hook, n, w, l);
        }

        // ---------- janela: arrastar, redimensionar, borda neon ----------
        void DragStart(object s, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                base.WndProc(ref m);
                if ((int)m.Result == 1)
                {
                    var p = PointToClient(new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16))));
                    int g = 8;
                    bool L = p.X < g, R = p.X >= ClientSize.Width - g, T = p.Y < g, B = p.Y >= ClientSize.Height - g;
                    if (T && L) m.Result = (IntPtr)HTTOPLEFT;
                    else if (T && R) m.Result = (IntPtr)HTTOPRIGHT;
                    else if (B && L) m.Result = (IntPtr)HTBOTTOMLEFT;
                    else if (B && R) m.Result = (IntPtr)HTBOTTOMRIGHT;
                    else if (L) m.Result = (IntPtr)HTLEFT;
                    else if (R) m.Result = (IntPtr)HTRIGHT;
                    else if (T) m.Result = (IntPtr)HTTOP;
                    else if (B) m.Result = (IntPtr)HTBOTTOM;
                }
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var glow = new Pen(Color.FromArgb(60, CYAN), 6)) g.DrawRectangle(glow, 2, 2, Width - 5, Height - 5);
            using (var br = new LinearGradientBrush(r, CYAN, MAGENTA, 45f))
            using (var pen = new Pen(br, 2)) g.DrawRectangle(pen, 1, 1, Width - 3, Height - 3);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
            base.OnFormClosed(e);
        }
    }
}