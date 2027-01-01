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

// MaDisX 睿存 · 入口与基础设施：快捷方式、Program、图标、详情卡片

static class ShortcutTools
{
    public static string EjectShortcutPath()
    {
        string name = AppInfo.Product + " " + AppInfo.Chinese + " 公开版 - 安全弹出.lnk";
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), name);
    }

    public static string CreateEjectShortcut()
    {
        return Create(EjectShortcutPath(),"-eject-headless","安全弹出");
    }

    internal static string Create(string path,string args,string label)
    {
        if(args!="-eject-headless" && PublicNavigation.Resolve(args)=="")throw new ArgumentException("未知入口");
        string exe=Application.ExecutablePath;
        string work=Path.GetDirectoryName(exe);
        if(File.Exists(path)) throw new IOException("同名快捷方式已存在，未覆盖。");
        string icon = Path.Combine(work,args=="-eject-headless"?@"icons\RayDisk-eject.ico":@"icons\RayDisk.ico");
        if (!File.Exists(icon)) icon = Path.Combine(work, @"icons\RayDisk.ico");
        if (!File.Exists(icon)) icon = exe;

        object shell = null;
        object lnk = null;
        try
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) throw new InvalidOperationException("系统未注册 WScript.Shell");
            shell = Activator.CreateInstance(t);
            lnk = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod,
                null, shell, new object[] { path });
            Type lt = lnk.GetType();
            lt.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, lnk, new object[] { exe });
            lt.InvokeMember("Arguments", System.Reflection.BindingFlags.SetProperty, null, lnk, new object[] { args });
            lt.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, lnk, new object[] { work });
            lt.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, lnk, new object[] { icon + ",0" });
            lt.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, lnk,
                new object[] { AppInfo.Product + " " + AppInfo.Chinese + " · "+ label +" v" + AppInfo.Version });
            lt.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, lnk, new object[0]);
        }
        finally
        {
            if (lnk != null) { try { System.Runtime.InteropServices.Marshal.ReleaseComObject(lnk); } catch { } }
            if (shell != null) { try { System.Runtime.InteropServices.Marshal.ReleaseComObject(shell); } catch { } }
        }
        return path;
    }
}

// ===================== 入口 =====================
static class Program
{
    internal static readonly Stopwatch StartupWatch = new Stopwatch();
    internal static string StartSource = "manual";

