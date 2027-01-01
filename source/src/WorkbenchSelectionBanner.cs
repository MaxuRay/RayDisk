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

// 左侧选盘标识：当前选中磁盘的编号、型号、接口与信任状态
sealed class WorkbenchSelectionBanner : Control, IThemeAware
{
    readonly Font tagFont = new Font("Microsoft YaHei UI", 8F, FontStyle.Bold);
    readonly Font bodyFont = new Font("Microsoft YaHei UI", 8.8F);
    DiskItem disk;
    string message = "尚未选择磁盘";

    public WorkbenchSelectionBanner()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        Height = 48;
    }

    public void SetDisk(DiskItem d)
    {
        disk = d;
        if (d == null) message = "尚未选择磁盘";
        Height = PreferredHeight();
        Invalidate();
    }

    const TextFormatFlags BannerFlags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
    Rectangle tagBox, firstBox, secondBox;
    string firstLine, secondLine;
    internal int PreferredHeight()
    {
        int w = Width - 16;
        Size tagSize = TextRenderer.MeasureText(disk == null ? "提示" : "已选", tagFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        int tagW = tagSize.Width + 8;
        if (w <= tagW + 10) return Height;
        int lineW = w - tagW - 6;
        firstLine = disk == null ? message : "磁盘 " + disk.NumberText + " · " + disk.DisplayName;
        secondLine = disk == null ? "" : disk.BusText + " · 盘符 " + disk.DriveLabels +
            (disk.White ? " · 已信任" : " · 未加白名单");
        Size line = TextRenderer.MeasureText(firstLine, bodyFont, new Size(lineW, 0), BannerFlags);
        if (line.Width > lineW)
        {
            firstLine = MainForm.WrapToWidth(firstLine, bodyFont, lineW - 2);
            line = TextRenderer.MeasureText(firstLine, bodyFont, new Size(lineW, 0), BannerFlags);
        }
        int firstH = Math.Max(tagSize.Height + 4, line.Height + 2);
        tagBox = new Rectangle(9, 6, tagW, tagSize.Height + 4);
        firstBox = new Rectangle(tagBox.Right + 6, 7, lineW, firstH);
        int secondH = disk == null ? 0 : TextRenderer.MeasureText(secondLine, bodyFont, new Size(w, 0), BannerFlags).Height + 2;
        secondBox = new Rectangle(9, firstBox.Bottom + 1, w, secondH);
        return secondBox.Bottom + 7;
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
        Rectangle box = new Rectangle(0, 2, Math.Max(10, Width - 1), Math.Max(10, Height - 6));
        using (GraphicsPath path = MainForm.RoundPath(box, 8))
        {
            if (hc)
            {
                using (SolidBrush b = new SolidBrush(SystemColors.Window)) g.FillPath(b, path);
                using (Pen p = new Pen(SystemColors.WindowText)) g.DrawPath(p, path);
            }
            else
            {
                Color top = MainForm.BlendColor(ThemeManager.Surface, ThemeManager.Accent, dark ? 18 : 10);
                Color bottom = MainForm.BlendColor(ThemeManager.Surface, ThemeManager.Accent, dark ? 6 : 3);
                using (LinearGradientBrush lg = new LinearGradientBrush(
                    new Rectangle(0, 0, Math.Max(1, box.Width), Math.Max(1, box.Height)), top, bottom, 90f))
                    g.FillPath(lg, path);
                using (Pen p = new Pen(MainForm.BlendColor(ThemeManager.Border, ThemeManager.Accent, dark ? 28 : 18)))
                    g.DrawPath(p, path);
                using (SolidBrush accent = new SolidBrush(ThemeManager.Accent))
                    g.FillRectangle(accent, new Rectangle(box.X + 1, box.Y + 1, 3, Math.Max(2, box.Height - 2)));
            }
        }

        Color textColor = hc ? SystemColors.WindowText : ThemeManager.Text;
        Color muted = hc ? SystemColors.GrayText : ThemeManager.SubText;
        Rectangle tag = tagBox;
        if (!hc)
        {
            using (GraphicsPath path = MainForm.RoundPath(tag, 5))
            using (SolidBrush b = new SolidBrush(ThemeManager.Accent))
                g.FillPath(b, path);
        }
        TextRenderer.DrawText(g, disk == null ? "提示" : "已选", tagFont, tag,
            hc ? SystemColors.WindowText : ContrastText(ThemeManager.Accent),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        TextRenderer.DrawText(g, firstLine, bodyFont, firstBox, disk == null ? muted : textColor, BannerFlags);
        if (disk != null) TextRenderer.DrawText(g, secondLine, bodyFont, secondBox, muted, BannerFlags);
    }

    static Color ContrastText(Color c)
    {
        double lum = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
        return lum > 150 ? Color.FromArgb(40, 26, 16) : Color.White;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tagFont.Dispose();
            bodyFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
