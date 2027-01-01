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

partial class WorkbenchHeroCard
{
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        bool hc = SystemInformation.HighContrast;
        if (Width <= 8 || Height <= 8) return;

        Rectangle box = new Rectangle(0, 0, Width - 1, Height - 1);
        using (GraphicsPath path = RoundPath(box, 10))
        {
            if (hc)
            {
                using (SolidBrush b = new SolidBrush(SystemColors.Window)) g.FillPath(b, path);
                using (Pen p = new Pen(SystemColors.WindowText)) g.DrawPath(p, path);
            }
            else
            {
                // 浅冷色玻璃底：冷蓝青打底，品牌橙只留在细线与主按钮上，危险色留给珊瑚色按钮
                Color top = MixColor(ThemeManager.Surface, CoolTone(), ThemeManager.IsDark ? 14 : 8);
                Color bottom = MixColor(ThemeManager.Surface, CoolTone(), ThemeManager.IsDark ? 4 : 2);
                Rectangle fillRect = new Rectangle(box.X, box.Y, Math.Max(2, box.Width), Math.Max(2, box.Height));
                using (LinearGradientBrush fill = new LinearGradientBrush(fillRect, top, bottom, 90f))
                    g.FillPath(fill, path);
                using (Pen p = new Pen(MixColor(ThemeManager.Border, CoolTone(), ThemeManager.IsDark ? 26 : 18)))
                    g.DrawPath(p, path);
                using (Pen shine = new Pen(ThemeManager.GlassHighlight))
                    g.DrawLine(shine, box.X + 12, box.Y + 1, box.Right - 12, box.Y + 1);
                using (SolidBrush accent = new SolidBrush(ThemeManager.Accent))
                    g.FillRectangle(accent, new Rectangle(1, 12, 4, Math.Max(18, Height - 24)));
            }
        }

        Color textColor = hc ? SystemColors.WindowText : ThemeManager.Text;
        Color muted = hc ? SystemColors.GrayText : ThemeManager.SubText;
        TextFormatFlags leftFlags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
        TextFormatFlags wrapFlags = TextFormatFlags.Left | TextFormatFlags.NoPrefix |
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding;
        TextFormatFlags centerFlags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;

        if (!hc)
        {
            int dotY = rectEyebrow.Y + Math.Max(0, (rectEyebrow.Height - 10) / 2);
            using (GraphicsPath mark = RoundPath(new Rectangle(rectEyebrow.X - 10, dotY, 5, 10), 2))
            using (SolidBrush accent = new SolidBrush(ThemeManager.Accent))
                g.FillPath(accent, mark);
        }
        TextRenderer.DrawText(g, DeviceState(), eyebrowFont, rectEyebrow,
            hc ? SystemColors.WindowText : ThemeManager.Accent, leftFlags);
        DrawBadge(g, rectBadge, BadgeText(), BadgeTone(), hc);

        DrawNumberTile(g, hc);
        TextRenderer.DrawText(g, string.IsNullOrEmpty(titleWrapped) ? TitleText() : titleWrapped,
            titleFontUsed == null ? titleFont : titleFontUsed,
            rectTitle, textColor, wrapFlags);
        TextRenderer.DrawText(g, string.IsNullOrEmpty(subtitleWrapped) ? SubtitleText() : subtitleWrapped,
            subFont, rectSub, muted, wrapFlags);

        DrawCapacityRing(g, hc, muted, centerFlags);
        DrawHealthBlock(g, hc, muted, textColor, leftFlags);

