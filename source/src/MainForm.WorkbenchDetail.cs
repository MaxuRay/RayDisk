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

partial class MainForm
{
    // ---------- 右列：选中盘工作台（概览卡 + 详情/报告） ----------
    void BuildWorkbenchDetail(Panel host)
    {
        host.BackColor = ThemeManager.FormBack;

        detailWorkspace = new Panel();
        detailWorkspace.Dock = DockStyle.Fill;
        detailWorkspace.Padding = new Padding(2, 8, 2, 6);
        detailWorkspace.BackColor = ThemeManager.FormBack;
        host.Controls.Add(detailWorkspace);

        hero = new WorkbenchHeroCard(
            delegate { DoHealth(); },
            delegate { ShowDetailsFor(Selected); },
            delegate { DoEject(); },
            delegate { DoSpeed(); },
            delegate { DoScan(); },
            delegate { ShowWhitelist(); });
        hero.Dock = DockStyle.Top;
        hero.DiskUpdated = delegate { UpdateWorkbenchHealth(); };
        hero.Resize += delegate { SyncDetailScrollExtent(); };

        // 外层滚动承载「Hero 概览 + 详情卡片」整列：窄窗/高缩放下 Hero 撑高时，
        // 用户可纵向滚到下方全部按钮与详情，绝不让 hero 把详情压成 0，也不裁掉任何按钮。
        detailScroll = new Panel();
        detailScroll.Dock = DockStyle.Fill;
        detailScroll.AutoScroll = true;
        detailScroll.BackColor = ThemeManager.FormBack;

        detailContent = new Panel();
        detailContent.Dock = DockStyle.Top;
        detailContent.Padding = new Padding(0, 10, 0, 0);
        detailContent.BackColor = ThemeManager.FormBack;
        detailContent.MinimumSize = new Size(0, 150);
        txt.VisibleChanged += delegate { SyncDetailScrollExtent(); };

        txt.Dock = DockStyle.Fill;
        txt.Multiline = true;
        txt.ReadOnly = true;
        txt.WordWrap = false;
        txt.ScrollBars = ScrollBars.Both;
        txt.BackColor = Color.White;
        txt.Font = new Font("Consolas", 9.5f);
        txt.BorderStyle = BorderStyle.None;
        txt.Visible = false;

        detailHost = new FlowLayoutPanel();
        detailHost.Dock = DockStyle.Fill;
        detailHost.FlowDirection = FlowDirection.TopDown;
        detailHost.WrapContents = false;
        detailHost.AutoScroll = false;
        detailHost.Padding = new Padding(0, 0, 0, 0);
        detailHost.BackColor = ThemeManager.FormBack;
        detailHost.Visible = true;
        detailHost.Resize += delegate { AdjustDetailHost(); };
        detailHost.VisibleChanged += delegate { AdjustDetailHost(); };

        detailContent.Controls.Add(txt);
        detailContent.Controls.Add(detailHost);
        detailScroll.Controls.Add(detailContent);
        detailScroll.Controls.Add(hero);
        detailWorkspace.Controls.Add(detailScroll);
        detailScroll.Resize += delegate { SyncDetailScrollExtent(); };
        SyncDetailScrollExtent();
    }

