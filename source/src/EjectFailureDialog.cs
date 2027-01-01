using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

// ===================== 弹出失败诊断卡片（P0-4） =====================
// 替代原来简陋的 MessageBox.Show("弹出失败，原因：…")：
//   · 清晰展示 失败码 / 否决类型 / CR 码 / 设备型号 / 耗时 / 占用进程 / 处理建议
//   · 同一设备 5 分钟内第 2 次及以上失败时，顶部合并展示「已连续失败 N 次」+ 时间点 + 错误码变化 + 退避提示
//   · 底部按钮：重试弹出（仅传入重试回调时显示）/ 查看完整日志 / 稍后拔出（关闭）
// 安全约束：没有、也不会提供任何「强制卸载 / 强杀占用进程」按钮或逻辑。

internal sealed class EjectFailureDialog : Form
{
    private readonly EjectFailureDetail detail;
    private readonly List<EjectFailureEntry> history;
    private readonly bool allowRetry;

    private EjectFailureDialog(EjectFailureDetail detail, List<EjectFailureEntry> history,
        bool allowRetry, Action viewLog)
    {
        this.detail = detail == null ? new EjectFailureDetail() : detail;
        this.history = history == null ? new List<EjectFailureEntry>() : history;
        this.allowRetry = allowRetry;
        BuildUi(viewLog);
    }

    /// <summary>
    /// 显示诊断卡片并返回用户选择。
    /// owner 为 null 时用于 headless（无主窗体）；retry 非 null 时才显示「重试弹出」按钮，
    /// 用户点它且卡片返回 Retry 后由本方法回调 retry（调用方负责真正的重试动作）。
    /// </summary>
    public static DialogResult ShowCard(IWin32Window owner, EjectFailureDetail detail,
        List<EjectFailureEntry> history, Action retry, Action viewLog)
    {
        DialogResult r;
        if (detail != null && (detail.Code == EjectDiagnostics.CodeTargetChanged || detail.Code==EjectDiagnostics.CodeUnconfirmed || detail.Code==EjectDiagnostics.CodeDenied)) retry = null;
        using (EjectFailureDialog f = new EjectFailureDialog(detail, history, retry != null, viewLog))
        {
            r = owner == null ? f.ShowDialog() : f.ShowDialog(owner);
        }
        if (r == DialogResult.Retry && retry != null)
        {
            try { retry(); } catch { }
        }
        return r;
    }

    // ---------- 界面 ----------
    private void BuildUi(Action viewLog)
    {
        Text = AppInfo.Product + " 睿存 · 弹出失败诊断";
        Font = new Font("Microsoft YaHei UI", 9F);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterParent;
        UIUtil.FitToScreen(this);
        ClientSize = new Size(700, 620);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        ThemeManager.Prepare(this);

        int contentWidth = ClientSize.Width - 52 - SystemInformation.VerticalScrollBarWidth;

        Panel content = new Panel();
        content.Dock = DockStyle.Fill;
        content.AutoScroll = true;

        TableLayoutPanel root = new TableLayoutPanel();
        root.Dock = DockStyle.Top;
        root.AutoSize = true;
        root.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        root.ColumnCount = 1;
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.Padding = new Padding(18, 14, 18, 10);
        content.Controls.Add(root);

        // 标题
        Label title = new Label();
        title.Text = "安全弹出失败";
        title.Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold);
        title.AutoSize = true;
        title.Margin = new Padding(0, 0, 0, 2);
        AddRootRow(root, title);

        // 一句话摘要
        Label sub = new Label();
        sub.Text = detail.Summary.Length == 0 ? detail.Title : detail.Summary;
        sub.AutoSize = true;
        sub.MaximumSize = new Size(contentWidth, 0);
        sub.ForeColor = ThemeManager.SubText;
        sub.Margin = new Padding(0, 0, 0, 10);
        AddRootRow(root, sub);

        // 5 分钟内连续失败汇总（第 2 次起显示）
        string merged = EjectFailureHistory.Describe(history);
        if (merged.Length > 0)
        {
            Label band = new Label();
            band.Text = merged.TrimEnd();
            band.AutoSize = true;
            band.MaximumSize = new Size(contentWidth, 0);
            band.BackColor = ThemeManager.IsDark ? Color.FromArgb(58, 46, 24) : Color.FromArgb(255, 246, 226);
            band.ForeColor = ThemeManager.IsDark ? Color.FromArgb(246, 214, 150) : Color.FromArgb(122, 78, 12);
            band.Padding = new Padding(12, 10, 12, 10);
            band.Margin = new Padding(0, 0, 0, 12);
            AddRootRow(root, band);
        }

