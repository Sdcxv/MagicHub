using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace HwCharge
{
    internal sealed class ThemePalette
    {
        public bool IsDark;
        public Color WindowBg;
        public Color WindowBorder;
        public Color CardBg;
        public Color CardBorder;
        public Color TextPrimary;
        public Color TextSecondary;
        public Color TextMuted;
        public Color AccentBlue;
        public Color AccentBlueSoft;
        public Color AccentGreen;
        public Color AccentGreenSoft;
        public Color AccentAmber;
        public Color AccentAmberSoft;
        public Color AccentTeal;
        public Color AccentTealSoft;
        public Color ControlBg;
        public Color ControlHover;
        public Color SliderTrack;

        public static ThemePalette Create(bool dark)
        {
            ThemePalette p = new ThemePalette();
            p.IsDark = dark;
            if (dark)
            {
                p.WindowBg        = Color.FromArgb(28, 30, 36);
                p.WindowBorder    = Color.FromArgb(55, 60, 72);
                p.CardBg          = Color.FromArgb(38, 41, 49);
                p.CardBorder      = Color.FromArgb(58, 63, 76);
                p.TextPrimary     = Color.FromArgb(243, 244, 246);
                p.TextSecondary   = Color.FromArgb(180, 188, 202);
                p.TextMuted       = Color.FromArgb(128, 138, 154);
                p.AccentBlue      = Color.FromArgb(96, 165, 250);
                p.AccentBlueSoft  = Color.FromArgb(34, 54, 92);
                p.AccentGreen     = Color.FromArgb(52, 211, 153);
                p.AccentGreenSoft = Color.FromArgb(22, 68, 56);
                p.AccentAmber     = Color.FromArgb(251, 191, 36);
                p.AccentAmberSoft = Color.FromArgb(74, 54, 22);
                p.AccentTeal      = Color.FromArgb(45, 212, 191);
                p.AccentTealSoft  = Color.FromArgb(20, 64, 64);
                p.ControlBg       = Color.FromArgb(48, 52, 62);
                p.ControlHover    = Color.FromArgb(62, 67, 80);
                p.SliderTrack     = Color.FromArgb(65, 71, 84);
            }
            else
            {
                p.WindowBg        = Color.FromArgb(245, 247, 251);
                p.WindowBorder    = Color.FromArgb(214, 220, 232);
                p.CardBg          = Color.FromArgb(255, 255, 255);
                p.CardBorder      = Color.FromArgb(228, 233, 242);
                p.TextPrimary     = Color.FromArgb(17, 24, 39);
                p.TextSecondary   = Color.FromArgb(75, 85, 99);
                p.TextMuted       = Color.FromArgb(135, 146, 162);
                p.AccentBlue      = Color.FromArgb(37, 99, 235);
                p.AccentBlueSoft  = Color.FromArgb(232, 241, 255);
                p.AccentGreen     = Color.FromArgb(5, 150, 105);
                p.AccentGreenSoft = Color.FromArgb(228, 249, 240);
                p.AccentAmber     = Color.FromArgb(217, 119, 6);
                p.AccentAmberSoft = Color.FromArgb(254, 244, 222);
                p.AccentTeal      = Color.FromArgb(13, 148, 136);
                p.AccentTealSoft  = Color.FromArgb(224, 247, 244);
                p.ControlBg       = Color.FromArgb(238, 242, 248);
                p.ControlHover    = Color.FromArgb(224, 231, 241);
                p.SliderTrack     = Color.FromArgb(218, 224, 235);
            }
            return p;
        }
    }

    internal static class UiDraw
    {
        public static GraphicsPath RoundedRect(RectangleF bounds, float radius)
        {
            float d = Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height));
            GraphicsPath path = new GraphicsPath();
            if (d <= 0.5f)
            {
                path.AddRectangle(bounds);
                return path;
            }
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    // 现代圆角胶囊滑块（替代老式 TrackBar）
    internal sealed class ModernSlider : Control
    {
        private int _min = 10;
        private int _max = 100;
        private int _value = 50;
        private int _markerValue = 50;
        private bool _dragging;
        private bool _hover;
        private ThemePalette _theme;

        public event EventHandler ValueChanged;

        public ModernSlider(ThemePalette theme)
        {
            _theme = theme;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        public void SetTheme(ThemePalette theme)
        {
            _theme = theme;
            Invalidate();
        }

        public int Minimum { get { return _min; } set { _min = value; Invalidate(); } }
        public int Maximum { get { return _max; } set { _max = value; Invalidate(); } }
        public int MarkerValue { get { return _markerValue; } set { _markerValue = value; Invalidate(); } }

        public int Value
        {
            get { return _value; }
            set
            {
                int v = Math.Max(_min, Math.Min(_max, value));
                if (v != _value)
                {
                    _value = v;
                    Invalidate();
                }
            }
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                UpdateFromX(e.X);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging)
            {
                UpdateFromX(e.X);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _dragging = false;
            base.OnMouseUp(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int step = e.Delta > 0 ? 5 : -5;
            int next = Math.Max(_min, Math.Min(_max, _value + step));
            if (next != _value)
            {
                _value = next;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
            base.OnMouseWheel(e);
        }

        private void UpdateFromX(int x)
        {
            float pad = Height * 0.42f;
            float trackW = Math.Max(1f, Width - pad * 2f);
            float ratio = Math.Max(0f, Math.Min(1f, (x - pad) / trackW));
            int next = _min + (int)Math.Round(ratio * (_max - _min));
            // 靠近 50% 刻度轻微磁吸，手感更好
            if (Math.Abs(next - _markerValue) <= 2) next = _markerValue;
            if (next != _value)
            {
                _value = next;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : _theme.CardBg);

            float pad = Height * 0.42f;
            float trackH = Math.Max(5f, Height * 0.24f);
            float trackY = (Height - trackH) / 2f;
            float trackW = Math.Max(1f, Width - pad * 2f);
            float ratio = (_max > _min) ? (float)(_value - _min) / (_max - _min) : 0f;
            float fillW = Math.Max(trackH, trackW * ratio);

            // 背景轨道
            using (GraphicsPath trackPath = UiDraw.RoundedRect(new RectangleF(pad, trackY, trackW, trackH), trackH / 2f))
            using (SolidBrush trackBrush = new SolidBrush(_theme.SliderTrack))
            {
                g.FillPath(trackBrush, trackPath);
            }

            // 激活填充
            Color activeColor = (_value <= 55) ? _theme.AccentTeal : _theme.AccentBlue;
            using (GraphicsPath fillPath = UiDraw.RoundedRect(new RectangleF(pad, trackY, fillW, trackH), trackH / 2f))
            using (SolidBrush fillBrush = new SolidBrush(activeColor))
            {
                g.FillPath(fillBrush, fillPath);
            }

            // 50% 开会亮度推荐刻度小圆点
            if (_markerValue >= _min && _markerValue <= _max)
            {
                float mRatio = (float)(_markerValue - _min) / (_max - _min);
                float mx = pad + trackW * mRatio;
                float dot = Math.Max(3f, trackH * 0.48f);
                using (SolidBrush dotBrush = new SolidBrush(Color.FromArgb(140, _theme.TextMuted)))
                {
                    g.FillEllipse(dotBrush, mx - dot / 2f, trackY + trackH + 2f, dot, dot);
                }
            }

            // 圆形拇指旋钮
            float thumbR = (_hover || _dragging) ? Height * 0.36f : Height * 0.32f;
            float cx = pad + trackW * ratio;
            float cy = Height / 2f;
            using (SolidBrush outer = new SolidBrush(Color.White))
            using (Pen border = new Pen(activeColor, 2.2f))
            {
                g.FillEllipse(outer, cx - thumbR, cy - thumbR, thumbR * 2f, thumbR * 2f);
                g.DrawEllipse(border, cx - thumbR, cy - thumbR, thumbR * 2f, thumbR * 2f);
            }
        }
    }

    // 现代圆角滑动开关 Toggle Switch
    internal sealed class ModernToggle : Control
    {
        private bool _checked;
        private bool _hover;
        private ThemePalette _theme;
        public event EventHandler CheckedChanged;

        public ModernToggle(ThemePalette theme)
        {
            _theme = theme;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        public void SetTheme(ThemePalette theme) { _theme = theme; Invalidate(); }

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked != value)
                {
                    _checked = value;
                    Invalidate();
                }
            }
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnClick(EventArgs e)
        {
            _checked = !_checked;
            Invalidate();
            if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : _theme.WindowBg);

            RectangleF rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            Color bg = _checked ? _theme.AccentBlue : (_hover ? _theme.ControlHover : _theme.SliderTrack);
            using (GraphicsPath path = UiDraw.RoundedRect(rect, rect.Height / 2f))
            using (SolidBrush b = new SolidBrush(bg))
            {
                g.FillPath(b, path);
            }

            float pad = 3f;
            float d = rect.Height - pad * 2f;
            float x = _checked ? (rect.Right - pad - d) : (rect.Left + pad);
            using (SolidBrush knob = new SolidBrush(Color.White))
            {
                g.FillEllipse(knob, x, rect.Top + pad, d, d);
            }
        }
    }

    // 现代模式选择卡片按钮
    internal sealed class ModePillButton : Control
    {
        private string _title;
        private string _subtitle;
        private bool _selected;
        private bool _hover;
        private Color _accent;
        private Color _accentSoft;
        private ThemePalette _theme;

        public ModePillButton(ThemePalette theme, string title, string subtitle, Color accent, Color accentSoft)
        {
            _theme = theme;
            _title = title;
            _subtitle = subtitle;
            _accent = accent;
            _accentSoft = accentSoft;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        public void SetTheme(ThemePalette theme, Color accent, Color accentSoft)
        {
            _theme = theme;
            _accent = accent;
            _accentSoft = accentSoft;
            Invalidate();
        }

        public string Subtitle { get { return _subtitle; } set { _subtitle = value; Invalidate(); } }

        public bool Selected
        {
            get { return _selected; }
            set { if (_selected != value) { _selected = value; Invalidate(); } }
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : _theme.WindowBg);

            RectangleF rect = new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f);
            Color bg = _selected ? _accentSoft : (_hover ? _theme.ControlHover : _theme.CardBg);
            Color border = _selected ? _accent : _theme.CardBorder;

            using (GraphicsPath path = UiDraw.RoundedRect(rect, 10f))
            using (SolidBrush b = new SolidBrush(bg))
            using (Pen pen = new Pen(border, _selected ? 1.6f : 1f))
            {
                g.FillPath(b, path);
                g.DrawPath(pen, path);
            }

            // 选中态顶部小状态点
            if (_selected)
            {
                float dot = 6f;
                using (SolidBrush db = new SolidBrush(_accent))
                {
                    g.FillEllipse(db, rect.Right - dot - 7f, rect.Top + 7f, dot, dot);
                }
            }

            using (Font fTitle = new Font("Microsoft YaHei UI", 9.5f, _selected ? FontStyle.Bold : FontStyle.Regular))
            using (Font fSub = new Font("Segoe UI", 8f, FontStyle.Regular))
            using (SolidBrush bTitle = new SolidBrush(_selected ? _accent : _theme.TextPrimary))
            using (SolidBrush bSub = new SolidBrush(_selected ? _accent : _theme.TextMuted))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.DrawString(_title, fTitle, bTitle, new RectangleF(4f, 6f, Width - 8f, Height * 0.50f), sf);
                g.DrawString(_subtitle, fSub, bSub, new RectangleF(4f, Height * 0.50f, Width - 8f, Height * 0.42f), sf);
            }
        }
    }

    // 简洁圆角小按钮
    internal sealed class ChipButton : Control
    {
        private bool _hover;
        private ThemePalette _theme;
        private bool _primary;

        public ChipButton(ThemePalette theme, string text, bool primary = false)
        {
            _theme = theme;
            _primary = primary;
            Text = text;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        public void SetTheme(ThemePalette theme) { _theme = theme; Invalidate(); }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : _theme.CardBg);

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color bg = _primary
                ? (_hover ? ControlPaint.Light(_theme.AccentBlue, 0.1f) : _theme.AccentBlue)
                : (_hover ? _theme.ControlHover : _theme.ControlBg);
            Color fg = _primary ? Color.White : _theme.TextPrimary;

            using (GraphicsPath path = UiDraw.RoundedRect(rect, 7f))
            using (SolidBrush b = new SolidBrush(bg))
            {
                g.FillPath(b, path);
            }

            using (Font f = new Font("Microsoft YaHei UI", 8.2f, _primary ? FontStyle.Bold : FontStyle.Regular))
            using (SolidBrush tb = new SolidBrush(fg))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.DrawString(Text, f, tb, rect, sf);
            }
        }
    }

    internal sealed class MainForm : Form
    {
        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;
        private const int CS_DROPSHADOW = 0x00020000;

        // 常量：工作日 07:30 ~ 18:00
        private const int WorkStartMinute = 7 * 60 + 30;
        private const int WorkEndMinute   = 18 * 60;
        private const int FullOnceHours   = 6;

        private readonly EventWaitHandle _showEvent;
        private readonly NotifyIcon _trayIcon;
        private readonly ContextMenuStrip _trayMenu;
        private readonly ToolStripMenuItem _trayHeaderItem;
        private readonly ToolStripMenuItem _trayAdaptiveItem;
        private readonly ToolStripMenuItem _trayFullItem;
        private readonly ToolStripMenuItem _trayProtectItem;

        private ThemePalette _theme;
        private readonly float _dpi;
        private bool _allowClose;
        private bool _startHidden;
        private bool _customExpanded;
        private bool _suppressUi;
        private bool? _lastOnAc;
        private DateTime _lastTickUtc = DateTime.UtcNow;
        private DateTime _lastDeactivate = DateTime.MinValue;

        private ChargeLimit _lastLimit;
        private bool _hasLimit;
        private BatteryPowerStatus _lastPower;
        private string _activeReason = "正在读取硬件状态...";
        private int _currentBrightness = 80;

        private Icon _currentTrayIcon;

        // 控件
        private Panel _statusCard;
        private Panel _meetingCard;
        private Panel _customCard;
        private Panel _footerBar;

        private ModePillButton _btnAdaptive;
        private ModePillButton _btnFullOnce;
        private ModePillButton _btnProtect70;

        private Label _lblBrightnessVal;
        private ModernSlider _brightnessSlider;
        private ChipButton _btnMeet50;
        private ChipButton _btnRestoreAc;
        private ModernToggle _toggleMeetingAuto;
        private Label _lblMeetingAuto;

        private NumericUpDown _numLower;
        private NumericUpDown _numUpper;
        private ChipButton _btnApplyCustom;

        private ModernToggle _toggleAutoStart;
        private Label _lblAutoStart;
        private LinkLabel _lnkCustom;
        private LinkLabel _lnkExit;

        private readonly System.Windows.Forms.Timer _tickTimer;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= CS_DROPSHADOW;
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW: 不在 Alt-Tab 占位置
                return cp;
            }
        }

        public MainForm(bool startHidden, EventWaitHandle showEvent)
        {
            _startHidden = startHidden;
            _showEvent = showEvent;
            _theme = ThemePalette.Create(SettingsStore.IsDarkTheme());

            using (Graphics screen = Graphics.FromHwnd(IntPtr.Zero))
            {
                _dpi = Math.Max(1f, screen.DpiX / 96f);
            }

            DoubleBuffered = true;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = _theme.WindowBg;
            Font = new Font("Microsoft YaHei UI", 9f);
            KeyPreview = true;
            ClientSize = SZ(356, 396);

            BuildUi();

            // 右键托盘快捷菜单
            _trayMenu = new ContextMenuStrip();
            _trayHeaderItem = new ToolStripMenuItem("HwCharge 电源伴侣");
            _trayHeaderItem.Enabled = false;
            _trayMenu.Items.Add(_trayHeaderItem);
            _trayMenu.Items.Add(new ToolStripSeparator());

            _trayAdaptiveItem = new ToolStripMenuItem("智能自适应 (80+ / 70%)", null, delegate { SwitchMode(ChargeControlMode.Adaptive); });
            _trayFullItem     = new ToolStripMenuItem("临时满充 100% (6小时)", null, delegate { SwitchMode(ChargeControlMode.FullOnce); });
            _trayProtectItem  = new ToolStripMenuItem("深度护电 70% (40-70%)", null, delegate { SwitchMode(ChargeControlMode.Protect70); });
            _trayMenu.Items.Add(_trayAdaptiveItem);
            _trayMenu.Items.Add(_trayFullItem);
            _trayMenu.Items.Add(_trayProtectItem);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(new ToolStripMenuItem("一键开会亮度 (50%)", null, delegate { ApplyManualBrightness(SettingsStore.GetMeetingBrightness()); }));
            _trayMenu.Items.Add(new ToolStripMenuItem("恢复工位亮度", null, delegate { ApplyManualBrightness(SettingsStore.GetSavedAcBrightness()); }));
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(new ToolStripMenuItem("打开控制面板", null, delegate { ShowFlyout(); }));
            _trayMenu.Items.Add(new ToolStripMenuItem("退出", null, delegate { ExitApp(); }));

            _trayIcon = new NotifyIcon();
            _trayIcon.ContextMenuStrip = _trayMenu;
            _trayIcon.Visible = true;
            _trayIcon.MouseClick += OnTrayClick;

            // 每 60 秒做一次轻量调度检查（不频繁写 WMI）
            _tickTimer = new System.Windows.Forms.Timer();
            _tickTimer.Interval = 60000;
            _tickTimer.Tick += delegate { RunAdaptiveCycle(false); };
            _tickTimer.Start();

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.UserPreferenceChanged += OnThemePreferenceChanged;

            Load += OnFormLoad;
            Deactivate += OnFormDeactivate;
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Hide(); };
            FormClosing += OnFormClosing;

            StartShowListenerThread();
        }

        private void BuildUi()
        {
            int pad = S(14);
            int cardW = S(328);

            // 1. 顶部实时状态自绘卡
            _statusCard = new DoubleBufferedPanel();
            _statusCard.Location = P(14, 14);
            _statusCard.Size = SZ(328, 108);
            _statusCard.BackColor = _theme.WindowBg;
            _statusCard.Paint += PaintStatusCard;
            _statusCard.MouseClick += OnStatusCardClick;
            Controls.Add(_statusCard);

            // 2. 三大模式大胶囊按钮
            int pillW = S(104);
            int pillH = S(58);
            int pillY = S(132);
            int gap   = S(8);

            _btnAdaptive = new ModePillButton(_theme, "智能自适应", "80+ / 70%", _theme.AccentBlue, _theme.AccentBlueSoft);
            _btnAdaptive.Location = new Point(pad, pillY);
            _btnAdaptive.Size = new Size(pillW, pillH);
            _btnAdaptive.Click += delegate { SwitchMode(ChargeControlMode.Adaptive); };
            Controls.Add(_btnAdaptive);

            _btnFullOnce = new ModePillButton(_theme, "临时满充", "100% · 6h", _theme.AccentAmber, _theme.AccentAmberSoft);
            _btnFullOnce.Location = new Point(pad + pillW + gap, pillY);
            _btnFullOnce.Size = new Size(pillW, pillH);
            _btnFullOnce.Click += delegate { SwitchMode(ChargeControlMode.FullOnce); };
            Controls.Add(_btnFullOnce);

            _btnProtect70 = new ModePillButton(_theme, "深度护电", "40–70%", _theme.AccentGreen, _theme.AccentGreenSoft);
            _btnProtect70.Location = new Point(pad + (pillW + gap) * 2, pillY);
            _btnProtect70.Size = new Size(pillW, pillH);
            _btnProtect70.Click += delegate { SwitchMode(ChargeControlMode.Protect70); };
            Controls.Add(_btnProtect70);

            // 3. 开会快捷控制卡（最靠近底部托盘起点，高频顺手！）
            _meetingCard = new DoubleBufferedPanel();
            _meetingCard.Location = P(14, 202);
            _meetingCard.Size = SZ(328, 134);
            _meetingCard.BackColor = _theme.WindowBg;
            _meetingCard.Paint += PaintCardBg;
            Controls.Add(_meetingCard);

            Label lblBrTitle = new Label();
            lblBrTitle.Text = "屏幕亮度";
            lblBrTitle.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            lblBrTitle.ForeColor = _theme.TextPrimary;
            lblBrTitle.BackColor = Color.Transparent;
            lblBrTitle.Location = P(14, 12);
            lblBrTitle.Size = SZ(72, 22);
            _meetingCard.Controls.Add(lblBrTitle);

            _lblBrightnessVal = new Label();
            _lblBrightnessVal.Text = "80%";
            _lblBrightnessVal.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            _lblBrightnessVal.ForeColor = _theme.AccentBlue;
            _lblBrightnessVal.BackColor = Color.Transparent;
            _lblBrightnessVal.Location = P(84, 12);
            _lblBrightnessVal.Size = SZ(48, 22);
            _meetingCard.Controls.Add(_lblBrightnessVal);

            _btnMeet50 = new ChipButton(_theme, "50% 开会");
            _btnMeet50.Location = P(180, 10);
            _btnMeet50.Size = SZ(68, 24);
            _btnMeet50.Click += delegate { ApplyManualBrightness(SettingsStore.GetMeetingBrightness()); };
            _meetingCard.Controls.Add(_btnMeet50);

            _btnRestoreAc = new ChipButton(_theme, "工位亮度");
            _btnRestoreAc.Location = P(252, 10);
            _btnRestoreAc.Size = SZ(64, 24);
            _btnRestoreAc.Click += delegate { ApplyManualBrightness(SettingsStore.GetSavedAcBrightness()); };
            _meetingCard.Controls.Add(_btnRestoreAc);

            _brightnessSlider = new ModernSlider(_theme);
            _brightnessSlider.Minimum = 10;
            _brightnessSlider.Maximum = 100;
            _brightnessSlider.MarkerValue = 50;
            _brightnessSlider.Value = 80;
            _brightnessSlider.Location = P(10, 42);
            _brightnessSlider.Size = SZ(308, 30);
            _brightnessSlider.ValueChanged += OnBrightnessSliderChanged;
            _meetingCard.Controls.Add(_brightnessSlider);

            // 拔电自动 50% + 节能开关行
            _toggleMeetingAuto = new ModernToggle(_theme);
            _toggleMeetingAuto.Location = P(14, 88);
            _toggleMeetingAuto.Size = SZ(38, 21);
            _toggleMeetingAuto.CheckedChanged += OnMeetingAutoToggled;
            _meetingCard.Controls.Add(_toggleMeetingAuto);

            _lblMeetingAuto = new Label();
            _lblMeetingAuto.Text = "拔电去开会自动 50% 亮度 + 节能";
            _lblMeetingAuto.Font = new Font("Microsoft YaHei UI", 8.8f);
            _lblMeetingAuto.ForeColor = _theme.TextPrimary;
            _lblMeetingAuto.BackColor = Color.Transparent;
            _lblMeetingAuto.Location = P(60, 86);
            _lblMeetingAuto.Size = SZ(256, 20);
            _lblMeetingAuto.Cursor = Cursors.Hand;
            _lblMeetingAuto.Click += delegate { _toggleMeetingAuto.Checked = !_toggleMeetingAuto.Checked; OnMeetingAutoToggled(null, EventArgs.Empty); };
            _meetingCard.Controls.Add(_lblMeetingAuto);

            Label lblMeetHint = new Label();
            lblMeetHint.Text = "回工位插电自动恢复原亮度 · 中途手调不覆盖";
            lblMeetHint.Font = new Font("Microsoft YaHei UI", 7.8f);
            lblMeetHint.ForeColor = _theme.TextMuted;
            lblMeetHint.BackColor = Color.Transparent;
            lblMeetHint.Location = P(60, 106);
            lblMeetHint.Size = SZ(256, 18);
            _meetingCard.Controls.Add(lblMeetHint);

            // 4. 可折叠自定义上限卡（默认隐藏，保持简洁）
            _customCard = new DoubleBufferedPanel();
            _customCard.Location = P(14, 346);
            _customCard.Size = SZ(328, 52);
            _customCard.BackColor = _theme.WindowBg;
            _customCard.Visible = false;
            _customCard.Paint += PaintCardBg;
            Controls.Add(_customCard);

            Label lblC1 = new Label { Text = "自定义范围", ForeColor = _theme.TextSecondary, BackColor = Color.Transparent, Location = P(12, 16), Size = SZ(70, 20), Font = new Font("Microsoft YaHei UI", 8.5f) };
            _customCard.Controls.Add(lblC1);

            _numLower = new NumericUpDown { Minimum = 40, Maximum = 95, Value = 60, Location = P(86, 13), Size = SZ(54, 24) };
            _customCard.Controls.Add(_numLower);

            Label lblDash = new Label { Text = "~", ForeColor = _theme.TextMuted, BackColor = Color.Transparent, Location = P(144, 15), Size = SZ(16, 20), TextAlign = ContentAlignment.MiddleCenter };
            _customCard.Controls.Add(lblDash);

            _numUpper = new NumericUpDown { Minimum = 45, Maximum = 100, Value = 80, Location = P(162, 13), Size = SZ(54, 24) };
            _customCard.Controls.Add(_numUpper);

            _btnApplyCustom = new ChipButton(_theme, "应用", true);
            _btnApplyCustom.Location = P(248, 12);
            _btnApplyCustom.Size = SZ(66, 26);
            _btnApplyCustom.Click += OnApplyCustomClicked;
            _customCard.Controls.Add(_btnApplyCustom);

            // 5. 底部极简控制栏
            _footerBar = new Panel();
            _footerBar.Location = P(14, 348);
            _footerBar.Size = SZ(328, 36);
            _footerBar.BackColor = _theme.WindowBg;
            Controls.Add(_footerBar);

            _toggleAutoStart = new ModernToggle(_theme);
            _toggleAutoStart.Location = P(2, 8);
            _toggleAutoStart.Size = SZ(36, 19);
            _toggleAutoStart.CheckedChanged += OnAutoStartToggled;
            _footerBar.Controls.Add(_toggleAutoStart);

            _lblAutoStart = new Label();
            _lblAutoStart.Text = "开机静默自启";
            _lblAutoStart.Font = new Font("Microsoft YaHei UI", 8.5f);
            _lblAutoStart.ForeColor = _theme.TextSecondary;
            _lblAutoStart.Location = P(44, 8);
            _lblAutoStart.Size = SZ(96, 20);
            _lblAutoStart.Cursor = Cursors.Hand;
            _lblAutoStart.Click += delegate { _toggleAutoStart.Checked = !_toggleAutoStart.Checked; OnAutoStartToggled(null, EventArgs.Empty); };
            _footerBar.Controls.Add(_lblAutoStart);

            _lnkCustom = new LinkLabel();
            _lnkCustom.Text = "自定义 ▾";
            _lnkCustom.Font = new Font("Microsoft YaHei UI", 8.5f);
            _lnkCustom.LinkBehavior = LinkBehavior.HoverUnderline;
            _lnkCustom.LinkColor = _theme.TextSecondary;
            _lnkCustom.ActiveLinkColor = _theme.AccentBlue;
            _lnkCustom.Location = P(214, 8);
            _lnkCustom.Size = SZ(64, 20);
            _lnkCustom.TextAlign = ContentAlignment.MiddleRight;
            _lnkCustom.LinkClicked += delegate { ToggleCustomPanel(); };
            _footerBar.Controls.Add(_lnkCustom);

            _lnkExit = new LinkLabel();
            _lnkExit.Text = "退出";
            _lnkExit.Font = new Font("Microsoft YaHei UI", 8.5f);
            _lnkExit.LinkBehavior = LinkBehavior.HoverUnderline;
            _lnkExit.LinkColor = _theme.TextMuted;
            _lnkExit.ActiveLinkColor = Color.FromArgb(220, 38, 38);
            _lnkExit.Location = P(284, 8);
            _lnkExit.Size = SZ(42, 20);
            _lnkExit.TextAlign = ContentAlignment.MiddleRight;
            _lnkExit.LinkClicked += delegate { ExitApp(); };
            _footerBar.Controls.Add(_lnkExit);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int pref = DWMWCP_ROUND;
                DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
            }
            catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen border = new Pen(_theme.WindowBorder, 1f))
            {
                e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            }
        }

        private void PaintCardBg(object sender, PaintEventArgs e)
        {
            Control c = (Control)sender;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(_theme.WindowBg);
            RectangleF r = new RectangleF(0.5f, 0.5f, c.Width - 1.5f, c.Height - 1.5f);
            using (GraphicsPath path = UiDraw.RoundedRect(r, 12f))
            using (SolidBrush b = new SolidBrush(_theme.CardBg))
            using (Pen p = new Pen(_theme.CardBorder, 1f))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
        }

        private void PaintStatusCard(object sender, PaintEventArgs e)
        {
            PaintCardBg(sender, e);
            Control c = (Control)sender;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            int pct = (_lastPower.Available && _lastPower.Percent >= 0) ? _lastPower.Percent : 0;
            bool onAc = _lastPower.OnAc;

            // 大号电量数字
            using (Font fBig = new Font("Segoe UI", 24f, FontStyle.Bold))
            using (SolidBrush bPri = new SolidBrush(_theme.TextPrimary))
            {
                g.DrawString(pct + "%", fBig, bPri, S(14), S(10));
            }

            // 状态胶囊
            string stateText;
            Color badgeBg;
            Color badgeFg;
            if (!onAc)
            {
                stateText = "开会省电中";
                badgeBg = _theme.AccentTealSoft;
                badgeFg = _theme.AccentTeal;
            }
            else if (_lastPower.IsCharging)
            {
                stateText = "充电中";
                badgeBg = _theme.AccentBlueSoft;
                badgeFg = _theme.AccentBlue;
            }
            else
            {
                stateText = "插电直供 · 已停充";
                badgeBg = _theme.AccentGreenSoft;
                badgeFg = _theme.AccentGreen;
            }

            using (Font fBadge = new Font("Microsoft YaHei UI", 8.2f, FontStyle.Bold))
            {
                SizeF sz = g.MeasureString(stateText, fBadge);
                RectangleF br = new RectangleF(S(102), S(20), sz.Width + S(14), S(22));
                using (GraphicsPath bp = UiDraw.RoundedRect(br, S(11)))
                using (SolidBrush bb = new SolidBrush(badgeBg))
                using (SolidBrush bf = new SolidBrush(badgeFg))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.FillPath(bb, bp);
                    g.DrawString(stateText, fBadge, bf, br, sf);
                }
            }

            // 右上角极简 ↻ 和 ✕ 按钮
            using (Font fIcon = new Font("Segoe UI Symbol", 9.5f))
            using (SolidBrush bm = new SolidBrush(_theme.TextMuted))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.DrawString("↻", fIcon, bm, new RectangleF(c.Width - S(52), S(10), S(22), S(22)), sf);
                g.DrawString("✕", fIcon, bm, new RectangleF(c.Width - S(28), S(10), S(22), S(22)), sf);
            }

            // EC 实际硬件阈值标签
            string ecText = _hasLimit ? string.Format("EC 限充: {0}%–{1}%", _lastLimit.Lower, _lastLimit.Upper) : "EC 未读取";
            using (Font fEc = new Font("Segoe UI", 8.5f, FontStyle.Bold))
            using (SolidBrush bSec = new SolidBrush(_theme.TextSecondary))
            {
                g.DrawString(ecText, fEc, bSec, S(16), S(54));
            }

            // 精致电量条 + EC 上限刻度线
            float barX = S(16);
            float barY = S(75);
            float barW = c.Width - S(32);
            float barH = S(6);
            using (GraphicsPath tp = UiDraw.RoundedRect(new RectangleF(barX, barY, barW, barH), barH / 2f))
            using (SolidBrush tb = new SolidBrush(_theme.SliderTrack))
            {
                g.FillPath(tb, tp);
            }

            float fillW = Math.Max(barH, barW * Math.Max(0, Math.Min(100, pct)) / 100f);
            Color barColor = !onAc ? _theme.AccentTeal : (_hasLimit && _lastLimit.Upper <= 75 ? _theme.AccentGreen : (_hasLimit && _lastLimit.Upper >= 95 ? _theme.AccentAmber : _theme.AccentBlue));
            using (GraphicsPath fp = UiDraw.RoundedRect(new RectangleF(barX, barY, fillW, barH), barH / 2f))
            using (SolidBrush fb = new SolidBrush(barColor))
            {
                g.FillPath(fb, fp);
            }

            if (_hasLimit && _lastLimit.Upper < 100)
            {
                float capX = barX + barW * _lastLimit.Upper / 100f;
                using (Pen capPen = new Pen(_theme.TextPrimary, 2f))
                {
                    g.DrawLine(capPen, capX, barY - 2f, capX, barY + barH + 2f);
                }
            }

            // 底部实时说明文案
            using (Font fNote = new Font("Microsoft YaHei UI", 7.8f))
            using (SolidBrush bMut = new SolidBrush(_theme.TextMuted))
            {
                g.DrawString(_activeReason, fNote, bMut, new RectangleF(S(16), S(86), c.Width - S(32), S(18)));
            }
        }

        private void OnStatusCardClick(object sender, MouseEventArgs e)
        {
            // 点击右上角刷新或收起
            if (e.Y <= S(34))
            {
                if (e.X >= _statusCard.Width - S(30))
                {
                    Hide();
                }
                else if (e.X >= _statusCard.Width - S(56))
                {
                    RunAdaptiveCycle(true);
                }
            }
        }

        private void OnFormLoad(object sender, EventArgs e)
        {
            _suppressUi = true;
            try
            {
                _toggleMeetingAuto.Checked = SettingsStore.GetMeetingAutoEnabled();
                byte cl, cu;
                SettingsStore.GetCustomRange(out cl, out cu);
                _numLower.Value = cl;
                _numUpper.Value = cu;
                try { _toggleAutoStart.Checked = TaskSchedulerHelper.IsAutoStartEnabled(); }
                catch { _toggleAutoStart.Checked = false; }
            }
            finally
            {
                _suppressUi = false;
            }

            // 初始化当前电源与亮度基线
            _lastPower = WmiBatteryClient.GetBatteryPowerStatus();
            _lastOnAc = _lastPower.OnAc;
            int br = WmiBatteryClient.GetBrightness();
            if (br >= 10)
            {
                _currentBrightness = br;
                _brightnessSlider.Value = br;
                _lblBrightnessVal.Text = br + "%";
                if (_lastPower.OnAc && br >= 50)
                {
                    SettingsStore.SetSavedAcBrightness(br);
                }
            }

            if (SettingsStore.GetMeetingAutoEnabled())
            {
                PowerPolicyHelper.ConfigureMeetingPowerPolicy(true);
            }

            RunAdaptiveCycle(true);

            if (_startHidden)
            {
                BeginInvoke((Action)Hide);
            }
            else
            {
                PositionNearTray();
            }
        }

        private void PositionNearTray()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int margin = S(12);
            Location = new Point(wa.Right - Width - margin, wa.Bottom - Height - margin);
        }

        private void ShowFlyout()
        {
            _startHidden = false;
            int br = WmiBatteryClient.GetBrightness();
            if (br >= 10)
            {
                _currentBrightness = br;
                _brightnessSlider.Value = br;
                _lblBrightnessVal.Text = br + "%";
            }
            RunAdaptiveCycle(false);
            PositionNearTray();
            Show();
            Activate();
        }

        private void OnFormDeactivate(object sender, EventArgs e)
        {
            _lastDeactivate = DateTime.UtcNow;
            Hide();
        }

        private void OnTrayClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                // 如果刚刚因为点托盘导致失焦隐藏，避免闪烁立即再弹
                if (Visible)
                {
                    Hide();
                }
                else if ((DateTime.UtcNow - _lastDeactivate).TotalMilliseconds > 220)
                {
                    ShowFlyout();
                }
            }
        }

        private void ToggleCustomPanel()
        {
            _customExpanded = !_customExpanded;
            _customCard.Visible = _customExpanded;
            _lnkCustom.Text = _customExpanded ? "收起 ▴" : "自定义 ▾";
            _footerBar.Location = _customExpanded ? P(14, 408) : P(14, 348);
            ClientSize = _customExpanded ? SZ(356, 456) : SZ(356, 396);
            PositionNearTray();
            Invalidate();
        }

        private void SwitchMode(ChargeControlMode mode)
        {
            SettingsStore.SetMode(mode);
            if (mode == ChargeControlMode.FullOnce)
            {
                SettingsStore.SetFullUntilUtc(DateTime.UtcNow.AddHours(FullOnceHours));
                SettingsStore.SetFullReachedHigh(false);
            }
            else
            {
                SettingsStore.SetFullUntilUtc(null);
                SettingsStore.SetFullReachedHigh(false);
            }
            RunAdaptiveCycle(true);
        }

        private void OnApplyCustomClicked(object sender, EventArgs e)
        {
            int l = (int)_numLower.Value;
            int u = (int)_numUpper.Value;
            if (l >= u)
            {
                _activeReason = "下限必须小于上限";
                _statusCard.Invalidate();
                return;
            }
            SettingsStore.SaveCustomRange((byte)l, (byte)u);
            SettingsStore.SetMode(ChargeControlMode.Custom);
            SettingsStore.SetFullUntilUtc(null);
            RunAdaptiveCycle(true);
        }

        private void OnBrightnessSliderChanged(object sender, EventArgs e)
        {
            ApplyManualBrightness(_brightnessSlider.Value);
        }

        private void ApplyManualBrightness(int level)
        {
            int v = Math.Max(10, Math.Min(100, level));
            _currentBrightness = v;
            _brightnessSlider.Value = v;
            _lblBrightnessVal.Text = v + "%";
            WmiBatteryClient.SetBrightness(v);
            if (_lastPower.OnAc && v >= 50)
            {
                SettingsStore.SetSavedAcBrightness(v);
            }
            UpdateTrayVisuals(false);
        }

        private void OnMeetingAutoToggled(object sender, EventArgs e)
        {
            if (_suppressUi) return;
            bool enabled = _toggleMeetingAuto.Checked;
            SettingsStore.SetMeetingAutoEnabled(enabled);
            PowerPolicyHelper.ConfigureMeetingPowerPolicy(enabled);
        }

        private void OnAutoStartToggled(object sender, EventArgs e)
        {
            if (_suppressUi) return;
            try
            {
                TaskSchedulerHelper.SetAutoStart(_toggleAutoStart.Checked, Application.ExecutablePath);
            }
            catch (Exception ex)
            {
                _suppressUi = true;
                _toggleAutoStart.Checked = !_toggleAutoStart.Checked;
                _suppressUi = false;
                _activeReason = "自启设置失败：" + ex.Message;
                _statusCard.Invalidate();
            }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (IsDisposed) return;
            if (e.Mode == PowerModes.StatusChange)
            {
                BeginInvoke((Action)HandlePowerStatusChange);
            }
            else if (e.Mode == PowerModes.Resume)
            {
                // 休眠/睡眠唤醒稍等 1.5 秒待 EC 就绪后补写
                System.Windows.Forms.Timer delay = new System.Windows.Forms.Timer();
                delay.Interval = 1500;
                delay.Tick += delegate
                {
                    delay.Stop();
                    delay.Dispose();
                    if (!IsDisposed) RunAdaptiveCycle(true);
                };
                delay.Start();
            }
        }

        private void HandlePowerStatusChange()
        {
            BatteryPowerStatus cur = WmiBatteryClient.GetBatteryPowerStatus();
            bool prevOnAc = _lastOnAc.HasValue ? _lastOnAc.Value : cur.OnAc;
            _lastPower = cur;

            if (prevOnAc != cur.OnAc)
            {
                _lastOnAc = cur.OnAc;

                if (SettingsStore.GetMeetingAutoEnabled())
                {
                    if (!cur.OnAc)
                    {
                        // AC -> Battery：拔电去开会，记住当前工位亮度并切 50%
                        int nowBr = WmiBatteryClient.GetBrightness();
                        int meetBr = SettingsStore.GetMeetingBrightness();
                        if (nowBr > meetBr)
                        {
                            SettingsStore.SetSavedAcBrightness(nowBr);
                        }
                        if (WmiBatteryClient.SetBrightness(meetBr))
                        {
                            _currentBrightness = meetBr;
                            _brightnessSlider.Value = meetBr;
                            _lblBrightnessVal.Text = meetBr + "%";
                        }
                    }
                    else
                    {
                        // Battery -> AC：回工位插电，恢复工位亮度
                        int restoreBr = SettingsStore.GetSavedAcBrightness();
                        if (WmiBatteryClient.SetBrightness(restoreBr))
                        {
                            _currentBrightness = restoreBr;
                            _brightnessSlider.Value = restoreBr;
                            _lblBrightnessVal.Text = restoreBr + "%";
                        }

                        // 若临时满充已充到高位且刚刚离电外出归来，自动恢复智能模式
                        if (SettingsStore.GetMode() == ChargeControlMode.FullOnce && SettingsStore.GetFullReachedHigh())
                        {
                            SettingsStore.SetMode(ChargeControlMode.Adaptive);
                            SettingsStore.SetFullUntilUtc(null);
                            SettingsStore.SetFullReachedHigh(false);
                        }
                    }
                }
            }

            RunAdaptiveCycle(false);
        }

        private static bool IsWorkHours(DateTime localNow)
        {
            if (localNow.DayOfWeek == DayOfWeek.Saturday || localNow.DayOfWeek == DayOfWeek.Sunday)
            {
                return false;
            }
            int mins = localNow.Hour * 60 + localNow.Minute;
            return mins >= WorkStartMinute && mins < WorkEndMinute;
        }

        private void RunAdaptiveCycle(bool forceWriteCheck)
        {
            DateTime nowLocal = DateTime.Now;
            DateTime nowUtc = DateTime.UtcNow;
            _lastPower = WmiBatteryClient.GetBatteryPowerStatus();

            // 累计非工作时段离电分钟数（供周末/晚间自适应）
            double deltaMins = (nowUtc - _lastTickUtc).TotalMinutes;
            _lastTickUtc = nowUtc;
            bool workNow = IsWorkHours(nowLocal);
            if (!_lastPower.OnAc && !workNow && deltaMins >= 0.5 && deltaMins <= 10)
            {
                SettingsStore.AddOffHoursDcMinutes((int)Math.Round(deltaMins));
            }

            ChargeControlMode mode = SettingsStore.GetMode();

            // 检查临时满充 6 小时倒计时
            if (mode == ChargeControlMode.FullOnce)
            {
                if (_lastPower.Percent >= 97)
                {
                    SettingsStore.SetFullReachedHigh(true);
                }

                DateTime? until = SettingsStore.GetFullUntilUtc();
                if (!until.HasValue || nowUtc >= until.Value)
                {
                    mode = ChargeControlMode.Adaptive;
                    SettingsStore.SetMode(mode);
                    SettingsStore.SetFullUntilUtc(null);
                    SettingsStore.SetFullReachedHigh(false);
                }
            }

            // 计算目标上下限
            byte targetLower;
            byte targetUpper;
            if (mode == ChargeControlMode.FullOnce)
            {
                targetLower = 95;
                targetUpper = 100;
                DateTime? until = SettingsStore.GetFullUntilUtc();
                TimeSpan rem = until.HasValue ? (until.Value - nowUtc) : TimeSpan.Zero;
                string remStr = string.Format("{0}h {1:D2}m", (int)rem.TotalHours, Math.Max(0, rem.Minutes));
                _activeReason = "临时满充 100% · 剩余 " + remStr + " 自动回归护电";
                _btnFullOnce.Subtitle = "余 " + remStr;
            }
            else if (mode == ChargeControlMode.Protect70)
            {
                targetLower = 40;
                targetUpper = 70;
                _activeReason = "手动深度护电 · 长期插电推荐档位";
                _btnFullOnce.Subtitle = "100% · 6h";
            }
            else if (mode == ChargeControlMode.Custom)
            {
                SettingsStore.GetCustomRange(out targetLower, out targetUpper);
                _activeReason = string.Format("自定义限充模式 · {0}%–{1}%", targetLower, targetUpper);
                _btnFullOnce.Subtitle = "100% · 6h";
            }
            else
            {
                _btnFullOnce.Subtitle = "100% · 6h";
                if (workNow)
                {
                    targetLower = 78;
                    targetUpper = 85;
                    _activeReason = "工作日 07:30–18:00 开会待命 · 18:00 自动切 70%";
                }
                else
                {
                    int offMins = SettingsStore.GetOffHoursDcMinutes();
                    if (offMins >= 30)
                    {
                        targetLower = 60;
                        targetUpper = 80;
                        _activeReason = "非工作时段移动办公自适应 · 自动放宽至 80%";
                    }
                    else
                    {
                        targetLower = 40;
                        targetUpper = 70;
                        _activeReason = "非工作时段深度护电 · 下个工作日 07:30 补至 85%";
                    }
                }
            }

            // 读取当前 EC，仅当不一致时才写入
            bool hasErr = false;
            try
            {
                ChargeLimit cur = WmiBatteryClient.GetLimit();
                if (cur.Lower != targetLower || cur.Upper != targetUpper || forceWriteCheck)
                {
                    if (cur.Lower != targetLower || cur.Upper != targetUpper)
                    {
                        cur = WmiBatteryClient.SetLimit(targetLower, targetUpper);
                    }
                }
                _lastLimit = cur;
                _hasLimit = true;
                SettingsStore.SaveLastLimit(cur.Lower, cur.Upper);
            }
            catch (Exception ex)
            {
                hasErr = true;
                _hasLimit = false;
                _activeReason = WmiBatteryClient.FormatFriendlyError(ex);
            }

            // 同步三模式高亮与右键菜单
            _btnAdaptive.Selected  = (mode == ChargeControlMode.Adaptive);
            _btnFullOnce.Selected  = (mode == ChargeControlMode.FullOnce);
            _btnProtect70.Selected = (mode == ChargeControlMode.Protect70);

            _trayAdaptiveItem.Checked = (mode == ChargeControlMode.Adaptive);
            _trayFullItem.Checked     = (mode == ChargeControlMode.FullOnce);
            _trayProtectItem.Checked  = (mode == ChargeControlMode.Protect70);

            UpdateTrayVisuals(hasErr);
            _statusCard.Invalidate();
        }

        private void UpdateTrayVisuals(bool hasError)
        {
            int upper = _hasLimit ? (int)_lastLimit.Upper : -1;
            ChargeControlMode mode = SettingsStore.GetMode();

            Icon next = TrayIconRenderer.CreateBadgeIcon(upper, hasError, !_lastPower.OnAc, _lastPower.Percent, mode);
            Icon prev = _currentTrayIcon;
            _currentTrayIcon = next;
            _trayIcon.Icon = next;
            if (prev != null) prev.Dispose();

            string src = _lastPower.OnAc ? (_lastPower.IsCharging ? "充电中" : "已停充") : "开会省电";
            string lim = _hasLimit ? string.Format("{0}-{1}%", _lastLimit.Lower, _lastLimit.Upper) : "错误";
            string tip = string.Format("电量 {0}% ({1}) | 限充 {2} | 亮度 {3}%", _lastPower.Percent, src, lim, _currentBrightness);
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            _trayIcon.Text = tip;
            _trayHeaderItem.Text = string.Format("电量 {0}% · 限充 {1}", _lastPower.Percent, lim);
        }

        private void OnThemePreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.General || IsDisposed) return;
            bool dark = SettingsStore.IsDarkTheme();
            if (dark == _theme.IsDark) return;
            BeginInvoke((Action)delegate
            {
                _theme = ThemePalette.Create(dark);
                BackColor = _theme.WindowBg;
                _statusCard.BackColor = _theme.WindowBg;
                _meetingCard.BackColor = _theme.WindowBg;
                _customCard.BackColor = _theme.WindowBg;
                _footerBar.BackColor = _theme.WindowBg;
                _btnAdaptive.SetTheme(_theme, _theme.AccentBlue, _theme.AccentBlueSoft);
                _btnFullOnce.SetTheme(_theme, _theme.AccentAmber, _theme.AccentAmberSoft);
                _btnProtect70.SetTheme(_theme, _theme.AccentGreen, _theme.AccentGreenSoft);
                _brightnessSlider.SetTheme(_theme);
                _toggleMeetingAuto.SetTheme(_theme);
                _toggleAutoStart.SetTheme(_theme);
                _btnMeet50.SetTheme(_theme);
                _btnRestoreAc.SetTheme(_theme);
                _btnApplyCustom.SetTheme(_theme);
                _lblMeetingAuto.ForeColor = _theme.TextPrimary;
                _lblAutoStart.ForeColor = _theme.TextSecondary;
                _lnkCustom.LinkColor = _theme.TextSecondary;
                _lnkExit.LinkColor = _theme.TextMuted;
                Invalidate(true);
            });
        }

        private void StartShowListenerThread()
        {
            if (_showEvent == null) return;
            Thread t = new Thread((ThreadStart)delegate
            {
                while (true)
                {
                    try
                    {
                        _showEvent.WaitOne();
                        if (IsDisposed) break;
                        BeginInvoke((Action)ShowFlyout);
                    }
                    catch { break; }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void ExitApp()
        {
            _allowClose = true;
            Close();
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.UserPreferenceChanged -= OnThemePreferenceChanged;
            _tickTimer.Stop();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            if (_currentTrayIcon != null) _currentTrayIcon.Dispose();
        }

        private int S(int px) { return (int)Math.Round(px * _dpi); }
        private Point P(int x, int y) { return new Point(S(x), S(y)); }
        private Size SZ(int w, int h) { return new Size(S(w), S(h)); }
    }

    internal sealed class DoubleBufferedPanel : Panel
    {
        public DoubleBufferedPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }
    }
}