    internal static bool IsAdmin()
    {
        try
        {
            WindowsIdentity id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    [STAThread]
    static void Main(string[] args)
    {
        if(args.Length>0 && args[0]=="-once") {
            if(args.Length==4 && IsAdmin()) {
                Application.EnableVisualStyles();
                PrepareAccent();
                AppInfo.Load(AppDomain.CurrentDomain.BaseDirectory);
                MainForm.RunAuthorized(args[1],args[2],args[3]);
            }
            return;
        }
        if(args.Length>1)return;
        string arg=args.Length==0?"":args[0];
        string route=PublicNavigation.Resolve(arg);
        if(route!="") {
            try {
                using(var router=new PublicNavigation.Router(PublicNavigation.Name(),arg)) {
                    if(router.Primary) {
                        StartSource=route=="main"?"manual":route;
                        Run(args,false,false,false,false,false,router);
                    } else if(!router.Forwarded)MessageBox.Show("已有实例暂时无法接收请求，请稍后再试。",AppInfo.Product);
                }
            } catch(Exception ex){MessageBox.Show(ex.Message,AppInfo.Product);}
            return;
        }
        switch(arg.ToLowerInvariant()) {
            case "-eject":
            case "-eject-headless":
                bool headless=arg.Equals("-eject-headless",StringComparison.OrdinalIgnoreCase);
                StartSource=headless?"eject-headless":"eject";
                EjectGate.Run(IsAdmin(),false,delegate{Run(args,!headless,headless,false,false,false,null);});
                return;
            case "-makeshortcut":Run(args,false,false,true,false,false,null);return;
            case "-bench":Run(args,false,false,false,true,false,null);return;
            case "-selftest":Run(args,false,false,false,false,true,null);return;
            default:return;
        }
    }

    internal static void PrepareAccent()
    {
        ThemeManager.SetPalette(System.Drawing.Color.FromArgb(144, 91, 10), System.Drawing.Color.FromArgb(244, 196, 95), ThemeManager.Finish.Marine);
    }

    static void Run(string[] args, bool ejectMode, bool headlessEject, bool makeShortcut, bool bench, bool selfTest,PublicNavigation.Router navigation)
    {
        CrashGuard.Install("RayDisk.Public");
        var scan = headlessEject && !makeShortcut && !bench && !selfTest ? EjectHeadless.BeginScan() : null;
        if (scan == null) PrepareAccent();
        string exeDir = Path.GetDirectoryName(Application.ExecutablePath);
        AppInfo.Load(exeDir);

        bool firstRun = !Settings.ConfigExists();
        Settings.Load();
        AppLog.MinLevel = Settings.LogLevel;
        AppLog.FirstRun = firstRun;
        AppLog.StartSource = StartSource;
        Program.StartupWatch.Restart();

        if (makeShortcut)
        {
            try
            {
                string p = ShortcutTools.CreateEjectShortcut();
                AppLog.Action("快捷方式", "create_eject_shortcut", "success", "", "", 0, "0", "path=" + p + " src=cli");
                Console.WriteLine(p);
            }
            catch (Exception ex)
            {
                AppLog.ErrorAction("快捷方式", "create_eject_shortcut", "", "", 0, "exception", ex.Message);
                Console.WriteLine("FAILED: " + ex.Message);
            }
            return;
        }

        if (bench)
        {
            Bench();
            return;
        }

        if (selfTest)
        {
            SelfTest();
            return;
        }

        // 快捷方式安全弹出：不建主窗体，先把视觉样式准备好，让进度/选盘窗口立刻以现代控件样式出现
        if (headlessEject)
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
            }
            catch { }
            int result = EjectHeadless.Run(scan);
            AppLog.Action("弹出", "eject_headless", result == 0 ? "success" : result == 1 ? "fail" : "skipped",
                "", StartupWatch.ElapsedMilliseconds, result.ToString(), "src=" + StartSource);
            return;
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

            // 兜底：任何窗体若仍在用 .NET 默认图标，运行后自动补上应用图标
            Application.Idle += delegate
            {
                try
                {
                    foreach (Form open in Application.OpenForms)
                    {
                        if (open == null) continue;
                        Icon cur = open.Icon;
                        if (cur == null || cur.Handle == SystemIcons.Application.Handle)
                            open.Icon = AppIconLoader.Get();
                    }
                }
                catch { }
            };

        try {
            using(var window = new MainForm(ejectMode,false)) {
                if(navigation==null)Application.Run(window);
                else navigation.Run(window);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("崩溃", ex);
            AppLog.ErrorAction("崩溃", "unhandled", "", "", 0, "crash", "未处理异常，程序退出");
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "madisx-crash.log"), ex.ToString()); } catch { }
            MessageBox.Show("程序启动失败: " + ex.Message + "\r\n详细日志: %TEMP%\\madisx-crash.log",
                AppInfo.Product, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // 启动性能基准：各阶段耗时写入 %TEMP%\madisx-bench.log
    static void Bench()
    {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("RayDisk 睿存启动基准 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("");
        long sumNew = 0;

        Stopwatch sw = Stopwatch.StartNew();
        AppInfo.Load(Path.GetDirectoryName(Application.ExecutablePath));
        sb.AppendLine("version.json      : " + sw.ElapsedMilliseconds + " ms");
        sumNew += sw.ElapsedMilliseconds;

        sw.Restart();
        Settings.Load();
        sb.AppendLine("settings.json     : " + sw.ElapsedMilliseconds + " ms");
        sumNew += sw.ElapsedMilliseconds;

        sw.Restart();
        bool adm = IsAdmin();
        sb.AppendLine("IsAdmin           : " + sw.ElapsedMilliseconds + " ms (=" + adm + ")");
        sumNew += sw.ElapsedMilliseconds;

        sw.Restart();
        int wmiCount = 0;
        try
        {
            foreach (ManagementObject o in new ManagementObjectSearcher("SELECT Index,Model FROM Win32_DiskDrive").Get())
                wmiCount++;
        }
        catch { }
        sb.AppendLine("WMI Win32_DiskDrive: " + sw.ElapsedMilliseconds + " ms (" + wmiCount + " 项，普通枚举按需回退)");

        sw.Restart();
        List<DiskItem> fast = MainForm.EnumerateDisks();
        sb.AppendLine("EnumerateDisks(新) : " + sw.ElapsedMilliseconds + " ms -> " + fast.Count + " 块");
        sumNew += sw.ElapsedMilliseconds;

        sw.Restart();
        sb.AppendLine("新启动路径合计(不含窗口创建): " + sumNew + " ms");
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "madisx-bench.log"), sb.ToString(), Encoding.UTF8);
    }

    static void SelfTest()
    {
        // Public diagnostic command reports counts only and never opens SMART/ATA channels.
        Inventory snapshot=MainForm.EnumerateDisks();
        MessageBox.Show(snapshot.Summary,AppInfo.Product+" · 枚举诊断");
    }
}

// 统一图标加载：优先使用 icons\RayDisk.ico（多尺寸帧，标题栏/托盘/Alt-Tab 都清晰），
// 缺失时退回从 exe 提取，最后退回系统默认图标。
internal static class AppIconLoader
{
    private static Icon cached;

    internal static Icon Get()
    {
        if (cached != null) return cached;
        try
        {
            string ico = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icons", "RayDisk.ico");
            if (System.IO.File.Exists(ico)) { cached = new Icon(ico); return cached; }
        }
        catch { }
        try { cached = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        if (cached == null) cached = SystemIcons.Application;
        return cached;
    }
}

class DiskDetailCard : Panel, IThemeAware
{
    readonly string titleText;
    readonly Label header;
    internal event EventHandler ExpansionChanged;

