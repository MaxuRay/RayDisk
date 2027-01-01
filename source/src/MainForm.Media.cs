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

// MaDisX 睿存 · 安全弹出 / 测速 / 扫描与帮助入口

partial class MainForm
{
    void DoEject()
    {
        detailGen++;
        DiskItem d = Selected;
        if (busy || d == null || !d.CanRequestEject || !disks.Contains(d))
        {
            MessageBox.Show(this, "请刷新列表，重新选择身份可核对的外接磁盘。", AppInfo.Product,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!AccessFor("eject",d)) return;
        EjectConfirmation confirmation = EjectConfirmation.Request(this, d);
        if (confirmation == null)
        {
            if (closeAfterAction) Close();
            return;
        }
        // 确认窗口打开期间，设备轮询可能已更新工作台。
        if (busy || Selected != d || !d.CanRequestEject || !disks.Contains(d))
        {
            MessageBox.Show(this, EjectDiagnostics.TargetChanged, AppInfo.Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            if (closeAfterAction) Close();
            return;
        }
        if(recordHistory && d.CanRemember) Settings.LastEject=d.HistoryKey;
        RunEject(d, confirmation);
    }

    // 弹出动作本体：失败时弹「弹出失败诊断卡片」（同一设备 5 分钟内多次失败合并展示 + 一键重试）
    // 安全约束：只提供诊断信息、建议动作、重试与查看日志，绝不自动强制卸载、绝不结束占用进程
    void RunEject(DiskItem d, EjectConfirmation confirmation)
    {
        string body = "";
        bool ok = false;
        EjectFailureDetail fail = null;
        List<EjectFailureEntry> recent = null;

        RunAsync("正在安全弹出 " + d.Model + " ...", delegate
        {
            StringBuilder log = new StringBuilder();
            Stopwatch swEject = Stopwatch.StartNew();
            ok = EjectUsbDisk(confirmation, log, null);
            long ejectMs = swEject.ElapsedMilliseconds;
            body = log.ToString();
            if (ok)
            {
                AppLog.Action("弹出", "eject", "success", d.HistoryKey, d.Model, ejectMs, "0",
                    "letters=" + d.LettersText);
                EjectFailureHistory.Reset(d.HistoryKey);
            }
            else
            {
                // 每次失败都 100% 落明细日志（不丢任何一次尝试记录）
                fail = EjectDiagnostics.Parse(body, d.Model, d.HistoryKey, ejectMs);
                fail.DeviceText = d.DriveLabels;
                recent = EjectFailureHistory.Add(d.HistoryKey, fail);
                EjectDiagnostics.ApplyAdvice(fail, recent.Count);
                AppLog.ErrorAction("弹出", "eject", d.HistoryKey, d.Model, ejectMs, fail.Code,
                    EjectDiagnostics.LogDetail(fail));
            }
            if (ok) Thread.Sleep(600);
            BeginInvoke((Action)delegate { LoadDisks(); });
        }, delegate
        {
            ShowEjectResult(d, body, ok, fail, recent);
        });
    }

    // 弹出结果展示：成功走提示框；失败走诊断卡片（重试 / 查看完整日志 / 稍后拔出）
    void ShowEjectResult(DiskItem d, string body, bool ok, EjectFailureDetail fail, List<EjectFailureEntry> recent)
    {
        ShowReport(body, false);
        SetStatus(ok ? "已安全弹出 · " + d.Model :
            fail!=null&&fail.Code==EjectDiagnostics.CodeUnconfirmed?"弹出结果未确认 · 请保持连接并刷新列表":
            "弹出失败 · "+d.Model+" · 请查看明细");
        if (ok)
        {
            MessageBox.Show(this, "已安全弹出, 现在可以拔掉数据线。", AppInfo.Product,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            if (closeAfterAction) BeginInvoke((Action)Close);
            return;
        }

        // 一键重试：只在普通 GUI 模式提供（-eject 自动关闭模式下不再重试）
        Action retry = null;
        if (!closeAfterAction)
        {
            retry = delegate { BeginInvoke((Action)delegate { DoEject(); }); };
        }
        Action viewLog = delegate { ShowReport(body, false); try { txt.Focus(); } catch { } };

        EjectFailureDialog.ShowCard(this, fail, recent, retry, viewLog);
        if (closeAfterAction) BeginInvoke((Action)Close);
    }

    // ---------- 速度测试 ----------
    void DoSpeed()
    {
        detailGen++;
        DiskItem d = Selected;
        if (d == null) return;
        if (!AccessFor("speed",d)) return;
        RunAsync("正在测试 " + d.Model + " 的读取速度 ...", delegate
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("-------- 速度测试 (顺序读) --------");
            Stopwatch swSpeed = Stopwatch.StartNew();
            string speedSummary;
            SpeedTest(d, sb, out speedSummary);
            long speedMs = swSpeed.ElapsedMilliseconds;
            if (speedSummary.StartsWith("open_failed") || speedSummary == "no_size")
                AppLog.ErrorAction("测速", "speed_test", d.HistoryKey, d.Model, speedMs, speedSummary,
                    "测速未能完成（设备打开或容量读取失败）");
            else
                AppLog.Action("测速", "speed_test", "success", d.HistoryKey, d.Model, speedMs, "0",
                    "speeds=" + speedSummary);
            string body = sb.ToString();
            BeginInvoke((Action)delegate { ShowReport(body, true); SetStatus("速度测试完成"); });
        }, null);
    }

    // ---------- 全盘扫描 ----------
    void DoScan(bool fromSidebar = false)
    {
        if (scanning)
        {
            // 共享侧栏按固定标题绘制并保存排序。点这个入口时先核对正在扫描的目标。
            SurfaceScan current = activeScan;
            if (current.Stopping) return;
            if (fromSidebar && MessageBox.Show(this,
                "正在扫描 " + current.Target + "。\r\n要停止这次扫描吗？已读取的进度会保留在上次扫描报告中。",
                "停止扫描", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (activeScan == current && current.Cancel())
            {
                UpdateButtons();
                SetStatus("正在停止扫描，等待当前读取结束…");
            }
            return;
        }
        DiskItem d = Selected;
        if (busy || d == null) return;
        if (!disks.Contains(d)) { SetStatus("请等待磁盘列表刷新后再扫描。"); return; }
        if (!AccessFor("scan",d)) return;
        if (MessageBox.Show(this,
            "将对磁盘 " + d.Number + " · " + d.Model + " (" + DiskItem.FmtSize(d.Size) + ") 做只读表面扫描。\r\n" +
            "机械盘约 8-10 小时/TB, NVMe 约 10-30 分钟/TB。\r\n" +
            "扫描中可点「停止扫描」中断, 不影响数据。继续?",
            "全盘表面扫描", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        if (busy || Selected != d || !disks.Contains(d))
        {
            SetStatus("磁盘列表已变更，请重新选择要扫描的磁盘。");
            return;
        }

        SurfaceScan scan = activeScan = new SurfaceScan(d);
        SetBusy(true);
        ShowReport("正在进行全盘表面扫描（只读）　" + scan.Target + "\r\n进度显示在状态栏，扫描结束后将在这里显示报告。", false);
        SetStatus("开始扫描 " + d.Model + " ...");
        Thread t = new Thread(delegate ()
        {
            scan.Run(delegate { return OpenSurfaceDisk(d); }, delegate (long done, long total, int pct)
            {
                if (scan.Stopping || IsDisposed || Disposing) return;
                BeginInvoke((Action)delegate
                {
                    if (activeScan == scan && !scan.Stopping)
                        SetStatus("扫描中 " + pct + "%  已读 " + DiskItem.FmtSize(done) + " / " + DiskItem.FmtSize(total));
                });
            });
            try
            {
                BeginInvoke((Action)delegate
                {
                    lastScans[scan.DeviceKey] = scan;
                    activeScan = null;
                    SetBusy(false);
                    if (closeAfterScan) { Close(); return; }
                    if (Selected == d) ShowReport(scan.Report(false), false);
                    SetStatus(d.Model + " · " + scan.Status + "　选中该盘后按 Ctrl+F9 可回看报告");
                });
            }
            catch (InvalidOperationException) { } // 系统已关闭窗口，扫描结果已记入日志。
        });
        t.IsBackground = true;
        t.Start();
    }

    void ShowLastScan()
    {
        if (busy) { SetStatus("请等待当前操作结束后再回看扫描报告。"); return; }
        DiskItem d = Selected;
        if (d == null || !disks.Contains(d)) { SetStatus("请先选择磁盘。"); return; }
        string remote;
        if (remoteScans.TryGetValue(d.ScanIdentity,out remote)) {ShowReport(remote,false); SetStatus("本次会话的上次扫描报告");return;}
        SurfaceScan scan;
        if (!lastScans.TryGetValue(d.ScanIdentity, out scan))
        {
            ShowReport("本次会话没有这块磁盘的扫描报告。", false);
            SetStatus("暂无上次扫描报告");
            return;
        }
        ShowReport(scan.Report(true), false);
        SetStatus("上次扫描报告 · 历史记录，不代表当前状态");
    }

    // ---------- 帮助 ----------
    void OpenDoc(string name)
    {
        try
        {
            string p = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), name);
            if (!File.Exists(p)) { MessageBox.Show(this, "找不到文件: " + p); return; }
            Process.Start("notepad.exe", "\"" + p + "\"");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }

    // 打开 MaDisX 日志管家
    void OpenLogKeeper()
    {
        try
        {
            ShowLocalLogs();
        }
        catch (Exception ex) { MessageBox.Show(this, "启动日志管家失败：" + ex.Message); }
    }

    // 打开家族升级日志阅读器
    void ShowChangelog()
    {
        try
        {
            string p = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "CHANGELOG.md");
            using (UpgradeLogForm v = new UpgradeLogForm(p, AppInfo.Version))
                v.ShowDialog(this);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }

    internal static string ReadRights(bool thirdParty)
    {
        string resource=thirdParty?"PublicThirdPartyNotices":"PublicRights";
        using(var stream=typeof(MainForm).Assembly.GetManifestResourceStream(resource))
        {
            if(stream==null)throw new InvalidDataException("缺少权利说明资源，请检查构建。");
            using(var reader=new StreamReader(stream,new UTF8Encoding(false,true)))
                return reader.ReadToEnd();
        }
    }

    static void ShowRights(IWin32Window owner)
    {
        using(var window=new Form{Text="权利说明与第三方告知 · "+AppInfo.Product,
            StartPosition=FormStartPosition.CenterParent,Size=new Size(760,560),MinimumSize=new Size(500,360)})
        using(var tabs=new TabControl{Dock=DockStyle.Fill})
        {
            window.Font=new Font("Microsoft YaHei UI",9F);
            foreach(bool third in new bool[]{false,true}) {
                var page=new TabPage(third?"第三方告知":"权利说明");
                var body=new TextBox{Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,
                    WordWrap=true,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None,
                    Text=ReadRights(third).Replace("\r\n","\n").Replace("\n","\r\n")};
                page.Padding=new Padding(14);
                page.Controls.Add(body);
                tabs.TabPages.Add(page);
            }
            window.Controls.Add(tabs);
            ThemeManager.Apply(window);
            window.ShowDialog(owner);
        }
    }

    void ShowAbout()
    {
        AboutModel m = new AboutModel();
        m.TechName = AppInfo.Product;
        m.ChineseName = AppInfo.Chinese;
        m.Code = "RD";
        m.Version = AppInfo.Version;
        m.Build = AppInfo.Build;
        m.Tagline = AppInfo.Tagline;
        m.Description = AppInfo.Description;
        m.Features = new string[] { "主窗口和快捷弹出都会提示未核验素材，复核设备和任务并等待睿序释放磁盘",
            "按操作单次授权，主窗口保持普通权限，不安装后台服务",
            "物理磁盘健康体检：SMART / NVMe 健康日志",
            "安全弹出：USB 与雷电/USB4 外接盘（系统不提供入口的也认得出）",
            "弹出失败诊断：定位占用进程、否决类型与错误码，可一键重试",
            "白名单信任、接口设备插入历史与行为记录",
            "磁盘详细信息、速度测试与全盘表面扫描，显示实际覆盖比例、慢块和中止原因",
            "磁盘 → 上次扫描报告（Ctrl+F9），只回看本次会话中该盘最近一次扫描",
            "本地日志 与升级日志阅读器"
        };
        m.Runtime = new string[] {
            "Windows 10 / 11 x64",
            ".NET Framework 4.8",
            "普通权限先列盘，身份无法核准时只可查看",
            "速度测试与全盘表面扫描需要管理员权限：只为当前操作请求授权",
            "由使用者确认 Windows 权限请求，取消后不安装任何服务"
        };
        m.DataPaths = new string[] {
            "设置文件：%LOCALAPPDATA%\\RayDisk.Public\\settings.json",
            "运行日志：%LOCALAPPDATA%\\RayDisk.Public\\logs",
            "磁盘缓存：%LOCALAPPDATA%\\RayDisk.Public\\diskcache.json",
            "扫描报告仅保存在本次会话内，关闭程序后只保留运行日志中的扫描摘要",
            "所有日志与配置仅保存在本机，不上传云端"
        };
        m.Family = new string[] {
            "RO   RayOrder 睿序",
            "RD   RayDisk 睿存",
            "RG   RayGuard 睿管",
            "独立公开版",
            "RP   RayPort 睿港",
            "R    OneRay 睿"
        };
        try
        {
            string png = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "icons", "RayDisk-256.png");
            if (File.Exists(png)) using (Image img = Image.FromFile(png)) m.Icon = new Bitmap(img);
        }
        catch { }
        m.OpenFolder = delegate { try { Process.Start("explorer.exe", "\"" + Path.GetDirectoryName(Application.ExecutablePath) + "\""); } catch { } };
        m.OpenChangelog = delegate { ShowChangelog(); };
        using (Form f = new Form())
        {
            f.Text = "关于 " + AppInfo.Product + " " + AppInfo.Chinese;
            f.Size = new Size(880, 780);
            f.StartPosition = FormStartPosition.CenterParent;
            f.MinimizeBox = false;
            f.ShowInTaskbar = false;
            try { f.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            ThemeManager.Prepare(f);
            m.ExtraText="权利与第三方告知";
            m.ExtraAction=delegate {ShowRights(f);};
            f.Controls.Add(AboutKit.Build(m));
            ThemeManager.Apply(f);
            f.ShowDialog(this);
        }
    }
    // ===================== 底层读取 =====================
}
