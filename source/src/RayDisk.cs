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

// ===================== 产品信息 =====================

partial class MainForm : Form
{
    ListView lv = new ListView();
    TextBox txt = new TextBox();
    FlowLayoutPanel detailHost;
    StatusStrip status = new StatusStrip();
    ToolStripStatusLabel lblStatus = new ToolStripStatusLabel();
    ToolStripStatusLabel lblVersion = new ToolStripStatusLabel();
    ToolStrip tool = new ToolStrip();
    ToolStripButton btnRefresh, btnInfo, btnHistory, btnWhitelist, btnHealth, btnEject, btnEjectShortcut, btnSpeed, btnScan;
    SplitContainer sp;
    bool recordHistory, recordActivity;
    List<DiskItem> disks = new List<DiskItem>();
    volatile bool busy = false;
    ToolStripMenuItem menuScan;
    SurfaceScan activeScan;
    bool scanning { get { return activeScan != null; } }
    readonly Dictionary<string, SurfaceScan> lastScans = new Dictionary<string, SurfaceScan>();
    bool autoEject = false;
    bool closeAfterAction = false;
    bool pickTest = false;
    bool prompted = false;
    bool closeAfterScan;
    bool startupLogged = false;
    string lastDiskSignature = "";
    readonly ProbeQueue probes = new ProbeQueue();
    int detailGen = 0;