    // 分栏初始化：可拖动、最小宽度按窗口实际宽度收敛，窗口至少保留 300+320；
    // 详情内容宽度不足时由详情区纵向滚动承担，而不是把左右两栏压扁。
    void SetupWorkbenchSplit()
    {
        if (sp == null) return;

        // 顶层最小尺寸包含家族导航栏，且不超过当前屏幕工作区。
        Rectangle wa = Screen.FromControl(this).WorkingArea;
        int minW = 760;
        int minH = 620;
        if (wa.Width > 0) minW = Math.Min(minW, wa.Width);
        if (wa.Height > 0) minH = Math.Min(minH, wa.Height);
        Size minTarget = new Size(minW, minH);
        if (MinimumSize.Width != minTarget.Width || MinimumSize.Height != minTarget.Height) MinimumSize = minTarget;
        if (WindowState == FormWindowState.Normal && wa.Width > 0 && wa.Height > 0)
        {
            int w = Math.Min(wa.Width, Width);
            int h = Math.Min(wa.Height, Height);
            Bounds = new Rectangle(Math.Max(wa.Left, Math.Min(Left, wa.Right - w)),
                Math.Max(wa.Top, Math.Min(Top, wa.Bottom - h)), w, h);
        }

        sp.IsSplitterFixed = false;
        sp.SplitterWidth = 6;
        sp.Panel1.BackColor = ThemeManager.FormBack;
        sp.Panel2.BackColor = ThemeManager.FormBack;
        try { if (lblStatus != null) lblStatus.AutoSize = false; } catch { }
        try { if (lblVersion != null) lblVersion.Padding = new Padding(12, 0, 0, 0); } catch { }
        ApplySplitBounds();
        ApplySplitRatio();
        if (!workbenchSplitHooked)
        {
            workbenchSplitHooked = true;
            sp.SplitterMoved += delegate
            {
                if (sp.Width <= 0) return;
                float ratio = (float)sp.SplitterDistance / sp.Width;
                if (ratio >= 0.25f && ratio <= 0.75f) workbenchRailRatio = ratio;
            };
            sp.SizeChanged += delegate
            {
                ApplySplitBounds();
                ApplySplitRatio();
                // 一步缩放时 SplitContainer 可能保留旧 SplitterDistance，子面板暂时越界；
                // 位置不对则延后一拍重新分配并强制重排。
                if (sp.Panel2.Right != sp.ClientSize.Width || sp.Panel1.Height != sp.ClientSize.Height)
                {
                    sp.BeginInvoke((Action)delegate
                    {
                        if (sp.IsDisposed || !sp.IsHandleCreated) return;
                        ApplySplitBounds();
                        ApplySplitRatio();
                        sp.PerformLayout();
                    });
                }
            };
        }
    }

    void ApplySplitBounds()
    {
        if (sp == null || sp.Width <= 0) return;
        // 内容区保底：左列表 300、右详情 340；room 不足时按 room 收敛，
        // 保证 min1+min2+splitter 永不大于 sp.Width（否则 SplitContainer 内部会把窗口顶回去）。
        int min1 = 300, min2 = 340;
        int room = Math.Max(0, sp.Width - sp.SplitterWidth);
        if (room < min1 + min2)
        {
            min1 = Math.Min(min1, room / 2);
            min2 = Math.Min(min2, room - min1);
            if (min1 + min2 > room) min1 = Math.Max(1, room - min2);
        }
        try { if (sp.Panel1MinSize != min1) sp.Panel1MinSize = min1; } catch { }
        try { if (sp.Panel2MinSize != min2) sp.Panel2MinSize = min2; } catch { }
    }

    void ApplySplitRatio()
    {
        if (sp == null || sp.Width <= 0) return;
        int min1 = Math.Max(1, sp.Panel1MinSize);
        int min2 = Math.Max(1, sp.Panel2MinSize);
        int max = sp.Width - min2 - sp.SplitterWidth;
        // 等宽唯一解（max == min1）也必须赋值：否则缩放时 SplitterDistance 保留旧值，
        // 把 Panel2 挤到容器外（760 窄窗右栏整块不可见的直接原因）。
        if (max < min1) return;
        int desired = (int)Math.Round(sp.Width * workbenchRailRatio);
        desired = Math.Max(min1, Math.Min(max, desired));
        try { if (Math.Abs(sp.SplitterDistance - desired) > 1) sp.SplitterDistance = desired; } catch { }
    }

