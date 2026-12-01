using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace UsbValidatorCN
{
    public static class ThemeColors
    {
        public static readonly Color BgWindow = Color.FromArgb(11, 17, 32);       // #0B1120
        public static readonly Color BgCard = Color.FromArgb(19, 28, 49);         // #131C31
        public static readonly Color BgTile = Color.FromArgb(26, 38, 64);         // #1A2640
        public static readonly Color BgInput = Color.FromArgb(15, 23, 42);        // #0F172A
        public static readonly Color BorderCard = Color.FromArgb(38, 53, 82);     // #263552
        public static readonly Color BorderBright = Color.FromArgb(59, 82, 122);

        public static readonly Color TextPrimary = Color.FromArgb(241, 245, 249); // #F1F5F9
        public static readonly Color TextSecondary = Color.FromArgb(148, 163, 184); // #94A3B8
        public static readonly Color TextMuted = Color.FromArgb(100, 116, 139);   // #64748B

        public static readonly Color AccentBlue = Color.FromArgb(59, 130, 246);   // #3B82F6
        public static readonly Color AccentBlueHover = Color.FromArgb(37, 99, 235);
        public static readonly Color AccentCyan = Color.FromArgb(56, 189, 248);   // #38BDF8
        public static readonly Color AccentGreen = Color.FromArgb(16, 185, 129);  // #10B981
        public static readonly Color AccentGreenBright = Color.FromArgb(52, 211, 153);
        public static readonly Color AccentAmber = Color.FromArgb(245, 158, 11);  // #F59E0B
        public static readonly Color AccentOrange = Color.FromArgb(249, 115, 22); // #F97316
        public static readonly Color AccentRed = Color.FromArgb(239, 68, 68);     // #EF4444

        public static readonly Color CellPending = Color.FromArgb(34, 47, 72);
        public static readonly Color CellWritten = Color.FromArgb(56, 189, 248);
        public static readonly Color CellPassFast = Color.FromArgb(16, 185, 129);
        public static readonly Color CellPassNormal = Color.FromArgb(52, 211, 153);
        public static readonly Color CellPassSlow = Color.FromArgb(245, 158, 11);
        public static readonly Color CellFailWrap = Color.FromArgb(249, 115, 22);
        public static readonly Color CellFailBad = Color.FromArgb(239, 68, 68);

        public static Color ColorForCell(CellState state)
        {
            switch (state)
            {
                case CellState.WrittenWaiting: return CellWritten;
                case CellState.PassFast: return CellPassFast;
                case CellState.PassNormal: return CellPassNormal;
                case CellState.PassSlow: return CellPassSlow;
                case CellState.FailWrapped: return CellFailWrap;
                case CellState.FailAllZero:
                case CellState.FailCorrupt:
                case CellState.FailIoError: return CellFailBad;
                default: return CellPending;
            }
        }

        public static GraphicsPath CreateRoundedRect(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = radius * 2;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;
            if (d <= 0)
            {
                path.AddRectangle(rect);
                return path;
            }
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    public class RoundedCardPanel : Panel
    {
        public int CornerRadius { get; set; }
        public Color CardBackColor { get; set; }
        public Color BorderColor { get; set; }
        public int BorderThickness { get; set; }

        public RoundedCardPanel()
        {
            CornerRadius = 10;
            CardBackColor = ThemeColors.BgCard;
            BorderColor = ThemeColors.BorderCard;
            BorderThickness = 1;
            BackColor = Color.Transparent;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = ThemeColors.CreateRoundedRect(rect, CornerRadius))
            using (SolidBrush br = new SolidBrush(CardBackColor))
            {
                e.Graphics.FillPath(br, path);
                if (BorderThickness > 0)
                {
                    using (Pen pen = new Pen(BorderColor, BorderThickness))
                    {
                        e.Graphics.DrawPath(pen, path);
                    }
                }
            }
            base.OnPaint(e);
        }
    }

    public class ModernButton : Button
    {
        public int CornerRadius { get; set; }
        public Color NormalColor { get; set; }
        public Color HoverColor { get; set; }
        public Color PressedColor { get; set; }
        public Color BorderCol { get; set; }
        private bool _hovering;
        private bool _pressing;

        public ModernButton()
        {
            CornerRadius = 8;
            NormalColor = ThemeColors.AccentBlue;
            HoverColor = ThemeColors.AccentBlueHover;
            PressedColor = Color.FromArgb(29, 78, 216);
            BorderCol = Color.Transparent;
            ForeColor = Color.White;
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hovering = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovering = false; _pressing = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _pressing = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressing = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color bg = NormalColor;
            Color fg = ForeColor;
            if (!Enabled)
            {
                bg = Color.FromArgb(30, 41, 59);
                fg = ThemeColors.TextMuted;
            }
            else if (_pressing) bg = PressedColor;
            else if (_hovering) bg = HoverColor;

            Color parentBg = Parent != null ? Parent.BackColor : ThemeColors.BgCard;
            if (parentBg == Color.Transparent) parentBg = ThemeColors.BgCard;
            using (SolidBrush clearBr = new SolidBrush(parentBg))
                e.Graphics.FillRectangle(clearBr, ClientRectangle);

            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = ThemeColors.CreateRoundedRect(rect, CornerRadius))
            using (SolidBrush br = new SolidBrush(bg))
            {
                e.Graphics.FillPath(br, path);
                if (BorderCol != Color.Transparent)
                {
                    using (Pen pen = new Pen(BorderCol, 1))
                        e.Graphics.DrawPath(pen, path);
                }
            }

            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    public class ModernProgressBar : Control
    {
        private double _value;
        public double Value
        {
            get { return _value; }
            set { _value = Math.Max(0, Math.Min(100, value)); Invalidate(); }
        }
        public Color FillColor { get; set; }
        public Color SurfaceBackColor { get; set; }
        public string CenterText { get; set; }

        public ModernProgressBar()
        {
            FillColor = ThemeColors.AccentBlue;
            SurfaceBackColor = Color.FromArgb(20, 32, 56);
            CenterText = "";
            Height = 24;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(SurfaceBackColor))
                e.Graphics.FillRectangle(bg, ClientRectangle);

            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            int rad = Math.Max(4, (Height - 2) / 2);
            using (GraphicsPath track = ThemeColors.CreateRoundedRect(rect, rad))
            using (SolidBrush trackBr = new SolidBrush(Color.FromArgb(14, 22, 38)))
            {
                e.Graphics.FillPath(trackBr, track);
                if (_value > 0.2)
                {
                    int fillW = Math.Max(Height, (int)(Width * (_value / 100.0)));
                    if (fillW > Width - 1) fillW = Width - 1;
                    Rectangle fillRect = new Rectangle(0, 0, fillW, Height - 1);
                    using (GraphicsPath fp = ThemeColors.CreateRoundedRect(fillRect, rad))
                    using (SolidBrush fb = new SolidBrush(FillColor))
                    {
                        e.Graphics.FillPath(fb, fp);
                    }
                }
                using (Pen pen = new Pen(ThemeColors.BorderCard, 1))
                    e.Graphics.DrawPath(pen, track);
            }

            string label = string.IsNullOrEmpty(CenterText) ? string.Format("{0:F0}%", _value) : CenterText;
            TextRenderer.DrawText(e.Graphics, label, Font, ClientRectangle, ThemeColors.TextPrimary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    public class GridLegendBar : Control
    {
        public int CountOk { get; set; }
        public int CountSlow { get; set; }
        public int CountWrap { get; set; }
        public int CountBad { get; set; }
        public int CountPending { get; set; }
        public double ElapsedSeconds { get; set; }

        public GridLegendBar()
        {
            CountPending = 576;
            BackColor = ThemeColors.BgCard;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void SetCounts(int ok, int slow, int wrap, int bad, int pending, double elapsedSec)
        {
            CountOk = ok; CountSlow = slow; CountWrap = wrap; CountBad = bad; CountPending = pending; ElapsedSeconds = elapsedSec;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(ThemeColors.BgCard))
                g.FillRectangle(bg, ClientRectangle);

            int box = Math.Max(10, Height - 12);
            int yBox = (Height - box) / 2;
            int x = 2;

            x = DrawItem(g, x, yBox, box, ThemeColors.CellPassFast, string.Format("正常: {0}", CountOk));
            x = DrawItem(g, x, yBox, box, ThemeColors.CellPassSlow, string.Format("偏慢: {0}", CountSlow));
            x = DrawItem(g, x, yBox, box, ThemeColors.CellFailWrap, string.Format("回绕假盘: {0}", CountWrap));
            x = DrawItem(g, x, yBox, box, ThemeColors.CellFailBad, string.Format("全零/坏块: {0}", CountBad));
            if (ElapsedSeconds > 0.05)
                x = DrawItem(g, x, yBox, box, ThemeColors.AccentCyan, string.Format("耗时: {0:F1}s", ElapsedSeconds));
            else
                x = DrawItem(g, x, yBox, box, ThemeColors.CellPending, string.Format("待检: {0}", CountPending));
        }

        private int DrawItem(Graphics g, int x, int yBox, int box, Color color, string text)
        {
            using (GraphicsPath p = ThemeColors.CreateRoundedRect(new Rectangle(x, yBox, box, box), 3))
            using (SolidBrush br = new SolidBrush(color))
                g.FillPath(br, p);

            Size sz = TextRenderer.MeasureText(g, text, Font, new Size(400, Height), TextFormatFlags.NoPadding);
            Rectangle tr = new Rectangle(x + box + 5, 0, sz.Width + 6, Height);
            TextRenderer.DrawText(g, text, Font, tr, ThemeColors.TextSecondary, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            return tr.Right + 12;
        }
    }

    public class Grid576Control : Control
    {
        private int _cols = 24;
        private int _rows = 24;
        private ProbePointResult[] _points;
        private int _hoveredIdx = -1;
        private int _activeIdx = -1;
        private Rectangle _gridBounds;
        private float _cellStepX;
        private float _cellStepY;

        public event Action<ProbePointResult> HoveredPointChanged;

        public int TotalCells { get { return _cols * _rows; } }

        public Grid576Control()
        {
            _points = new ProbePointResult[_cols * _rows];
            ResetGrid(576);
            BackColor = ThemeColors.BgCard;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void ResetGrid(int count)
        {
            if (count == 16) { _cols = 4; _rows = 4; }
            else if (count == 36) { _cols = 6; _rows = 6; }
            else if (count == 144) { _cols = 12; _rows = 12; }
            else { _cols = 24; _rows = 24; }
            _points = new ProbePointResult[_cols * _rows];
            for (int i = 0; i < _points.Length; i++)
            {
                _points[i] = new ProbePointResult();
                _points[i].Index = i;
                _points[i].State = CellState.Pending;
            }
            _activeIdx = -1;
            _hoveredIdx = -1;
            Invalidate();
        }

        public void ResetGrid()
        {
            ResetGrid(_cols * _rows);
        }

        public void UpdatePoint(int index, ProbePointResult pt, int activeIndex)
        {
            if (index >= 0 && index < _points.Length && pt != null)
            {
                _points[index] = pt;
            }
            _activeIdx = activeIndex;
            Invalidate();
        }

        public void SetAllPoints(ProbePointResult[] pts)
        {
            if (pts == null || pts.Length == 0) return;
            if (pts.Length != _cols * _rows) ResetGrid(pts.Length);
            for (int i = 0; i < Math.Min(pts.Length, _points.Length); i++)
            {
                _points[i] = pts[i];
            }
            _activeIdx = -1;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (SolidBrush bg = new SolidBrush(ThemeColors.BgInput))
            using (GraphicsPath bgPath = ThemeColors.CreateRoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), 8))
            {
                g.FillPath(bg, bgPath);
                using (Pen border = new Pen(ThemeColors.BorderCard, 1))
                    g.DrawPath(border, bgPath);
            }

            int padX = Math.Max(12, Width / 55);
            int padTop = Math.Max(22, Height / 18);
            int padBottom = Math.Max(22, Height / 18);
            int availW = Math.Max(48, Width - padX * 2);
            int availH = Math.Max(48, Height - padTop - padBottom);
            _gridBounds = new Rectangle(padX, padTop, availW, availH);

            _cellStepX = (float)availW / _cols;
            _cellStepY = (float)availH / _rows;
            float gap = Math.Max(2.0f, Math.Min(_cellStepX, _cellStepY) * (_cols == 12 ? 0.14f : 0.16f));

            Rectangle topBar = new Rectangle(padX, 2, availW, padTop - 2);
            TextRenderer.DrawText(g, "0% 盘头", Font, topBar, ThemeColors.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "50% 中部", Font, topBar, ThemeColors.TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "100% 盘尾", Font, topBar, ThemeColors.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);

            int total = _cols * _rows;
            for (int i = 0; i < total; i++)
            {
                int r = i / _cols;
                int c = i % _cols;
                float x = padX + c * _cellStepX + gap * 0.5f;
                float y = padTop + r * _cellStepY + gap * 0.5f;
                float w = Math.Max(2f, _cellStepX - gap);
                float h = Math.Max(2f, _cellStepY - gap);

                Color fill = ThemeColors.ColorForCell(_points[i].State);
                Rectangle cellRect = new Rectangle((int)Math.Round(x), (int)Math.Round(y), (int)Math.Round(w), (int)Math.Round(h));

                int tileRadius = _cols <= 6 ? 8 : (_cols == 12 ? 4 : 2);
                using (GraphicsPath cp = ThemeColors.CreateRoundedRect(cellRect, tileRadius))
                using (SolidBrush cb = new SolidBrush(fill))
                {
                    g.FillPath(cb, cp);
                }

                // For large 4x4 (16 pts) or 6x6 (36 pts) tiles, print crisp point number + GB offset inside each tile!
                if (_cols <= 6 && cellRect.Width >= 42 && cellRect.Height >= 28)
                {
                    string lbl = _points[i].OffsetBytes > 0
                        ? string.Format("#{0}\r\n{1}", i + 1, NativeWin32.FormatBytes(_points[i].OffsetBytes))
                        : string.Format("#{0}", i + 1);
                    TextRenderer.DrawText(g, lbl, Font, cellRect, ThemeColors.TextPrimary,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }

                if (i == _activeIdx)
                {
                    using (Pen ap = new Pen(Color.White, 2f))
                        g.DrawRectangle(ap, cellRect);
                }
                else if (i == _hoveredIdx)
                {
                    using (Pen hp = new Pen(Color.FromArgb(248, 250, 252), 2f))
                        g.DrawRectangle(hp, cellRect.X - 1, cellRect.Y - 1, cellRect.Width + 2, cellRect.Height + 2);
                }
            }

            Rectangle botBar = new Rectangle(padX, Height - padBottom, availW, padBottom - 2);
            string cap = string.Format("{0}×{1} = {2} 物理抽检分布图（4KB 单页无缓存直测 · 悬停查看单点详情）", _cols, _rows, total);
            TextRenderer.DrawText(g, cap, Font, botBar, ThemeColors.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = HitTest(e.X, e.Y);
            if (idx != _hoveredIdx)
            {
                _hoveredIdx = idx;
                Invalidate();
                if (HoveredPointChanged != null)
                {
                    HoveredPointChanged(idx >= 0 && idx < _points.Length ? _points[idx] : null);
                }
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoveredIdx != -1)
            {
                _hoveredIdx = -1;
                Invalidate();
                if (HoveredPointChanged != null) HoveredPointChanged(null);
            }
        }

        private int HitTest(int x, int y)
        {
            if (!_gridBounds.Contains(x, y) || _cellStepX <= 0 || _cellStepY <= 0) return -1;
            int c = (int)((x - _gridBounds.X) / _cellStepX);
            int r = (int)((y - _gridBounds.Y) / _cellStepY);
            if (c < 0 || c >= _cols || r < 0 || r >= _rows) return -1;
            return r * _cols + c;
        }
    }

    public class DeepScanVisualControl : Control
    {
        private readonly CellState[] _segments = new CellState[240];
        private readonly List<double> _writeSamples = new List<double>();
        private readonly List<double> _readSamples = new List<double>();

        public DeepScanVisualControl()
        {
            BackColor = ThemeColors.BgCard;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void ResetVisual()
        {
            for (int i = 0; i < _segments.Length; i++) _segments[i] = CellState.Pending;
            _writeSamples.Clear();
            _readSamples.Clear();
            Invalidate();
        }

        public void PushProgress(int segmentIdx, CellState state, double writeMBs, double readMBs)
        {
            if (segmentIdx >= 0 && segmentIdx < _segments.Length)
            {
                // Fill up to segmentIdx for smooth bar
                for (int i = 0; i <= segmentIdx; i++)
                {
                    if (_segments[i] == CellState.Pending || (_segments[i] == CellState.WrittenWaiting && state != CellState.WrittenWaiting))
                        _segments[i] = state;
                }
                _segments[segmentIdx] = state;
            }
            if (writeMBs > 0.01)
            {
                _writeSamples.Add(writeMBs);
                if (_writeSamples.Count > 120) _writeSamples.RemoveAt(0);
            }
            if (readMBs > 0.01)
            {
                _readSamples.Add(readMBs);
                if (_readSamples.Count > 120) _readSamples.RemoveAt(0);
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (SolidBrush bg = new SolidBrush(ThemeColors.BgInput))
            using (GraphicsPath bgPath = ThemeColors.CreateRoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), 8))
            {
                g.FillPath(bg, bgPath);
                using (Pen border = new Pen(ThemeColors.BorderCard, 1))
                    g.DrawPath(border, bgPath);
            }

            int pad = Math.Max(12, Width / 52);
            int lblH = Math.Max(18, (int)(Font.GetHeight(g) + 4));
            int barTop = lblH + 4;
            int barH = Math.Max(20, Height / 9);
            int barW = Math.Max(40, Width - pad * 2);

            TextRenderer.DrawText(g, "全盘剩余空间校验分布图 (0% → 100%)", Font, new Rectangle(pad, 2, barW, lblH), ThemeColors.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

            // Draw 240 segments
            float segW = (float)barW / _segments.Length;
            for (int i = 0; i < _segments.Length; i++)
            {
                Color c = ThemeColors.ColorForCell(_segments[i]);
                using (SolidBrush br = new SolidBrush(c))
                {
                    g.FillRectangle(br, pad + i * segW, barTop, Math.Max(1f, segW + 0.5f), barH);
                }
            }
            using (Pen bp = new Pen(ThemeColors.BorderCard, 1))
                g.DrawRectangle(bp, pad, barTop, barW, barH);

            // Speed curve area
            int chartHeaderY = barTop + barH + 8;
            int chartTop = chartHeaderY + lblH + 8;
            int chartH = Math.Max(50, Height - chartTop - 12);
            int yAxisW = Math.Max(38, Width / 15);
            Rectangle chartRect = new Rectangle(pad + yAxisW, chartTop, Math.Max(60, Width - pad * 2 - yAxisW), chartH);

            Rectangle hdrRect = new Rectangle(pad, chartHeaderY, barW, lblH);
            TextRenderer.DrawText(g, "实时绕过缓存速度曲线 (MB/s)", Font, hdrRect, ThemeColors.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            Size readSz = TextRenderer.MeasureText(g, "● 读取", Font);
            Rectangle readLblRect = new Rectangle(hdrRect.Right - readSz.Width, chartHeaderY, readSz.Width, lblH);
            Size writeSz = TextRenderer.MeasureText(g, "● 写入", Font);
            Rectangle writeLblRect = new Rectangle(readLblRect.Left - writeSz.Width - 10, chartHeaderY, writeSz.Width, lblH);
            TextRenderer.DrawText(g, "● 写入", Font, writeLblRect, ThemeColors.AccentGreen, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "● 读取", Font, readLblRect, ThemeColors.AccentCyan, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);

            double maxVal = 20.0;
            foreach (double v in _writeSamples) if (v > maxVal) maxVal = v;
            foreach (double v in _readSamples) if (v > maxVal) maxVal = v;
            maxVal = Math.Ceiling(maxVal / 10.0) * 10.0;

            using (Pen gridPen = new Pen(Color.FromArgb(30, 44, 70), 1))
            {
                for (int k = 0; k <= 3; k++)
                {
                    int y = chartRect.Top + (int)(chartRect.Height * (1.0 - k / 3.0));
                    g.DrawLine(gridPen, chartRect.Left, y, chartRect.Right, y);
                    string lbl = string.Format("{0:F0}", maxVal * k / 3.0);
                    TextRenderer.DrawText(g, lbl, Font, new Rectangle(pad, y - lblH / 2, yAxisW - 4, lblH), ThemeColors.TextMuted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                }
                g.DrawRectangle(gridPen, chartRect);
            }

            DrawSeries(g, chartRect, _writeSamples, maxVal, ThemeColors.AccentGreen);
            DrawSeries(g, chartRect, _readSamples, maxVal, ThemeColors.AccentCyan);
        }

        private void DrawSeries(Graphics g, Rectangle rect, List<double> samples, double maxVal, Color color)
        {
            if (samples.Count < 2) return;
            PointF[] pts = new PointF[samples.Count];
            for (int i = 0; i < samples.Count; i++)
            {
                float x = rect.Left + (float)i / Math.Max(1, samples.Count - 1) * rect.Width;
                float y = rect.Bottom - (float)Math.Min(1.0, samples[i] / maxVal) * rect.Height;
                pts[i] = new PointF(x, y);
            }
            using (Pen p = new Pen(color, 2f))
                g.DrawLines(p, pts);
        }
    }
}