    sealed class DisclosureLabel : Label
    {
        internal DisclosureLabel()
        {
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                e.SuppressKeyPress = true;
                OnClick(EventArgs.Empty);
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3), ForeColor, BackColor);
        }
    }
    readonly FlowLayoutPanel body;
    readonly List<Label> rows = new List<Label>();
    bool expanded = true;
    bool laying;
    const int HeadHeight = 34;
    const int SidePad = 16;

    Color CardBack { get { return ThemeManager.IsDark ? Color.FromArgb(35, 42, 49) : Color.FromArgb(250, 251, 253); } }
    Color HeaderBack { get { return ThemeManager.IsDark ? Color.FromArgb(48, 57, 66) : Color.FromArgb(238, 242, 246); } }
    Color CardBorder { get { return ThemeManager.IsDark ? Color.FromArgb(68, 78, 88) : Color.FromArgb(208, 215, 223); } }

    public DiskDetailCard(string title, List<string> lines)
    {
        titleText = title;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoSize = false;
        BackColor = CardBack;
        Padding = new Padding(4, 0, 4, 4);
        Height = HeadHeight;

        body = new FlowLayoutPanel();
        body.Dock = DockStyle.None;
        body.AutoSize = false;
        body.AutoScroll = false;
        body.FlowDirection = FlowDirection.TopDown;
        body.WrapContents = false;
        body.Padding = new Padding(0);
        body.BackColor = CardBack;
        if (lines != null)
        {
            foreach (string line in lines)
            {
                if (string.IsNullOrEmpty(line)) continue;
                Label row = new Label();
                row.Text = line;
                row.AutoSize = false;
                row.UseMnemonic = false;
                row.Tag = line;
                row.Font = new Font("Microsoft YaHei UI", 9F);
                row.ForeColor = ThemeManager.Text;
                row.BackColor = CardBack;
                row.Margin = new Padding(0, 0, 0, 4);
                rows.Add(row);
                body.Controls.Add(row);
            }
        }

        header = new DisclosureLabel();
        header.UseMnemonic = false;
        header.AccessibleName = "收起 " + title;
        header.Text = "▾  " + title;
        header.Dock = DockStyle.Top;
        header.Height = HeadHeight;
        header.AutoSize = false;
        header.TextAlign = ContentAlignment.MiddleLeft;
        header.Padding = new Padding(12, 0, 12, 0);
        header.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
        header.ForeColor = ThemeManager.Accent;
        header.BackColor = HeaderBack;
        header.Cursor = Cursors.Hand;
        header.Click += delegate
        {
            expanded = !expanded;
            header.Text = (expanded ? "▾  " : "▸  ") + titleText;
            header.AccessibleName = (expanded ? "收起 " : "展开 ") + titleText;
            Relayout();
            if (ExpansionChanged != null) ExpansionChanged(this, EventArgs.Empty);
        };

        Controls.Add(body);
        Controls.Add(header);
        Relayout();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (!laying) Relayout();
    }

    // 按真实可用宽度量行高，卡片高度随内容（不留空白、不被拉伸）
    void Relayout()
    {
        if (laying || body == null || header == null) return;
        laying = true;
        try
        {
            int inner = Math.Max(1, ClientSize.Width - Padding.Horizontal);
            int avail = Math.Max(1, inner - SidePad * 2);
            int headH = Math.Max(HeadHeight, header.GetPreferredSize(new Size(inner, 0)).Height + 10);
            header.Height = headH;
            int y = 0;
            body.SuspendLayout();
            try
            {
                foreach (Label row in rows)
                {
                    // 从原文重排路径和长设备标识，缩放后不保留上一次的断行。
                    string wrapped = MainForm.WrapToWidth((string)row.Tag, row.Font, Math.Max(1, avail - 8));
                    if (row.Text != wrapped) row.Text = wrapped;
                    row.Width = avail;
                    row.Height = Math.Max(18, row.GetPreferredSize(new Size(avail, 0)).Height + 4);
                    y += row.Height + row.Margin.Bottom;
                }
                body.SetBounds(Padding.Left + SidePad, Padding.Top + headH + 6, avail, y + 2);
            }
            finally { body.ResumeLayout(true); }
            Height = expanded ? body.Bottom + Padding.Bottom + 6 : headH + Padding.Vertical;
            body.Visible = expanded;
            Invalidate();
        }
        finally { laying = false; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Rectangle r = ClientRectangle;
        r.Width -= 1; r.Height -= 1;
        if (r.Width > 2 && r.Height > 2)
            using (Pen p = new Pen(CardBorder)) e.Graphics.DrawRectangle(p, r);
    }

    public void ApplyTheme(bool dark)
    {
        BackColor = CardBack;
        header.ForeColor = ThemeManager.Accent;
        header.BackColor = HeaderBack;
        body.BackColor = CardBack;
        foreach (Label row in rows)
        {
            row.ForeColor = ThemeManager.Text;
            row.BackColor = CardBack;
        }
        Invalidate();
    }
}
