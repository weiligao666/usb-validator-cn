using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using System.Windows.Forms;

namespace UsbValidatorCN
{
    public sealed class MainForm : Form
    {
        private readonly int _autoSelectDiskNumber;
        private readonly string _snapshotPath;
        private readonly int _initialTab;
        private readonly bool _isAdmin;
        private float _scale = 1.0f;

        private List<UsbDiskInfo> _disks = new List<UsbDiskInfo>();
        private UsbDiskInfo _selectedDisk;

        private Quick576Summary _lastQuick576;
        private DeepScanSummary _lastDeep;
        private SpeedHealthSummary _lastSpeed;

        private int _activeMode = 0; // 0 = 576 Quick, 1 = Deep Full, 2 = Speed & File Health
        private volatile bool _isRunning = false;
        private volatile bool _cancelRequested = false;

        // Plug-lock (ValiDrive style) state
        private bool _plugLockWaiting = false;
        private HashSet<int> _plugLockBaselineDisks = new HashSet<int>();
        private System.Windows.Forms.Timer _hotplugTimer;

        // Smooth 1Hz stopwatch & smoothed ETA countdown timer (never jumps on slow drives!)
        private System.Windows.Forms.Timer _clockTimer;
        private Stopwatch _runWatch = new Stopwatch();
        private double _lastPct = 0;
        private double _smoothedTotalSec = -1;
        private int _livePassCnt, _liveSlowCnt, _liveWrapCnt, _liveBadCnt, _livePendCnt;

        // Header controls
        private ModernButton _btnAdminPill;
        private ModernButton _btnPlugLock;
        private ModernButton _btnRefresh;

        // Device Hardware Card
        private ComboBox _cmbDevices;
        private Label _lblRiskBadge;
        private Label _valCtrlLine1;
        private Label _valCtrlLine2;
        private Label _valDeclLine1;
        private Label _valDeclLine2;
        private Label _valIfaceLine1;
        private Label _valIfaceLine2;
        private Label _valModelLine1;
        private Label _valModelLine2;
        private Label _lblHwNote;

        // Left Workspace Tabs & Views
        private ModernButton _tabQuick;
        private ModernButton _tabDeep;
        private ModernButton _tabSpeed;

        private Panel _paneQuick;
        private ComboBox _cmbGridDensity;
        private Grid576Control _grid576;
        private GridLegendBar _legendBar;
        private Label _lblHoverInfo;

        private Panel _paneDeep;
        private CheckBox _chkStopOnFirst;
        private CheckBox _chkAutoClean;
        private ComboBox _cmbChunkSize;
        private ComboBox _cmbTestLimit;
        private DeepScanVisualControl _deepVisual;
        private TextBox _txtDeepLog;

        private Panel _paneSpeed;
        private Label _valBenchSeqW;
        private Label _valBenchSeqR;
        private Label _valBench4kW;
        private Label _valBench4kR;
        private Label _lblBenchGrade;
        private Label _lblFileScanSummary;
        private TextBox _txtFileScanList;

        // Right Column: Verdict + Telemetry + Actions
        private RoundedCardPanel _cardVerdict;
        private Label _lblVerdictTitle;
        private Label _lblVerdictDesc;
        private Label _lblVerdictAdvice;
        private ModernProgressBar _progressBar;
        private Label _lblProgressPhase;

        private Label _statRealCap;
        private Label _statWriteSpeed;
        private Label _statReadSpeed;
        private Label _statLatency;

        private ModernButton _btnStartStop;
        private ModernButton _btnSavePng;
        private ModernButton _btnSaveTxt;
        private ModernButton _btnShrinkGuide;

        private Label _lblFooterStatus;

        public MainForm(int autoSelectDiskNumber, string snapshotPath, int initialTab)
        {
            _autoSelectDiskNumber = autoSelectDiskNumber;
            _snapshotPath = snapshotPath;
            _initialTab = (initialTab >= 0 && initialTab <= 2) ? initialTab : 0;
            _isAdmin = NativeWin32.IsAdministrator();

            ComputeScaleFactor();
            InitializeWindow();
            BuildLayout();
            SwitchMode(_initialTab);

            _hotplugTimer = new System.Windows.Forms.Timer();
            _hotplugTimer.Interval = 600;
            _hotplugTimer.Tick += delegate
            {
                _hotplugTimer.Stop();
                HandleHotplugRefresh();
            };

            _clockTimer = new System.Windows.Forms.Timer();
            _clockTimer.Interval = 250;
            _clockTimer.Tick += delegate { OnClockTimerTick(); };

            Shown += delegate
            {
                NativeWin32.EnableDarkTitleBar(Handle);
                RefreshDevices(_autoSelectDiskNumber);
                if (!string.IsNullOrEmpty(_snapshotPath))
                {
                    System.Windows.Forms.Timer snapTimer = new System.Windows.Forms.Timer();
                    snapTimer.Interval = 400;
                    snapTimer.Tick += delegate
                    {
                        snapTimer.Stop();
                        try
                        {
                            using (Bitmap bmp = new Bitmap(Width, Height))
                            {
                                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                                bmp.Save(_snapshotPath, ImageFormat.Png);
                            }
                        }
                        catch { }
                        Close();
                    };
                    snapTimer.Start();
                }
            };
        }

        private void ComputeScaleFactor()
        {
            float dpiScale = 1.0f;
            try
            {
                using (Graphics g = CreateGraphics())
                {
                    dpiScale = g.DpiX / 96.0f;
                }
            }
            catch { }

            // Clamp smoothly to fit screen working area with margin on any monitor
            try
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                float maxW = (wa.Width - 48f) / 1160f;
                float maxH = (wa.Height - 56f) / 790f;
                _scale = Math.Max(0.85f, Math.Min(dpiScale, Math.Min(maxW, maxH)));
            }
            catch
            {
                _scale = dpiScale;
            }
        }

        private int S(int px) { return (int)Math.Round(px * _scale); }

        private Font MkFont(float logicalPx, FontStyle style)
        {
            return new Font("Microsoft YaHei UI", Math.Max(9f, logicalPx * _scale), style, GraphicsUnit.Pixel);
        }

        private Font MkMonoFont(float logicalPx)
        {
            return new Font("Consolas", Math.Max(9f, logicalPx * _scale), FontStyle.Regular, GraphicsUnit.Pixel);
        }