        // 关键字段网格
        TableLayoutPanel grid = new TableLayoutPanel();
        grid.ColumnCount = 2;
        grid.AutoSize = true;
        grid.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        grid.Width = contentWidth;
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, contentWidth - 96));
        grid.Margin = new Padding(0, 0, 0, 10);
        AddRootRow(root, grid);

        AddRow(grid, "失败码", detail.Code, true);
        AddRow(grid, "否决类型", detail.VetoLine(), false);
        AddRow(grid, "CR 码", detail.CrLine(), false);
        if (detail.Win32Code >= 0) AddRow(grid, "Win32 码", detail.Win32Line(), false);
        AddRow(grid, "设备型号", detail.Model.Length == 0 ? "—" : detail.Model, false);
        AddRow(grid, "盘符", detail.DeviceText.Length == 0 ? "—" : detail.DeviceText, false);
        AddRow(grid, "耗时", detail.DurationText(), true);
        AddRow(grid, "占用进程", detail.HoldersLine(), false);
        if (history.Count >= 2)
            AddRow(grid, "连续失败", history.Count + " 次 / " + EjectFailureHistory.WindowMinutes + " 分钟", true);

        // 处理建议
        Label adviceTitle = new Label();
        adviceTitle.Text = "处理建议";
        adviceTitle.AutoSize = true;
        adviceTitle.ForeColor = ThemeManager.SubText;
        adviceTitle.Margin = new Padding(0, 0, 0, 4);
        AddRootRow(root, adviceTitle);

        Panel adviceBox = new Panel();
        adviceBox.Width = contentWidth;
        adviceBox.Height = 112;
        adviceBox.Margin = new Padding(0, 0, 0, 10);
        TextBox advice = new TextBox();
        advice.Multiline = true;
        advice.ReadOnly = true;
        advice.TabStop = false;
        advice.ScrollBars = ScrollBars.Vertical;
        advice.BorderStyle = BorderStyle.FixedSingle;
        advice.Dock = DockStyle.Fill;
        advice.BackColor = ThemeManager.InputBack;
        advice.ForeColor = ThemeManager.Text;
        advice.Font = new Font("Microsoft YaHei UI", 9F);
        advice.Text = detail.Advice.Length == 0 ? "（暂无建议）" : detail.Advice;
        advice.SelectionStart = 0;
        advice.SelectionLength = 0;
        adviceBox.Controls.Add(advice);
        AddRootRow(root, adviceBox);

        // 安全声明
        Label safe = new Label();
        safe.Text = "安全提示：本工具只做诊断与建议，不会自动强制卸载设备，也不会结束占用进程。";
        safe.AutoSize = true;
        safe.MaximumSize = new Size(contentWidth, 0);
        safe.ForeColor = ThemeManager.SubText;
        safe.Margin = new Padding(0, 0, 0, 0);
        AddRootRow(root, safe);

        // 底部按钮
        FlowLayoutPanel bar = new FlowLayoutPanel();
        bar.Dock = DockStyle.Fill;
        bar.FlowDirection = FlowDirection.RightToLeft;
        bar.WrapContents = true;
        bar.AutoSize = true;
        bar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        bar.Padding = new Padding(12, 10, 16, 10);

        Button btnClose = MakeButton("稍后拔出（关闭）", 132);
        btnClose.DialogResult = DialogResult.Cancel;

        Button btnRetry = null;
        if (allowRetry)
        {
            btnRetry = MakeButton("重试弹出", 104);
            btnRetry.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            btnRetry.Click += delegate
            {
                DialogResult = DialogResult.Retry;
                Close();
            };
            bar.Controls.Add(btnRetry);
        }
        if (viewLog != null)
        {
            Button btnLog = MakeButton("查看完整日志", 118);
            btnLog.Click += delegate
            {
                try { viewLog(); } catch { }
            };
            bar.Controls.Add(btnLog);
        }
        bar.Controls.Add(btnClose);

        TableLayoutPanel shell = new TableLayoutPanel();
        shell.Dock = DockStyle.Fill;
        shell.ColumnCount = 1;
        shell.RowCount = 2;
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        shell.Controls.Add(content, 0, 0);
        shell.Controls.Add(bar, 0, 1);
        Controls.Add(shell);

        AcceptButton = btnClose;
        CancelButton = btnClose;
        ActiveControl = btnClose;

        // 按内容高度自适应（内容过高时由 AutoScroll 滚动）
        int want = root.GetPreferredSize(new Size(700, 0)).Height + 58 + 8;
        int h = Math.Max(420, Math.Min(780, want));
        ClientSize = new Size(700, h);

        ThemeManager.Apply(this);
    }

    private static void AddRootRow(TableLayoutPanel root, Control c)
    {
        int r = root.RowCount;
        root.RowCount = r + 1;
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(c, 0, r);
    }

    private static Button MakeButton(string text, int width)
    {
        Button b = new Button();
        b.Text = text;
        b.AutoSize = true;
        b.MinimumSize = new Size(width, 36);
        b.Padding = new Padding(8, 4, 8, 4);
        b.Margin = new Padding(8, 0, 0, 0);
        b.UseVisualStyleBackColor = true;
        return b;
    }

    private void AddRow(TableLayoutPanel grid, string name, string value, bool mono)
    {
        int r = grid.RowCount;
        grid.RowCount = r + 1;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        Label n = new Label();
        n.Text = name;
        n.AutoSize = true;
        n.ForeColor = ThemeManager.SubText;
        n.Margin = new Padding(0, 4, 8, 4);

        Label v = new Label();
        v.Text = value == null || value.Length == 0 ? "—" : value;
        v.AutoSize = true;
        v.UseMnemonic = false;
        v.MaximumSize = new Size(grid.ColumnStyles[1].Width > 0 ? (int)grid.ColumnStyles[1].Width - 8 : 520, 0);
        v.ForeColor = ThemeManager.Text;
        v.Margin = new Padding(0, 4, 0, 4);
        if (mono) v.Font = new Font("Consolas", 9.5f);

        grid.Controls.Add(n, 0, r);
        grid.Controls.Add(v, 1, r);
    }
}