    // 卡片和概览共用一个纵向滚动区域，文本报告保留原生文本框的滚动行为。
    bool sizingDetail;
    void SyncDetailScrollExtent()
    {
        if (sizingDetail || detailScroll == null || detailContent == null || detailScroll.IsDisposed) return;
        if (detailScroll.ClientSize.Height <= 0 || detailHost == null) return;
        sizingDetail = true;
        try
        {
            int heroH = hero == null ? 0 : hero.Height;
            int contentH = Math.Max(150, detailScroll.ClientSize.Height - heroH);
            if (!txt.Visible)
            {
                int rows = detailContent.Padding.Vertical;
                foreach (Control c in detailHost.Controls) rows += c.Height + c.Margin.Vertical;
                contentH = Math.Max(contentH, rows);
            }
            if (detailContent.Height != contentH) detailContent.Height = contentH;
            if (detailHost.Height != contentH - detailContent.Padding.Vertical) detailContent.PerformLayout();
            int total = heroH + contentH;
            if (detailScroll.AutoScrollMinSize.Height != total)
                detailScroll.AutoScrollMinSize = new Size(0, total);
        }
        finally { sizingDetail = false; }
    }

    void AdjustDetailHost()
    {
        if (detailHost == null || adjustingDetail || detailHost.IsDisposed || detailHost.ClientSize.Width <= 0) return;
        adjustingDetail = true;
        try
        {
            detailHost.SuspendLayout();
            foreach (Control c in detailHost.Controls)
            {
                int width = Math.Max(1, detailHost.ClientSize.Width - c.Margin.Horizontal);
                if (c is Label) c.MaximumSize = new Size(width, 0);
                else if (c.Width != width) c.Width = width;
            }
        }
        finally
        {
            detailHost.ResumeLayout(true);
            adjustingDetail = false;
        }
        SyncDetailScrollExtent();
    }