        private void InitializeWindow()
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = "中文 U 盘真伪检测器 v2.2 极速全能版（576/144/36/16 点抽检 + 深度满盘校验 + 主控识别）";
            ClientSize = new Size(S(1152), S(780));
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = ThemeColors.BgWindow;
            ForeColor = ThemeColors.TextPrimary;
            Font = MkFont(13f, FontStyle.Regular);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            DoubleBuffered = true;

            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }
        }

        private void BuildLayout()
        {
            // =====================================================
            // TOP HEADER BAR (y = 10..66)
            // =====================================================
            Panel header = new Panel();
            header.Bounds = new Rectangle(S(16), S(10), S(1120), S(56));
            header.BackColor = Color.Transparent;
            Controls.Add(header);

            Label lblLogo = new Label();
            lblLogo.Text = "🛡️ 中文 U 盘真伪检测器";
            lblLogo.Font = MkFont(22f, FontStyle.Bold);
            lblLogo.ForeColor = ThemeColors.TextPrimary;
            lblLogo.Bounds = new Rectangle(0, 0, S(360), S(32));
            header.Controls.Add(lblLogo);

            Label lblSub = new Label();
            lblSub.Text = "绿色单文件 · 绕过系统缓存直测 · 576 点红绿格子抽检 + 深度满盘校验 + 主控识别";
            lblSub.Font = MkFont(12f, FontStyle.Regular);
            lblSub.ForeColor = ThemeColors.TextSecondary;
            lblSub.Bounds = new Rectangle(S(2), S(34), S(600), S(20));
            header.Controls.Add(lblSub);

            _btnRefresh = new ModernButton();
            _btnRefresh.Text = "🔄 刷新设备";
            _btnRefresh.Font = MkFont(12.5f, FontStyle.Bold);
            _btnRefresh.CornerRadius = S(7);
            _btnRefresh.Bounds = new Rectangle(S(1012), S(10), S(108), S(36));
            _btnRefresh.NormalColor = ThemeColors.BgTile;
            _btnRefresh.HoverColor = Color.FromArgb(37, 53, 88);
            _btnRefresh.BorderCol = ThemeColors.BorderBright;
            _btnRefresh.Click += delegate { if (!_isRunning) RefreshDevices(-1); };
            header.Controls.Add(_btnRefresh);

            _btnPlugLock = new ModernButton();
            _btnPlugLock.Text = "🔌 拔插锁定新盘";
            _btnPlugLock.Font = MkFont(12.5f, FontStyle.Bold);
            _btnPlugLock.CornerRadius = S(7);
            _btnPlugLock.Bounds = new Rectangle(S(866), S(10), S(136), S(36));
            _btnPlugLock.NormalColor = Color.FromArgb(30, 58, 95);
            _btnPlugLock.HoverColor = Color.FromArgb(37, 74, 120);
            _btnPlugLock.BorderCol = ThemeColors.AccentBlue;
            _btnPlugLock.Click += delegate { TogglePlugLockMode(); };
            header.Controls.Add(_btnPlugLock);

            _btnAdminPill = new ModernButton();
            _btnAdminPill.Font = MkFont(12f, FontStyle.Bold);
            _btnAdminPill.CornerRadius = S(7);
            _btnAdminPill.Bounds = new Rectangle(S(622), S(10), S(234), S(36));
            if (_isAdmin)
            {
                _btnAdminPill.Text = "✅ 管理员模式（支持 576 直检）";
                _btnAdminPill.NormalColor = Color.FromArgb(14, 65, 52);
                _btnAdminPill.HoverColor = Color.FromArgb(14, 65, 52);
                _btnAdminPill.BorderCol = ThemeColors.AccentGreen;
                _btnAdminPill.Cursor = Cursors.Default;
            }
            else
            {
                _btnAdminPill.Text = "🔑 普通权限 · 点此提权 576 直检";
                _btnAdminPill.NormalColor = Color.FromArgb(100, 62, 12);
                _btnAdminPill.HoverColor = Color.FromArgb(130, 82, 16);
                _btnAdminPill.BorderCol = ThemeColors.AccentAmber;
                _btnAdminPill.Click += delegate { RelaunchAsAdmin(); };
            }
            header.Controls.Add(_btnAdminPill);

            // =====================================================
            // ROW 1: DEVICE SELECTOR & HARDWARE CARD (y = 72..226)
            // =====================================================
            RoundedCardPanel hwCard = new RoundedCardPanel();
            hwCard.CornerRadius = S(10);
            hwCard.Bounds = new Rectangle(S(16), S(72), S(1120), S(154));
            Controls.Add(hwCard);

            Label lblDev = new Label();
            lblDev.Text = "待测 USB 设备：";
            lblDev.Font = MkFont(13.5f, FontStyle.Bold);
            lblDev.ForeColor = ThemeColors.TextPrimary;
            lblDev.Bounds = new Rectangle(S(14), S(14), S(124), S(26));
            lblDev.TextAlign = ContentAlignment.MiddleLeft;
            hwCard.Controls.Add(lblDev);

            _cmbDevices = CreateDarkComboBox(S(140), S(12), S(652), S(30), MkFont(13f, FontStyle.Regular));
            _cmbDevices.SelectedIndexChanged += delegate
            {
                if (_cmbDevices.SelectedIndex >= 0 && _cmbDevices.SelectedIndex < _disks.Count)
                {
                    SelectDisk(_disks[_cmbDevices.SelectedIndex]);
                }
            };
            hwCard.Controls.Add(_cmbDevices);

            _lblRiskBadge = new Label();
            _lblRiskBadge.Bounds = new Rectangle(S(804), S(12), S(302), S(30));
            _lblRiskBadge.Font = MkFont(12f, FontStyle.Bold);
            _lblRiskBadge.TextAlign = ContentAlignment.MiddleCenter;
            _lblRiskBadge.BackColor = ThemeColors.BgTile;
            _lblRiskBadge.ForeColor = ThemeColors.TextSecondary;
            _lblRiskBadge.Text = "等待选择 U 盘";
            hwCard.Controls.Add(_lblRiskBadge);

            // 4 Hardware Info Mini-Tiles (2 crisp lines each!)
            int tileY = S(50);
            int tileH = S(66);
            int tileGap = S(10);
            int tileW = (S(1120) - S(28) - tileGap * 3) / 4;

            AddTwoLineHwTile(hwCard, S(14) + (tileW + tileGap) * 0, tileY, tileW, tileH,
                "芯片主控与 VID / PID", out _valCtrlLine1, out _valCtrlLine2, ThemeColors.AccentCyan);
            AddTwoLineHwTile(hwCard, S(14) + (tileW + tileGap) * 1, tileY, tileW, tileH,
                "标称容量（仅 U 盘自称 · 未验证）", out _valDeclLine1, out _valDeclLine2, ThemeColors.AccentAmber);
            AddTwoLineHwTile(hwCard, S(14) + (tileW + tileGap) * 2, tileY, tileW, tileH,
                "USB 接口速率与文件系统", out _valIfaceLine1, out _valIfaceLine2, ThemeColors.TextPrimary);
            AddTwoLineHwTile(hwCard, S(14) + (tileW + tileGap) * 3, tileY, tileW, tileH,
                "设备型号与硬件序列号", out _valModelLine1, out _valModelLine2, ThemeColors.TextPrimary);

            _lblHwNote = new Label();
            _lblHwNote.Bounds = new Rectangle(S(16), S(122), S(1088), S(24));
            _lblHwNote.Font = MkFont(12f, FontStyle.Regular);
            _lblHwNote.ForeColor = ThemeColors.TextSecondary;
            _lblHwNote.AutoEllipsis = true;
            _lblHwNote.Text = "💡 提示：请插入待测 U 盘（系统盘 C: 与本地内置硬盘已强制屏蔽，绝不会误操作）。";
            hwCard.Controls.Add(_lblHwNote);

            // =====================================================
            // ROW 2 LEFT: MODE TABS & VISUALIZATION CARD (x=16, y=236, w=654, h=510)
            // =====================================================
            RoundedCardPanel leftCard = new RoundedCardPanel();
            leftCard.CornerRadius = S(10);
            leftCard.Bounds = new Rectangle(S(16), S(236), S(654), S(510));
            Controls.Add(leftCard);

            _tabQuick = CreateModeTab(leftCard, "⚡ 576 点快速抽检 (约1分钟)", S(12), S(10), S(214), 0);
            _tabDeep = CreateModeTab(leftCard, "🔍 深度满盘校验 (H2testw)", S(232), S(10), S(210), 1);
            _tabSpeed = CreateModeTab(leftCard, "🚀 测速与文件体检", S(448), S(10), S(194), 2);

            BuildQuick576Pane(leftCard);
            BuildDeepScanPane(leftCard);
            BuildSpeedHealthPane(leftCard);

            // =====================================================
            // ROW 2 RIGHT: VERDICT + TELEMETRY + ACTIONS (x=682, y=236, w=454, h=510)
            // =====================================================
            // Card 1: Big Verdict Banner (h=222)
            _cardVerdict = new RoundedCardPanel();
            _cardVerdict.CornerRadius = S(10);
            _cardVerdict.Bounds = new Rectangle(S(682), S(236), S(454), S(222));
            _cardVerdict.CardBackColor = Color.FromArgb(20, 32, 56);
            _cardVerdict.BorderColor = ThemeColors.BorderBright;
            _cardVerdict.BorderThickness = 2;
            Controls.Add(_cardVerdict);

            _lblVerdictTitle = new Label();
            _lblVerdictTitle.Bounds = new Rectangle(S(16), S(14), S(422), S(32));
            _lblVerdictTitle.Font = MkFont(18.5f, FontStyle.Bold);
            _lblVerdictTitle.ForeColor = ThemeColors.TextPrimary;
            _lblVerdictTitle.Text = "等待开始真伪验证";
            _cardVerdict.Controls.Add(_lblVerdictTitle);

            _lblVerdictDesc = new Label();
            _lblVerdictDesc.Bounds = new Rectangle(S(16), S(50), S(422), S(60));
            _lblVerdictDesc.Font = MkFont(12.5f, FontStyle.Regular);
            _lblVerdictDesc.ForeColor = ThemeColors.TextSecondary;
            _lblVerdictDesc.Text = "注意：上方显示的容量仅是 U 盘主控向系统「自称」的数字，扩容假盘也会显示 128GB！请点击下方按钮执行真实硬件校验。";
            _cardVerdict.Controls.Add(_lblVerdictDesc);

            _lblVerdictAdvice = new Label();
            _lblVerdictAdvice.Bounds = new Rectangle(S(16), S(112), S(422), S(42));
            _lblVerdictAdvice.Font = MkFont(12f, FontStyle.Bold);
            _lblVerdictAdvice.ForeColor = ThemeColors.AccentCyan;
            _lblVerdictAdvice.Text = "推荐流程：先跑「576 点快速抽检」(约 1 分钟秒破假盘)，若全绿且需彻底压测再跑「深度满盘校验」。";
            _cardVerdict.Controls.Add(_lblVerdictAdvice);

            _progressBar = new ModernProgressBar();
            _progressBar.Bounds = new Rectangle(S(16), S(162), S(422), S(24));
            _progressBar.Font = MkFont(12f, FontStyle.Bold);
            _progressBar.SurfaceBackColor = _cardVerdict.CardBackColor;
            _progressBar.CenterText = "就绪";
            _cardVerdict.Controls.Add(_progressBar);

            _lblProgressPhase = new Label();
            _lblProgressPhase.Bounds = new Rectangle(S(16), S(192), S(422), S(20));
            _lblProgressPhase.Font = MkFont(11.5f, FontStyle.Regular);
            _lblProgressPhase.ForeColor = ThemeColors.TextSecondary;
            _lblProgressPhase.Text = "状态：空闲等待指令";
            _cardVerdict.Controls.Add(_lblProgressPhase);

            // Card 2: 2x2 Telemetry Metrics (y=468, h=126)
            RoundedCardPanel statCard = new RoundedCardPanel();
            statCard.CornerRadius = S(10);
            statCard.Bounds = new Rectangle(S(682), S(468), S(454), S(126));
            Controls.Add(statCard);

            _statRealCap = AddMetricTile(statCard, S(12), S(10), S(210), S(50), "实测真实可用容量", "待检测", ThemeColors.AccentGreenBright);
            _statWriteSpeed = AddMetricTile(statCard, S(232), S(10), S(210), S(50), "绕过缓存写入速度", "-- MB/s", ThemeColors.AccentCyan);
            _statReadSpeed = AddMetricTile(statCard, S(12), S(66), S(210), S(50), "绕过缓存读取速度", "-- MB/s", ThemeColors.AccentBlue);
            _statLatency = AddMetricTile(statCard, S(232), S(66), S(210), S(50), "平均延迟 / 异常点数", "--", ThemeColors.TextPrimary);

            // Card 3: Action & Evidence Export Toolbox (y=604, h=142)
            RoundedCardPanel actCard = new RoundedCardPanel();
            actCard.CornerRadius = S(10);
            actCard.Bounds = new Rectangle(S(682), S(604), S(454), S(142));
            Controls.Add(actCard);

            _btnStartStop = new ModernButton();
            _btnStartStop.CornerRadius = S(8);
            _btnStartStop.Bounds = new Rectangle(S(14), S(12), S(426), S(44));
            _btnStartStop.Font = MkFont(15.5f, FontStyle.Bold);
            _btnStartStop.NormalColor = ThemeColors.AccentGreen;
            _btnStartStop.HoverColor = Color.FromArgb(5, 150, 105);
            _btnStartStop.PressedColor = Color.FromArgb(4, 120, 87);
            _btnStartStop.Text = "🚀 开始 576 点快速验真（约 1 分钟）";
            _btnStartStop.Click += delegate { OnStartOrStopClicked(); };
            actCard.Controls.Add(_btnStartStop);

            _btnSavePng = new ModernButton();
            _btnSavePng.CornerRadius = S(7);
            _btnSavePng.Bounds = new Rectangle(S(14), S(64), S(208), S(34));
            _btnSavePng.Font = MkFont(12.5f, FontStyle.Bold);
            _btnSavePng.NormalColor = ThemeColors.BgTile;
            _btnSavePng.HoverColor = Color.FromArgb(37, 53, 88);
            _btnSavePng.BorderCol = ThemeColors.BorderBright;
            _btnSavePng.Text = "📷 保存高清截图证据";
            _btnSavePng.Click += delegate { ExportScreenshot(); };
            actCard.Controls.Add(_btnSavePng);

            _btnSaveTxt = new ModernButton();
            _btnSaveTxt.CornerRadius = S(7);
            _btnSaveTxt.Bounds = new Rectangle(S(232), S(64), S(208), S(34));
            _btnSaveTxt.Font = MkFont(12.5f, FontStyle.Bold);
            _btnSaveTxt.NormalColor = ThemeColors.BgTile;
            _btnSaveTxt.HoverColor = Color.FromArgb(37, 53, 88);
            _btnSaveTxt.BorderCol = ThemeColors.BorderBright;
            _btnSaveTxt.Text = "📄 导出中文维权报告";
            _btnSaveTxt.Click += delegate { ExportTextReport(); };
            actCard.Controls.Add(_btnSaveTxt);

            _btnShrinkGuide = new ModernButton();
            _btnShrinkGuide.CornerRadius = S(7);
            _btnShrinkGuide.Bounds = new Rectangle(S(14), S(104), S(426), S(28));
            _btnShrinkGuide.Font = MkFont(12f, FontStyle.Bold);
            _btnShrinkGuide.NormalColor = Color.FromArgb(30, 41, 59);
            _btnShrinkGuide.HoverColor = Color.FromArgb(51, 65, 85);
            _btnShrinkGuide.BorderCol = ThemeColors.BorderCard;
            _btnShrinkGuide.Text = "🛠️ 扩容盘缩容隔离参考 / 买盘验真防坑指南";
            _btnShrinkGuide.Click += delegate { ShowShrinkAndAdviceDialog(); };
            actCard.Controls.Add(_btnShrinkGuide);

            // =====================================================
            // BOTTOM SAFETY FOOTER (y = 752..774)
            // =====================================================
            _lblFooterStatus = new Label();
            _lblFooterStatus.Bounds = new Rectangle(S(18), S(752), S(1116), S(22));
            _lblFooterStatus.Font = MkFont(11.5f, FontStyle.Regular);
            _lblFooterStatus.ForeColor = ThemeColors.TextMuted;
            _lblFooterStatus.Text = "🔒 安全护盾已开启：已自动屏蔽系统盘 (C:) 及本地内置硬盘，仅允许检测 USB 移动设备 · 纯本地绿色单文件，不联网、不写注册表";
            Controls.Add(_lblFooterStatus);
        }

        private ComboBox CreateDarkComboBox(int x, int y, int w, int h, Font font)
        {
            ComboBox cb = new ComboBox();
            cb.DropDownStyle = ComboBoxStyle.DropDownList;
            cb.FlatStyle = FlatStyle.Flat;
            cb.DrawMode = DrawMode.OwnerDrawFixed;
            cb.BackColor = ThemeColors.BgInput;
            cb.ForeColor = ThemeColors.TextPrimary;
            cb.Font = font;
            cb.ItemHeight = Math.Max(18, h - S(6));
            cb.Bounds = new Rectangle(x, y, w, h);
            cb.DrawItem += delegate(object sender, DrawItemEventArgs e)
            {
                if (e.Index < 0) return;
                ComboBox box = (ComboBox)sender;
                bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
                Color bg = selected ? ThemeColors.AccentBlue : ThemeColors.BgInput;
                Color fg = selected ? Color.White : ThemeColors.TextPrimary;
                using (SolidBrush br = new SolidBrush(bg))
                    e.Graphics.FillRectangle(br, e.Bounds);
                string txt = box.Items[e.Index].ToString();
                Rectangle tr = new Rectangle(e.Bounds.X + S(6), e.Bounds.Y, e.Bounds.Width - S(10), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, txt, box.Font, tr, fg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            };
            return cb;
        }

        private void AddTwoLineHwTile(Control parent, int x, int y, int w, int h, string title, out Label line1, out Label line2, Color line1Color)
        {
            RoundedCardPanel p = new RoundedCardPanel();
            p.Bounds = new Rectangle(x, y, w, h);
            p.CornerRadius = S(6);
            p.CardBackColor = ThemeColors.BgTile;
            p.BorderColor = ThemeColors.BorderCard;
            parent.Controls.Add(p);

            Label lTitle = new Label();
            lTitle.Text = title;
            lTitle.Font = MkFont(11f, FontStyle.Regular);
            lTitle.ForeColor = ThemeColors.TextMuted;
            lTitle.Bounds = new Rectangle(S(10), S(5), w - S(16), S(16));
            lTitle.AutoEllipsis = true;
            p.Controls.Add(lTitle);

            line1 = new Label();
            line1.Text = "--";
            line1.Font = MkFont(13f, FontStyle.Bold);
            line1.ForeColor = line1Color;
            line1.Bounds = new Rectangle(S(10), S(23), w - S(16), S(20));
            line1.AutoEllipsis = true;
            p.Controls.Add(line1);

            line2 = new Label();
            line2.Text = "";
            line2.Font = MkFont(11f, FontStyle.Regular);
            line2.ForeColor = ThemeColors.TextSecondary;
            line2.Bounds = new Rectangle(S(10), S(44), w - S(16), S(18));
            line2.AutoEllipsis = true;
            p.Controls.Add(line2);
        }

        private Label AddMetricTile(Control parent, int x, int y, int w, int h, string title, string initVal, Color valColor)
        {
            RoundedCardPanel p = new RoundedCardPanel();
            p.Bounds = new Rectangle(x, y, w, h);
            p.CornerRadius = S(6);
            p.CardBackColor = ThemeColors.BgTile;
            p.BorderColor = ThemeColors.BorderCard;
            parent.Controls.Add(p);

            Label lt = new Label();
            lt.Text = title;
            lt.Font = MkFont(11f, FontStyle.Regular);
            lt.ForeColor = ThemeColors.TextMuted;
            lt.Bounds = new Rectangle(S(10), S(5), w - S(16), S(16));
            p.Controls.Add(lt);

            Label lv = new Label();
            lv.Text = initVal;
            lv.Font = MkFont(15.5f, FontStyle.Bold);
            lv.ForeColor = valColor;
            lv.Bounds = new Rectangle(S(10), S(23), w - S(16), S(24));
            lv.AutoEllipsis = true;
            p.Controls.Add(lv);
            return lv;
        }

        private ModernButton CreateModeTab(Control parent, string text, int x, int y, int w, int modeIdx)
        {
            ModernButton b = new ModernButton();
            b.Text = text;
            b.Font = MkFont(12.5f, FontStyle.Bold);
            b.Bounds = new Rectangle(x, y, w, S(34));
            b.CornerRadius = S(7);
            b.Click += delegate
            {
                if (_isRunning)
                {
                    MessageBox.Show("当前正在进行检测，请先等待完成或点击停止后再切换模式。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                SwitchMode(modeIdx);
            };
            parent.Controls.Add(b);
            return b;
        }

        private void BuildQuick576Pane(Control parent)
        {
            _paneQuick = new Panel();
            _paneQuick.Bounds = new Rectangle(S(12), S(52), S(630), S(448));
            _paneQuick.BackColor = Color.Transparent;
            parent.Controls.Add(_paneQuick);

            // Highlighted density selector strip so it's impossible to miss!
            RoundedCardPanel densBar = new RoundedCardPanel();
            densBar.Bounds = new Rectangle(0, 0, S(630), S(36));
            densBar.CornerRadius = S(7);
            densBar.CardBackColor = Color.FromArgb(24, 39, 68);
            densBar.BorderColor = ThemeColors.AccentBlue;
            _paneQuick.Controls.Add(densBar);

            Label lDens = new Label();
            lDens.Text = "⚙️ 抽检精度：";
            lDens.Font = MkFont(12.5f, FontStyle.Bold);
            lDens.ForeColor = ThemeColors.AccentCyan;
            lDens.Bounds = new Rectangle(S(10), S(5), S(96), S(26));
            lDens.TextAlign = ContentAlignment.MiddleLeft;
            densBar.Controls.Add(lDens);

            _cmbGridDensity = CreateDarkComboBox(S(108), S(5), S(390), S(26), MkFont(12f, FontStyle.Bold));
            _cmbGridDensity.Items.AddRange(new object[]
            {
                "⚡ 标准 576 点 (24×24 · ValiDrive 级 · USB 3.0 推荐)",
                "🚀 极速 144 点 (12×12 · 常规 USB 2.0 · 快 4 倍)",
                "🐢 慢盘 36 点 (6×6 · 慢速盘推荐 · 快 16 倍)",
                "⚡ 闪电 16 点 (4×4 · 极慢盘 1~2 分钟出结论 · 快 36 倍)"
            });
            _cmbGridDensity.SelectedIndex = 0;
            _cmbGridDensity.SelectedIndexChanged += delegate
            {
                if (_isRunning) return;
                int pts = GetSelectedQuickPointCount();
                _grid576.ResetGrid(pts);
                _legendBar.SetCounts(0, 0, 0, 0, pts, 0);
                UpdateStartButtonLabel();
            };
            densBar.Controls.Add(_cmbGridDensity);

            Label lOptHint = new Label();
            lOptHint.Text = "慢盘推荐 16/36 点";
            lOptHint.Font = MkFont(11f, FontStyle.Bold);
            lOptHint.ForeColor = ThemeColors.AccentAmber;
            lOptHint.Bounds = new Rectangle(S(504), S(5), S(118), S(26));
            lOptHint.TextAlign = ContentAlignment.MiddleRight;
            densBar.Controls.Add(lOptHint);

            _grid576 = new Grid576Control();
            _grid576.Font = MkFont(11f, FontStyle.Regular);
            _grid576.Bounds = new Rectangle(0, S(42), S(630), S(342));
            _grid576.HoveredPointChanged += OnGridHoveredPointChanged;
            _paneQuick.Controls.Add(_grid576);

            _legendBar = new GridLegendBar();
            _legendBar.Font = MkFont(12f, FontStyle.Bold);
            _legendBar.Bounds = new Rectangle(0, S(388), S(630), S(24));
            _paneQuick.Controls.Add(_legendBar);

            _lblHoverInfo = new Label();
            _lblHoverInfo.Bounds = new Rectangle(0, S(415), S(630), S(31));
            _lblHoverInfo.BackColor = ThemeColors.BgInput;
            _lblHoverInfo.ForeColor = ThemeColors.AccentCyan;
            _lblHoverInfo.Font = MkFont(12f, FontStyle.Regular);
            _lblHoverInfo.TextAlign = ContentAlignment.MiddleLeft;
            _lblHoverInfo.Padding = new Padding(S(8), 0, S(8), 0);
            _lblHoverInfo.AutoEllipsis = true;
            _lblHoverInfo.Text = "悬停格子查看：序号 / 偏移地址 / LBA / 读写延迟 / 异常原因（无损还原保护已开启）";
            _paneQuick.Controls.Add(_lblHoverInfo);
        }

        private int GetSelectedQuickPointCount()
        {
            if (_cmbGridDensity == null) return UnbufferedTester.GRID_COUNT_STANDARD;
            switch (_cmbGridDensity.SelectedIndex)
            {
                case 1: return UnbufferedTester.GRID_COUNT_TURBO;
                case 2: return UnbufferedTester.GRID_COUNT_SLOW;
                case 3: return UnbufferedTester.GRID_COUNT_FLASH;
                default: return UnbufferedTester.GRID_COUNT_STANDARD;
            }
        }

        private void BuildDeepScanPane(Control parent)
        {
            _paneDeep = new Panel();
            _paneDeep.Bounds = new Rectangle(S(12), S(52), S(630), S(448));
            _paneDeep.BackColor = Color.Transparent;
            _paneDeep.Visible = false;
            parent.Controls.Add(_paneDeep);

            RoundedCardPanel optBar = new RoundedCardPanel();
            optBar.Bounds = new Rectangle(0, 0, S(630), S(74));
            optBar.CardBackColor = ThemeColors.BgTile;
            optBar.CornerRadius = S(7);
            _paneDeep.Controls.Add(optBar);

            _chkStopOnFirst = new CheckBox();
            _chkStopOnFirst.Text = "触及假容量/坏块立即停止（智能极速边界模式，推荐）";
            _chkStopOnFirst.Checked = true;
            _chkStopOnFirst.AutoSize = true;
            _chkStopOnFirst.ForeColor = ThemeColors.TextPrimary;
            _chkStopOnFirst.Font = MkFont(12.5f, FontStyle.Bold);
            _chkStopOnFirst.Location = new Point(S(12), S(10));
            optBar.Controls.Add(_chkStopOnFirst);

            _chkAutoClean = new CheckBox();
            _chkAutoClean.Text = "结束后自动删除临时文件";
            _chkAutoClean.Checked = true;
            _chkAutoClean.AutoSize = true;
            _chkAutoClean.ForeColor = ThemeColors.TextSecondary;
            _chkAutoClean.Font = MkFont(12f, FontStyle.Regular);
            _chkAutoClean.Location = new Point(S(430), S(10));
            optBar.Controls.Add(_chkAutoClean);

            Label lChunk = new Label();
            lChunk.Text = "单轮校验块：";
            lChunk.ForeColor = ThemeColors.TextSecondary;
            lChunk.Font = MkFont(12f, FontStyle.Regular);
            lChunk.AutoSize = true;
            lChunk.Location = new Point(S(12), S(44));
            optBar.Controls.Add(lChunk);

            _cmbChunkSize = CreateDarkComboBox(S(100), S(39), S(150), S(26), MkFont(12f, FontStyle.Regular));
            _cmbChunkSize.Items.AddRange(new object[] { "16 MB (慢盘推荐)", "32 MB", "64 MB (默认推荐)", "128 MB (高速盘)" });
            _cmbChunkSize.SelectedIndex = 2;
            optBar.Controls.Add(_cmbChunkSize);

            Label lLimit = new Label();
            lLimit.Text = "测试范围：";
            lLimit.ForeColor = ThemeColors.TextSecondary;
            lLimit.Font = MkFont(12f, FontStyle.Regular);
            lLimit.AutoSize = true;
            lLimit.Location = new Point(S(268), S(44));
            optBar.Controls.Add(lLimit);

            _cmbTestLimit = CreateDarkComboBox(S(342), S(39), S(274), S(26), MkFont(12f, FontStyle.Regular));
            _cmbTestLimit.Items.AddRange(new object[] { "全部剩余空间 (完整 H2testw)", "前 4 GB (快速摸底)", "前 8 GB", "前 16 GB", "前 32 GB" });
            _cmbTestLimit.SelectedIndex = 0;
            optBar.Controls.Add(_cmbTestLimit);

            _deepVisual = new DeepScanVisualControl();
            _deepVisual.Font = MkFont(11.5f, FontStyle.Regular);
            _deepVisual.Bounds = new Rectangle(0, S(82), S(630), S(198));
            _paneDeep.Controls.Add(_deepVisual);

            _txtDeepLog = new TextBox();
            _txtDeepLog.Multiline = true;
            _txtDeepLog.ReadOnly = true;
            _txtDeepLog.ScrollBars = ScrollBars.Vertical;
            _txtDeepLog.BackColor = ThemeColors.BgInput;
            _txtDeepLog.ForeColor = Color.FromArgb(186, 230, 253);
            _txtDeepLog.BorderStyle = BorderStyle.FixedSingle;
            _txtDeepLog.Font = MkMonoFont(12f);
            _txtDeepLog.Bounds = new Rectangle(0, S(288), S(630), S(158));
            _txtDeepLog.Text = "就绪：选择已格式化的 U 盘后点击右侧按钮开始绕过缓存逐字节深度校验（自动适配 FAT32 1GB 分卷，不破坏原有文件）。\r\n";
            _paneDeep.Controls.Add(_txtDeepLog);
        }

        private void BuildSpeedHealthPane(Control parent)
        {
            _paneSpeed = new Panel();
            _paneSpeed.Bounds = new Rectangle(S(12), S(52), S(630), S(448));
            _paneSpeed.BackColor = Color.Transparent;
            _paneSpeed.Visible = false;
            parent.Controls.Add(_paneSpeed);

            _valBenchSeqW = AddMetricTile(_paneSpeed, 0, 0, S(308), S(66), "绕过缓存 · 顺序写入速度 (Sequential Write)", "-- MB/s", ThemeColors.AccentGreenBright);
            _valBenchSeqR = AddMetricTile(_paneSpeed, S(322), 0, S(308), S(66), "绕过缓存 · 顺序读取速度 (Sequential Read)", "-- MB/s", ThemeColors.AccentCyan);
            _valBench4kW = AddMetricTile(_paneSpeed, 0, S(74), S(308), S(66), "4K 随机写入性能 (Random 4K Write)", "-- MB/s (-- IOPS)", ThemeColors.AccentAmber);
            _valBench4kR = AddMetricTile(_paneSpeed, S(322), S(74), S(308), S(66), "4K 随机读取性能 (Random 4K Read)", "-- MB/s (-- IOPS)", ThemeColors.AccentBlue);

            _lblBenchGrade = new Label();
            _lblBenchGrade.Bounds = new Rectangle(0, S(148), S(630), S(32));
            _lblBenchGrade.BackColor = ThemeColors.BgTile;
            _lblBenchGrade.ForeColor = ThemeColors.TextPrimary;
            _lblBenchGrade.Font = MkFont(13f, FontStyle.Bold);
            _lblBenchGrade.TextAlign = ContentAlignment.MiddleCenter;
            _lblBenchGrade.Text = "测速评级：点击右侧按钮执行无缓存读写测速 + 现有文件全零损坏体检";
            _paneSpeed.Controls.Add(_lblBenchGrade);

            _lblFileScanSummary = new Label();
            _lblFileScanSummary.Bounds = new Rectangle(S(2), S(188), S(626), S(24));
            _lblFileScanSummary.Font = MkFont(12.5f, FontStyle.Bold);
            _lblFileScanSummary.ForeColor = ThemeColors.TextSecondary;
            _lblFileScanSummary.Text = "📂 U 盘现有文件静默损坏抽检（纯只读不写，排查文件全 0x00/0xFF 变空）：等待运行";
            _paneSpeed.Controls.Add(_lblFileScanSummary);

            _txtFileScanList = new TextBox();
            _txtFileScanList.Multiline = true;
            _txtFileScanList.ReadOnly = true;
            _txtFileScanList.ScrollBars = ScrollBars.Vertical;
            _txtFileScanList.BackColor = ThemeColors.BgInput;
            _txtFileScanList.ForeColor = ThemeColors.TextPrimary;
            _txtFileScanList.BorderStyle = BorderStyle.FixedSingle;
            _txtFileScanList.Font = MkFont(12.5f, FontStyle.Regular);
            _txtFileScanList.Bounds = new Rectangle(0, S(218), S(630), S(228));
            _txtFileScanList.Text = "本功能无需管理员权限：\r\n1. 先对 U 盘执行绕过系统缓存的顺序与 4K 随机读写测速（测完自动清理临时文件）；\r\n2. 再对 U 盘内已存放的照片、压缩包、文档等进行只读抽检，自动排查是否存在扩容盘常见的「文件还在但内容已变成全 0」静默损坏，以及根目录是否出现 FOUND.000 坏表碎片。";
            _paneSpeed.Controls.Add(_txtFileScanList);
        }

        private void SwitchMode(int mode)
        {
            _activeMode = mode;
            _paneQuick.Visible = (mode == 0);
            _paneDeep.Visible = (mode == 1);
            _paneSpeed.Visible = (mode == 2);

            StyleTab(_tabQuick, mode == 0);
            StyleTab(_tabDeep, mode == 1);
            StyleTab(_tabSpeed, mode == 2);

            UpdateStartButtonLabel();
        }

        private void StyleTab(ModernButton btn, bool active)
        {
            if (active)
            {
                btn.NormalColor = ThemeColors.AccentBlue;
                btn.HoverColor = ThemeColors.AccentBlueHover;
                btn.BorderCol = ThemeColors.AccentCyan;
                btn.ForeColor = Color.White;
            }
            else
            {
                btn.NormalColor = ThemeColors.BgTile;
                btn.HoverColor = Color.FromArgb(37, 53, 88);
                btn.BorderCol = ThemeColors.BorderCard;
                btn.ForeColor = ThemeColors.TextSecondary;
            }
            btn.Invalidate();
        }

        private void UpdateStartButtonLabel()
        {
            if (_isRunning)
            {
                _btnStartStop.Text = "⏹ 安全停止并还原当前检测";
                _btnStartStop.NormalColor = ThemeColors.AccentRed;
                _btnStartStop.HoverColor = Color.FromArgb(220, 38, 38);
                _btnStartStop.PressedColor = Color.FromArgb(185, 28, 28);
            }
            else
            {
                _btnStartStop.NormalColor = ThemeColors.AccentGreen;
                _btnStartStop.HoverColor = Color.FromArgb(5, 150, 105);
                _btnStartStop.PressedColor = Color.FromArgb(4, 120, 87);
                if (_activeMode == 0)
                {
                    int pts = GetSelectedQuickPointCount();
                    _btnStartStop.Text = _isAdmin
                        ? string.Format("🚀 开始 {0} 点快速验真", pts)
                        : string.Format("🛡️ 提权并开始 {0} 点快速验真", pts);
                }
                else if (_activeMode == 1)
                    _btnStartStop.Text = "🔍 开始深度满盘校验（无需管理员）";
                else
                    _btnStartStop.Text = "⚡ 开始无缓存测速与文件体检";
            }
            _btnStartStop.Invalidate();
        }

        private void RefreshDevices(int preferDiskNumber)
        {
            int prevNum = preferDiskNumber >= 0 ? preferDiskNumber : (_selectedDisk != null ? _selectedDisk.DiskNumber : -1);
            _disks = UsbDeviceEnumerator.EnumerateUsbDisks();

            _cmbDevices.BeginUpdate();
            _cmbDevices.Items.Clear();
            int selIdx = -1;
            for (int i = 0; i < _disks.Count; i++)
            {
                _cmbDevices.Items.Add(_disks[i].DisplayTitle);
                if (_disks[i].DiskNumber == prevNum) selIdx = i;
            }
            _cmbDevices.EndUpdate();

            if (_disks.Count == 0)
            {
                _selectedDisk = null;
                _cmbDevices.Items.Add("（未检测到 USB 移动存储设备，请插入 U 盘后自动识别）");
                _cmbDevices.SelectedIndex = 0;
                ClearHardwareDisplay();
            }
            else
            {
                _cmbDevices.SelectedIndex = selIdx >= 0 ? selIdx : 0;
            }
        }

        private void ClearHardwareDisplay()
        {
            _valCtrlLine1.Text = "--"; _valCtrlLine2.Text = "";
            _valDeclLine1.Text = "--"; _valDeclLine2.Text = "";
            _valIfaceLine1.Text = "--"; _valIfaceLine2.Text = "";
            _valModelLine1.Text = "--"; _valModelLine2.Text = "";
            _lblRiskBadge.Text = "未插入 USB 存储设备";
            _lblRiskBadge.BackColor = ThemeColors.BgTile;
            _lblRiskBadge.ForeColor = ThemeColors.TextMuted;
            _lblHwNote.Text = "💡 请插入待测 U 盘（支持热插拔自动识别；已强制屏蔽本地系统盘与内置固态硬盘）。";
        }

        private void SelectDisk(UsbDiskInfo d)
        {
            _selectedDisk = d;
            if (d == null) { ClearHardwareDisplay(); return; }

            _valCtrlLine1.Text = string.IsNullOrEmpty(d.Vid) ? "未读出 VID/PID" : string.Format("VID_{0}  :  PID_{1}", d.Vid, d.Pid);
            _valCtrlLine2.Text = d.Controller.ControllerModel;

            _valDeclLine1.Text = string.Format("{0}  ({1})", NativeWin32.FormatDecimalGB(d.SizeBytes), NativeWin32.FormatBytes(d.SizeBytes));
            if (d.VolumeTotalBytes > 0 && d.VolumeTotalBytes < (long)(d.SizeBytes * 0.90))
            {
                _valDeclLine2.Text = string.Format("当前分区 {0} 仅划 {1}（已缩容隔离）", d.PrimaryDriveLetter, NativeWin32.FormatBytes(d.VolumeTotalBytes));
            }
            else
            {
                _valDeclLine2.Text = "仅 U 盘固件自报容量，需点击下方实测";
            }

            _valIfaceLine1.Text = d.UsbSpeedText;
            _valIfaceLine2.Text = string.Format("文件系统：{0}  ·  分区：{1}", d.FileSystem, d.PartitionStyle);

            _valModelLine1.Text = string.Format("{0}  (REV {1})",
                string.IsNullOrEmpty(d.FriendlyName) ? "USB 磁盘" : d.FriendlyName,
                string.IsNullOrEmpty(d.ScsiRevision) ? "-" : d.ScsiRevision);
            _valModelLine2.Text = "SN：" + (string.IsNullOrEmpty(d.SerialNumber) ? "无序列号" : d.SerialNumber);

            if (d.Controller.IsHighRiskFake)
            {
                _lblRiskBadge.Text = "⚠️ 高危扩容盘特征预警！强烈建议抽检";
                _lblRiskBadge.BackColor = Color.FromArgb(127, 29, 29);
                _lblRiskBadge.ForeColor = Color.FromArgb(254, 202, 202);
            }
            else if (d.Controller.IsKnownGenuineBrand)
            {
                _lblRiskBadge.Text = "✅ 常见品牌厂商 VID（建议抽检复核）";
                _lblRiskBadge.BackColor = Color.FromArgb(14, 65, 52);
                _lblRiskBadge.ForeColor = Color.FromArgb(167, 243, 208);
            }
            else
            {
                _lblRiskBadge.Text = "ℹ️ 常规 USB 设备（容量尚未实测）";
                _lblRiskBadge.BackColor = ThemeColors.BgTile;
                _lblRiskBadge.ForeColor = ThemeColors.AccentCyan;
            }

            _lblHwNote.Text = "🔍 主控诊断：" + d.Controller.RiskNote +
                (d.FileSystem.Contains("RAW") ? " | 注：当前为 RAW 未格式化盘，可直接用「576 点快速抽检」验真！" : "");
        }

        private void TogglePlugLockMode()
        {
            if (_isRunning) return;
            if (!_plugLockWaiting)
            {
                _plugLockBaselineDisks.Clear();
                foreach (UsbDiskInfo d in UsbDeviceEnumerator.EnumerateUsbDisks())
                    _plugLockBaselineDisks.Add(d.DiskNumber);

                _plugLockWaiting = true;
                _btnPlugLock.Text = "⏳ 等待插盘(取消)";
                _btnPlugLock.NormalColor = Color.FromArgb(120, 65, 10);
                _btnPlugLock.BorderCol = ThemeColors.AccentAmber;
                _btnPlugLock.Invalidate();

                SetVerdictBanner(Color.FromArgb(40, 32, 16), ThemeColors.AccentAmber,
                    "🔌 拔插自动锁定模式已开启",
                    "请先拔出待测 U 盘（若已插着），然后再重新插回电脑 USB 口。\r\n一旦检测到新插入的 U 盘，程序会自动锁定该盘，彻底杜绝选错盘！",
                    "与 ValiDrive 相同的防误选机制，插上后自动解除等待并选中目标盘。");
            }
            else
            {
                CancelPlugLockMode();
            }
        }

        private void CancelPlugLockMode()
        {
            _plugLockWaiting = false;
            _btnPlugLock.Text = "🔌 拔插锁定新盘";
            _btnPlugLock.NormalColor = Color.FromArgb(30, 58, 95);
            _btnPlugLock.BorderCol = ThemeColors.AccentBlue;
            _btnPlugLock.Invalidate();
        }

        private void HandleHotplugRefresh()
        {
            if (_isRunning) return;
            List<UsbDiskInfo> latest = UsbDeviceEnumerator.EnumerateUsbDisks();

            if (_plugLockWaiting)
            {
                HashSet<int> nowIds = new HashSet<int>();
                foreach (UsbDiskInfo d in latest) nowIds.Add(d.DiskNumber);
                _plugLockBaselineDisks.IntersectWith(nowIds);

                foreach (UsbDiskInfo d in latest)
                {
                    if (!_plugLockBaselineDisks.Contains(d.DiskNumber))
                    {
                        CancelPlugLockMode();
                        RefreshDevices(d.DiskNumber);
                        SetVerdictBanner(Color.FromArgb(16, 48, 72), ThemeColors.AccentCyan,
                            string.Format("🎯 已自动锁定新插入的 U 盘（磁盘 {0}）", d.DiskNumber),
                            string.Format("设备：{0} | 标称 {1} ({2})。\r\n请点击下方绿色按钮立即开始真实容量验真！",
                                d.FriendlyName, NativeWin32.FormatDecimalGB(d.SizeBytes), d.Controller.VendorName),
                            "已确认锁定为您刚刚插入的设备，安全无误。");
                        return;
                    }
                }
            }

            RefreshDevices(-1);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == NativeWin32.WM_DEVICECHANGE)
            {
                int w = m.WParam.ToInt32();
                if (w == NativeWin32.DBT_DEVICEARRIVAL ||
                    w == NativeWin32.DBT_DEVICEREMOVECOMPLETE ||
                    w == NativeWin32.DBT_DEVNODES_CHANGED)
                {
                    if (_hotplugTimer != null && !_isRunning)
                    {
                        _hotplugTimer.Stop();
                        _hotplugTimer.Start();
                    }
                }
            }
        }

        private void RelaunchAsAdmin()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = Application.ExecutablePath;
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                if (_selectedDisk != null)
                {
                    psi.Arguments = string.Format("--auto-disk {0}", _selectedDisk.DiskNumber);
                }
                Process.Start(psi);
                Application.Exit();
            }
            catch (Exception ex)
            {
                MessageBox.Show("未能获取管理员权限：" + ex.Message + "\r\n提示：您仍可在普通权限下使用「模式二：深度满盘校验」和「模式三：测速与文件体检」。",
                    "提权已取消", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void OnGridHoveredPointChanged(ProbePointResult pt)
        {
            if (pt == null)
            {
                _lblHoverInfo.Text = "悬停格子查看：序号 / 偏移地址 / LBA / 读写延迟 / 异常原因（无损还原保护已开启）";
                _lblHoverInfo.ForeColor = ThemeColors.AccentCyan;
                return;
            }
            _lblHoverInfo.Text = string.Format("格子 #{0:D3} | 偏移 {1} (LBA {2:N0}) | 写 {3:F1}ms · 读 {4:F1}ms | {5}",
                pt.Index + 1,
                NativeWin32.FormatBytes(pt.OffsetBytes),
                pt.Lba,
                pt.WriteMs,
                pt.ReadMs,
                pt.Detail);
            if (pt.State == CellState.FailAllZero || pt.State == CellState.FailCorrupt || pt.State == CellState.FailIoError)
                _lblHoverInfo.ForeColor = Color.FromArgb(252, 165, 165);
            else if (pt.State == CellState.FailWrapped)
                _lblHoverInfo.ForeColor = Color.FromArgb(253, 186, 116);
            else if (pt.State == CellState.PassFast || pt.State == CellState.PassNormal)
                _lblHoverInfo.ForeColor = Color.FromArgb(110, 231, 183);
            else
                _lblHoverInfo.ForeColor = ThemeColors.AccentCyan;
        }

        private void OnStartOrStopClicked()
        {
            if (_isRunning)
            {
                _cancelRequested = true;
                _btnStartStop.Enabled = false;
                _lblProgressPhase.Text = "正在安全中止并无损还原数据，请勿拔出 U 盘...";
                return;
            }

            if (_selectedDisk == null)
            {
                MessageBox.Show("请先插入并选择一个需要检测的 USB 设备。", "未选择设备", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (_activeMode == 0)
            {
                if (!_isAdmin)
                {
                    DialogResult dr = MessageBox.Show(
                        "「模式一：576 点快速物理抽检」需要管理员权限以绕过 Windows 文件系统直接访问 U 盘物理扇区（与 ValiDrive 相同）。\r\n\r\n是否立即以管理员身份重启并自动选中当前 U 盘？",
                        "需要管理员权限", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (dr == DialogResult.Yes) RelaunchAsAdmin();
                    return;
                }
                StartQuick576Test(_selectedDisk);
            }
            else if (_activeMode == 1)
            {
                StartDeepScanTest(_selectedDisk);
            }
            else
            {
                StartSpeedHealthTest(_selectedDisk);
            }
        }

        private void SetRunningUI(bool running)
        {
            _isRunning = running;
            _cancelRequested = false;
            _cmbDevices.Enabled = !running;
            if (_cmbGridDensity != null) _cmbGridDensity.Enabled = !running;
            _btnRefresh.Enabled = !running;
            _btnPlugLock.Enabled = !running;
            _btnStartStop.Enabled = true;
            if (running)
            {
                _lastPct = 0;
                _smoothedTotalSec = -1;
                _runWatch.Reset();
                _runWatch.Start();
                _clockTimer.Start();
            }
            else
            {
                _clockTimer.Stop();
                _runWatch.Stop();
            }
            UpdateStartButtonLabel();
        }

        private void OnClockTimerTick()
        {
            if (!_isRunning) return;
            double elapsed = _runWatch.Elapsed.TotalSeconds;
            string elapsedStr = FormatStopwatch(elapsed);
            string etaPart = "";
            if (_smoothedTotalSec > 0)
            {
                double rem = Math.Max(0.0, _smoothedTotalSec - elapsed);
                etaPart = " · 剩余约 " + FormatStopwatch(rem);
            }
            else if (_lastPct > 2.0 && elapsed >= 2.0)
            {
                double estTotal = elapsed / (_lastPct / 100.0);
                double rem = Math.Max(0.0, estTotal - elapsed);
                etaPart = " · 剩余约 " + FormatStopwatch(rem);
            }
            _progressBar.CenterText = string.Format("{0:F0}%  |  已用 {1}{2}", _lastPct, elapsedStr, etaPart);
            if (_activeMode == 0 && _legendBar != null)
            {
                _legendBar.SetCounts(_livePassCnt, _liveSlowCnt, _liveWrapCnt, _liveBadCnt, _livePendCnt, elapsed);
            }
        }

        private void UpdateSmoothedEta(double workerEtaSec)
        {
            if (workerEtaSec < 0) return;
            double candidateTotal = _runWatch.Elapsed.TotalSeconds + workerEtaSec;
            if (_smoothedTotalSec <= 0)
                _smoothedTotalSec = candidateTotal;
            else
                _smoothedTotalSec = _smoothedTotalSec * 0.72 + candidateTotal * 0.28;
        }

        private static string FormatStopwatch(double sec)
        {
            if (sec < 0) sec = 0;
            int total = (int)Math.Floor(sec);
            int h = total / 3600;
            int m = (total % 3600) / 60;
            int s = total % 60;
            if (h > 0) return string.Format("{0:D2}:{1:D2}:{2:D2}", h, m, s);
            return string.Format("{0:D2}:{1:D2}", m, s);
        }

        private void SetVerdictBanner(Color bg, Color border, string title, string desc, string advice)
        {
            _cardVerdict.CardBackColor = bg;
            _cardVerdict.BorderColor = border;
            _progressBar.SurfaceBackColor = bg;
            _cardVerdict.Invalidate();
            _progressBar.Invalidate();
            _lblVerdictTitle.Text = title;
            _lblVerdictDesc.Text = desc;
            _lblVerdictAdvice.Text = advice;
        }

        private void StartQuick576Test(UsbDiskInfo disk)
        {
            int pointCount = GetSelectedQuickPointCount();
            _livePassCnt = 0; _liveSlowCnt = 0; _liveWrapCnt = 0; _liveBadCnt = 0; _livePendCnt = pointCount;
            SetRunningUI(true);
            _grid576.ResetGrid(pointCount);
            _legendBar.SetCounts(0, 0, 0, 0, pointCount, 0);
            _progressBar.Value = 0;
            _progressBar.FillColor = ThemeColors.AccentBlue;
            _progressBar.CenterText = "0%  |  已用 00:00";
            _statRealCap.Text = "检测中...";
            _statWriteSpeed.Text = "检测中...";
            _statReadSpeed.Text = "检测中...";
            _statLatency.Text = "检测中...";

            SetVerdictBanner(Color.FromArgb(18, 36, 66), ThemeColors.AccentBlue,
                string.Format("⚡ 正在执行 {0} 点绕过缓存抽检...", pointCount),
                string.Format("目标：磁盘 {0} ({1} · 标称 {2})。\r\n⚠️ 物理扇区校验进行中，请勿拔出 U 盘！结束后将自动无损还原所有原扇区。",
                    disk.DiskNumber, disk.FriendlyName, NativeWin32.FormatDecimalGB(disk.SizeBytes)),
                "阶段：1.读取备份 → 2.倒序直写 → 3.绕过缓存核验 → 4.无损还原");

            Thread worker = new Thread(delegate()
            {
                Quick576Summary res = UnbufferedTester.RunQuick576(
                    disk,
                    pointCount,
                    delegate(Quick576Progress q)
                    {
                        BeginInvoke(new Action(delegate
                        {
                            _lastPct = q.Percent;
                            _progressBar.Value = q.Percent;
                            UpdateSmoothedEta(q.EtaSec);
                            _lblProgressPhase.Text = q.Phase;
                            if (q.ActiveIndex >= 0 && q.Point != null)
                            {
                                _grid576.UpdatePoint(q.ActiveIndex, q.Point, q.ActiveIndex);
                            }
                            _livePassCnt = q.PassCount;
                            _liveSlowCnt = q.SlowCount;
                            _liveWrapCnt = q.WrapCount;
                            _liveBadCnt = q.BadCount;
                            _livePendCnt = q.PendingCount;
                            OnClockTimerTick();
                            if (q.AvgWriteMs > 0.01)
                            {
                                _statLatency.Text = string.Format("均写 {0:F1}ms / 均读 {1:F1}ms", q.AvgWriteMs, q.AvgReadMs);
                                if (pointCount >= 144 && q.AvgWriteMs >= 1500.0)
                                {
                                    _lblVerdictAdvice.ForeColor = ThemeColors.AccentAmber;
                                    _lblVerdictAdvice.Text = string.Format("💡 此盘单点随机写约 {0:F1} 秒（入门 TLC 慢盘特征），建议停止后在左侧「抽检精度」选「闪电 16 点」约 2 分钟出结论！", q.AvgWriteMs / 1000.0);
                                }
                            }
                        }));
                    },
                    delegate { return _cancelRequested; });

                BeginInvoke(new Action(delegate
                {
                    _lastQuick576 = res;
                    SetRunningUI(false);
                    ApplyQuick576Result(res);
                }));
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void ApplyQuick576Result(Quick576Summary res)
        {
            if (res.Points != null && res.Points.Length > 0)
            {
                _grid576.SetAllPoints(res.Points);
            }
            int passOk = res.PassFastCount + res.PassNormalCount;
            int failBad = res.FailZeroCount + res.FailCorruptCount + res.FailIoCount;
            _legendBar.SetCounts(passOk, res.PassSlowCount, res.FailWrappedCount, failBad, 0, res.ElapsedSeconds);

            _progressBar.Value = (res.Verdict == OverallVerdict.Error || res.Verdict == OverallVerdict.Cancelled) ? 0 : 100;
            _lblProgressPhase.Text = string.Format("检测结束 · 耗时 {0:F1} 秒 · 原扇区无损还原：{1}",
                res.ElapsedSeconds, res.RestoredCleanly ? "完成" : "无须/部分跳过");

            if (res.Verdict == OverallVerdict.PassGenuine)
            {
                _progressBar.FillColor = ThemeColors.AccentGreen;
                _progressBar.CenterText = "验证通过 100%";
                SetVerdictBanner(Color.FromArgb(12, 54, 42), ThemeColors.AccentGreen,
                    "✅ " + res.Headline, res.Subtext, res.Advice);
                _statRealCap.ForeColor = ThemeColors.AccentGreenBright;
            }
            else if (res.Verdict == OverallVerdict.PassSlowWarning)
            {
                _progressBar.FillColor = ThemeColors.AccentAmber;
                _progressBar.CenterText = "足容但偏慢";
                SetVerdictBanner(Color.FromArgb(58, 42, 12), ThemeColors.AccentAmber,
                    "⚠️ " + res.Headline, res.Subtext, res.Advice);
                _statRealCap.ForeColor = ThemeColors.AccentAmber;
            }
            else if (res.Verdict == OverallVerdict.FailExpandedFake || res.Verdict == OverallVerdict.FailBadSectors || res.Verdict == OverallVerdict.FailWriteProtected)
            {
                _progressBar.FillColor = ThemeColors.AccentRed;
                _progressBar.CenterText = "检测未通过";
                SetVerdictBanner(Color.FromArgb(72, 18, 22), ThemeColors.AccentRed,
                    "❌ " + res.Headline, res.Subtext, res.Advice);
                _statRealCap.ForeColor = ThemeColors.AccentRed;
            }
            else
            {
                _progressBar.FillColor = ThemeColors.AccentAmber;
                _progressBar.CenterText = res.Verdict == OverallVerdict.Cancelled ? "已停止" : "异常";
                SetVerdictBanner(Color.FromArgb(46, 36, 18), ThemeColors.AccentAmber,
                    "ℹ️ " + res.Headline, res.Subtext, "请检查提示信息后重试。");
                _statRealCap.ForeColor = ThemeColors.TextSecondary;
            }

            if (res.EstimatedRealBytes > 0)
                _statRealCap.Text = string.Format("{0} ({1:F0} MB)", NativeWin32.FormatBytes(res.EstimatedRealBytes), res.EstimatedRealBytes / 1048576.0);
            else if (res.Verdict == OverallVerdict.FailExpandedFake)
                _statRealCap.Text = "0 MB (完全失效)";
            else
                _statRealCap.Text = "--";

            _statWriteSpeed.Text = res.SeqWriteMBs > 0.05 ? string.Format("{0:F1} MB/s", res.SeqWriteMBs) : "需格式化测速";
            _statReadSpeed.Text = res.SeqReadMBs > 0.05 ? string.Format("{0:F1} MB/s", res.SeqReadMBs) : "--";
            int totalFail = res.FailWrappedCount + res.FailZeroCount + res.FailCorruptCount + res.FailIoCount;
            _statLatency.Text = string.Format("写 {0:F1}ms / 坏点 {1}", res.AvgWriteMs, totalFail);
        }

        private void StartDeepScanTest(UsbDiskInfo disk)
        {
            DeepScanOptions opt = new DeepScanOptions();
            opt.StopOnFirstError = _chkStopOnFirst.Checked;
            opt.AutoCleanTemp = _chkAutoClean.Checked;
            int[] chunks = new int[] { 16, 32, 64, 128 };
            opt.ChunkSizeMB = chunks[Math.Max(0, Math.Min(3, _cmbChunkSize.SelectedIndex))];
            long[] limits = new long[] { 0, 4L * 1073741824L, 8L * 1073741824L, 16L * 1073741824L, 32L * 1073741824L };
            opt.MaxTestBytes = limits[Math.Max(0, Math.Min(4, _cmbTestLimit.SelectedIndex))];

            SetRunningUI(true);
            _deepVisual.ResetVisual();
            _txtDeepLog.Clear();
            _txtDeepLog.AppendText(string.Format("[开始] 目标：{0} ({1} · 剩余 {2}) | 单轮块 {3} MB | 模式：{4}\r\n",
                disk.PrimaryDriveLetter, disk.FriendlyName, NativeWin32.FormatBytes(disk.VolumeFreeBytes),
                opt.ChunkSizeMB, opt.StopOnFirstError ? "智能边界速停" : "完整 H2testw 压测"));

            _progressBar.Value = 0;
            _progressBar.FillColor = ThemeColors.AccentBlue;
            SetVerdictBanner(Color.FromArgb(18, 36, 66), ThemeColors.AccentBlue,
                "🔍 正在执行深度满盘无缓存校验...",
                string.Format("使用 FILE_FLAG_NO_BUFFERING 逐字节直写直读（不破坏盘内原有文件），正在验证 {0} 盘真实容量...", disk.PrimaryDriveLetter),
                "可随时点击「安全停止」，停止后会自动清理临时校验文件。");

            Thread worker = new Thread(delegate()
            {
                DeepScanSummary res = UnbufferedTester.RunDeepFullScan(
                    disk, opt,
                    delegate(DeepScanProgress p)
                    {
                        BeginInvoke(new Action(delegate
                        {
                            _lastPct = p.Percent;
                            _progressBar.Value = p.Percent;
                            _lblProgressPhase.Text = p.Phase;
                            OnClockTimerTick();
                            _deepVisual.PushProgress(p.SegmentIndex, p.SegmentState, p.CurrentWriteMBs, p.CurrentReadMBs);
                            if (p.VerifiedGoodBytes > 0)
                                _statRealCap.Text = NativeWin32.FormatBytes(p.VerifiedGoodBytes);
                            if (p.CurrentWriteMBs > 0.01)
                                _statWriteSpeed.Text = string.Format("{0:F1} MB/s", p.CurrentWriteMBs);
                            if (p.CurrentReadMBs > 0.01)
                                _statReadSpeed.Text = string.Format("{0:F1} MB/s", p.CurrentReadMBs);
                            if (!string.IsNullOrEmpty(p.LogLine))
                                _txtDeepLog.AppendText(p.LogLine + "\r\n");
                        }));
                    },
                    delegate { return _cancelRequested; });

                BeginInvoke(new Action(delegate
                {
                    _lastDeep = res;
                    SetRunningUI(false);
                    ApplyDeepResult(res);
                }));
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void ApplyDeepResult(DeepScanSummary res)
        {
            _progressBar.Value = (res.Verdict == OverallVerdict.PassGenuine) ? 100 : _progressBar.Value;
            _lblProgressPhase.Text = string.Format("深度校验结束 · 耗时 {0:F1} 秒", res.ElapsedSeconds);

            if (res.Verdict == OverallVerdict.PassGenuine)
            {
                _progressBar.FillColor = ThemeColors.AccentGreen;
                _progressBar.CenterText = "0 损坏 · 通过";
                SetVerdictBanner(Color.FromArgb(12, 54, 42), ThemeColors.AccentGreen,
                    "✅ " + res.Headline, res.Subtext, res.Advice);
                _statRealCap.ForeColor = ThemeColors.AccentGreenBright;
            }
            else if (res.Verdict == OverallVerdict.FailExpandedFake)
            {
                _progressBar.FillColor = ThemeColors.AccentRed;
                _progressBar.CenterText = "发现假容量/坏块";
                SetVerdictBanner(Color.FromArgb(72, 18, 22), ThemeColors.AccentRed,
                    "❌ " + res.Headline, res.Subtext, res.Advice);
                _statRealCap.ForeColor = ThemeColors.AccentRed;
            }
            else
            {
                _progressBar.FillColor = ThemeColors.AccentAmber;
                _progressBar.CenterText = res.Verdict == OverallVerdict.Cancelled ? "已停止" : "提示";
                SetVerdictBanner(Color.FromArgb(46, 36, 18), ThemeColors.AccentAmber,
                    "ℹ️ " + res.Headline, res.Subtext, "可随时重新开始。");
            }

            if (res.VerifiedGoodBytes > 0)
                _statRealCap.Text = string.Format("{0} ({1:F0} MB)", NativeWin32.FormatBytes(res.VerifiedGoodBytes), res.VerifiedGoodBytes / 1048576.0);
            if (res.AvgWriteMBs > 0.01) _statWriteSpeed.Text = string.Format("{0:F1} MB/s", res.AvgWriteMBs);
            if (res.AvgReadMBs > 0.01) _statReadSpeed.Text = string.Format("{0:F1} MB/s", res.AvgReadMBs);
            _statLatency.Text = string.Format("损坏块: {0}", res.CorruptBlocks);
            _txtDeepLog.AppendText(string.Format("[结束] {0} — {1}\r\n", res.Headline, res.Subtext));
        }

        private void StartSpeedHealthTest(UsbDiskInfo disk)
        {
            SetRunningUI(true);
            _progressBar.Value = 0;
            _progressBar.FillColor = ThemeColors.AccentBlue;
            _valBenchSeqW.Text = "测速中...";
            _valBenchSeqR.Text = "测速中...";
            _valBench4kW.Text = "测速中...";
            _valBench4kR.Text = "测速中...";
            _txtFileScanList.Text = "正在执行绕过缓存测速与现有文件全零损坏扫描，请稍候...";

            SetVerdictBanner(Color.FromArgb(18, 36, 66), ThemeColors.AccentBlue,
                "🚀 正在执行绕过缓存测速 & 文件体检...",
                string.Format("目标：{0} 盘 ({1})。测速完成后自动清理临时文件，随后只读抽检现有文件是否已静默变空。", disk.PrimaryDriveLetter, disk.FriendlyName),
                "本模式纯文件级安全操作，不修改任何原有用户文件。");

            Thread worker = new Thread(delegate()
            {
                SpeedHealthSummary res = UnbufferedTester.RunSpeedAndFileHealth(
                    disk,
                    delegate(string phase, double pct)
                    {
                        BeginInvoke(new Action(delegate
                        {
                            _lastPct = pct;
                            _progressBar.Value = pct;
                            _lblProgressPhase.Text = phase;
                            OnClockTimerTick();
                        }));
                    },
                    delegate { return _cancelRequested; });

                BeginInvoke(new Action(delegate
                {
                    _lastSpeed = res;
                    SetRunningUI(false);
                    ApplySpeedHealthResult(res);
                }));
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void ApplySpeedHealthResult(SpeedHealthSummary res)
        {
            if (!string.IsNullOrEmpty(res.ErrorMessage) && res.SpeedSkippedRaw)
            {
                _progressBar.Value = 0;
                _progressBar.CenterText = "RAW 未格式化";
                SetVerdictBanner(Color.FromArgb(46, 36, 18), ThemeColors.AccentAmber,
                    "⚠️ 无法对 RAW 未格式化盘执行文件测速", res.ErrorMessage,
                    "请切换到「⚡ 576 点快速抽检」直接检测物理扇区真实容量！");
                _txtFileScanList.Text = res.ErrorMessage;
                return;
            }

            _progressBar.Value = 100;
            _progressBar.FillColor = res.FilesSuspectZero > 0 || res.FoundDirectories.Count > 0 ? ThemeColors.AccentAmber : ThemeColors.AccentGreen;
            _progressBar.CenterText = "体检完成";
            _lblProgressPhase.Text = "测速与现有文件抽检已完成";

            _valBenchSeqW.Text = string.Format("{0:F1} MB/s", res.SeqWriteMBs);
            _valBenchSeqR.Text = string.Format("{0:F1} MB/s", res.SeqReadMBs);
            _valBench4kW.Text = string.Format("{0:F2} MB/s ({1:F0} IOPS)", res.Rand4KWriteMBs, res.Rand4KWriteIops);
            _valBench4kR.Text = string.Format("{0:F2} MB/s ({1:F0} IOPS)", res.Rand4KReadMBs, res.Rand4KReadIops);
            _lblBenchGrade.Text = "速度综合评级：" + res.SpeedGrade;

            _statWriteSpeed.Text = string.Format("{0:F1} MB/s", res.SeqWriteMBs);
            _statReadSpeed.Text = string.Format("{0:F1} MB/s", res.SeqReadMBs);
            _statLatency.Text = string.Format("可疑全零文件: {0}", res.FilesSuspectZero);

            _lblFileScanSummary.Text = string.Format("📂 现有文件体检：抽检 {0} 个 | 完好 {1} 个 | 疑似全零损坏 {2} 个 | FOUND 碎片目录 {3} 个",
                res.FilesScanned, res.FilesHealthy, res.FilesSuspectZero, res.FoundDirectories.Count);

            if (res.FilesSuspectZero > 0 || res.FoundDirectories.Count > 0)
            {
                SetVerdictBanner(Color.FromArgb(72, 18, 22), ThemeColors.AccentRed,
                    "⚠️ 现有文件发现静默损坏或坏表痕迹！",
                    string.Format("发现 {0} 个疑似全零/全FF损坏文件，{1} 个 FOUND 坏表碎片目录。顺序写 {2:F1} MB/s，读 {3:F1} MB/s。",
                        res.FilesSuspectZero, res.FoundDirectories.Count, res.SeqWriteMBs, res.SeqReadMBs),
                    "这是扩容假盘越界丢数据的典型症状！请立即抢救其他完好资料并做 576 点容量验真。");

                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                if (res.FoundDirectories.Count > 0)
                    sb.AppendLine("⚠️ 根目录发现文件系统损坏恢复目录：" + string.Join(", ", res.FoundDirectories.ToArray()));
                foreach (string f in res.SuspectFileList)
                    sb.AppendLine("❌ [疑似全零损坏] " + f);
                _txtFileScanList.Text = sb.ToString();
            }
            else
            {
                SetVerdictBanner(Color.FromArgb(12, 54, 42), ThemeColors.AccentGreen,
                    "✅ 测速完成 · 现有抽检文件正常",
                    string.Format("无缓存顺序写入 {0:F1} MB/s，顺序读取 {1:F1} MB/s（{2}）。已抽检 {3} 个现有文件，未发现全零静默损坏。",
                        res.SeqWriteMBs, res.SeqReadMBs, res.SpeedGrade, res.FilesScanned),
                    "注意：现有文件正常不代表空余空间足容，建议配合「576 点快速抽检」验证全盘真实物理容量。");

                _txtFileScanList.Text = res.FilesScanned == 0
                    ? "✅ 当前盘内没有 >= 4 KB 的用户文件，根目录也未见 FOUND.000 损坏碎片。"
                    : string.Format("✅ 已只读抽检 {0} 个现有文件（抽查文件头/中/尾字节），全部正常无全零损坏，且无 FOUND 坏表目录。", res.FilesScanned);
            }
        }

        private void ExportScreenshot()
        {
            try
            {
                string path = ReportExporter.SaveScreenshotEvidence(this);
                DialogResult dr = MessageBox.Show(
                    "高清窗口截图已保存至：\r\n" + path + "\r\n\r\n是否立即在资源管理器中定位该截图文件？",
                    "截图保存成功", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (dr == DialogResult.Yes)
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show("保存截图失败：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ExportTextReport()
        {
            try
            {
                string path = ReportExporter.SaveTextReport(_selectedDisk, _lastQuick576, _lastDeep, _lastSpeed);
                DialogResult dr = MessageBox.Show(
                    "完整中文体检/维权报告已导出至：\r\n" + path + "\r\n\r\n是否立即打开查看？",
                    "报告导出成功", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (dr == DialogResult.Yes)
                    Process.Start("notepad.exe", "\"" + path + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show("导出报告失败：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ShowShrinkAndAdviceDialog()
        {
            long realBytes = 0;
            if (_lastQuick576 != null && _lastQuick576.Verdict == OverallVerdict.FailExpandedFake && _lastQuick576.EstimatedRealBytes > 0)
                realBytes = _lastQuick576.EstimatedRealBytes;
            else if (_lastDeep != null && _lastDeep.Verdict == OverallVerdict.FailExpandedFake && _lastDeep.VerifiedGoodBytes > 0)
                realBytes = _lastDeep.VerifiedGoodBytes;

            string msg;
            if (realBytes > 0)
            {
                long realMB = realBytes / 1048576L;
                long safeMB = Math.Max(64, (long)(realMB * 0.94 / 64.0) * 64L);
                msg = string.Format(
                    "【扩容盘安全缩容参考方案】\r\n\r\n" +
                    "• 实测真实物理容量：约 {0} ({1} MB)\r\n" +
                    "• 建议安全分区大小：{2} MB（约 {3:F2} GB，已预留约 6% 边缘坏块缓冲余量）\r\n\r\n" +
                    "操作方法（仅建议无法退货时应急使用）：\r\n" +
                    "1. 优先强烈建议：直接拿本软件保存的「高清截图 + 中文报告」找电商商家退货维权！\r\n" +
                    "2. 若确实想留作小容量临时盘：以管理员运行 diskpart，选中对应 USB 磁盘 → clean → create partition primary size={2} → format fs=exfat quick，把后面的虚假容量留在「未分配」区域即可彻底隔离。\r\n\r\n" +
                    "⚠️ 警告：扩容盘多使用劣质黑片颗粒，即使缩容后也绝不可存放重要照片或唯一备份！",
                    NativeWin32.FormatBytes(realBytes), realMB, safeMB, safeMB / 1024.0);
            }
            else
            {
                msg =
                    "【买 U 盘避坑 & 验真三步法】\r\n\r\n" +
                    "1. 到手确认收货前，先看本软件顶部的「主控与硬件预判」：\r\n" +
                    "   若出现 General UDisk / Generic Flash Disk 或 048D:04D2、ABCD:1234 且标称 64G/128G+，几乎必为扩容假盘。\r\n" +
                    "2. 点击「576 点快速抽检」（约 1 分钟）：\r\n" +
                    "   全绿 = 真实足容；前绿后红/橙 = 扩容盘，软件还会自动二分精测出真实容量（精确到 MB）。\r\n" +
                    "3. 如已测出扩容假盘：\r\n" +
                    "   不要继续拷文件！直接点「保存高清截图证据」和「导出中文维权报告」找平台售后退货；\r\n" +
                    "   若无法退货，测完后再次点击本按钮即可获取自动计算好的「安全缩容分区大小」。";
            }

            MessageBox.Show(msg, "缩容参考与防坑指南", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