        using (Pen p = new Pen(hc ? SystemColors.ControlDark : ThemeManager.Border))
            g.DrawLine(p, rectActionLine.Left, rectActionLine.Y, rectActionLine.Right, rectActionLine.Y);
        if (!hc)
        {
            using (SolidBrush accent = new SolidBrush(ThemeManager.Accent))
                g.FillRectangle(accent, new Rectangle(rectActionLine.X, rectActionLine.Y - 1, 36, 3));
        }
    }

    void DrawBadge(Graphics g, Rectangle r, string text, Tone tone, bool hc)
    {
        if (r.Width < 20) return;
        Color toneColor = hc ? SystemColors.Highlight : ToneColor(tone);
        using (GraphicsPath path = RoundPath(r, Math.Min(9, r.Height / 2)))
        {
            if (hc)
            {
                using (SolidBrush fill = new SolidBrush(SystemColors.Highlight)) g.FillPath(fill, path);
                using (Pen pen = new Pen(SystemColors.WindowText)) g.DrawPath(pen, path);
            }
            else
            {
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(ThemeManager.IsDark ? 46 : 24, toneColor)))
                    g.FillPath(fill, path);
                using (Pen pen = new Pen(Color.FromArgb(ThemeManager.IsDark ? 170 : 130, toneColor)))
                    g.DrawPath(pen, path);
            }
        }
        TextRenderer.DrawText(g, text, badgeFont, r,
            hc ? SystemColors.HighlightText : toneColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }

    void DrawNumberTile(Graphics g, bool hc)
    {
        Rectangle r = rectNumTile;
        if (r.Width <= 8) return;
        Tone tone = HealthTone();
        if (hc)
        {
            using (SolidBrush b = new SolidBrush(SystemColors.Window)) g.FillRectangle(b, r);
            using (Pen p = new Pen(SystemColors.WindowText)) g.DrawRectangle(p, r);
        }
        else
        {
            Color color = ToneColor(tone);
            Color fill = MixColor(ThemeManager.Surface, color, ThemeManager.IsDark ? 26 : 14);
            using (GraphicsPath path = RoundPath(r, 10))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, path);
                using (Pen p = new Pen(Color.FromArgb(ThemeManager.IsDark ? 170 : 130, color), 1.4f)) g.DrawPath(p, path);
            }
        }
        Color numColor = hc ? SystemColors.WindowText
            : (disk == null ? ThemeManager.SubText : ToneColor(tone));
        Rectangle nr = new Rectangle(r.X, r.Y + 3, r.Width, MeasureHeight(numFont));
        TextRenderer.DrawText(g, disk == null ? "—" : disk.NumberText, numFont, nr, numColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        Rectangle cr = new Rectangle(r.X, nr.Bottom + 2, r.Width, MeasureHeight(numCapFont));
        TextRenderer.DrawText(g, "磁盘", numCapFont, cr, hc ? SystemColors.WindowText : ThemeManager.SubText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }

    // 容量环只表达「盘符卷使用比例」，与右侧 SMART 健康评分互不代表
    void DrawCapacityRing(Graphics g, bool hc, Color muted, TextFormatFlags centerFlags)
    {
        Rectangle r = rectRing;
        if (r.Width <= 20) return;
        int thick = Math.Max(8, r.Width / 10);
        Rectangle arc = new Rectangle(r.X + thick / 2, r.Y + thick / 2, r.Width - thick, r.Height - thick);
        Color inner = hc ? SystemColors.Window : MixColor(ThemeManager.Surface, CoolTone(), ThemeManager.IsDark ? 12 : 7);
        using (SolidBrush ib = new SolidBrush(inner)) g.FillEllipse(ib, arc);
        Color track = hc ? SystemColors.ControlDark : Color.FromArgb(ThemeManager.IsDark ? 90 : 60, ThemeManager.Border);
        using (Pen p = new Pen(track, thick)) g.DrawEllipse(p, arc);

        bool valid = disk != null && disk.VolumeSize > 0;
        double ratio = CapacityRatio();
        if (valid && ratio > 0)
        {
            Color fill = hc ? SystemColors.Highlight : CapacityToneColor();
            using (Pen p = new Pen(fill, thick))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                float sweep = (float)Math.Min(359.5, ratio * 360.0);
                g.DrawArc(p, arc, -90f, sweep);
            }
        }

        string pct, cap;
        if (disk == null) { pct = "—"; cap = "选择磁盘"; }
        else if (!valid) { pct = "—"; cap = "未挂载"; }
        else { pct = (ratio * 100.0).ToString("F0") + "%"; cap = "卷使用率"; }
        Color pctColor = hc ? SystemColors.WindowText : (valid ? CapacityToneColor() : muted);
        int pctH = MeasureHeight(ringFont) + 2;
        int captionH = MeasureHeight(captionFont) + 2;
        Rectangle pr = new Rectangle(r.X, r.Y + (r.Height - pctH - captionH) / 2, r.Width, pctH);
        TextRenderer.DrawText(g, pct, ringFont, pr, pctColor, centerFlags);
        Rectangle cr = new Rectangle(r.X, pr.Bottom, r.Width, captionH);
        TextRenderer.DrawText(g, cap, captionFont, cr, muted, centerFlags);
    }

    // SMART 健康评分：独立 0–100 量表。没有检测结果时不显示分数，只显示「未检测」。
    void DrawHealthBlock(Graphics g, bool hc, Color muted, Color textColor, TextFormatFlags leftFlags)
    {
        TextRenderer.DrawText(g, "SMART 健康评分", captionFont, rectHealthTitle,
            hc ? SystemColors.WindowText : ThemeManager.SubText, leftFlags);
        Tone tone = HealthTone();
        DrawHealthChip(g, rectHealthChip, HealthChipText(), tone, hc);

        int s = ScoreValue();
        Color toneColor = hc ? SystemColors.WindowText : ToneColor(tone);
        if (s >= 0)
        {
            string numText = s.ToString();
            Size ns = TextRenderer.MeasureText(numText, scoreFont);
            int numberH = MeasureHeight(scoreFont) + 2;   // 分数只占自身数字高度，不含单位行
            Rectangle nr = new Rectangle(rectHealthValue.X, rectHealthValue.Y,
                Math.Min(rectHealthValue.Width, ns.Width + 4), numberH);
            TextRenderer.DrawText(g, numText, scoreFont, nr, toneColor, leftFlags);
            if (rectHealthUnit.Width > 0)
                TextRenderer.DrawText(g, "/ 100", captionFont, rectHealthUnit, muted, leftFlags);
        }
        else
        {
            TextRenderer.DrawText(g, loading ? "读取中" : "未检测", scoreSmallFont, rectHealthValue,
                hc ? SystemColors.WindowText : muted, leftFlags);
        }

        TextRenderer.DrawText(g, healthWrapped, bodyFont, rectHealthMeta,
            hc ? SystemColors.WindowText : (failed ? ToneColor(Tone.Bad) : muted),
            TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);

        Rectangle bar = rectHealthBar;
        if (bar.Width > 4)
        {
            Color track = hc ? SystemColors.ControlDark : Color.FromArgb(165, ThemeManager.Border);
            using (GraphicsPath path = RoundPath(bar, 3))
            using (SolidBrush b = new SolidBrush(track)) g.FillPath(b, path);
            if (s >= 0)
            {
                int w = Math.Max(3, (int)Math.Round(bar.Width * Math.Max(0, Math.Min(100, s)) / 100.0));
                Rectangle fillRect = new Rectangle(bar.X, bar.Y, Math.Min(bar.Width, w), bar.Height);
                using (GraphicsPath path = RoundPath(fillRect, 3))
                using (SolidBrush b = new SolidBrush(hc ? SystemColors.Highlight : toneColor)) g.FillPath(b, path);
            }
        }

        TextRenderer.DrawText(g, CapacityText(), bodyFont, rectCapText, muted,
            TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
    }

    void DrawHealthChip(Graphics g, Rectangle chip, string text, Tone tone, bool hc)
    {
        if (chip.Width < 20) return;
        Color color = hc ? SystemColors.WindowText : ToneColor(tone);
        if (hc)
        {
            using (Pen p = new Pen(SystemColors.WindowText)) g.DrawRectangle(p, chip);
        }
        else
        {
            Color fill = Color.FromArgb(ThemeManager.IsDark ? 70 : 40, color);
            using (GraphicsPath path = RoundPath(chip, 6))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, path);
                using (Pen p = new Pen(Color.FromArgb(ThemeManager.IsDark ? 175 : 140, color))) g.DrawPath(p, path);
            }
        }
        TextRenderer.DrawText(g, text, chipFont, chip, color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    double CapacityRatio()
    {
        if (disk == null) return 0;
        long total = disk.VolumeSize;
        if (total <= 0) return 0;
        long free = Math.Max(0, disk.VolumeFree);
        long used = Math.Max(0, total - free);
        return Math.Max(0, Math.Min(1, (double)used / total));
    }

    Color CapacityToneColor()
    {
        double ratio = CapacityRatio();
        if (ratio >= 0.95) return ToneColor(Tone.Bad);
        if (ratio >= 0.85) return ToneColor(Tone.Warn);
        return CoolTone();
    }

    string DeviceState()
    {
        if (disk == null) return "当前设备";
        if (!disk.CanEject) return "受保护 · 禁止弹出";
        if (!disk.HasCurrentIdentity) return "身份不足 · 刷新重选";
        return disk.CanRemember ? "设备已识别" : "仅本次识别 · 请核对";
    }

    string BadgeText()
    {
        if (scanning) return "扫描中";
        if (busy) return "任务中";
        if (disk == null) return "未选择";
        if (loading) return "读取中";
        if (failed) return "读取失败";
        return disk.White ? "空闲 · 已信任" : "空闲";
    }

    Tone BadgeTone()
    {
        if (loading) return Tone.Info;
        if (failed) return Tone.Bad;
        if (disk == null) return Tone.Neutral;
        return disk.White ? Tone.Good : Tone.Neutral;
    }

    string TitleText()
    {
        if (disk == null) return string.IsNullOrEmpty(message) ? "请选择磁盘" : message;
        return String.IsNullOrWhiteSpace(disk.Model) ? "型号未知" : disk.Model;
    }

    string SubtitleText()
    {
        if (disk == null) return message != null && message.Contains("未检测") ? "连接设备后刷新" : "先核对盘符和容量";
        string label = String.IsNullOrWhiteSpace(disk.VolumeLabel) ? "无卷标" : disk.VolumeLabel;
        return disk.DriveLabels + "  ·  " + label + "  ·  " +
            disk.SizeText + "  ·  " + disk.BusText;
    }

    string CapacityText()
    {
        if (loading && disk == null) return "正在读取卷容量 ...";
        if (disk == null) return "暂无卷容量";
        long total = disk.VolumeSize;
        if (total > 0)
        {
            long free = Math.Max(0, disk.VolumeFree);
            long used = Math.Max(0, total - free);
            return "已用 " + DiskItem.FmtSize(used) + " / " + DiskItem.FmtSize(total) +
                (Width < 380 ? "\n" : " · ") + "卷使用率与健康评分无关";
        }
        return "物理容量 " + disk.SizeText + " · 无盘符或未挂载，暂无卷使用率";
    }

    string HealthChipText()
    {
        if (loading) return "读取中";
        if (failed) return "读取失败";
        if (disk == null) return "未选择";
        if (ScoreValue() < 0) return disk.Health == "不支持" ? "SMART 不可用" : "未检测";
        // 选择磁盘会自动估算分数，只有手动“健康体检”才会更新 Health。
        return ToneOf(disk.Health) == Tone.Neutral ? "已评分" : "体检" + MainForm.HealthShortLabel(disk.Health);
    }

    string HealthMetaText()
    {
        if (failed) return "读取失败：" + (errorText.Length > 0 ? errorText : "请重试");
        if (loading) return "正在读取 SMART 健康数据 ...";
        if (disk == null) return "从左侧选择磁盘查看 SMART 健康评分";
        int s = ScoreValue();
        if (s < 0)
        {
            if (disk.Health == "不支持") return "SMART 日志不可用 · 未检测，不显示评分";
            return "未检测 · 0–100 独立量表，点「健康体检」读取";
        }
        StringBuilder sb = new StringBuilder();
        sb.Append("评级 ").Append(level.Length > 0 ? level : "—");
        string temp = TemperatureText();
        if (temp.Length > 0) sb.Append(" · ").Append(temp);
        if (disk.Health == "不支持") sb.Append(" · 体检不可用");
        else if (ToneOf(disk.Health) == Tone.Neutral) sb.Append(" · 尚未体检");
        return sb.ToString();
    }

    // 温度统一按 °C 显示；未读到（0 / 不支持 / 空）时整项不显示
    string TemperatureText()
    {
        if (string.IsNullOrEmpty(temperature)) return "";
        Match m = Regex.Match(temperature, @"-?\d+");
        int value;
        if (!m.Success || !int.TryParse(m.Value, out value) || value <= 0 || value > 150) return "";
        return "温度 " + value + " °C";
    }

    int ScoreValue()
    {
        string s = score;
        if (string.IsNullOrEmpty(s)) return -1;
        int value = 0, digits = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c >= '0' && c <= '9')
            {
                value = value * 10 + (c - '0');
                digits++;
            }
            else if (digits > 0) break;
        }
        if (digits == 0 || value < 0 || value > 100) return -1;
        return value;
    }

    Tone HealthTone()
    {
        if (loading) return Tone.Info;
        if (failed) return Tone.Bad;
        if (disk == null) return Tone.Neutral;
        Tone tone = ToneOf(disk.Health);
        if (tone == Tone.Neutral)
        {
            int s = ScoreValue();
            // 与 Estimate 返回的“优秀 / 良好 / 注意 / 高危”保持一致。
            if (s >= 70) return Tone.Good;
            if (s >= 50) return Tone.Warn;
            if (s >= 0) return Tone.Bad;
        }
        return tone;
    }

    Color ToneColor(Tone tone)
    {
        switch (tone)
        {
            case Tone.Good: return MainForm.GoodTone();
            case Tone.Warn: return MainForm.WarnTone();
            case Tone.Bad: return MainForm.BadTone();
            case Tone.Info: return ThemeManager.Accent;
            default: return ThemeManager.SubText;
        }
    }

    static Tone ToneOf(string health)
    {
        if (MainForm.HealthIsGood(health)) return Tone.Good;
        if (MainForm.HealthIsCaution(health)) return Tone.Warn;
        if (MainForm.HealthIsError(health)) return Tone.Bad;
        return Tone.Neutral;
    }

    // 冷蓝青：玻璃底与容量环使用，避免与健康状态色（青绿/橙/珊瑚）混用
    internal Color ActionBackdrop(int y)
    {
        int top = ThemeManager.IsDark ? 14 : 8;
        int bottom = ThemeManager.IsDark ? 4 : 2;
        int percent = top + (bottom - top) * Math.Max(0, Math.Min(y, Height)) / Math.Max(1, Height);
        return MixColor(ThemeManager.Surface, CoolTone(), percent);
    }

    static Color CoolTone()
    {
        return ThemeManager.IsDark ? Color.FromArgb(118, 190, 240) : Color.FromArgb(38, 108, 156);
    }

    static Color CoralTone()
    {
        return MainForm.BadTone();
    }

    static Color MixColor(Color a, Color b, int percent)
    {
        int rest = 100 - percent;
        return Color.FromArgb((a.R * rest + b.R * percent) / 100,
            (a.G * rest + b.G * percent) / 100,
            (a.B * rest + b.B * percent) / 100);
    }

    static GraphicsPath RoundPath(Rectangle r, int radius)
    {
        return MainForm.RoundPath(r, radius);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            eyebrowFont.Dispose();
            titleFont.Dispose();
            titleSmallFont.Dispose();
            numFont.Dispose();
            numCapFont.Dispose();
            subFont.Dispose();
            bodyFont.Dispose();
            captionFont.Dispose();
            tinyFont.Dispose();
            scoreFont.Dispose();
            scoreSmallFont.Dispose();
            ringFont.Dispose();
            chipFont.Dispose();
            badgeFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