    const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2;
    const uint OPEN_EXISTING = 3;
    const uint IOCTL_SCSI_PASS_THROUGH_DIRECT = 0x0004D014;
    const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405C;
    const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;
    const uint FSCTL_LOCK_VOLUME = 0x00090018;
    const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;
    const uint StorageDeviceProperty = 0;
    const uint StorageDeviceProtocolSpecificProperty = 49;
    const uint PropertyStandardQuery = 0;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share,
        IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
    static extern bool IoCtlA(SafeFileHandle h, uint code, byte[] inBuf, uint inSize,
        byte[] outBuf, uint outSize, out uint ret, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
    static extern bool IoCtlP(SafeFileHandle h, uint code, IntPtr inBuf, uint inSize,
        IntPtr outBuf, uint outSize, out uint ret, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool FlushFileBuffers(SafeFileHandle h);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Locate_DevNodeW(out uint devInst, string devId, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Parent(out uint parent, uint devInst, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_IDW(uint devInst, StringBuilder buffer, int len, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Request_Device_EjectW(uint devInst, out int vetoType,
        StringBuilder vetoName, int nameLen, IntPtr hwnd);

    [StructLayout(LayoutKind.Sequential)]
    struct SPT
    {
        public ushort Length;
        public byte ScsiStatus, PathId, TargetId, Lun, CdbLength, SenseInfoLength, DataIn;
        public uint DataTransferLength, TimeOutValue;
        public IntPtr DataBuffer;
        public uint SenseInfoOffset;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] Cdb;
    }

    public MainForm(bool ejectMode, bool pickTest)
    {
ThemeManager.Prepare(this);
        autoEject = ejectMode;
        closeAfterAction = ejectMode;
        if (closeAfterAction) { ShowInTaskbar = false; WindowState = FormWindowState.Minimized; }
        this.pickTest = pickTest;
        Text = AppInfo.FullTitle + (ejectMode ? " - 安全弹出" : "");
        Size = new Size(1020, 660);
        MinimumSize = new Size(840, 520);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(6F, 13F);
        AutoScaleMode = AutoScaleMode.Font;
        Font = new Font("Microsoft YaHei UI", 9f);
        try { Icon = AppIconLoader.Get(); } catch { }

        BuildBody();
        BuildStatus();
        BuildToolbar();
        BuildMenu();
        FamilySidebar.AttachActions(this, "MaDisX", "睿存", AppInfo.Version,
            new string[] { "刷新磁盘", "详细信息", "插入历史", "白名单", "健康体检", "安全弹出", "速度测试", "全盘扫描", "日志管家", "关于" },
            delegate(int i)
            {
                if (i == 0) btnRefresh.PerformClick();
                else if (i == 1) btnInfo.PerformClick();
                else if (i == 2) btnHistory.PerformClick();
                else if (i == 3) btnWhitelist.PerformClick();
                else if (i == 4) btnHealth.PerformClick();
                else if (i == 5) btnEject.PerformClick();
                else if (i == 6) btnSpeed.PerformClick();
                else if (i == 7) DoScan(true);
                else if (i == 8) OpenLogKeeper();
                else ShowAbout();
            });
        ThemeManager.Apply(this);
        FamilySidebar.Refresh(this);

        System.Windows.Forms.Timer priv = new System.Windows.Forms.Timer();
        // 设备变化轮询：4 秒一次，比对签名后自动刷新列表
        priv.Interval = 4000;
        priv.Tick += delegate { RequestProbe(false); };
        priv.Start();

        Load += (s, e) =>
        {
            try { SetupWorkbenchSplit(); } catch { }
            AppendLine(AppInfo.Banner);
            AppendLine("");
            ShowWorkbenchIdle("正在读取磁盘列表 ...");
            if (recordHistory) ShowCachedDisks();
            LoadDisks();
        };
        FormClosing += (s, e) =>
        {
            if (scanning)
            {
                activeScan.Cancel();
                UpdateButtons();
                if (e.CloseReason == CloseReason.UserClosing)
                {
                    closeAfterScan = true;
                    e.Cancel = true;
                    SetStatus("正在停止扫描，当前读取结束后关闭窗口…");
                    return;
                }
            }
            try { if(recordHistory) DeviceMonitor.Flush(); } catch { }
        };

    }

    // ---------- 界面 ----------
    void BuildMenu()
    {
        MenuStrip menu = new MenuStrip();
        menu.Font = Font;

        ToolStripMenuItem file = new ToolStripMenuItem("文件(&F)");
        file.DropDownItems.Add(Item("刷新磁盘列表", Keys.F5, delegate { LoadDisks(); }));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(Item("退出", Keys.None, delegate { Close(); }));

        ToolStripMenuItem tools = new ToolStripMenuItem("磁盘(&D)");
        tools.DropDownItems.Add(Item("详细信息（显示在右侧）", Keys.Control | Keys.I, delegate { ShowDetailsFor(Selected); }));
        tools.DropDownItems.Add(Item("详细信息（独立窗口）...", Keys.None, delegate { DoInfo(); }));
        tools.DropDownItems.Add(Item("健康体检", Keys.F6, delegate { DoHealth(); }));
        tools.DropDownItems.Add(Item("安全弹出可移动磁盘", Keys.F7, delegate { DoEject(); }));
        tools.DropDownItems.Add(Item("速度测试", Keys.F8, delegate { DoSpeed(); }));
        menuScan = Item("全盘表面扫描", Keys.F9, delegate { DoScan(); });
        tools.DropDownItems.Add(menuScan);
        tools.DropDownItems.Add(Item("上次扫描报告", Keys.Control | Keys.F9, delegate { ShowLastScan(); }));

        ToolStripMenuItem settings = new ToolStripMenuItem("设置(&S)");
        settings.DropDownItems.Add(Item("白名单管理...", Keys.Control | Keys.W, delegate { ShowWhitelist(); }));
        var history=new ToolStripMenuItem("本次运行记录设备历史和缓存"){CheckOnClick=true};
        var activity=new ToolStripMenuItem("本次运行记录未信任外接盘文件活动"){CheckOnClick=true};
        history.CheckedChanged+=delegate {
            if(recordHistory && !history.Checked) DeviceMonitor.Flush();
            recordHistory=history.Checked;
            prompted=false; LoadDisks();
        };
        activity.CheckedChanged+=delegate {
            recordActivity=activity.Checked;
            ApplyTrustState(disks);
        };
        settings.DropDownItems.Add(history);
        settings.DropDownItems.Add(activity);
        settings.DropDownItems.Add(Item("所选磁盘的临时授权会话…",Keys.None,delegate{AccessFor("session",Selected);}));
        settings.DropDownItems.Add(Item("导入只读报告…",Keys.None,delegate{ImportReport();}));
        settings.DropDownItems.Add(BuildLogLevelMenu());
        settings.DropDownItems.Add(Item("打开日志目录", Keys.None, delegate { OpenLogDir(); }));
        settings.DropDownItems.Add(new ToolStripSeparator());
        var links=new ToolStripMenuItem("创建本机快捷方式");
        foreach(string arg in new[]{"","-whitelist","-changelog","-eject-headless"}) {
            string route=arg;
            string label=route==""?"主窗口":route=="-whitelist"?"白名单":route=="-changelog"?"升级日志":"安全弹出";
            links.DropDownItems.Add(Item(label+"…",Keys.None,delegate {
                using(var dialog=new SaveFileDialog{Title="保存快捷方式",FileName="RayDisk 公开版 - "+label+".lnk",
                    Filter="Windows 快捷方式|*.lnk",AddExtension=true,DefaultExt="lnk",DereferenceLinks=false,RestoreDirectory=true}) {
                    if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                    try {
                        if(!dialog.FileName.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase) || dialog.FileName.StartsWith(@"\\") ||
                            dialog.FileName.IndexOf(':',2)>=0)throw new IOException("请选择本地 .lnk 文件。");
                        ShortcutTools.Create(dialog.FileName,route,label);SetStatus("已创建 "+label+" 快捷方式");
                    } catch(Exception ex){MessageBox.Show(this,ex.Message,AppInfo.Product);}
                }
            }));
        }
        settings.DropDownItems.Add(links);
        settings.DropDownItems.Add(Item("在桌面创建「安全弹出」快捷方式...", Keys.None, delegate { CreateEjectShortcut(); }));
        settings.DropDownItems.Add(new ToolStripSeparator());
        settings.DropDownItems.Add(Item("修复本程序的快捷方式图标…", Keys.None, delegate {
            if(MessageBox.Show(this,"仅检查当前用户桌面和开始菜单中指向本程序的快捷方式，更新图标。继续？",
                AppInfo.Product,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                SetStatus("已更新 "+ShortcutRepair.Run()+" 个图标");
        }));
        settings.DropDownItems.Add(ThemeManager.CreateMenu());

        ToolStripMenuItem help = new ToolStripMenuItem("帮助(&H)");
        help.DropDownItems.Add(Item("使用说明", Keys.None, delegate { OpenDoc("说明.txt"); }));
        help.DropDownItems.Add(Item("升级日志", Keys.None, delegate { ShowChangelog(); }));
        help.DropDownItems.Add(Item("查看本地日志", Keys.None, delegate { OpenLogKeeper(); }));
        help.DropDownItems.Add(Item("设备插入历史...", Keys.F12, delegate { ShowHistory(); }));
        help.DropDownItems.Add(Item("非白名单设备行为记录...", Keys.F11, delegate { ShowActivity(); }));
        help.DropDownItems.Add(new ToolStripSeparator());
        help.DropDownItems.Add(Item("关于 RayDisk 睿存", Keys.None, delegate { ShowAbout(); }));

        menu.Items.Add(file); menu.Items.Add(tools); menu.Items.Add(settings); menu.Items.Add(help);
        MainMenuStrip = menu;
        Controls.Add(menu);
    }

    // 日志级别切换（写入 settings.json 的 logLevel）
    ToolStripMenuItem logLevelRoot;
    readonly List<ToolStripMenuItem> logLevelItems = new List<ToolStripMenuItem>();

    ToolStripMenuItem BuildLogLevelMenu()
    {
        logLevelRoot = new ToolStripMenuItem("日志级别");
        logLevelItems.Clear();
        string[] levels = { "DEBUG", "INFO", "WARN", "ERROR" };
        foreach (string lv in levels)
        {
            string v = lv;
            ToolStripMenuItem it = new ToolStripMenuItem();
            logLevelItems.Add(it);
            it.Click += delegate
            {
                Settings.LogLevel = v;
                if(Settings.LogLevel!=v){SetStatus(Settings.LastError);return;}
                AppLog.MinLevel = v;
                AppLog.Action("设置", "log_level", "config", "success", "", "", 0, "0",
                    "日志级别切换为 " + v);
                SetStatus("日志级别已切换为 " + v);
                RefreshLogLevelMarks();
            };
            logLevelRoot.DropDownItems.Add(it);
        }
        RefreshLogLevelMarks();
        return logLevelRoot;
    }

    void RefreshLogLevelMarks()
    {
        string[] levels = { "DEBUG", "INFO", "WARN", "ERROR" };
        for (int i = 0; i < logLevelItems.Count && i < levels.Length; i++)
            logLevelItems[i].Text = levels[i] + (Settings.LogLevel == levels[i] ? "  ✓" : "");
    }

    // 在桌面创建「安全弹出」快捷方式（等价于 RayDisk.exe -eject）
    void CreateEjectShortcut()
    {
        try
        {
            string path = ShortcutTools.CreateEjectShortcut();
            string where = File.Exists(path) ? "已创建" : "创建后未找到文件";
            AppLog.Action("快捷方式", "create_eject_shortcut", "success", "", "", 0, "0", "path=" + path);
            SetStatus(where + "桌面快捷方式：" + Path.GetFileName(path));
            MessageBox.Show(this,
                where + "桌面快捷方式：\r\n" + path + "\r\n\r\n" +
                "双击即可进入 RayDisk 睿存的安全弹出流程。",
                AppInfo.Product + " - 快捷方式", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppLog.ErrorAction("快捷方式", "create_eject_shortcut", "", "", 0, "exception", ex.Message);
            MessageBox.Show(this,
                "创建快捷方式失败：" + ex.Message + "\r\n\r\n" +
                "可手动创建：目标 = RayDisk.exe，参数 = -eject", AppInfo.Product,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    void OpenLogDir()
    {
        try
        {
            Directory.CreateDirectory(AppLog.LogDir);
            Process.Start("explorer.exe", "\"" + AppLog.LogDir + "\"");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Product); }
    }

    ToolStripMenuItem Item(string text, Keys key, EventHandler h)
    {
        ToolStripMenuItem i = new ToolStripMenuItem(text);
        if (key != Keys.None) i.ShortcutKeys = key;
        i.Click += h;
        return i;
    }

    void BuildToolbar()
    {
        tool.GripStyle = ToolStripGripStyle.Hidden;
        tool.Font = Font;
        tool.Padding = new Padding(4, 2, 4, 2);
        btnRefresh = TBtn("刷新列表", delegate { LoadDisks(); });
        btnInfo = TBtn("详细信息", delegate { ShowDetailsFor(Selected); });
        btnHistory = TBtn("插入历史", delegate { ShowHistory(); });
        btnWhitelist = TBtn("白名单", delegate { ShowWhitelist(); });
        btnHealth = TBtn("健康体检", delegate { DoHealth(); });
        btnEject = TBtn("安全弹出", delegate { DoEject(); });
        btnEjectShortcut = TBtn("弹出快捷键", delegate { CreateEjectShortcut(); });
        btnSpeed = TBtn("速度测试", delegate { DoSpeed(); });
        btnScan = TBtn("全盘扫描", delegate { DoScan(); });
        tool.Items.Add(btnRefresh);
        tool.Items.Add(new ToolStripSeparator());
        tool.Items.Add(btnInfo);
        tool.Items.Add(btnHistory);
        tool.Items.Add(btnWhitelist);
        tool.Items.Add(btnHealth);
        tool.Items.Add(btnEject);
        tool.Items.Add(btnEjectShortcut);
        tool.Items.Add(btnSpeed);
        tool.Items.Add(btnScan);
        tool.Items.Add(new ToolStripSeparator());
        tool.Items.Add(TBtn("运行日志", delegate { OpenLogKeeper(); }));
        Controls.Add(tool);
        tool.Visible = false; // 功能已迁移到左侧 Family 导航，避免与上栏重复
    }

    ToolStripButton TBtn(string text, EventHandler h)
    {
        ToolStripButton b = new ToolStripButton(text);
        b.DisplayStyle = ToolStripItemDisplayStyle.Text;
        b.AutoSize = true;
        b.Padding = new Padding(8, 3, 8, 3);
        b.Click += h;
        return b;
    }

    void BuildBody()
    {
        sp = new SplitContainer();
        sp.Dock = DockStyle.Fill;
        sp.Orientation = Orientation.Vertical;
        sp.BackColor = ThemeManager.FormBack;

        // 左列：磁盘列表工作台（标题 + 真实枚举列表 + 热插拔脚注）
        BuildWorkbenchRail(sp.Panel1);

        // 右列：选中盘概览卡（容量/健康/操作） + 详情卡片或操作报告
        BuildWorkbenchDetail(sp.Panel2);

        Controls.Add(sp);
    }

    void BuildStatus()
    {
        status.AutoSize = false;
        status.Height = 38;
        status.Padding = new Padding(6, 4, 6, 4);
        status.SizingGrip = false;
        lblVersion.Text = AppInfo.Banner;
        lblVersion.ForeColor = Color.DimGray;
        status.ShowItemToolTips = true;
        lblVersion.ToolTipText = AppInfo.Banner;
        EventHandler fit = delegate
        {
            int needed = TextRenderer.MeasureText(lblStatus.Text, lblStatus.Font).Width +
                TextRenderer.MeasureText(AppInfo.Banner, lblVersion.Font).Width + status.Padding.Horizontal + 32;
            string caption = status.ClientSize.Width < needed ? "v" + AppInfo.Version : AppInfo.Banner;
            if (lblVersion.Text != caption) lblVersion.Text = caption;
            lblStatus.ToolTipText = lblStatus.Text;
        };
        lblStatus.TextChanged += fit;
        status.ClientSizeChanged += fit;
        lblStatus.Text = "就绪";
        lblStatus.Spring = true;
        lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        status.Items.Add(lblStatus);
        status.Items.Add(lblVersion);
        Controls.Add(status);
    }

    // ---------- 通用 ----------
    void SetStatus(string s)
    {
        if (InvokeRequired) { BeginInvoke((Action)delegate { SetStatus(s); }); return; }
        lblStatus.Text = s;
    }

    void AppendLine(string s)
    {
        if (InvokeRequired) { BeginInvoke((Action)delegate { AppendLine(s); }); return; }
        txt.AppendText(s + "\r\n");
    }

    void SetBusy(bool b)
    {
        if (InvokeRequired) { BeginInvoke((Action)delegate { SetBusy(b); }); return; }
        busy = b;
        Cursor = b ? Cursors.WaitCursor : Cursors.Default;
        UpdateButtons();
    }

    DiskItem Selected
    {
        get
        {
            if (lv.SelectedItems.Count != 1) return null;
            return lv.SelectedItems[0].Tag as DiskItem;
        }
    }

    // 启动瞬间先把上次的磁盘列表画出来，消除「空白等待」
    void ShowCachedDisks()
    {
        List<DiskItem> cached = DiskCache.Load();
        if (cached.Count == 0) return;
        cached.Sort(delegate (DiskItem a, DiskItem b) { return a.Number.CompareTo(b.Number); });
        lv.BeginUpdate();
        lv.Items.Clear();
        foreach (DiskItem it in cached)
        {
            ListViewItem row = new ListViewItem(it.Number.ToString());
            row.SubItems.Add(it.Model);
            row.SubItems.Add(it.BusText);
            row.SubItems.Add(it.SizeText);
            row.SubItems.Add("读取中…");
            row.SubItems.Add("—");
            row.Tag = it;
            row.ForeColor = Color.Gray;
            lv.Items.Add(row);
        }
        lv.EndUpdate();
        SetStatus("正在刷新磁盘列表 ...（先显示上次结果）");
    }

    void SelectDisk(DiskItem d)
    {
        if (d == null) return;
        foreach (ListViewItem row in lv.Items)
        {
            if (row.Tag == d)
            {
                row.Selected = true;
                lv.FocusedItem = row;
                lv.Focus();
                break;
            }
        }
    }

    static DiskItem FindByKey(List<DiskItem> list, string key)
    {
        return DiskSelection.FindUnique(list, key);
    }

    void UpdateButtons()
    {
        DiskItem d = Selected;
        bool has = d != null;
        btnRefresh.Enabled = !busy;
        btnInfo.Enabled = !busy && has;
        btnHistory.Enabled = !busy;
        btnWhitelist.Enabled = !busy;
        btnHealth.Enabled = !busy && has && d.HasCurrentIdentity;
        btnEject.Enabled = !busy && has && d.CanRequestEject;
        btnEjectShortcut.Enabled = !busy;
        btnSpeed.Enabled = !busy && has && d.HasCurrentIdentity;
        SetButtonEnabled(btnRailRefresh, !busy);
        SyncScanCommands(d);
    }

    void SyncScanCommands(DiskItem d)
    {
        bool stopping = scanning && activeScan.Stopping;
        btnScan.Enabled = !stopping && (scanning || (!busy && d != null && d.HasCurrentIdentity));
        btnScan.Text = stopping ? "正在停止" : scanning ? "停止扫描" : "全盘扫描";
        if (menuScan != null)
        {
            menuScan.Enabled = btnScan.Enabled;
            menuScan.Text = scanning ? btnScan.Text : "全盘表面扫描";
        }
        if (hero != null) hero.SyncActions(d, busy, scanning, stopping);
    }

}
