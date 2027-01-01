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

// MaDisX 睿存 · 磁盘工作台（主布局、选中盘概览卡与快捷操作）

partial class MainForm
{
    TableLayoutPanel railHeader;
    TableLayoutPanel railFooter;
    Label railTitle;
    Label railMeta;
    Label railFootHint;
    Label railClock;
    Button btnRailRefresh;
    WorkbenchHealthBar healthBar;
    WorkbenchSelectionBanner selectionBanner;
    Panel detailWorkspace;
    Panel detailScroll;
    Panel detailContent;
    WorkbenchHeroCard hero;
    bool diskCompactRows;   // 窄栏时列表改用单列整行自绘（型号独占宽度，不裁切）

    // 工作台分栏：可拖动、窄宽按比例收敛，详情区自行滚动而不是互相挤压
    float workbenchRailRatio = 0.42f;
    bool workbenchSplitHooked;
    bool adjustingDetail;

    // ---------- 左列：磁盘列表工作台 ----------
    void BuildWorkbenchRail(Panel host)
    {
        host.BackColor = ThemeManager.FormBack;

        railHeader = new TableLayoutPanel();
        railHeader.Dock = DockStyle.Top;
        railHeader.Height = 62;
        railHeader.Padding = new Padding(8, 3, 8, 2);
        railHeader.ColumnCount = 2;
        railHeader.RowCount = 2;
        railHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        railHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 60F));
        railHeader.RowStyles.Add(new RowStyle(SizeType.Absolute, 30F));
        railHeader.RowStyles.Add(new RowStyle(SizeType.Absolute, 20F));

        railTitle = new Label();
        railTitle.Text = "磁盘健康工作台";
        railTitle.Dock = DockStyle.Fill;
        railTitle.AutoSize = false;
        railTitle.AutoEllipsis = true;
        railTitle.TextAlign = ContentAlignment.MiddleLeft;
        Font fullTitle = new Font("Microsoft YaHei UI", 12.5F, FontStyle.Bold);
        Font smallTitle = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
        railTitle.Font = fullTitle;
        railTitle.Disposed += delegate { fullTitle.Dispose(); smallTitle.Dispose(); };
        railHeader.Resize += delegate
        {
            int available = railHeader.ClientSize.Width - railHeader.Padding.Horizontal - 68;
            railTitle.Font = TextRenderer.MeasureText(railTitle.Text, fullTitle).Width <= available ? fullTitle : smallTitle;
        };
        railTitle.Padding = new Padding(2, 0, 0, 0);
        railTitle.Margin = new Padding(0);

        railMeta = new Label();
        railMeta.Text = "正在读取磁盘列表 ...";
        railMeta.Dock = DockStyle.Fill;
        railMeta.AutoSize = false;
        railMeta.AutoEllipsis = true;
        railMeta.TextAlign = ContentAlignment.MiddleLeft;
        railMeta.Font = new Font("Microsoft YaHei UI", 8.5F);
        railMeta.ForeColor = ThemeManager.SubText;
        railMeta.Tag = "theme-muted";
        railMeta.Padding = new Padding(2, 0, 0, 0);
        railMeta.Margin = new Padding(0);

        btnRailRefresh = new Button();
        btnRailRefresh.Text = "刷新";
        btnRailRefresh.Dock = DockStyle.Fill;
        btnRailRefresh.Margin = new Padding(6, 2, 0, 0);
        btnRailRefresh.Font = new Font("Microsoft YaHei UI", 8.5F);
        btnRailRefresh.Cursor = Cursors.Hand;
        btnRailRefresh.Click += delegate { LoadDisks(); };

        railHeader.Controls.Add(railTitle, 0, 0);
        railHeader.Controls.Add(railMeta, 0, 1);
        railHeader.Controls.Add(btnRailRefresh, 1, 0);

        // 列表上方的标题区与下方脚注在视觉上框住真实枚举列表
        lv.Dock = DockStyle.Fill;
        lv.View = View.Details;
        lv.FullRowSelect = true;
        lv.HideSelection = false;
        lv.MultiSelect = false;
        lv.GridLines = false;
        lv.Font = new Font("Microsoft YaHei UI", 9f);
        lv.SmallImageList = new ImageList();
        lv.SmallImageList.ImageSize = new Size(1, 26);
        lv.ShowItemToolTips = true;
        lv.OwnerDraw = true;
        lv.DrawColumnHeader += DrawDiskColumnHeader;
        lv.DrawSubItem += DrawDiskRowCell;
        lv.Columns.Add("编号", 40, HorizontalAlignment.Center);
        lv.Columns.Add("型号", 168, HorizontalAlignment.Left);
        lv.Columns.Add("接口", 54, HorizontalAlignment.Left);
        lv.Columns.Add("容量", 74, HorizontalAlignment.Right);
        lv.Columns.Add("体检", 88, HorizontalAlignment.Left);
        lv.Columns.Add("白名单", 0, HorizontalAlignment.Center);
        lv.SelectedIndexChanged += delegate
        {
            UpdateButtons();
            UpdateSelectionBanner();
            if (Selected != null) { if (detailScroll != null) detailScroll.AutoScrollPosition = Point.Empty; if (recordHistory && Selected.CanRemember) Settings.LastSelected=Selected.HistoryKey; ShowDetailsFor(Selected); }
            else
            {
                detailGen++;
                if (!busy) { ShowWorkbenchIdle("请选择一块磁盘"); UpdateWorkbenchHealth(); }
            }
        };
        lv.DoubleClick += delegate { DoHealth(); };
        // WM_CREATE 可能先发出 Resize，此时原生表头尚无列，不能直接改列标题。
        lv.HandleCreated += delegate
        {
            lv.BeginInvoke((Action)delegate
            {
                if (lv.IsDisposed || !lv.IsHandleCreated) return;
                diskColumnsReady = true;
                AdjustDiskColumns();
            });
        };
        lv.HandleDestroyed += delegate { diskColumnsReady = false; };
        lv.Resize += delegate { AdjustDiskColumns(); };
        lv.ClientSizeChanged += delegate { AdjustDiskColumns(); };

        selectionBanner = new WorkbenchSelectionBanner();
        selectionBanner.Dock = DockStyle.Top;
        selectionBanner.Height = 48;
        selectionBanner.Margin = new Padding(0);
        selectionBanner.Resize += delegate
        {
            int need = selectionBanner.PreferredHeight();
            if (selectionBanner.Height != need) selectionBanner.Height = need;
        };

        Panel listHost = new Panel();
        listHost.Dock = DockStyle.Fill;
        listHost.Padding = new Padding(6, 2, 6, 2);
        listHost.Controls.Add(lv);
        listHost.Controls.Add(selectionBanner);

        healthBar = new WorkbenchHealthBar();
        healthBar.Dock = DockStyle.Top;
        healthBar.Height = 88;
        healthBar.Resize += delegate
        {
            int need = healthBar.PreferredHeight();
            if (healthBar.Height != need) healthBar.Height = need;
        };

        railFooter = new TableLayoutPanel();
        railFooter.Dock = DockStyle.Bottom;
        railFooter.Height = 44;
        railFooter.Padding = new Padding(8, 1, 8, 3);
        railFooter.ColumnCount = 2;
        railFooter.RowCount = 1;
        railFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        railFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130F));
        railFooter.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));

        // 两行显示完整脚注：1024 宽下也不被 AutoEllipsis 裁成「每 4 秒自...」
        railFootHint = new Label();
        railFootHint.Text = "热插拔监听\n每 4 秒自动检测";
        railFootHint.Dock = DockStyle.Fill;
        railFootHint.AutoSize = false;
        railFootHint.AutoEllipsis = false;
        railFootHint.TextAlign = ContentAlignment.MiddleLeft;
        railFootHint.Font = new Font("Microsoft YaHei UI", 8F);
        railFootHint.ForeColor = ThemeManager.SubText;
        railFootHint.Tag = "theme-muted";
        railFootHint.Margin = new Padding(0);

        railClock = new Label();
        railClock.Text = "最后刷新 --:--:--";
        railClock.Dock = DockStyle.Fill;
        railClock.AutoSize = false;
        railClock.AutoEllipsis = true;
        railClock.TextAlign = ContentAlignment.MiddleRight;
        railClock.Font = new Font("Microsoft YaHei UI", 8F);
        railClock.ForeColor = ThemeManager.SubText;
        railClock.Tag = "theme-muted";
        railClock.Margin = new Padding(0);

        railFooter.Controls.Add(railFootHint, 0, 0);
        railFooter.Controls.Add(railClock, 1, 0);

        railHeader.SetColumnSpan(railMeta, 2);
        railTitle.AutoEllipsis = railMeta.AutoEllipsis = railClock.AutoEllipsis = false;
        railHeader.Resize += delegate { LayoutRailLabels(); };
        railFooter.Resize += delegate { LayoutRailLabels(); };
        railMeta.TextChanged += delegate { LayoutRailLabels(); };
        railClock.TextChanged += delegate { LayoutRailLabels(); };

        host.Controls.Add(listHost);
        host.Controls.Add(railFooter);
        host.Controls.Add(healthBar);
        host.Controls.Add(railHeader);
        AdjustDiskColumns();
    }

    bool sizingRail;
    void LayoutRailLabels()
    {
        if (sizingRail || railHeader == null || railFooter == null) return;
        int w = railHeader.ClientSize.Width - railHeader.Padding.Horizontal;
        if (w <= 0 || railFooter.ClientSize.Width <= railFooter.Padding.Horizontal) return;
        sizingRail = true;
        try
        {
            Size refresh = TextRenderer.MeasureText(btnRailRefresh.Text, btnRailRefresh.Font);
            int buttonW = Math.Min(w, refresh.Width + 32);
            int titleH = Math.Max(Math.Max(38, refresh.Height + 22), RailLabelHeight(railTitle, w - buttonW));
            int metaH = RailLabelHeight(railMeta, w);
            railHeader.ColumnStyles[1].Width = buttonW;
            railHeader.RowStyles[0].Height = titleH;
            railHeader.RowStyles[1].Height = metaH;
            railHeader.Height = titleH + metaH + railHeader.Padding.Vertical;

            int footerW = railFooter.ClientSize.Width - railFooter.Padding.Horizontal;
            int clockW = Math.Min(footerW * 43 / 100, TextRenderer.MeasureText(railClock.Text, railClock.Font).Width + 4);
            int footerH = Math.Max(RailLabelHeight(railFootHint, footerW - clockW), RailLabelHeight(railClock, clockW));
            railFooter.ColumnStyles[1].Width = clockW;
            railFooter.RowStyles[0].Height = footerH;
            railFooter.Height = footerH + railFooter.Padding.Vertical;
        }
        finally { sizingRail = false; }
    }

    static int RailLabelHeight(Label label, int width)
    {
        int inner = width - label.Padding.Horizontal;
        if (inner <= 0) return label.Font.Height;
        return TextRenderer.MeasureText(label.Text, label.Font, new Size(inner, 0),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + label.Padding.Vertical + 3;
    }

    const TextFormatFlags DiskLine = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
    const TextFormatFlags DiskWrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
    bool sizingDiskList, diskColumnsReady;
    int DiskWidth(string text) { return TextRenderer.MeasureText(text, lv.Font, Size.Empty, DiskLine).Width; }

    void AdjustDiskColumns()
    {
        if (!diskColumnsReady || sizingDiskList || lv == null || lv.Columns.Count < 6 || lv.ClientSize.Width <= 12) return;
        sizingDiskList = true;
        try
        {
            int line = TextRenderer.MeasureText("国", lv.Font).Height;
            int number = DiskWidth("编号") + 16, capacity = DiskWidth("999.9 GB") + 14;
            int health = DiskWidth("未体检") + 32, bus = DiskWidth("NVMe") + 14;
            foreach (ListViewItem row in lv.Items)
            {
                DiskItem item = row.Tag as DiskItem;
                if (item == null) continue;
                capacity = Math.Max(capacity, DiskWidth(item.SizeText) + 14);
                bus = Math.Max(bus, DiskWidth(item.BusText) + 14);
            }
            // 变更行高后纵向滚动条可能显隐，第二遍用最终客户区宽度收敛。
            for (int pass = 0; pass < 2; pass++)
            {
                int available = lv.ClientSize.Width - 6;
                if (available <= 12) return;
                int modelMin = DiskWidth("型号") * 4 + DiskWidth("已信任") + 18;
                diskCompactRows = available < number + capacity + health + modelMin;
                string heading = diskCompactRows ? "磁盘型号与状态" : "编号";
                if (lv.Columns[0].Text != heading) lv.Columns[0].Text = heading;
                int port = available >= number + capacity + health + modelMin + bus ? bus : 0;
                int model = diskCompactRows ? available : available - number - port - capacity - health;
                int[] widths = diskCompactRows ? new int[] { available, 0, 0, 0, 0, 0 } :
                    new int[] { number, model, port, capacity, health, 0 };
                // 先收窄再放宽，避免原生 ListView 留下临时横向滚动条。
                for (int n = 0; n < 2; n++)
                    for (int i = 0; i < widths.Length; i++)
                        if ((n == 0 && lv.Columns[i].Width > widths[i]) || (n == 1 && lv.Columns[i].Width < widths[i]))
                            lv.Columns[i].Width = widths[i];
                int modelH = line;
                foreach (ListViewItem item in lv.Items)
                {
                    DiskItem d = item.Tag as DiskItem;
                    if (d == null) continue;
                    int w = model - 12 - (!diskCompactRows && d.White ? DiskWidth("已信任") + 8 : 0);
                    if (w <= 0) continue;
                    Size need = TextRenderer.MeasureText(d.Model, lv.Font, new Size(w, 0), DiskWrap);
                    if (need.Width > w) need = TextRenderer.MeasureText(WrapToWidth(d.Model, lv.Font, w), lv.Font, new Size(w,0), DiskWrap);
                    modelH = Math.Max(modelH, need.Height);
                }
                int rowH = Math.Min(256, modelH + (diskCompactRows ? line + 18 : 14));
                if (lv.SmallImageList != null && lv.SmallImageList.ImageSize.Height != rowH)
                    lv.SmallImageList.ImageSize = new Size(1, rowH);
                if (lv.ClientSize.Width == available + 6) break;
            }
            // 原生列表变更行高后重算列占宽，避免遗留横向滑块。
            if (lv.IsHandleCreated && lv.Columns[0].Width > 2)
            {
                int width = lv.Columns[0].Width;
                lv.Columns[0].Width = width - 1;
                lv.Columns[0].Width = width;
            }
        }
        finally { sizingDiskList = false; }
    }

    // Keep the device header neutral. Health remains independently signalled in each row.
    void DrawDiskColumnHeader(object sender, DrawListViewColumnHeaderEventArgs e)
    {
        bool hc = SystemInformation.HighContrast;
        Color back = hc ? SystemColors.Control : ThemeManager.Surface;
        Color fore = hc ? SystemColors.ControlText : ThemeManager.SubText;
        using (SolidBrush b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);
        TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
        switch (e.ColumnIndex)
        {
            case 0:
            case 5: flags |= TextFormatFlags.HorizontalCenter; break;
            case 3: flags |= TextFormatFlags.Right; break;
            default: flags |= TextFormatFlags.Left; break;
        }
        Rectangle r = e.Bounds;
        r.Inflate(-6, 0);
        if (r.Width <= 0) return;
        string heading = e.Header.Text;
        TextRenderer.DrawText(e.Graphics, heading, lv.Font, r, fore, flags);
        using (Pen p = new Pen(hc ? SystemColors.ControlDark : ThemeManager.Border))
            e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);

    }

    // 悬停可能只重绘一个子项。背景与文字在同一次 DrawSubItem 中画完，避免抹掉相邻列。
    void DrawDiskRowCell(object sender, DrawListViewSubItemEventArgs e)
    {
        if (diskCompactRows && e.ColumnIndex != 0) return;
        Rectangle cell = diskCompactRows ? e.Item.Bounds : e.Bounds;
        if (cell.Width <= 0 || cell.Height <= 0) return;

        DiskItem d = e.Item.Tag as DiskItem;
        bool hc = SystemInformation.HighContrast;
        bool selected = e.Item.Selected;
        Color back;
        if (hc) back = selected ? SystemColors.Highlight : SystemColors.Window;
        else if (selected) back = BlendColor(ThemeManager.InputBack, ThemeManager.Accent, ThemeManager.IsDark ? 10 : 8);
        else if ((e.ItemIndex & 1) == 1) back = BlendColor(ThemeManager.InputBack, ThemeManager.Surface, 38);
        else back = ThemeManager.InputBack;
        using (SolidBrush b = new SolidBrush(back)) e.Graphics.FillRectangle(b, cell);
        if (!hc && e.ColumnIndex == 0)
        {
            Color tone = HealthColor(d == null ? null : d.Health);
            using (SolidBrush bar = new SolidBrush(tone))
                e.Graphics.FillRectangle(bar, new Rectangle(cell.X, cell.Y + 2, 3, Math.Max(2, cell.Height - 4)));
        }

        bool cached = d != null && (d.Health == "缓存" || d.Health == "读取中…");
        Color fore = hc ? (selected ? SystemColors.HighlightText : SystemColors.WindowText)
            : (cached ? ThemeManager.SubText : ThemeManager.Text);
        // 单列整行模式：整行只在第 0 列绘制一次，避免空列重复/错位
        if (diskCompactRows)
        {
            DrawDiskCompactRow(e.Graphics, cell, d, hc, selected, fore);
            return;
        }
        if (e.ColumnIndex == 4 && d != null)
        {
            DrawDiskHealthChip(e.Graphics, cell, d.Health, hc, selected);
            return;
        }
        if (e.ColumnIndex == 1 && d != null)
        {
            DrawDiskModelCell(e.Graphics, cell, d, hc, selected);
            return;
        }
        TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
        switch (e.ColumnIndex)
        {
            case 0:
                flags |= TextFormatFlags.HorizontalCenter;
                if (!hc) fore = selected ? ThemeManager.Text : HealthColor(d == null ? null : d.Health);
                break;
            case 3: flags |= TextFormatFlags.Right; break;
            case 5:
                flags |= TextFormatFlags.HorizontalCenter;
                if (!hc && d != null) fore = d.White ? GoodTone() : ThemeManager.SubText;
                break;
            default: flags |= TextFormatFlags.Left; break;
        }
        Rectangle r = cell;
        r.Inflate(-6, 0);
        TextRenderer.DrawText(e.Graphics, e.SubItem.Text, lv.Font, r, fore, flags);
    }

    void DrawDiskHealthChip(Graphics g, Rectangle cell, string health, bool hc, bool selected)
    {
        // 只显示四类短标签，完整结论（健康 / 基本正常 / 不支持…）放在 tooltip
        string text = HealthShortLabel(health);
        Color tone = hc ? (selected ? SystemColors.HighlightText : SystemColors.WindowText) : HealthColor(health);
        int maxW = Math.Max(1, cell.Width - 10);
        Size measured = TextRenderer.MeasureText(text, lv.Font);
        int w = Math.Min(maxW, measured.Width + 18);
        int h = Math.Min(cell.Height - 4, measured.Height + 4);
        Rectangle chip = new Rectangle(cell.X + 5, cell.Y + Math.Max(0, (cell.Height - h) / 2), w, h);
        if (hc)
        {
            using (Pen p = new Pen(SystemColors.WindowText)) g.DrawRectangle(p, chip);
        }
        else
        {
            Color baseBack = selected
                ? BlendColor(ThemeManager.InputBack, ThemeManager.Accent, ThemeManager.IsDark ? 10 : 8)
                : ThemeManager.InputBack;
            Color back = BlendColor(baseBack, tone, ThemeManager.IsDark ? 15 : 9);
            using (GraphicsPath path = RoundPath(chip, 6))
            {
                using (SolidBrush b = new SolidBrush(back)) g.FillPath(b, path);
                using (Pen p = new Pen(Color.FromArgb(ThemeManager.IsDark ? 80 : 62, tone))) g.DrawPath(p, path);
            }
        }
        int dot = 5;
        int dy = chip.Y + (chip.Height - dot) / 2;
        using (SolidBrush dotBrush = new SolidBrush(tone)) g.FillEllipse(dotBrush, chip.X + 6, dy, dot, dot);
        Rectangle tr = new Rectangle(chip.X + 14, chip.Y, Math.Max(8, chip.Width - 17), chip.Height);
        TextRenderer.DrawText(g, text, lv.Font, tr, tone, TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    void DrawModelText(Graphics g, string model, Rectangle box, Color fore)
    {
        if (box.Width < 1 || box.Height < 1) return;
        string text = model;
        Size need = TextRenderer.MeasureText(text, lv.Font, new Size(box.Width,0), DiskWrap);
        if (need.Width > box.Width)
        {
            text = WrapToWidth(model, lv.Font, box.Width);
            need = TextRenderer.MeasureText(text, lv.Font, new Size(box.Width,0), DiskWrap);
        }
        if (need.Height <= box.Height)
        {
            box.Y += (box.Height - need.Height) / 2;
            box.Height = need.Height;
            TextRenderer.DrawText(g, text, lv.Font, box, fore, DiskWrap);
            return;
        }
        using (Font smaller = new Font(lv.Font.FontFamily, lv.Font.SizeInPoints * 0.9F))
            TextRenderer.DrawText(g, text, smaller, box, fore, DiskWrap | TextFormatFlags.EndEllipsis);
    }

    void DrawDiskModelCell(Graphics g, Rectangle cell, DiskItem d, bool hc, bool selected)
    {
        Color fore = hc ? (selected ? SystemColors.HighlightText : SystemColors.WindowText) : ThemeManager.Text;
        cell.Inflate(-6, 0);
        if (d.White)
        {
            int trust = DiskWidth("已信任") + 8;
            cell.Width -= trust;
            TextRenderer.DrawText(g, "已信任", lv.Font, new Rectangle(cell.Right, cell.Y, trust, cell.Height),
                hc ? fore : GoodTone(), DiskLine | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        }
        DrawModelText(g, (d.CanRemember?"":"身份待核对 · ")+d.Model, cell, fore);
    }

    // 窄栏中，型号独占上方，状态、编号和容量使用下方的独立行。
    void DrawDiskCompactRow(Graphics g, Rectangle cell, DiskItem d, bool hc, bool selected, Color fore)
    {
        if (d == null) return;
        cell.Inflate(-6, -3);
        if (cell.Width <= 0) return;
        int lineH = TextRenderer.MeasureText("国", lv.Font).Height + 4;
        Rectangle model = new Rectangle(cell.X, cell.Y, cell.Width, cell.Height - lineH - 2);
        DrawModelText(g, (d.CanRemember?"":"身份待核对 · ")+d.Model, model, fore);
        string id = "#" + d.NumberText + " " + d.DriveLabels + (d.White ? " 已信任" : "");
        string health = HealthShortLabel(d.Health);
        string capacity = d.SizeText;
        int left = DiskWidth(id), right = DiskWidth(capacity);
        Rectangle info = new Rectangle(cell.X, cell.Bottom - lineH, cell.Width, lineH);
        TextFormatFlags flags = DiskLine | TextFormatFlags.VerticalCenter;
        if (left + right + DiskWidth(health) + 10 > info.Width)
        {
            using (Font smaller = new Font(lv.Font.FontFamily, lv.Font.SizeInPoints * 0.86F))
                TextRenderer.DrawText(g, id + " " + health + " " + capacity, smaller, info, fore, flags);
            return;
        }
        TextRenderer.DrawText(g, id, lv.Font, new Rectangle(info.X, info.Y, left, lineH), fore, flags);
        Rectangle chip = new Rectangle(info.X + left + 4, info.Y, info.Width - left - right - 8, lineH);
        TextRenderer.DrawText(g, health, lv.Font, chip, hc ? fore : HealthColor(d.Health), flags | TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, capacity, lv.Font, new Rectangle(info.Right - right, info.Y, right, lineH), fore, flags | TextFormatFlags.Right);
    }

    // 工作台统一状态色：青绿=健康、橙=注意、珊瑚=异常、灰=无结论。
    // 高对比模式下由调用方改用系统色，这里只负责常规主题。
    internal static Color GoodTone()
    {
        bool dark = ThemeManager.IsDark;
        return dark ? Color.FromArgb(112, 224, 208) : Color.FromArgb(13, 112, 104);
    }

    internal static Color WarnTone()
    {
        bool dark = ThemeManager.IsDark;
        return dark ? Color.FromArgb(246, 190, 90) : Color.FromArgb(158, 94, 8);
    }

    internal static Color BadTone()
    {
        bool dark = ThemeManager.IsDark;
        return dark ? Color.FromArgb(255, 143, 112) : Color.FromArgb(190, 62, 40);
    }

    // 健康结论只有四类：healthy / caution / error / unknown（含未体检、SMART 不可用）
    internal static bool HealthIsGood(string health)
    {
        return !string.IsNullOrEmpty(health) &&
            (health.StartsWith("健康") || health.StartsWith("正常"));
    }

    internal static bool HealthIsCaution(string health)
    {
        return !string.IsNullOrEmpty(health) &&
            (health.StartsWith("基本正常") || health.StartsWith("注意"));
    }

    internal static bool HealthIsError(string health)
    {
        return !string.IsNullOrEmpty(health) &&
            (health.StartsWith("异常") || health.StartsWith("失败"));
    }

    internal static string HealthShortLabel(string health)
    {
        if (string.IsNullOrEmpty(health) || health == "未体检") return "未体检";
        if (health == "不支持") return "不支持";
        if (health.StartsWith("健康") || health.StartsWith("正常")) return "正常";
        if (health.StartsWith("基本正常") || health.StartsWith("注意")) return "注意";
        if (health.StartsWith("异常") || health.StartsWith("失败")) return "异常";
        if (health.StartsWith("缓存") || health.IndexOf("读取中") >= 0) return "读取中";
        return "无结论";
    }

    internal static Color BlendColor(Color a, Color b, int percent)
    {
        int rest = 100 - percent;
        return Color.FromArgb((a.R * rest + b.R * percent) / 100,
            (a.G * rest + b.G * percent) / 100,
            (a.B * rest + b.B * percent) / 100);
    }

    // 自绘圆角路径，供列表胶囊与概览条共用
    internal static GraphicsPath RoundPath(Rectangle r, int radius)
    {
        GraphicsPath path = new GraphicsPath();
        if (r.Width <= 1 || r.Height <= 1)
        {
            path.AddRectangle(r);
            return path;
        }
        int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d < 2) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
