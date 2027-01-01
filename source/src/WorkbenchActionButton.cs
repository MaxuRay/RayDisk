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

// 工作台操作按钮：暖橙主操作 + 珊瑚色安全弹出，禁用/焦点/深浅色都由本类自绘
sealed class WorkbenchActionButton : Button, IThemeAware
{
    public enum Kind { Normal, Primary, Danger }

    readonly Kind kind;
    bool hover, press;

    public WorkbenchActionButton(string text, Kind kind)
    {
        this.kind = kind;
        Text = text;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    public void ApplyTheme(bool dark)
    {
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        hover = false;
        press = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) press = true;
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        press = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { press = true; Invalidate(); }
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { press = false; Invalidate(); }
        base.OnKeyUp(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        press = false;
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        hover = false;
        press = false;
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        bool hc = SystemInformation.HighContrast;
        Color fill, fore, border;
        if (!Enabled)
        {
            fill = hc ? SystemColors.Control : MainForm.BlendColor(ThemeManager.ButtonBack, ThemeManager.Surface, 60);
            fore = hc ? SystemColors.GrayText : ThemeManager.SubText;
            border = hc ? SystemColors.ControlDark : ThemeManager.Border;
        }
        else if (hc)
        {
            if (kind == Kind.Primary || kind == Kind.Danger)
            {
                fill = SystemColors.Highlight;
                fore = SystemColors.HighlightText;
            }
            else
            {
                fill = SystemColors.Control;
                fore = SystemColors.ControlText;
            }
            border = SystemColors.ControlText;
        }
        else
        {
            if (kind == Kind.Primary)
            {
                fill = ThemeManager.Accent;
                fore = ContrastText(fill);
                border = MainForm.BlendColor(fill, Color.Black, 18);
            }
            else if (kind == Kind.Danger)
            {
                fore = Coral();
                fill = MainForm.BlendColor(ThemeManager.Surface, fore, ThemeManager.IsDark ? 12 : 7);
                border = MainForm.BlendColor(ThemeManager.Surface, fore, 35);
            }
            else
            {
                fill = ThemeManager.ButtonBack;
                fore = ThemeManager.Text;
                border = ThemeManager.Border;
            }
            if (hover) fill = MainForm.BlendColor(fill, fore, 6);
            if (press) fill = MainForm.BlendColor(fill, Color.Black, 14);
        }

        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        Rectangle box = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        WorkbenchHeroCard parent = Parent as WorkbenchHeroCard;
        g.Clear(hc ? SystemColors.Window : parent == null ? ThemeManager.Surface : parent.ActionBackdrop(Top + Height / 2));
        int radius = Math.Max(9, Math.Min(16, Height / 3));
        using (GraphicsPath path = MainForm.RoundPath(box, radius))
        {
            if (Enabled && !hc && !press)
            {
                Color top = MainForm.BlendColor(fill, Color.White, ThemeManager.IsDark ? 7 : 4);
                Color bottom = MainForm.BlendColor(fill, Color.Black, ThemeManager.IsDark ? 6 : 2);
                using (Brush face = new LinearGradientBrush(box, top, bottom, 85F)) g.FillPath(face, path);
                if (Width > radius * 2)
                    using (Pen shine = new Pen(Color.FromArgb(ThemeManager.IsDark ? 52 : 112, Color.White)))
                        g.DrawLine(shine, radius, 1, Width - radius, 1);
            }
            else using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, path);
            using (Pen p = new Pen(border)) g.DrawPath(p, path);
        }

        Rectangle tr = new Rectangle(4, 0, Math.Max(4, Width - 8), Height);
        TextRenderer.DrawText(g, Text, Font, tr, fore,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g,
                new Rectangle(3, 3, Math.Max(1, Width - 7), Math.Max(1, Height - 7)), fore, fill);
    }

    static Color Coral()
    {
        return ThemeManager.IsDark ? Color.FromArgb(255, 143, 112) : Color.FromArgb(166, 49, 33);
    }

    static Color ContrastText(Color c)
    {
        double lum = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
        return lum > 150 ? Color.FromArgb(40, 26, 16) : Color.White;
    }
}
