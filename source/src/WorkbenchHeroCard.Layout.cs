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

// 选中盘概览卡：暖橙/珊瑚色磁盘健康工作台。
// 磁盘编号、容量、健康等级/评分、温度与信任状态全部来自 DiskItem 和详情线程，
// 读取中、无盘符、读取失败分别显示真实状态，不使用固定示例值。
partial class WorkbenchHeroCard : Panel, IThemeAware
{
    enum Tone { Neutral, Info, Good, Warn, Bad }

    readonly WorkbenchActionButton btnHealth, btnInfo, btnEject, btnSpeed, btnScan, btnWhite;
    readonly WorkbenchActionButton[] actions;

    readonly Font eyebrowFont = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold);
    readonly Font titleFont = new Font("Microsoft YaHei UI", 13.5F, FontStyle.Bold);
    readonly Font titleSmallFont = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
    readonly Font numFont = new Font("Microsoft YaHei UI", 18F, FontStyle.Bold);
    readonly Font numCapFont = new Font("Microsoft YaHei UI", 7F);
    readonly Font subFont = new Font("Microsoft YaHei UI", 8.8F);
    readonly Font bodyFont = new Font("Microsoft YaHei UI", 8.8F);
    readonly Font captionFont = new Font("Microsoft YaHei UI", 8F);
    readonly Font tinyFont = new Font("Microsoft YaHei UI", 7.5F);
    readonly Font scoreFont = new Font("Microsoft YaHei UI", 20F, FontStyle.Bold);
    readonly Font scoreSmallFont = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
    readonly Font ringFont = new Font("Microsoft YaHei UI", 16F, FontStyle.Bold);
    readonly Font chipFont = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
    readonly Font badgeFont = new Font("Microsoft YaHei UI", 8F, FontStyle.Bold);

    DiskItem disk;
    string message = "正在准备磁盘工作台 ...";
    bool loading;
    bool failed;
    bool busy;
    bool scanning, stopping;
    string errorText = "";
    string score = "";
    string level = "";
    string temperature = "";
    string readTime = "";
    bool laying;
    Font titleFontUsed = null;
    string titleWrapped = "";
    string subtitleWrapped = "";
    string healthWrapped = "";

    public Action DiskUpdated;

    Rectangle rectEyebrow, rectBadge, rectNumTile, rectTitle, rectSub, rectRing;
    Rectangle rectHealthCap, rectHealthTitle, rectHealthValue, rectHealthUnit, rectHealthChip;
    Rectangle rectHealthMeta, rectHealthBar, rectCapText, rectActionLine;

    public WorkbenchHeroCard(Action onHealth, Action onInfo, Action onEject,
        Action onSpeed, Action onScan, Action onWhitelist)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        BackColor = ThemeManager.Surface;
        Height = 258;
        Width = 640;
        Padding = new Padding(0);

        btnHealth = MakeAction("健康体检", onHealth, WorkbenchActionButton.Kind.Primary);
        btnEject = MakeAction("安全弹出", onEject, WorkbenchActionButton.Kind.Danger);
        btnInfo = MakeAction("详细信息", onInfo, WorkbenchActionButton.Kind.Normal);
        btnSpeed = MakeAction("速度测试", onSpeed, WorkbenchActionButton.Kind.Normal);
        btnScan = MakeAction("全盘扫描", onScan, WorkbenchActionButton.Kind.Normal);
        btnWhite = MakeAction("白名单", onWhitelist, WorkbenchActionButton.Kind.Normal);
        actions = new WorkbenchActionButton[] { btnHealth, btnEject, btnInfo, btnSpeed, btnScan, btnWhite };
        foreach (WorkbenchActionButton b in actions) Controls.Add(b);

        ApplyActionStyles();
        SyncActions(null, false, false);
    }

    WorkbenchActionButton MakeAction(string text, Action click, WorkbenchActionButton.Kind kind)
    {
        WorkbenchActionButton b = new WorkbenchActionButton(text, kind);
        b.AutoSize = false;
        b.AutoEllipsis = true;
        b.Font = new Font("Microsoft YaHei UI", 8.5F);
        b.TabStop = true;
        if (click != null) b.Click += delegate { try { click(); } catch { } };
        return b;
    }

    void ApplyActionStyles()
    {
        if (actions == null) return;
        foreach (WorkbenchActionButton b in actions) b.ApplyTheme(ThemeManager.IsDark);
    }

    public void SyncActions(DiskItem d, bool isBusy, bool isScanning, bool isStopping = false)
    {
        busy = isBusy;
        scanning = isScanning;
        stopping = isStopping;
        disk = d;
        bool has = d != null;
        btnHealth.Enabled = has && !busy;
        btnEject.Enabled = has && !busy && disk.CanRequestEject;
        btnInfo.Enabled = has && !busy;
        btnSpeed.Enabled = has && !busy;
        btnScan.Enabled = !stopping && has && (scanning || !busy);
        btnWhite.Enabled = !busy;
        string scanText = stopping ? "正在停止" : scanning ? "停止扫描" : "全盘扫描";
        if (btnScan.Text != scanText) btnScan.Text = scanText;
        ApplyActionStyles();
        LayoutContent();
        Invalidate();
    }

    public void SetIdle(string text)
    {
        disk = null;
        loading = false;
        failed = false;
        errorText = "";
        score = "";
        level = "";
        temperature = "";
        readTime = "";
        message = text == null ? "" : text;
        SyncActions(null, busy, scanning, stopping);
    }

    public void SetLoading(DiskItem d)
    {
        disk = d;
        loading = true;
        failed = false;
        errorText = "";
        score = "";
        level = "";
        temperature = "";
        readTime = "";
        ApplyActionStyles();
        LayoutContent();
        Invalidate();
    }

    public void SetDetails(DiskItem d, string healthScore, string riskLevel,
        string temp, string readAt, string error)
    {
        if (d != null) disk = d;
        loading = false;
        failed = !string.IsNullOrEmpty(error);
        errorText = error == null ? "" : error;
        score = healthScore == null ? "" : healthScore.Trim();
        level = riskLevel == null ? "" : riskLevel.Trim();
        temperature = temp == null ? "" : temp.Trim();
        readTime = readAt == null ? "" : readAt;
        ApplyActionStyles();
        LayoutContent();
        Invalidate();
    }

    // 体检完成或白名单变化后只刷新状态文字，保留已读到的评分/风险/温度
    public void RefreshDisk(DiskItem d)
    {
        if (d == null) return;
        disk = d;
        // 信任/白名单状态可能改变徽标文本宽度，重排一次保证不被截断
        LayoutContent();
        Invalidate();
        if (DiskUpdated != null) DiskUpdated();
    }

    public void ApplyTheme(bool dark)
    {
        BackColor = ThemeManager.Surface;
        ApplyActionStyles();
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutContent();
    }

    int MeasureHeight(Font f)
    {
        return Math.Max(14, TextRenderer.MeasureText("国", f).Height);
    }

    int ButtonWidth(WorkbenchActionButton b)
    {
        Size sz = TextRenderer.MeasureText(b.Text, b.Font, new Size(int.MaxValue, 0),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        return Math.Max(40, sz.Width + 12);
    }

    // 自绘布局与子按钮位置共用同一组矩形；窄宽度时标题换行、
    // 容量环与健康块上下堆叠，保证标题和关键数值不被截断。
    void LayoutContent()
    {
        if (laying || actions == null) return;
        laying = true;
        try
        {
            int width = ClientSize.Width;
            if (width <= 0) return;
            int pad = width < 320 ? 10 : 14;
            int avail = width - pad * 2;
            if (avail < 40) return;
            int y = pad;
            const TextFormatFlags oneLine = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            Size eyebrow = TextRenderer.MeasureText(DeviceState(), eyebrowFont, Size.Empty, oneLine);
            Size badge = TextRenderer.MeasureText(BadgeText(), badgeFont, Size.Empty, oneLine);
            int badgeW = Math.Min(avail, badge.Width + 14);
            int badgeH = badge.Height + 6;
            bool separate = eyebrow.Width + 18 + badgeW > avail;
            int headH = separate ? eyebrow.Height + 2 : Math.Max(eyebrow.Height, badgeH);
            rectEyebrow = new Rectangle(pad + 12, y, avail - 12 - (separate ? 0 : badgeW + 6), headH);
            rectBadge = new Rectangle(width - pad - badgeW, separate ? rectEyebrow.Bottom + 3 : y, badgeW, badgeH);
            y = Math.Max(rectEyebrow.Bottom, rectBadge.Bottom) + 6;

            int tile = Math.Min(avail, MeasureHeight(numFont) + MeasureHeight(numCapFont) + 8);
            rectNumTile = new Rectangle(pad, y, tile, tile);
            int tx = rectNumTile.Right + 8;
            int tw = width - pad - tx;
            int titleY = y + 2;
            if (tw < MeasureHeight(titleSmallFont) * 2)
            {
                tx = pad;
                tw = avail;
                titleY = rectNumTile.Bottom + 4;
            }
            // 型号完整换行，不给整张卡片绑定会遮挡禁用按钮的原生浮窗。
            string title = TitleText();
            if (AccessibleName != title) AccessibleName = title;
            titleFontUsed = width < 480 ? titleSmallFont : titleFont;
            titleWrapped = WrapTextToWidth(title, titleFontUsed, tw);
            Size titleSize = MeasureWrapped(titleWrapped, titleFontUsed, tw);
            if (titleSize.Height > MeasureHeight(titleFont) * 2)
            {
                titleFontUsed = titleSmallFont;
                titleWrapped = WrapTextToWidth(title, titleFontUsed, tw);
                titleSize = MeasureWrapped(titleWrapped, titleFontUsed, tw);
            }
            rectTitle = new Rectangle(tx, titleY, tw, titleSize.Height + 2);
            int subY = rectTitle.Bottom + 3;
            if (MeasureWrapped(SubtitleText(), subFont, tw).Height > MeasureHeight(subFont) * 2 || titleY > y + 2)
            {
                subY = Math.Max(rectNumTile.Bottom + 4, subY);
                tx = pad;
                tw = avail;
            }
            subtitleWrapped = WrapTextToWidth(SubtitleText(), subFont, tw);
            rectSub = new Rectangle(tx, subY, tw, MeasureWrapped(subtitleWrapped, subFont, tw).Height + 2);
            y = Math.Max(rectNumTile.Bottom, rectSub.Bottom) + 8;

            AccessibleDescription = DeviceState() + " · " + BadgeText() + " · " + SubtitleText();
            int metricsTop = y;
            // 容量环明确是「卷使用率」，与右侧 SMART 健康评分是两套独立量表。
            // 环径按可用宽实测（两侧留白 + 健康块最小可读宽），堆叠与否由实测决定。
            int sValue = ScoreValue();
            Size chipSz0 = TextRenderer.MeasureText(HealthChipText(), chipFont);
            int chipW0 = chipSz0.Width + 20;
            int chipH0 = Math.Max(18, chipSz0.Height + 6);
            int minTitleW = TextRenderer.MeasureText("SMART 健康评分", captionFont).Width + 8;
            int scoreNumW0 = sValue >= 0 ? TextRenderer.MeasureText(sValue.ToString(), scoreFont).Width + 4
                : TextRenderer.MeasureText("未检测", scoreSmallFont).Width + 4;
            int unitW0 = TextRenderer.MeasureText("/ 100", captionFont).Width + 6;
            int healthNeedW = Math.Max(chipW0 + 6 + minTitleW, scoreNumW0 + unitW0 + 4);
            // 以最宽百分比和说明两行的外接圆作为内径，另给两侧环线留空间。
            Size percent = TextRenderer.MeasureText("100%", ringFont, Size.Empty, oneLine);
            int linesH = percent.Height + MeasureHeight(captionFont) + 4;
            int diameter = (int)Math.Ceiling(Math.Sqrt(percent.Width * percent.Width + linesH * linesH) / 0.8);
            int ring = Math.Min(avail, diameter + 2);
            bool stacked = ring + 16 + healthNeedW > avail;
            rectRing = new Rectangle(stacked ? pad + (avail - ring) / 2 : pad, y, ring, ring);
            int metaH = MeasureHeight(bodyFont) + 2;
            int rw;
            int healthX;
            int cy;
            if (stacked)
            {
                cy = y + ring + 12;
                rw = avail;
                healthX = pad;
            }
            else
            {
                cy = y;
                healthX = pad + ring + 16;
                rw = width - pad - healthX;
            }

            // 标题与状态 chip：残宽不足时 chip 换行到标题下方，绝不把标题挤成省略
            int chipW = Math.Min(rw, chipW0);
            bool chipWrap = (minTitleW + chipW + 6) > rw;
            int capRowH = chipWrap ? chipH0 + 2 + chipH0 : chipH0;
            rectHealthCap = new Rectangle(healthX, cy, rw, capRowH);
            rectHealthTitle = new Rectangle(healthX, cy, chipWrap ? rw : Math.Max(20, rw - chipW - 6), chipH0);
            if (chipWrap)
                rectHealthChip = new Rectangle(healthX, cy + chipH0 + 2, chipW, chipH0);
            else
                rectHealthChip = new Rectangle(rectHealthCap.Right - chipW, cy, chipW, chipH0);

            // 分数与单位分开测绘：能并排则单位贴在分数右侧，放不下则单位换行到分数下方
            int valueY = rectHealthCap.Bottom + 2;
            int unitH = MeasureHeight(captionFont) + 2;
            int unitW = sValue >= 0 ? unitW0 : 0;
            int numberH = sValue >= 0 ? MeasureHeight(scoreFont) + 2 : MeasureHeight(scoreSmallFont) + 6;
            if (sValue >= 0)
            {
                int numW = TextRenderer.MeasureText(sValue.ToString(), scoreFont).Width + 4;
                bool unitWrap = (numW + unitW + 4) > rw;
                if (unitWrap)
                {
                    rectHealthValue = new Rectangle(healthX, valueY, rw, numberH + unitH);
                    rectHealthUnit = new Rectangle(healthX, valueY + numberH, Math.Min(rw, unitW), unitH);
                }
                else
                {
                    rectHealthValue = new Rectangle(healthX, valueY, Math.Min(rw, numW + unitW + 4), numberH);
                    rectHealthUnit = new Rectangle(healthX + numW + 4, valueY + numberH - unitH - 2, unitW, unitH);
                }
            }
            else
            {
                rectHealthValue = new Rectangle(healthX, valueY, rw, numberH);
                rectHealthUnit = new Rectangle(healthX, valueY + numberH, 0, 0);
            }

            healthWrapped = WrapTextToWidth(HealthMetaText(), bodyFont, rw);
            Size metaSize = MeasureWrapped(healthWrapped, bodyFont, rw);
            int metaLineH = Math.Max(metaH, metaSize.Height + 2);
            rectHealthMeta = new Rectangle(healthX, rectHealthValue.Bottom + 2, rw, metaLineH);
            rectHealthBar = new Rectangle(healthX, rectHealthMeta.Bottom + 4, rw, 6);

            // 容量说明通栏放在环/评分块下方，明确「仅代表盘符卷使用比例」
            Size capSize = MeasureWrapped(CapacityText(), bodyFont, avail);
            int capTextH = Math.Max(metaH, capSize.Height + 2);
            rectCapText = new Rectangle(pad, Math.Max(rectRing.Bottom, rectHealthBar.Bottom) + 8, avail, capTextH);
            y = rectCapText.Bottom + 10;

            rectActionLine = new Rectangle(pad, y, avail, 1);
            y += 10;

            // 六项操作按相同列宽对齐，保留从左到右的键盘和视觉顺序。
            int gap = width < 320 ? 6 : 8, btnH = Math.Max(36, actions[0].Font.Height + 22);
            int minW = 0;
            foreach (WorkbenchActionButton action in actions)
                minW = Math.Max(minW, ButtonWidth(action));
            int fit = (avail + gap) / (minW + gap);
            int cols = fit >= 6 ? 6 : fit >= 3 ? 3 : fit >= 2 ? 2 : 1;
            // 窄窗纵向排布时，先展示操作区，避免容量环把整排操作推到首屏外。
            int total = y + actions.Length / cols * (btnH + gap) - gap + pad;
            if (stacked || width < 560)
            {
                int shift = actions.Length / cols * (btnH + gap) + 12;
                rectRing.Offset(0, shift);
                rectHealthCap.Offset(0, shift);
                rectHealthTitle.Offset(0, shift);
                rectHealthChip.Offset(0, shift);
                rectHealthValue.Offset(0, shift);
                rectHealthUnit.Offset(0, shift);
                rectHealthMeta.Offset(0, shift);
                rectHealthBar.Offset(0, shift);
                rectCapText.Offset(0, shift);
                y = metricsTop;
                rectActionLine.Y = metricsTop + shift - 10;
                total = rectCapText.Bottom + pad;
            }
            for (int i = 0; i < actions.Length; i++)
            {
                int col = i % cols;
                int left = pad + (avail + gap) * col / cols;
                int right = pad + (avail + gap) * (col + 1) / cols - gap;
                actions[i].SetBounds(left, y + i / cols * (btnH + gap), right - left, btnH);
            }
            if (Height != total) Height = total;
        }
        finally { laying = false; }
    }

    static Size MeasureWrapped(string text, Font font, int width)
    {
        return TextRenderer.MeasureText(text, font, new Size(Math.Max(20, width), 0),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }

    // GDI 对连续的设备标识不会自动断词，仅在这种情况下插入软换行。
    static string WrapTextToWidth(string text, Font font, int width)
    {
        return MeasureWrapped(text, font, width).Width <= width ? text : MainForm.WrapToWidth(text, font, width);
    }
}
