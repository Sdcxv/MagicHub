using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HwCharge
{
    internal static class TrayIconRenderer
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        private const int SM_CXSMICON = 49;

        public static int GetTaskbarIconSize()
        {
            try
            {
                uint dpi = GetDpiForSystem();
                if (dpi >= 96)
                {
                    int px = GetSystemMetricsForDpi(SM_CXSMICON, dpi);
                    if (px >= 16 && px <= 64) return px;
                }
            }
            catch { }
            return Math.Max(16, Math.Min(64, SystemInformation.SmallIconSize.Width));
        }

        /// <summary>
        /// Win11 原生风格托盘圆环仪表图标：
        /// - 270° 开口圆环（视觉分量与旁边的输入法、Wi-Fi、电池图标协调）
        /// - 圆环颜色随当前性能档位（省电青绿 / 平衡强调蓝 / 高能猩红），高负载或异常自动警示
        /// - 中央居中粗体 CPU 占用数字（高 DPI 超采样抗锯齿，杜绝低分辨率模糊与孤立细线）
        /// - 保持亮屏开启时在底部开口处亮起一颗微型圆点
        /// </summary>
        /// <summary>
        /// 直接生成 Win32 HICON（调用方负责最终 DestroyIcon），避免 Icon.Clone() 重复分配。
        /// </summary>
        public static IntPtr CreateCpuBadgeHIcon(int cpuPercent, bool hasError, bool keepAwake, PerfTier perfTier = PerfTier.BalancedOffice)
        {
            int targetPx = GetTaskbarIconSize();
            // 始终用高分辨率（至少 32px）绘制，由系统平滑缩放至实际托盘尺寸，保证弧线与数字锐利
            int renderPx = Math.Max(32, targetPx * 2);
            if (renderPx > 64) renderPx = 64;
            bool darkTaskbar = SettingsStore.IsTaskbarDark();
            using (Bitmap bmp = RenderCpuBadgeBitmap(cpuPercent, darkTaskbar, hasError, keepAwake, renderPx, perfTier))
            {
                return bmp.GetHicon();
            }
        }

        public static Icon CreateCpuBadgeIcon(int cpuPercent, bool hasError, bool keepAwake, PerfTier perfTier = PerfTier.BalancedOffice)
        {
            IntPtr hIcon = CreateCpuBadgeHIcon(cpuPercent, hasError, keepAwake, perfTier);
            try
            {
                using (Icon temp = Icon.FromHandle(hIcon))
                {
                    return (Icon)temp.Clone();
                }
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }

        public static Bitmap RenderCpuBadgeBitmap(int cpuPercent, bool darkTaskbar, bool hasError, bool keepAwake, int size, PerfTier perfTier = PerfTier.BalancedOffice)
        {
            int pct = Math.Max(0, Math.Min(100, cpuPercent));
            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                // 基础色与 Win11 系统图标统一（提高底环对比度，低负载时仍保持完整圆环轮廓与视觉分量）
                Color textColor  = darkTaskbar ? Color.FromArgb(250, 251, 253) : Color.FromArgb(20, 23, 30);
                Color trackColor = darkTaskbar ? Color.FromArgb(128, 255, 255, 255) : Color.FromArgb(108, 24, 27, 34);

                byte ar, ag, ab;
                SettingsStore.GetFluentAccentRgb(darkTaskbar, out ar, out ag, out ab);
                Color ringColor;
                if (hasError)
                {
                    ringColor = Color.FromArgb(235, 78, 78);
                }
                else if (pct >= 88)
                {
                    ringColor = darkTaskbar ? Color.FromArgb(239, 68, 91) : Color.FromArgb(220, 38, 38);
                }
                else if (pct >= 70)
                {
                    ringColor = darkTaskbar ? Color.FromArgb(238, 162, 42) : Color.FromArgb(217, 119, 6);
                }
                else if (perfTier == PerfTier.QuietMeeting)
                {
                    ringColor = darkTaskbar ? Color.FromArgb(46, 206, 176) : Color.FromArgb(13, 148, 136);
                }
                else if (perfTier == PerfTier.FullBoost)
                {
                    ringColor = darkTaskbar ? Color.FromArgb(235, 68, 96) : Color.FromArgb(220, 38, 38);
                }
                else
                {
                    ringColor = Color.FromArgb(ar, ag, ab);
                }

                // 270° 开口圆环几何：贴边撑满图标画布，大小与系统托盘图标（中 / Wi-Fi / 音量）视觉对齐
                float stroke = Math.Max(2.0f, size * 0.125f);
                float pad = stroke * 0.52f + size * 0.005f;
                float diam = size - pad * 2f;
                RectangleF arcRect = new RectangleF(pad, pad, diam, diam);
                const float startAngle = 135f;
                const float maxSweep = 270f;

                using (Pen trackPen = new Pen(trackColor, stroke))
                {
                    trackPen.StartCap = LineCap.Round;
                    trackPen.EndCap = LineCap.Round;
                    g.DrawArc(trackPen, arcRect, startAngle, maxSweep);
                }

                if (pct > 0)
                {
                    float sweep = Math.Max(10f, maxSweep * (pct / 100f));
                    using (Pen activePen = new Pen(ringColor, stroke))
                    {
                        activePen.StartCap = LineCap.Round;
                        activePen.EndCap = LineCap.Round;
                        g.DrawArc(activePen, arcRect, startAngle, sweep);
                    }
                }

                // 保持亮屏指示点：落在底部圆环开口正中，不破坏外轮廓
                if (keepAwake)
                {
                    float dotSz = Math.Max(2.4f, stroke * 1.12f);
                    float dotX = (size - dotSz) / 2f;
                    float dotY = size - pad - dotSz * 0.62f;
                    using (SolidBrush db = new SolidBrush(Color.FromArgb(ar, ag, ab)))
                    {
                        g.FillEllipse(db, dotX, dotY, dotSz, dotSz);
                    }
                }

                // 中央粗体数字（放大至与系统托盘字形高度接近，清晰易读）
                string txt = pct.ToString();
                float fontRatio = (txt.Length == 1) ? 0.57f : ((txt.Length == 2) ? 0.48f : 0.36f);
                float fontPx = Math.Max(8.5f, size * fontRatio);

                using (Font font = new Font("Segoe UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel))
                using (SolidBrush sb = new SolidBrush(textColor))
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    float optOffsetY = -size * 0.01f;
                    RectangleF textRect = new RectangleF(0f, optOffsetY, size, size);
                    g.DrawString(txt, font, sb, textRect, sf);
                }
            }
            return bmp;
        }
    }

    /// <summary>
    /// 零闪烁 Win32 原生托盘图标宿主（直调 Shell_NotifyIconW）：
    /// 1. 仅提示文案变化时只发 NIF_TIP（绝不附带 NIF_ICON，根治 Win11 任务栏图标每 2 秒重绘闪烁）；
    /// 2. 图标与文案同时变化时合并为单次原子 NIM_MODIFY（杜绝 WinForms NotifyIcon 连续两次 NIM_MODIFY）；
    /// 3. 延迟一拍 DestroyIcon（保留上一帧 HICON 至下一次图标替换），避免 Win11 XAML 任务栏异步取图竞态；
    /// 4. 监听 WM_TASKBARCREATED，Explorer 重启后自动恢复托盘图标；支持 127 字符提示文案。
    /// </summary>
    internal sealed class NativeTrayIcon : IDisposable
    {
        private const int WM_APP = 0x8000;
        private const int WM_TRAYICON = WM_APP + 1;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONUP = 0x0205;

        private const int NIM_ADD    = 0x00000000;
        private const int NIM_MODIFY = 0x00000001;
        private const int NIM_DELETE = 0x00000002;

        private const int NIF_MESSAGE = 0x00000001;
        private const int NIF_ICON    = 0x00000002;
        private const int NIF_TIP     = 0x00000004;
        private const int NIF_INFO    = 0x00000010;

        private const int NIIF_INFO    = 0x00000001;
        private const int NIIF_WARNING = 0x00000002;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATAW
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uID;
            public int uFlags;
            public int uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;
            public int dwState;
            public int dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;
            public int uTimeoutOrVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;
            public int dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Shell_NotifyIconW(int dwMessage, ref NOTIFYICONDATAW lpData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessageW(string lpString);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private sealed class TraySinkWindow : NativeWindow
        {
            private readonly NativeTrayIcon _owner;
            public TraySinkWindow(NativeTrayIcon owner)
            {
                _owner = owner;
                CreateHandle(new CreateParams { Caption = "MagicHub_TraySink" });
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_TRAYICON)
                {
                    int mouseMsg = (int)(m.LParam.ToInt64() & 0xFFFF);
                    if (mouseMsg == WM_LBUTTONUP) _owner.RaiseLeftClick();
                    else if (mouseMsg == WM_RBUTTONUP) _owner.RaiseRightClick();
                    return;
                }
                if (_owner._wmTaskbarCreated != 0 && (uint)m.Msg == _owner._wmTaskbarCreated)
                {
                    _owner.ReaddAfterExplorerRestart();
                    return;
                }
                base.WndProc(ref m);
            }
        }

        private readonly TraySinkWindow _sink;
        private readonly uint _wmTaskbarCreated;
        private bool _added;
        private bool _disposed;
        private IntPtr _currentHIcon = IntPtr.Zero;
        private IntPtr _retiringHIcon = IntPtr.Zero;
        private string _lastTip = "";
        private int _iconUpdateCount;
        private int _tipOnlyUpdateCount;

        public event Action LeftClick;
        public event Action RightClick;

        public string Text { get { return _lastTip; } }
        public int IconUpdateCount { get { return _iconUpdateCount; } }
        public int TipOnlyUpdateCount { get { return _tipOnlyUpdateCount; } }

        public NativeTrayIcon()
        {
            _wmTaskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            _sink = new TraySinkWindow(this);
        }

        private void RaiseLeftClick()
        {
            if (!_disposed && LeftClick != null) LeftClick();
        }

        private void RaiseRightClick()
        {
            if (!_disposed && RightClick != null) RightClick();
        }

        private NOTIFYICONDATAW CreateBaseData()
        {
            NOTIFYICONDATAW nid = new NOTIFYICONDATAW();
            nid.cbSize = Marshal.SizeOf(typeof(NOTIFYICONDATAW));
            nid.hWnd = _sink.Handle;
            nid.uID = 1;
            return nid;
        }

        private static string Truncate(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return (s.Length > maxLen) ? s.Substring(0, maxLen) : s;
        }

        public void Update(IntPtr newHIcon, string newTip)
        {
            if (_disposed || _sink == null || _sink.Handle == IntPtr.Zero)
            {
                if (newHIcon != IntPtr.Zero) DestroyIcon(newHIcon);
                return;
            }

            string cleanTip = Truncate(newTip, 127);
            bool iconChanged = (newHIcon != IntPtr.Zero);
            bool tipChanged = !string.Equals(cleanTip, _lastTip, StringComparison.Ordinal);

            if (!_added)
            {
                IntPtr hAdd = iconChanged ? newHIcon : _currentHIcon;
                if (hAdd == IntPtr.Zero) return;
                NOTIFYICONDATAW add = CreateBaseData();
                add.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
                add.uCallbackMessage = WM_TRAYICON;
                add.hIcon = hAdd;
                add.szTip = cleanTip;
                if (Shell_NotifyIconW(NIM_ADD, ref add))
                {
                    _added = true;
                    if (iconChanged)
                    {
                        if (_retiringHIcon != IntPtr.Zero) DestroyIcon(_retiringHIcon);
                        _retiringHIcon = _currentHIcon;
                        _currentHIcon = newHIcon;
                    }
                    _lastTip = cleanTip;
                    _iconUpdateCount++;
                }
                else if (iconChanged)
                {
                    DestroyIcon(newHIcon);
                }
                return;
            }

            if (!iconChanged && !tipChanged) return;

            NOTIFYICONDATAW mod = CreateBaseData();
            int flags = 0;
            if (iconChanged)
            {
                flags |= NIF_ICON;
                mod.hIcon = newHIcon;
            }
            if (tipChanged)
            {
                flags |= NIF_TIP;
                mod.szTip = cleanTip;
            }
            mod.uFlags = flags;
            bool ok = Shell_NotifyIconW(NIM_MODIFY, ref mod);

            if (!ok)
            {
                // 任务栏刷新、RDP 重连或 Explorer 短暂异常后 NIM_MODIFY 可能失败；无论图标还是文案更新都立刻尝试重注册
                IntPtr hFallback = iconChanged ? newHIcon : _currentHIcon;
                if (hFallback != IntPtr.Zero)
                {
                    NOTIFYICONDATAW add = CreateBaseData();
                    add.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
                    add.uCallbackMessage = WM_TRAYICON;
                    add.hIcon = hFallback;
                    add.szTip = cleanTip;
                    if (Shell_NotifyIconW(NIM_ADD, ref add))
                    {
                        _added = true;
                        ok = true;
                    }
                    else
                    {
                        _added = false;
                    }
                }
                else
                {
                    _added = false;
                }
            }

            if (iconChanged)
            {
                if (ok)
                {
                    if (_retiringHIcon != IntPtr.Zero) DestroyIcon(_retiringHIcon);
                    _retiringHIcon = _currentHIcon;
                    _currentHIcon = newHIcon;
                    _iconUpdateCount++;
                }
                else
                {
                    DestroyIcon(newHIcon);
                }
            }
            else if (tipChanged && ok)
            {
                _tipOnlyUpdateCount++;
            }

            if (tipChanged && ok)
                _lastTip = cleanTip;
        }

        public void ShowBalloonTip(int timeoutMs, string title, string text, bool isWarning)
        {
            if (_disposed || !_added || _sink == null || _sink.Handle == IntPtr.Zero) return;
            NOTIFYICONDATAW nid = CreateBaseData();
            nid.uFlags = NIF_INFO;
            nid.szInfoTitle = Truncate(title, 63);
            nid.szInfo = Truncate(text, 255);
            nid.uTimeoutOrVersion = Math.Max(1000, timeoutMs);
            nid.dwInfoFlags = isWarning ? NIIF_WARNING : NIIF_INFO;
            Shell_NotifyIconW(NIM_MODIFY, ref nid);
        }

        private void ReaddAfterExplorerRestart()
        {
            if (_disposed || _currentHIcon == IntPtr.Zero || _sink == null || _sink.Handle == IntPtr.Zero) return;
            NOTIFYICONDATAW add = CreateBaseData();
            add.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
            add.uCallbackMessage = WM_TRAYICON;
            add.hIcon = _currentHIcon;
            add.szTip = _lastTip;
            _added = Shell_NotifyIconW(NIM_ADD, ref add);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_added && _sink != null && _sink.Handle != IntPtr.Zero)
                {
                    NOTIFYICONDATAW del = CreateBaseData();
                    Shell_NotifyIconW(NIM_DELETE, ref del);
                }
            }
            catch { }
            _added = false;
            if (_currentHIcon != IntPtr.Zero) { DestroyIcon(_currentHIcon); _currentHIcon = IntPtr.Zero; }
            if (_retiringHIcon != IntPtr.Zero) { DestroyIcon(_retiringHIcon); _retiringHIcon = IntPtr.Zero; }
            if (_sink != null) { try { _sink.DestroyHandle(); } catch { } }
        }
    }
}
