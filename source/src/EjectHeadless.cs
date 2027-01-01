using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Media;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// 安全弹出快捷方式的无主窗体入口。
// 所有磁盘都需要用户显式确认，单盘也不例外；
// 多盘时只有完整列表能唯一识别历史记录才会预选，快速列表须选择并核对。
// 结果反馈：成功弹出后给出明确的绿色成功提示（含设备名与耗时，短暂停留后自动关闭，也可点「完成」），
//          并播放系统提示音；失败仍是「弹出失败诊断卡片」（支持一键重试 + 查看完整日志）。
// 安全约束：不自动强制卸载、不强杀占用进程。
static class EjectHeadless
{
    // 单次运行最多尝试次数：只有用户手动点「重试弹出」才会进入下一轮，绝不自动重试
    const int MaxManualAttempts = 8;

    // 提前在后台执行原有只读枚举，与加载配置、样式和窗口创建重叠。
    internal sealed class DiskScan
    {
        internal List<DiskItem> Disks;
        internal List<MainForm.EjectDevice> Devices;
        internal Exception Error;
        internal volatile bool IsCompleted;
    }

    internal static DiskScan BeginScan()
    {
        DiskScan scan = new DiskScan();
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                scan.Devices = MainForm.EjectDevices();
                if (scan.Devices.Count == 0) scan.Disks = FullScan();
            }
            catch (Exception ex) { scan.Error = ex; }
            finally { scan.IsCompleted = true; } // 发布结果后才允许 UI 读取
        });
        return scan;
    }

    internal static List<DiskItem> FullScan()
    {
        Inventory available=MainForm.EnumerateDisks();
        if(available.Failed) throw new IOException(available.Summary);
        List<DiskItem> disks = available.FindAll(delegate (DiskItem x) { return x.CanEject; });
        foreach (DiskItem disk in disks) { string label = disk.DisplayName; }
        return disks;
    }

    internal static int Run(DiskScan scan)
    {
        try
        {
            // 慢设备也先显示可取消的选盘框。UI 线程只读取已完成的结果，
            // 取消后随窗体释放定时器，后台枚举不持有窗体且不会发起弹出。
            DiskItem pick;
            MainForm.EjectDevice device;
            using (EjectPickForm f = new EjectPickForm())
            using (System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer())
            {
                Exception error = null;
                Action check = delegate
                {
                    if (!scan.IsCompleted) return;
                    timer.Stop();
                    try
                    {
                        if (scan.Error != null) throw scan.Error;
                        List<DiskItem> disks = scan.Disks;
                        if (disks == null) f.SetDevices(scan.Devices);
                        else if (disks.Count == 0) f.DialogResult = DialogResult.Abort;
                        else f.SetDisks(disks, Settings.LastEject);
                    }
                    catch (Exception ex)
                    {
                        error = ex.GetBaseException();
                        f.DialogResult = DialogResult.Abort;
                    }
                };
                timer.Interval = 30;
                timer.Tick += delegate { check(); };
                f.Load += delegate { if (scan.IsCompleted) check(); else timer.Start(); };

                DialogResult result = f.ShowDialog();
                if (error != null) throw error;
                if (result == DialogResult.Abort)
                {
                    MessageBox.Show("没有检测到可安全弹出的移动硬盘/U 盘（USB 或雷电/USB4 外接）。\r\n插好设备后再点桌面的「安全弹出」。",
                        AppInfo.Product + " - 安全弹出", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 2;
                }
                if (result != DialogResult.OK || f.Selected == null) return 3;
                pick = f.Selected;
                device = f.SelectedDevice;
            }

            Program.PrepareAccent();
            if (!Program.IsAdmin()) return MainForm.LaunchOnce("eject",pick,null);
            return RunTarget(pick,device);
        }
        catch(Exception ex) { MessageBox.Show(ex.Message,AppInfo.Product); return 1; }
    }

    internal static int RunTarget(DiskItem pick, MainForm.EjectDevice device)
    {
        try {
            for (int attempt = 1; attempt <= MaxManualAttempts; attempt++)
            {
                EjectConfirmation confirmation = EjectConfirmation.Request(null, pick);
                if (confirmation == null) return 3;
                // 进度窗口先出现，弹出在后台线程跑：点击后立刻有反馈，不会出现「窗口没了但还在等」的空档
                List<EjectFailureEntry> recent = null;
                EjectFailureDetail fail = null;
                long ms = 0;
                bool ok = false;

                using (EjectProgressForm pf = new EjectProgressForm(pick, device, confirmation))
                {
                    pf.Begin(attempt);
                    Application.Run(pf);
                    ok = pf.Succeeded;
                    ms = pf.ElapsedMilliseconds;
                    fail = pf.Failure;
                    recent = pf.RecentFailures;
                }

                if (ok)
                {
                    EjectFailureHistory.Reset(pick.HistoryKey);
                    return 0;
                }

                // 失败：诊断卡片（headless 没有主窗体，retry 传空回调由外层循环重新开始）
                DialogResult r = EjectFailureDialog.ShowCard(null, fail, recent,
                    delegate { }, delegate { OpenLogFile(); });
                if (r != DialogResult.Retry) return 1;
            }
            return 1;
        }
        catch (Exception ex)
        {
            try { AppLog.Error("弹出", ex); } catch { }
            MessageBox.Show("安全弹出失败：" + ex.Message,
                AppInfo.Product + " - 安全弹出", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
    }

    // 「查看完整日志」：headless 下直接打开当天日志文件（没有则打开日志目录）
    static void OpenLogFile()
    {
        try
        {
            string p = AppLog.TextPath();
            if (File.Exists(p)) { Process.Start("notepad.exe", "\"" + p + "\""); return; }
            string dir = AppLog.LogDir;
            if (Directory.Exists(dir)) { Process.Start("explorer.exe", "\"" + dir + "\""); return; }
            MessageBox.Show("日志目录还不存在：\r\n" + dir,
                AppInfo.Product + " - 安全弹出", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("打开日志失败：" + ex.Message,
                AppInfo.Product + " - 安全弹出", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}

// 弹出进度 / 结果窗口：
//   开始时显示「正在安全弹出 目标 + 已用时间」，弹出在后台线程执行；
//   成功 → 变成绿色 ✔ 提示并停留 1.8 秒后自动关闭（也可点「完成」）；
//   失败 → 直接关闭并把诊断数据交给调用方去弹「失败诊断卡片」。
class EjectProgressForm : Form
{
    readonly DiskItem disk;
    readonly MainForm.EjectDevice device;
    readonly EjectConfirmation confirmation;
    readonly Label head;
    readonly Label sub;
    readonly Label hint;
    readonly ProgressBar bar;
    readonly Button done;
    readonly System.Windows.Forms.Timer tick;

    readonly Stopwatch watch = Stopwatch.StartNew();
    bool running;

    internal bool Succeeded { get; private set; }
    internal long ElapsedMilliseconds { get; private set; }
    internal EjectFailureDetail Failure { get; private set; }
    internal List<EjectFailureEntry> RecentFailures { get; private set; }

    public EjectProgressForm(DiskItem d, MainForm.EjectDevice device, EjectConfirmation confirmation)
    {
        disk = d;
        this.confirmation = confirmation;
        this.device = device;
        Text = AppInfo.Product + " 睿存 · 安全弹出";
        ClientSize = new Size(452, 188);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = true;
        BackColor = Color.FromArgb(250, 250, 252);
        Font = new Font("Microsoft YaHei UI", 9F);
        try { Icon = AppIconLoader.Get(); } catch { }

        head = new Label();
        head.Text = "正在安全弹出 ...";
        head.Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold);
        head.AutoSize = true;
        head.Location = new Point(20, 18);
        head.ForeColor = Color.FromArgb(38, 40, 46);
        Controls.Add(head);

        sub = new Label();
        sub.Text = "磁盘 " + d.Number + " · " + d.DisplayName + (d.DisplayName == d.Model ? "" : "（" + d.Model + "）");
        sub.AutoSize = true;
        sub.Location = new Point(22, 62);
        sub.ForeColor = Color.FromArgb(70, 70, 76);
        Controls.Add(sub);

        Label meta = new Label();
        meta.Text = d.DriveLabels + "    容量 " + d.SizeText + "    接口 " + d.BusText;
        meta.AutoSize = true;
        meta.Location = new Point(22, 86);
        meta.ForeColor = Color.FromArgb(120, 120, 128);
        Controls.Add(meta);

        bar = new ProgressBar();
        bar.Style = ProgressBarStyle.Marquee;
        bar.MarqueeAnimationSpeed = 24;
        bar.Location = new Point(22, 116);
        bar.Size = new Size(408, 8);
        Controls.Add(bar);

        hint = new Label();
        hint.Text = "请稍候：正在刷新缓存、卸载卷并通知系统移除设备 ...";
        hint.AutoSize = true;
        hint.Location = new Point(22, 134);
        hint.ForeColor = Color.FromArgb(130, 130, 138);
        Controls.Add(hint);

        done = new Button();
        done.Text = "完成";
        done.Size = new Size(92, 30);
        done.Location = new Point(338, 146);
        done.Visible = false;
        done.Click += delegate { Close(); };
        Controls.Add(done);

        tick = new System.Windows.Forms.Timer();
        tick.Interval = 250;
        tick.Tick += delegate
        {
            if (!running) return;
            hint.Text = "请稍候：正在刷新缓存、卸载卷并通知系统移除设备 ...  " +
                        (watch.ElapsedMilliseconds / 1000.0).ToString("0.0") + " s";
        };

        Shown += delegate { StartWork(); };
        FormClosing += delegate(object s, FormClosingEventArgs e)
        {
            // 弹出进行中不允许关窗：避免用户以为「关掉窗口就等于没弹出」，实际后台仍在移除设备
            if (running && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            tick.Stop();
        };

        Disposed += delegate { try { tick.Dispose(); } catch { } };
    }

    internal void Begin(int attempt)
    {
        this.attemptNo = attempt;
    }

    int attemptNo = 1;

    void StartWork()
    {
        running = true;
        watch.Restart();
        tick.Start();
        ThreadPool.QueueUserWorkItem(delegate
        {
            StringBuilder sb = new StringBuilder();
            Stopwatch sw = Stopwatch.StartNew();
            bool ok = false;
            try
            {
                ok = MainForm.EjectUsbDisk(confirmation, sb, device);
            }
            catch (Exception ex)
            {
                try { sb.AppendLine("异常: " + ex.Message); } catch { }
            }
            long ms = sw.ElapsedMilliseconds;

            EjectFailureDetail fail = null;
            List<EjectFailureEntry> recent = null;
            try
            {
                if (ok)
                {
                    AppLog.Action("弹出", "eject", "success", disk.HistoryKey, disk.Model, ms, "0",
                        "letters=" + disk.LettersText + " src=headless attempt=" + attemptNo);
                }
                else
                {
                    string body = sb.ToString();
                    fail = EjectDiagnostics.Parse(body, disk.Model, disk.HistoryKey, ms);
                    fail.DeviceText = disk.DriveLabels;
                    recent = EjectFailureHistory.Add(disk.HistoryKey, fail);
                    EjectDiagnostics.ApplyAdvice(fail, recent.Count);
                    AppLog.ErrorAction("弹出", "eject", disk.HistoryKey, disk.Model, ms, fail.Code,
                        EjectDiagnostics.LogDetail(fail) + " src=headless attempt=" + attemptNo);
                }
            }
            catch { }

            try
            {
                BeginInvoke((Action)delegate { Finish(ok, ms, fail, recent); });
            }
            catch { }
        });
    }

    void Finish(bool ok, long ms, EjectFailureDetail fail, List<EjectFailureEntry> recent)
    {
        running = false;
        tick.Stop();
        ElapsedMilliseconds = ms;
        Succeeded = ok;
        Failure = fail;
        RecentFailures = recent;

        if (!ok)
        {
            DialogResult = DialogResult.Abort;
            Close();
            return;
        }

        // 成功提示：绿色勾 + 设备名 + 耗时，停留一会儿让用户看清，然后自动关闭
        head.Text = "✔ 已安全弹出";
        head.ForeColor = Color.FromArgb(16, 124, 62);
        string name = disk.DisplayName;
        if (name != disk.Model) name += "（" + disk.Model + "）";   // 名称与型号相同时不重复显示括号
        sub.Text = name + " " + disk.DriveLabels + " 已移除";
        sub.ForeColor = Color.FromArgb(40, 44, 50);
        hint.Text = "现在可以拔掉数据线了    用时 " + (ms / 1000.0).ToString("0.0") + " s";
        hint.ForeColor = Color.FromArgb(34, 120, 74);
        bar.Visible = false;
        done.Visible = true;
        done.Text = "完成";
        done.BringToFront();
        AcceptButton = done;
        ActiveControl = done;

        try { SystemSounds.Asterisk.Play(); } catch { }

        System.Windows.Forms.Timer hold = new System.Windows.Forms.Timer();
        hold.Interval = 1800;
        hold.Tick += delegate { hold.Stop(); hold.Dispose(); try { Close(); } catch { } };
        hold.Start();
    }
}

// 快捷方式弹出前的选盘 + 确认窗口（单盘、多盘均显示，回车确认）
class EjectPickForm : Form
{
    private readonly ComboBox combo;
    private readonly Label detail, title, warn;
    private readonly Button ok, fullScan;
    private readonly System.Windows.Forms.Timer checkTimer;
    private DeviceCheck currentCheck;
    private bool completeList;
    private readonly Dictionary<MainForm.EjectDevice, DeviceCheck> checks =
        new Dictionary<MainForm.EjectDevice, DeviceCheck>();

    private sealed class DeviceCheck
    {
        internal volatile bool Done;
        internal DiskItem Disk;
    }

    internal MainForm.EjectDevice SelectedDevice { get; private set; }
    public DiskItem Selected { get; private set; }

    public EjectPickForm()
    {
        SuspendLayout();
        Text = AppInfo.Product + " 睿存 · 安全弹出";
        ClientSize = new Size(470, 300);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        TopMost = true;
        Font = new Font("Microsoft YaHei UI", 9F);
        BackColor = Color.FromArgb(250, 250, 252);

        title = new Label();
        title.Text = "正在读取可安全弹出的移动磁盘…";
        title.Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
        title.AutoSize = true;
        title.Location = new Point(18, 16);
        Controls.Add(title);

        combo = new SettingChoice();
        combo.DropDownStyle = ComboBoxStyle.DropDownList;
        combo.Location = new Point(18, 50);
        combo.Size = new Size(434, 26);
        combo.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        combo.Enabled = false;
        var field = new SettingField(combo,"移动磁盘");
        Controls.Add(field);

        detail = new Label();
        detail.AutoSize = false;
        detail.UseMnemonic = false;
        detail.Location = new Point(18, 88);
        detail.Size = new Size(434, 92);
        detail.ForeColor = Color.FromArgb(70, 70, 76);
        Controls.Add(detail);

        warn = new Label();
        warn.AutoSize = false;
        warn.Location = new Point(18, 188);
        warn.Size = new Size(434, 54);
        warn.ForeColor = Color.FromArgb(150, 100, 30);
        Controls.Add(warn);

        Button cancel = new NumberButton("取消",false);
        cancel.Text = "取消";
        cancel.Size = new Size(92, 30);
        cancel.Location = new Point(258, 250);
        cancel.DialogResult = DialogResult.Cancel;
        Controls.Add(cancel);

        ok = new NumberButton("等待核对",false);
        ok.EnabledChanged += delegate { ok.Text = ok.Enabled ? "下一步" : "等待核对"; };
        ok.Enabled = false;
        ok.Size = new Size(102, 30);
        ok.Location = new Point(356, 250);
        ok.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        Controls.Add(ok);

        ok.Click += delegate
        {
            if (!ok.Enabled || !combo.Enabled) return;
            Item it = combo.SelectedItem as Item;
            if (it != null && it.Disk.CanRequestEject)
            {
                Selected = it.Disk;
                SelectedDevice = null;
            }
            else if (combo.SelectedItem is MainForm.EjectDevice && currentCheck != null &&
                     currentCheck.Done && currentCheck.Disk != null && currentCheck.Disk.CanRequestEject)
            {
                Selected = currentCheck.Disk;
                SelectedDevice = combo.SelectedItem as MainForm.EjectDevice;
            }
            else return;
            DialogResult = DialogResult.OK;
            Close();
        };
        CancelButton = cancel;

        fullScan = new NumberButton("查找其他磁盘",false);
        fullScan.Text = "查找其他磁盘";
        fullScan.Size = new Size(120, 30);
        fullScan.Location = new Point(18, 250);
        fullScan.Visible = false;
        fullScan.Click += delegate { ScanAll(); };
        Controls.Add(fullScan);

        checkTimer = new System.Windows.Forms.Timer();
        checkTimer.Interval = 20;
        checkTimer.Tick += delegate { UpdateCheckedDevice(); };
        Disposed += delegate { checkTimer.Dispose(); };
        combo.SelectedIndexChanged += delegate { SelectDevice(); };
        warn.Tag="theme-accent";
        Program.PrepareAccent();
        ThemeManager.Prepare(this);
        ThemeManager.Apply(this);
        Action layout = delegate {
            int pad=NumberStyle.S(18), gap=NumberStyle.S(10);
            int width=Math.Min(NumberStyle.S(500),Screen.FromControl(this).WorkingArea.Width-40);
            int inner=width-2*pad;
            title.Location=new Point(pad,pad);
            field.SetBounds(pad-NumberStyle.S(3),title.Bottom+gap,inner+NumberStyle.S(6),field.GetPreferredSize(Size.Empty).Height);
            int dh=Math.Max(Font.Height*3,detail.GetPreferredSize(new Size(inner,0)).Height);
            detail.SetBounds(pad,field.Bottom+gap,inner,dh);
            int wh=Math.Max(Font.Height*2,warn.GetPreferredSize(new Size(inner,0)).Height);
            warn.SetBounds(pad,detail.Bottom+gap,inner,wh);
            int y=warn.Bottom+gap, h=Font.Height+NumberStyle.S(22);
            fullScan.SetBounds(pad,y,NumberStyle.S(135),h);
            ok.SetBounds(width-pad-NumberStyle.S(110),y,NumberStyle.S(110),h);
            cancel.SetBounds(ok.Left-NumberStyle.S(104),y,NumberStyle.S(100),h);
            ClientSize=new Size(width,y+h+pad);
        };


        detail.TextChanged+=delegate { layout(); };
        warn.TextChanged+=delegate { layout(); };
        Shown+=delegate { layout(); };
        layout();
        ResumeLayout(true);
    }

    internal void SetDevices(List<MainForm.EjectDevice> devices)
    {
        ResetSelection(false);
        title.Text = "选择要安全弹出的移动磁盘";
        detail.Text = "选中设备后读取该盘的盘符和容量，核对后才能确认。";
        if (devices == null || devices.Count == 0)
        {
            detail.Text = "未找到可选设备，请重新连接后再试。";
            return;
        }
        // 同一物理盘可能经多个设备接口出现。只比较本轮核实的编号，不按名称或容量合并。
        HashSet<int> seen = new HashSet<int>();
        foreach (MainForm.EjectDevice device in devices)
            if (device.Number < 0 || seen.Add(device.Number)) combo.Items.Add(device);
        if (combo.Items.Count > 1) combo.Items.Insert(0, "请选择磁盘");
        combo.Enabled = true;
        fullScan.Visible = true;
        combo.SelectedIndex = 0;
        ActiveControl = combo;
    }

    private void SelectDevice()
    {
        ok.Enabled = false;
        AcceptButton = null;
        checkTimer.Stop();
        currentCheck = null;
        warn.Text = "";
        if (completeList)
        {
            Item item = combo.SelectedItem as Item;
            if (item == null || !item.Disk.CanRequestEject)
            {
                detail.Text = "请选择一块移动磁盘，核对盘符、容量和序列号后再确认。";
                return;
            }
            ShowDetail(item.Disk);
            warn.Text = "下一步将核对素材任务并请你确认弹出。确认成功前请勿拔盘。";
            ok.Enabled = true;
            AcceptButton = ok;
            return;
        }
        MainForm.EjectDevice device = combo.SelectedItem as MainForm.EjectDevice;
        if (device == null)
        {
            detail.Text = "选中设备后读取该盘的盘符和容量，核对后才能确认。";
            return;
        }

        detail.Text = "正在核对选中磁盘的盘符和容量…";
        if (!checks.TryGetValue(device, out currentCheck) || (currentCheck.Done && currentCheck.Disk == null))
        {
            DeviceCheck check = new DeviceCheck();
            currentCheck = check;
            checks[device] = check;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    DiskItem disk = device.Check();
                    if (disk != null) { string label = disk.DisplayName; }
                    check.Disk = disk;
                }
                catch (Exception ex) { AppLog.Error("读取磁盘", ex); }
                finally { check.Done = true; }
            });
        }
        if (currentCheck.Done) UpdateCheckedDevice();
        else checkTimer.Start();
    }

    private void UpdateCheckedDevice()
    {
        if (currentCheck == null || !currentCheck.Done) return;
        checkTimer.Stop();
        if (currentCheck.Disk == null || !currentCheck.Disk.CanRequestEject)
        {
            detail.Text = "无法核对该磁盘。请重新连接设备，或点「查找其他磁盘」。";
            return;
        }
        ShowDetail(currentCheck.Disk);
        warn.Text = "请先关闭占用该盘的窗口、同步或扫描任务。下一步将核对素材并请你确认。";
        ok.Enabled = true;
        AcceptButton = ok;
    }

    private void ScanAll()
    {
        checkTimer.Stop();
        currentCheck = null;
        combo.Enabled = false;
        ok.Enabled = false;
        AcceptButton = null;
        fullScan.Enabled = false;
        detail.Text = "正在查找全部可安全弹出的移动磁盘…";
        DeviceCheck status = new DeviceCheck();
        List<DiskItem> disks = null;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try { disks = EjectHeadless.FullScan(); }
            catch (Exception ex) { AppLog.Error("读取磁盘", ex); }
            finally { status.Done = true; }
        });
        var timer = new System.Windows.Forms.Timer { Interval = 30 };
        Disposed += delegate { timer.Dispose(); };
        timer.Tick += delegate
        {
            if (!status.Done) return;
            timer.Dispose();
            if (disks != null && disks.Count > 0) SetDisks(disks, Settings.LastEject);
            else
            {
                detail.Text = "没有找到可安全弹出的磁盘，请重新连接设备后再试。";
                combo.Enabled = true;
                fullScan.Enabled = true;
            }
        };
        timer.Start();
    }

    private void ResetSelection(bool complete)
    {
        checkTimer.Stop();
        currentCheck = null;
        Selected = null;
        SelectedDevice = null;
        ok.Enabled = false;
        AcceptButton = null;
        combo.Enabled = false;
        completeList = complete;
        combo.Items.Clear();
        warn.Text = "";
    }

    internal void SetDisks(List<DiskItem> disks, string preferKey)
    {
        ResetSelection(true);
        fullScan.Visible = false;
        List<DiskItem> choices = disks == null ? new List<DiskItem>() :
            disks.FindAll(delegate(DiskItem d) { return d != null && d.CanEject; });
        bool onlyOne = choices.Count == 1;
        title.Text = onlyOne ? "确认要安全弹出的移动磁盘" : "选择要安全弹出的移动磁盘";
        if (choices.Count == 0)
        {
            detail.Text = "未找到可安全弹出的移动磁盘，请重新连接后再试。";
            return;
        }
        DiskItem preferred = onlyOne && choices[0].CanRemember ? choices[0] : DiskSelection.FindUnique(choices, preferKey);
        if (preferred == null) combo.Items.Add("请选择磁盘");
        foreach (DiskItem disk in choices) combo.Items.Add(new Item(disk));
        combo.Enabled = true;
        combo.SelectedIndex = preferred == null ? 0 : choices.IndexOf(preferred);
        ActiveControl = combo;
    }

    private void ShowDetail(DiskItem d)
    {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("磁盘 " + d.Number + "  ·  " + d.DisplayName + (d.DisplayName != d.Model ? "（" + d.Model + "）" : ""));
        sb.AppendLine("容量：" + d.SizeText + (d.FreeText.Length > 0 ? "    可用：" + d.FreeText : "") + "    盘符：" + d.DriveLabels);
        sb.AppendLine("接口：" + d.BusText + (!d.CanRemember ? "    身份待核对，不继承历史" : "    序列号：" + d.Serial));
        detail.Text = sb.ToString();
    }

    private class Item
    {
        public readonly DiskItem Disk;
        public Item(DiskItem d) { Disk = d; }
        public override string ToString()
        {
            string name = Disk.DisplayName;
            if (name != Disk.Model) name += "（" + Disk.Model + "）";
            return "磁盘 " + Disk.Number + " · " + Disk.DriveLabels + " · " + name + " · " + Disk.SizeText;
        }
    }
}
