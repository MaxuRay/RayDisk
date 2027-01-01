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

// MaDisX 睿存 · 磁盘枚举与体检动作

partial class MainForm
{
    void RunAsync(string statusText, Action work, Action done)
    {
        if (busy) return;
        SetBusy(true);
        SetStatus(statusText);
        Thread t = new Thread(delegate ()
        {
            Exception err = null;
            try { work(); }
            catch (Exception ex) { err = ex; }
            finally
            {
                BeginInvoke((Action)delegate
                {
                    SetBusy(false);
                    if (done != null) done();
                    PumpProbe();
                    if (err != null) MessageBox.Show(this, err.Message, "出错", MessageBoxButtons.OK, MessageBoxIcon.Error);
                });
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    // ---------- 枚举 ----------
    // 同型号设备在同一盘符替换时，序列号变化也需触发刷新。
    static string DiskSignature(List<DiskItem> list)
    {
        if (list == null || list.Count == 0) return "0";
        StringBuilder sb = new StringBuilder();
        foreach (DiskItem d in list)
        {
            sb.Append(d.Number).Append('|')
              .Append(d.Notice).Append('|').Append(d.Bus).Append('|').Append(d.Removable).Append('|').Append(d.InstanceId).Append('|')
              .Append(d.ObservationKey).Append('|')
              .Append(d.Model).Append('|')
              .Append(d.Size).Append('|')
              .Append(d.LettersText).Append(';');
        }
        return sb.ToString();
    }

    void LoadDisks() { RequestProbe(true); }

    void RequestProbe(bool manual)
    {
        if (!manual && busy) return;
        probes.Request(manual);
        PumpProbe();
    }

    void PumpProbe()
    {
        if (busy || Disposing || IsDisposed || !IsHandleCreated) return;
        bool manual;
        long ticket = probes.Take(out manual);
        if (ticket == 0) return;
        if (manual) SetStatus("正在枚举物理磁盘 ...");
        ThreadPool.QueueUserWorkItem(delegate
        {
            Inventory list = null;
            try { list = EnumerateDisks(); }
            catch (Exception ex) { AppLog.Warn("枚举",ex.GetType().Name); }
            try
            {
                BeginInvoke((Action)delegate
                {
                    try
                    {
                        if (!probes.Complete(ticket)) return;
                        if (busy) { probes.Request(manual); return; }
                        if (list==null) list=new Inventory{Partial=true};
                        if (recordHistory && list.CompleteSources && (list.CanPersist || list.Exists(x=>x.CanRemember))) DeviceMonitor.Tick(list);
                        if (!manual && DiskSignature(list) == lastDiskSignature &&
                            (disks as Inventory)!=null && ((Inventory)disks).Partial==list.Partial) return;
                        bool cached=!recordHistory || !list.CanPersist || DiskCache.Save(list);
                        ApplyProbe(list);
                        if(!cached) SetStatus("磁盘缓存"+DiskCache.LastError);
                    }
                    catch (Exception ex) { SetStatus("刷新失败，请重试 · " + ex.Message); }
                    finally { PumpProbe(); }
                });
            }
            catch (InvalidOperationException) { }
        });
    }

    void ApplyProbe(Inventory list)
    {
            detailGen++;
            DiskItem prior = Selected;
            string wanted = prior == null ? Settings.LastSelected :
                prior.CanRemember ? prior.HistoryKey : "";
            string insertedKey = DiskSelection.SingleNewDevice(disks, list);
            disks = list;
            lv.BeginUpdate();
            lv.Items.Clear();
            foreach (DiskItem it in list)
            {
                ListViewItem row = new ListViewItem(it.NumberText);
                row.SubItems.Add(it.Model);
                row.SubItems.Add(it.BusText);
                row.SubItems.Add(it.SizeText);
                row.SubItems.Add(it.Health);
                row.SubItems.Add(it.White ? "是" : "否");
                row.Tag = it;
                lv.Items.Add(row);
            }
            lv.EndUpdate();
            ApplyTrustState(list);
            ApplyDiskRowHealth();
            UpdateWorkbenchSummary();
            UpdateWorkbenchClock();
            lastDiskSignature = DiskSignature(list);
            // 仅在新插入设备或上次停留的设备能唯一识别时恢复多盘选择。
            DiskItem def = FindByKey(list, wanted);
            if (prior == null && String.IsNullOrEmpty(wanted))
            {
                def = FindByKey(list, insertedKey);
                if (def == null && list.Count == 1 && list[0].CanRemember) def = list[0];
            }
            if (def != null) SelectDisk(def);
            else if (list.Count > 0)
            {
                ShowWorkbenchIdle("请重新选择磁盘");
                UpdateWorkbenchHealth();
            }
            else ShowWorkbenchIdle(list.Summary);
            SetStatus(list.Summary);
            UpdateButtons();
            if (!startupLogged)
            {
                startupLogged = true;
                AppLog.Startup(Program.StartSource, Program.StartupWatch.ElapsedMilliseconds, list.Count);
                AppLog.Action("枚举", "enumerate_disks", list.Failed?"failed":list.Partial?"partial":"success", "", "", 0, "0",
                    "disks=" + list.Count);
            }

            if (recordHistory && list.CanPersist && !prompted)
            {
                prompted = true;
                List<DeviceRegistry.Dev> allDev = DeviceRegistry.LoadDevices();
                int freshCount = 0;
                foreach (DeviceRegistry.Dev r in allDev)
                    if (r.Present && !r.White && !r.Ack) freshCount++;
                if (freshCount > 0)
                {
                    SetStatus("⚠ 发现 " + freshCount + " 台新设备（未加白名单），可在白名单管理中添加");
                    foreach (DeviceRegistry.Dev r in allDev)
                        if (r.Present && !r.White && !r.Ack) r.Ack = true;
                    DeviceRegistry.SaveDevices(allDev);
                }
            }

            if (pickTest)
            {
                pickTest = false;
                DiskItem pre = FindByKey(list, Settings.LastEject);
                DiskPicker pk = new DiskPicker(list, pre, "选择磁盘（测试）- " + AppInfo.Product);
                DialogResult dr = pk.ShowDialog(this);
                string res = (dr == DialogResult.OK && pk.Chosen != null) ? ("PICKED " + pk.Chosen.Key) : "CANCELLED";
                try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "madisx-picktest.log"), res); } catch { }
                Close();
                return;
            }

            if (list.Failed) {autoEject=false; return;}
            if (autoEject)
            {
                autoEject = false;
                List<DiskItem> usbList = list.FindAll(delegate (DiskItem x) { return x.CanEject; });
                if (usbList.Count == 0)
                {
                    SetStatus("没有检测到可安全弹出的移动磁盘");
                    MessageBox.Show(this, "没有检测到可安全弹出的移动硬盘/U 盘（USB 或雷电/USB4 外接）。\r\n插好设备后点「刷新列表」再试。",
                        AppInfo.Product + " - 安全弹出", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    if (closeAfterAction) Close();
                    return;
                }
                // 智能预选：只有一块 USB 盘就直接用它；有多块时弹选择框，默认记住上次弹出的那一块
                DiskItem pick = usbList[0];
                if (usbList.Count > 1)
                {
                    DiskItem pre = FindByKey(usbList, Settings.LastEject);
                    using (DiskPicker pk = new DiskPicker(usbList, pre, "选择要安全弹出的磁盘 - " + AppInfo.Product))
                    {
                        if (pk.ShowDialog(this) != DialogResult.OK || pk.Chosen == null)
                        {
                            SetStatus("已取消安全弹出");
                            if (closeAfterAction) Close();
                            return;
                        }
                        pick = pk.Chosen;
                    }
                }
                if (!TrySelectEjectTarget(pick))
                {
                    SetStatus("磁盘列表已变更，请重新选择要弹出的磁盘");
                    if (closeAfterAction) Close();
                    return;
                }
                DoEject();
        }
    }

    bool TrySelectEjectTarget(DiskItem pick)
    {
        lv.SelectedItems.Clear();
        if (pick == null || !pick.CanEject || !disks.Contains(pick)) return false;
        SelectDisk(pick);
        return lv.SelectedItems.Count == 1 && Selected == pick;
    }

    // ---------- 健康体检 ----------
    void DoHealth()
    {
        detailGen++;
        DiskItem d = Selected;
        if (!AccessFor("health",d)) return;
        RunAsync("正在读取 " + d.Model + " 的健康数据 ...", delegate
        {
            string verdict;
            string body=HealthReport(d,out verdict);
            BeginInvoke((Action)delegate
            {
                ShowReport(body, false);
                d.Health = verdict;
                UpdateRow(d);
                SetStatus("体检完成 · " + d.Model + " · " + verdict);
            });
        }, null);
    }

    static string HealthReport(DiskItem d,out string verdict)
    {
            RequireCurrent(d);
            healthTarget=d;
            try { return ReadHealthReport(d,out verdict); }
            finally { healthTarget=null; }
    }

    static string ReadHealthReport(DiskItem d,out string verdict)
    {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("============================================================");
            sb.AppendLine("  磁盘 " + d.Number + "  |  " + d.Model);
            sb.AppendLine("  接口 " + d.BusText + "   盘符 " + d.LettersText + "   容量 " + d.Size + " 字节 (" + d.SizeText + ")");
            sb.AppendLine("  体检时间 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("============================================================");
            sb.AppendLine("");
            Stopwatch hw = Stopwatch.StartNew();
            if (d.Kind == 1)
            {
                byte[] h = NvmeHealth(d.Number);
                if (h == null)
                {
                    verdict = "不支持";
                    AppLog.WarnAction("体检", "nvme_health", d.HistoryKey, d.Model, hw.ElapsedMilliseconds,
                        "unsupported", "NVMe 健康日志不可用（可能由 RAID/VMD 接管，非磁盘故障）");
                    AppendNvmeUnsupported(sb);
                }
                else verdict = AppendNvmeReport(sb, h);
            }
            else
            {
                byte[] smart, thr; string err;
                if (!AtaSmart(d.Number, out smart, out thr, out err))
                {
                    verdict = "不支持";
                    AppLog.WarnAction("体检", "smart_read", d.HistoryKey, d.Model, hw.ElapsedMilliseconds,
                        "read_failed", "SMART/ATA 直通读取失败: " + err);
                    sb.AppendLine("  [无法读取] SMART 数据读取失败: " + err);
                    sb.AppendLine("");
                    sb.AppendLine("  可能原因:");
                    sb.AppendLine("    1. 硬盘盒桥接芯片不支持 SMART / ATA 直通");
                    sb.AppendLine("    2. 磁盘由 RAID / VMD 驱动接管, Windows 层不提供直通");
                    sb.AppendLine("    3. 程序未以管理员身份运行");
                    sb.AppendLine("");
                    sb.AppendLine("  可把该盘接到主板 SATA 口直连后再试。");
                }
                else verdict = AppendAtaReport(sb, d.Number, smart, thr);
            }

            LifeEstimate life = Estimate(d);
            sb.AppendLine("");
            sb.AppendLine("  ---- 预期寿命（参考估算） ----");
            sb.AppendLine("  健康评分 : " + (life.Score < 0 ? "—" : life.Score + " / 100") + "    风险等级 : " + life.Level);
            sb.AppendLine("  " + life.Remaining);
            if (life.Basis.Length > 0) sb.AppendLine("  " + life.Basis);
            sb.AppendLine("  说明: 基于 SMART 使用情况与使用强度的参考估算，不代表厂商保修/寿命承诺。");

            AppLog.Action("体检", "health", "success", d.HistoryKey, d.Model, hw.ElapsedMilliseconds, "0",
                "verdict=" + verdict + " score=" + life.Score + " level=" + life.Level + " bus=" + d.BusText);
            RequireCurrent(d);
            return sb.ToString();
    }

    void UpdateRow(DiskItem d)
    {
        foreach (ListViewItem row in lv.Items)
        {
            if (row.Tag == d)
            {
                row.SubItems[4].Text = d.Health;
                row.SubItems[4].ForeColor = HealthColor(d.Health);
                break;
            }
        }
        if (hero != null) hero.RefreshDisk(d);
    }

    // 预期寿命参考估算（基于 SMART 使用情况与使用强度，不是厂商承诺）
    static LifeEstimate Estimate(DiskItem d)
    {
        LifeEstimate le = new LifeEstimate();
        le.Score = 100;

        long hours = 0, cycles = 0, tempC = 0, realloc = 0, pending = 0, offline = 0, crc = 0, uncorrect = 0, spinRetry = 0;
        if (d.Kind == 1)
        {
            byte[] h = NvmeHealth(d.Number);
            if (h == null)
            {
                le.Score = -1;
                le.Level = "无法评估";
                le.Remaining = "NVMe 健康日志不可用（可能由 RAID/VMD 驱动接管）";
                return le;
            }
            int tempK = BitConverter.ToUInt16(h, 1);
            tempC = tempK - 273;
            int used = h[5], spare = h[3], spareThr = h[4];
            byte crit = h[0];
            long mediaErr = (long)Read64(h, 160);
            hours = (long)Read64(h, 128);
            cycles = (long)Read64(h, 112);
            double writeTB = Read64(h, 48) * 512000.0 / 1e12;
            double readTB = Read64(h, 32) * 512000.0 / 1e12;

            if (crit != 0) le.Score -= 40;
            if (mediaErr > 0) le.Score -= 40;
            if (spareThr > 0 && spare < spareThr) le.Score -= 30;
            if (used >= 90) le.Score -= 40;
            else if (used >= 80) le.Score -= 20;
            else if (used >= 60) le.Score -= 10;
            if (tempC > 70) le.Score -= 15;
            else if (tempC > 60) le.Score -= 8;

            if (used <= 0)
            {
                le.Remaining = "寿命已用 0%，尚无法按使用强度线性外推；建议每年复查一次";
            }
            else
            {
                double totalHours = (double)hours * 100.0 / used;
                double leftHours = totalHours - hours;
                if (leftHours < 0) leftHours = 0;
                double leftTB = writeTB * (100.0 - used) / used;
                le.Remaining = "按当前使用强度推算：剩余约 " + FmtHours(leftHours) +
                               "；还可写入约 " + leftTB.ToString("F1") + " TB（已写 " + writeTB.ToString("F1") + " TB）";
            }
            le.Basis = "依据：寿命已用 " + used + "%、通电 " + hours + " 小时、" + cycles + " 次、写入 " +
                       writeTB.ToString("F1") + " TB、读取 " + readTB.ToString("F1") + " TB、介质错误 " + mediaErr + "、温度 " + tempC + "℃";
        }
        else
        {
            byte[] smart, thr; string err;
            if (!AtaSmart(d.Number, out smart, out thr, out err))
            {
                le.Score = -1;
                le.Level = "无法评估";
                le.Remaining = "SMART 不可读（" + err + "）";
                return le;
            }
            for (int i = 0; i < 30; i++)
            {
                int off = 2 + i * 12;
                int id = smart[off];
                if (id == 0) continue;
                long raw = 0;
                for (int k = 5; k >= 0; k--) raw = (raw << 8) | smart[off + 5 + k];
                if (id == 9) hours = raw & 0xFFFFFFFFL;
                else if (id == 12) cycles = raw & 0xFFFFFFFFL;
                else if (id == 194) tempC = smart[off + 3];
                else if (id == 5) realloc = raw;
                else if (id == 197) pending = raw;
                else if (id == 198) offline = raw;
                else if (id == 199) crc = raw;
                else if (id == 187) uncorrect = raw;
                else if (id == 10) spinRetry = raw;
            }

            if (realloc > 0 || pending > 0 || offline > 0) le.Score -= 40;
            if (uncorrect > 0) le.Score -= 40;
            if (crc > 0) le.Score -= 10;
            if (spinRetry > 0) le.Score -= 10;
            if (tempC > 55) le.Score -= 15;
            else if (tempC > 50) le.Score -= 10;
            else if (tempC > 45) le.Score -= 5;

            // 参考设计寿命：企业级常见 5 年（43800 小时）
            double designHours = 5 * 365 * 24;
            double agePct = Math.Min(100.0, hours * 100.0 / designHours);
            if (agePct >= 85) le.Score -= 20;
            else if (agePct >= 60) le.Score -= 10;
            else if (agePct >= 40) le.Score -= 5;

            double leftHours = designHours - hours;
            if (leftHours < 0) leftHours = 0;
            le.Remaining = "按 5 年（43800 小时）企业级设计寿命参考：已用 " + hours + " 小时（" +
                           agePct.ToString("F1") + "%），剩余约 " + FmtHours(leftHours);
            if (realloc + pending + offline + uncorrect > 0)
                le.Remaining += "；⚠ 已出现坏道类异常，寿命估算不再适用，建议尽快备份并考虑更换";
            le.Basis = "依据：通电 " + hours + " 小时 / " + cycles + " 次、温度 " + tempC + "℃、重映射 " + realloc +
                       "、待映射 " + pending + "、离线坏道 " + offline + "、报告不可校正 " + uncorrect + "、CRC " + crc;
        }

        if (le.Score < 0) le.Score = 0;
        if (le.Score >= 85) le.Level = "优秀";
        else if (le.Score >= 70) le.Level = "良好";
        else if (le.Score >= 50) le.Level = "注意";
        else le.Level = "高危";
        return le;
    }

    static string FmtHours(double h)
    {
        if (h < 24) return h.ToString("F0") + " 小时";
        double days = h / 24;
        if (days < 365) return days.ToString("F0") + " 天";
        return (days / 365).ToString("F1") + " 年";
    }

    // ---------- 白名单 / 插入监控 ----------

}

// Owned by the form thread. A poll already covered by a running read costs nothing.
internal sealed class ProbeQueue
{
    long requested, active;
    bool queued, explicitRefresh;
    internal void Request(bool manual)
    {
        if (!manual && (active != 0 || queued)) return;
        requested++;
        explicitRefresh |= manual;
        queued = true;
    }
    internal long Take(out bool manual)
    {
        manual = explicitRefresh;
        if (!queued || active != 0) return 0;
        queued = explicitRefresh = false;
        return active = requested;
    }
    internal bool Complete(long ticket)
    {
        if (ticket == 0 || ticket != active) return false;
        active = 0;
        return requested == ticket;
    }
}
