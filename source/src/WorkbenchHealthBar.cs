using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Management;
using Microsoft.Win32.SafeHandles;

// 左侧健康概览：统计真实磁盘健康状态，加载中/无磁盘时如实显示
sealed class WorkbenchHealthBar : Control, IThemeAware
{
    readonly Font headFont = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold);
    readonly Font bodyFont = new Font("Microsoft YaHei UI", 8F);
    readonly Font tinyFont = new Font("Microsoft YaHei UI", 7.5F);
    int good, warn, bad, unknown, total;
    bool loading = true;
    string emptyText = "尚未读取磁盘列表";

    public WorkbenchHealthBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        Height = 64;
    }

    public void SetDisks(List<DiskItem> list)
    {
        good = warn = bad = unknown = 0;
        total = list == null ? 0 : list.Count;
        if (list != null)
        {
            foreach (DiskItem d in list) if (d != null) Bucket(d.Health);
        }
        loading = false;
        Height = PreferredHeight();
        Invalidate();
    }

    public void SetLoading()
    {
        loading = true;
        total = 0;
        good = warn = bad = unknown = 0;
        Height = PreferredHeight();
        Invalidate();
    }

    public void SetEmpty(string text)
    {
        loading = false;
        total = 0;
        good = warn = bad = unknown = 0;
        emptyText = string.IsNullOrEmpty(text) ? "尚未检测到物理磁盘" : text;
        Height = PreferredHeight();
        Invalidate();
    }

    static int MeasureHeight(Font f)
    {
        return TextRenderer.MeasureText("国", f).Height;
    }

    const TextFormatFlags SummaryFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;
    const string SummarySub = "仅统计体检结论，不含自动评分";
    int SummaryWidth { get { return Width - 24; } }
    int LegendHeight { get { return MeasureHeight(tinyFont) + 1; } }
    int BarHeight { get { return Math.Max(6, MeasureHeight(tinyFont) / 3); } }
    string SummaryCount { get { return loading ? "读取中" : "共 " + total + " 块"; } }
    int CountWidth { get { return TextRenderer.MeasureText(SummaryCount, bodyFont, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width; } }
    int SummaryTitleHeight()
    {
        // 用同一宽度预算分隔概览标题与右侧计数。
        int w = SummaryWidth - CountWidth - 12;
        if (w <= 40) return MeasureHeight(headFont);
        return TextRenderer.MeasureText("SMART 健康概览", headFont, new Size(w,0), SummaryFlags).Height + 2;
    }
    int SummarySubHeight()
    {
        return TextRenderer.MeasureText(SummarySub, tinyFont, new Size(SummaryWidth, 0), SummaryFlags).Height + 2;
    }
    bool TwoLegendRows()
    {
        int label = TextRenderer.MeasureText("无结论 " + total, tinyFont, new Size(int.MaxValue, 0), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
        return SummaryWidth / 4 < label + 16;
    }
    internal int PreferredHeight()
    {
        if (SummaryWidth < 40) return Height;
        int rows = TwoLegendRows() ? 2 : 1;
        return 6 + SummaryTitleHeight() + SummarySubHeight() + 4 + BarHeight + 5 + LegendHeight * rows + rows - 1 + 6;
    }

    void Bucket(string health)
    {
        // 四类严格互斥：健康=青绿、注意=橙、异常=珊瑚、无结论（含 SMART 不可用）=灰
        if (MainForm.HealthIsGood(health)) { good++; return; }
        if (MainForm.HealthIsCaution(health)) { warn++; return; }
        if (MainForm.HealthIsError(health)) { bad++; return; }
        unknown++;
    }

    public void ApplyTheme(bool dark)
    {
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        bool hc = SystemInformation.HighContrast;
        bool dark = ThemeManager.IsDark;
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        Rectangle box = new Rectangle(6, 2, Width - 12, Height - 4);
        if (box.Width < 40 || box.Height < 4) return;
        using (GraphicsPath path = MainForm.RoundPath(box, 9))
        {
            if (hc)
            {
                using (SolidBrush b = new SolidBrush(SystemColors.Window)) g.FillPath(b, path);
                using (Pen p = new Pen(SystemColors.WindowText)) g.DrawPath(p, path);
            }
            else
            {
                // 与概览卡同一套浅冷色玻璃底
                Color top = MainForm.BlendColor(ThemeManager.Surface, Cool(), dark ? 14 : 8);
                Color bottom = MainForm.BlendColor(ThemeManager.Surface, Cool(), dark ? 4 : 2);
                using (LinearGradientBrush lg = new LinearGradientBrush(
                    new Rectangle(0, 0, Math.Max(1, box.Width), Math.Max(1, box.Height)), top, bottom, 90f))
                    g.FillPath(lg, path);
                using (Pen p = new Pen(MainForm.BlendColor(ThemeManager.Border, Cool(), dark ? 26 : 18)))
                    g.DrawPath(p, path);
            }
        }

        Color muted = hc ? SystemColors.GrayText : ThemeManager.SubText;
        TextFormatFlags right = TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;

        if (SummaryWidth < 40) return;
        int x = box.X + 6;
        int legendW = SummaryWidth;
        int titleH = SummaryTitleHeight();
        int countW = CountWidth;
        int y = box.Y + 4;
        Rectangle title = new Rectangle(x + legendW - countW, y, countW, titleH);
        if (!hc)
        {
            using (SolidBrush accent = new SolidBrush(ThemeManager.Accent))
                g.FillRectangle(accent, new Rectangle(x, y + (titleH - 11) / 2, 3, 11));
        }
        Rectangle titleText = new Rectangle(x + 8, y, Math.Max(20, title.Left - x - 12), titleH);
        TextRenderer.DrawText(g, "SMART 健康概览", headFont, titleText,
            hc ? SystemColors.WindowText : ThemeManager.Accent, SummaryFlags);
        TextRenderer.DrawText(g, SummaryCount, bodyFont, title, hc ? SystemColors.WindowText : muted, right);
        Rectangle sub = new Rectangle(x, title.Bottom, legendW, SummarySubHeight());
        TextRenderer.DrawText(g, SummarySub, tinyFont, sub, hc ? SystemColors.WindowText : muted, SummaryFlags);
        if (loading || total == 0)
        {
            Rectangle msg = new Rectangle(x, sub.Bottom + 4, legendW, box.Bottom - sub.Bottom - 6);
            TextRenderer.DrawText(g, loading ? "正在读取磁盘列表 ..." : emptyText, bodyFont, msg,
                hc ? SystemColors.WindowText : muted, SummaryFlags);
            return;
        }
        bool twoRows = TwoLegendRows();
        int legendRows = twoRows ? 2 : 1;
        int legendH = LegendHeight;
        Rectangle bar = new Rectangle(x, sub.Bottom + 4, legendW, BarHeight);
        int legendTop = bar.Bottom + 5;
        using (GraphicsPath path = MainForm.RoundPath(bar, 3))
        using (SolidBrush b = new SolidBrush(hc ? SystemColors.ControlDark : Color.FromArgb(160, ThemeManager.Border)))
            g.FillPath(b, path);

        int sx = bar.X;
        int acc = 0;
        DrawSegment(g, bar, ref sx, ref acc, good, hc ? SystemColors.WindowText : GoodColor());
        DrawSegment(g, bar, ref sx, ref acc, warn, hc ? SystemColors.WindowText : WarnColor());
        DrawSegment(g, bar, ref sx, ref acc, bad, hc ? SystemColors.WindowText : BadColor());
        DrawSegment(g, bar, ref sx, ref acc, unknown, hc ? SystemColors.WindowText : muted);

        int cellW = legendW / (4 / legendRows);
        if (twoRows)
        {
            int row2 = legendTop + legendH + 1;
            DrawLegend(g, x, legendTop, cellW, hc, "正常", good, GoodColor(), muted);
            DrawLegend(g, x + cellW, legendTop, cellW, hc, "注意", warn, WarnColor(), muted);
            DrawLegend(g, x, row2, cellW, hc, "异常", bad, BadColor(), muted);
            DrawLegend(g, x + cellW, row2, cellW, hc, "无结论", unknown, muted, muted);
        }
        else
        {
            DrawLegend(g, x, legendTop, cellW, hc, "正常", good, GoodColor(), muted);
            DrawLegend(g, x + cellW, legendTop, cellW, hc, "注意", warn, WarnColor(), muted);
            DrawLegend(g, x + cellW * 2, legendTop, cellW, hc, "异常", bad, BadColor(), muted);
            DrawLegend(g, x + cellW * 3, legendTop, cellW, hc, "无结论", unknown, muted, muted);
        }
    }

    void DrawSegment(Graphics g, Rectangle bar, ref int sx, ref int acc, int count, Color color)
    {
        if (count <= 0 || total <= 0) return;
        acc += count;
        int boundary = bar.X + (int)Math.Round(bar.Width * (double)acc / total);
        int w = boundary - sx;
        if (w > 0)
        {
            Rectangle seg = new Rectangle(sx, bar.Y, Math.Max(1, w - 2), bar.Height);
            using (GraphicsPath path = MainForm.RoundPath(seg, 3))
            using (SolidBrush b = new SolidBrush(color)) g.FillPath(b, path);
        }
        sx = boundary;
    }

    void DrawLegend(Graphics g, int x, int y, int width, bool hc,
        string label, int count, Color color, Color muted)
    {
        int lineH = LegendHeight;
        int dot = Math.Max(5, (int)Math.Round(6 * (tinyFont.SizeInPoints / 7.5f)));
        using (SolidBrush b = new SolidBrush(hc ? SystemColors.WindowText : color))
            g.FillEllipse(b, x + 1, y + Math.Max(1, (lineH - dot) / 2), dot, dot);
        Rectangle textRect = new Rectangle(x + dot + 5, y, Math.Max(12, width - dot - 6), lineH);
        TextRenderer.DrawText(g, label + " " + count, tinyFont, textRect,
            hc ? SystemColors.WindowText : muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    static Color GoodColor() { return MainForm.GoodTone(); }
    static Color WarnColor() { return MainForm.WarnTone(); }
    static Color BadColor() { return MainForm.BadTone(); }
    static Color Cool() { return ThemeManager.IsDark ? Color.FromArgb(118, 190, 240) : Color.FromArgb(38, 108, 156); }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            headFont.Dispose();
            bodyFont.Dispose();
            tinyFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