    // 按像素宽度硬折行：优先在空格/路径分隔符处断开，没有断点时按字符断开
    internal static string WrapToWidth(string text, Font font, int width)
    {
        if (String.IsNullOrEmpty(text) || width <= 0) return text;
        StringBuilder result = new StringBuilder(text.Length);
        foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (result.Length > 0) result.Append('\n');
            int start = 0;
            while (start < line.Length)
            {
                // 整段量宽，避免逐字累加 GDI 的边距，特别是无空格的设备名和路径。
                int lo = start + 1, hi = line.Length;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) / 2;
                    int px = TextRenderer.MeasureText(line.Substring(start, mid - start), font,
                        new Size(int.MaxValue, 0), DiskLine).Width;
                    if (px <= width) lo = mid;
                    else hi = mid - 1;
                }
                int end = lo;
                if (end < line.Length)
                {
                    for (int p = end - 1; p > start + (end - start) / 2; p--)
                        if (" \t\\/:;，、".IndexOf(line[p]) >= 0) { end = p + 1; break; }
                    if (end > start + 1 && Char.IsHighSurrogate(line[end - 1])) end--;
                }
                result.Append(line, start, end - start);
                if (end < line.Length) result.Append('\n');
                start = end;
            }
        }
        return result.ToString();
    }

    static string AddBreakPoints(string text)
    {
        StringBuilder sb = new StringBuilder(text.Length + 8);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            sb.Append(c);
            if ((c == '\\' || c == '/' || c == ':' || c == ';' || c == '，' || c == '、') &&
                i > 0 && i < text.Length - 1 && text[i + 1] != '\u200B')
                sb.Append('\u200B');
        }
        return sb.ToString();
    }

    void UpdateWorkbenchSummary()
    {
        if (railMeta == null) return;
        List<DiskItem> list = disks ?? new List<DiskItem>();
        int white = 0, usb = 0;
        foreach (DiskItem d in list)
        {
            if (d.White) white++;
            if (d.CanEject) usb++;
        }
        string text = list.Count + " 块磁盘 · 已信任 " + white;
        if (usb > 0) text += " · 可移除 " + usb;
        railMeta.Text = text;
        AdjustDiskColumns();
        UpdateWorkbenchHealth();
        UpdateSelectionBanner();
    }

    void UpdateWorkbenchHealth()
    {
        if (healthBar != null) healthBar.SetDisks(disks);
    }

    void UpdateSelectionBanner()
    {
        if (selectionBanner != null) selectionBanner.SetDisk(Selected);
    }

    void UpdateWorkbenchClock()
    {
        if (railClock != null) railClock.Text = "最后刷新 " + DateTime.Now.ToString("HH:mm:ss");
    }

    void RefreshWorkbenchSelection()
    {
        if (hero == null) return;
        DiskItem d = Selected;
        if (d != null) hero.RefreshDisk(d);
        UpdateSelectionBanner();
    }

    // 列表健康列统一着色：浅/深色主题都保持可读，状态未读到时不染色
    internal static Color HealthColor(string health)
    {
        if (HealthIsGood(health)) return GoodTone();
        if (HealthIsCaution(health)) return WarnTone();
        if (HealthIsError(health)) return BadTone();
        return ThemeManager.SubText;
    }

    void ApplyDiskRowHealth()
    {
        if (lv == null) return;
        foreach (ListViewItem row in lv.Items)
        {
            DiskItem d = row.Tag as DiskItem;
            if (d == null) continue;
            if (row.SubItems.Count > 4) row.SubItems[4].ForeColor = HealthColor(d.Health);
            row.ToolTipText = (d.Notice==""?"":d.Notice+" · ")+d.Model + "（完整型号） · " + d.BusText + " · " + d.SizeText +
                " · 体检状态 " + (string.IsNullOrEmpty(d.Health) ? "未体检" : d.Health) +
                " · 盘符 " + d.DriveLabels + (d.White ? " · 已信任" : " · 未加白名单");
        }
    }

    // 无选中/无磁盘/加载中的工作台引导卡片
    void ShowWorkbenchIdle(string message)
    {
        if (detailHost == null) return;
        detailHost.SuspendLayout();
        try
        {
            Control[] old = new Control[detailHost.Controls.Count];
            detailHost.Controls.CopyTo(old, 0);
            detailHost.Controls.Clear();
            foreach (Control c in old) c.Dispose();


            Label hint = new Label();
            hint.AutoSize = true;
            hint.UseMnemonic = false;
            hint.Font = new Font("Microsoft YaHei UI", 9f);
            hint.ForeColor = ThemeManager.SubText;
            hint.Tag = "theme-muted";
            hint.Margin = new Padding(2, 0, 2, 6);
            hint.Text = message;
            AddCardRow(hint);

            List<string> lines = new List<string>();
            lines.Add("左侧列表来自本机物理磁盘枚举；容量、健康与接口信息均读取自设备本身。");
            lines.Add("选中磁盘后，右上方显示容量占用、健康状态与常用操作，下方按健康与寿命、使用情况、预期寿命、基本信息、接口特性分组。");
            lines.Add("设备插入或移除后自动刷新；新接入的 USB 磁盘会被优先选中，启动时先显示缓存列表再刷新真实数据。");
            AddDetailCard("磁盘工作台", lines);

            detailHost.Visible = true;
            txt.Visible = false;
            if (selectionBanner != null) selectionBanner.SetDisk(null);
            if (healthBar != null)
            {
                if (message != null && message.IndexOf("读取") >= 0) healthBar.SetLoading();
                else healthBar.SetEmpty(message);
            }
            if (hero != null) hero.SetIdle(message);
        }
        finally { detailHost.ResumeLayout(); }
        AdjustDetailHost();
    }

    // 供 hero 与详情区共用的设置启用态，避免禁用按钮仍显示高亮配色
    void SetButtonEnabled(Button button, bool enabled)
    {
        if (button == null || button.Enabled == enabled) return;
        button.Enabled = enabled;
        ThemeManager.StyleButton(button);
    }
}
