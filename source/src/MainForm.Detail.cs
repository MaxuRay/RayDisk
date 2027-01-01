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

// MaDisX 睿存 · 白名单、详情卡片与设备历史入口

partial class MainForm
{
    void ApplyTrustState(List<DiskItem> list)
    {
        List<DeviceRegistry.Dev> recs = DeviceRegistry.LoadDevices();
        DiskItem.MarkConflicts(list);
        DiskItem.CheckHistory(list,recs);
        lv.BeginUpdate();
            foreach (ListViewItem row in lv.Items)
            {
                DiskItem d = row.Tag as DiskItem;
                if (d == null) continue;
                DeviceRegistry.Dev r = DeviceRegistry.Find(recs, d.HistoryKey);
                d.White = d.CanRemember && r != null && r.White;
                if (row.SubItems.Count > 5) row.SubItems[5].Text = d.White ? "是" : "否";
            }
        lv.EndUpdate();
        var active = new HashSet<string>();
        foreach (DiskItem d in list) if (d.CanRemember && d.CanEject && !d.White && d.Letters.Count > 0) active.Add(d.HistoryKey);
        ActivityLogger.StopMissing(active);
        foreach (DiskItem d in list) StartStopMonitor(d);
        RefreshWorkbenchSelection();
    }

    // 白名单独立窗口（可在历史设备中勾选）
    void ShowWhitelist()
    {
        try
        {
            detailGen++;
            using (WhitelistForm f = new WhitelistForm(AppInfo.Product + " " + AppInfo.Chinese + " - 白名单管理"))
            {
                if(f.ShowDialog(this)==DialogResult.OK) ReloadTrust();
            }
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "madisx-wl-err.log"), ex.ToString()); } catch { }
        }
    }

    // 白名单变更后：刷新列表标记并重设监控
    internal void ReloadTrust()
    {
        ApplyTrustState(disks);
        UpdateWorkbenchSummary();
        SetStatus("白名单已更新：" + CountWhite() + " 台已信任");
    }

    int CountWhite()
    {
        List<DeviceRegistry.Dev> recs = DeviceRegistry.LoadDevices();
        int n = 0;
        foreach (DeviceRegistry.Dev r in recs) if (r.White) n++;
        return n;
    }

    void SaveTrust(DiskItem d)
    {
        if(!d.CanRemember){d.White=false;SetStatus("身份不确定，不能保存白名单。");return;}
        List<DeviceRegistry.Dev> recs = DeviceRegistry.LoadDevices();
        DeviceRegistry.Dev r = DeviceRegistry.Find(recs, d.HistoryKey);
        if (r == null)
        {
            r = new DeviceRegistry.Dev();
            r.Key = d.HistoryKey;
            r.Model = d.Model;
            r.Size = d.Size;
            r.First = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            r.Last = r.First;
            r.Count = 1;
            recs.Add(r);
        }
        r.White = d.White;
        r.Ack = true;
        if(!DeviceRegistry.SaveDevices(recs)){SetStatus(DeviceRegistry.LastError);return;}
        StartStopMonitor(d);
    }

    void StartStopMonitor(DiskItem d)
    {
        if (!recordActivity || !d.CanRemember || !d.CanEject || d.Letters.Count == 0) { ActivityLogger.Stop(d.HistoryKey); return; }
        if (d.White) ActivityLogger.Stop(d.HistoryKey);
        else if (d.Letters.Count > 0) ActivityLogger.Start(d.HistoryKey, d.Model, d.Letters);
    }

    void PromptNewDevices()
    {
        List<DeviceRegistry.Dev> recs = DeviceRegistry.LoadDevices();
        List<DeviceRegistry.Dev> fresh = new List<DeviceRegistry.Dev>();
        foreach (DeviceRegistry.Dev r in recs)
            if (r.Present && !r.White && !r.Ack) fresh.Add(r);

        if (fresh.Count == 0) return;
        using (TrustForm f = new TrustForm(AppInfo.Product + " " + AppInfo.Chinese + " - 新设备提醒", fresh))
        {
            if (f.ShowDialog(this) == DialogResult.OK)
            {
                List<DeviceRegistry.Dev> all = DeviceRegistry.LoadDevices();
                foreach (DeviceRegistry.Dev r in f.Selected)
                {
                    DeviceRegistry.Dev x = DeviceRegistry.Find(all, r.Key);
                    if (x != null) { x.White = true; x.Ack = true; }
                }
                foreach (DeviceRegistry.Dev r in fresh)
                {
                    DeviceRegistry.Dev x = DeviceRegistry.Find(all, r.Key);
                    if (x != null) x.Ack = true;
                }
                if(!DeviceRegistry.SaveDevices(all)){SetStatus(DeviceRegistry.LastError);return;}
                ApplyTrustState(disks);
            }
            else
            {
                List<DeviceRegistry.Dev> all = DeviceRegistry.LoadDevices();
                foreach (DeviceRegistry.Dev r in fresh)
                {
                    DeviceRegistry.Dev x = DeviceRegistry.Find(all, r.Key);
                    if (x != null) x.Ack = true;
                }
                if(!DeviceRegistry.SaveDevices(all)){SetStatus(DeviceRegistry.LastError);return;}
            }
        }
    }

    // ---------- 操作结果视图（体检/测速/扫描/弹出） ----------
    // 右侧有「卡片视图」和「文本视图」两种：卡片用于详情，文本用于操作结果
    void ShowReport(string body, bool append)
    {
        detailGen++;
        if (detailHost != null) detailHost.Visible = false;
        txt.Visible = true;
        txt.BringToFront();
        SyncDetailScrollExtent();
        if (!append) detailScroll.ScrollControlIntoView(txt);
        txt.BackColor = ThemeManager.InputBack;
        txt.ForeColor = ThemeManager.Text;
        txt.Font = new Font("Consolas", 9.5f);
        txt.WordWrap = false;
        txt.ScrollBars = ScrollBars.Both;
        if (!append) txt.Clear();
        else if (txt.TextLength > 0) txt.AppendText(Environment.NewLine);
        txt.AppendText(body);
        if (!append) txt.SelectionStart = 0;
        else txt.SelectionStart = txt.TextLength;
        txt.ScrollToCaret();
    }

    // ---------- 右侧详情（选中即显示） ----------
    void ShowDetailsFor(DiskItem d)
    {
        if (d == null) return;
        int gen = ++detailGen;
        if (hero != null) hero.SetLoading(d);
        Thread t = new Thread(delegate ()
        {
            List<string[]> rows;
            try {
                rows = CollectDiskDetails(d);
                string note = d.HasCurrentIdentity ? PhotoJourney.Disk(d.Letters) : "";
                if(note!="")rows.Insert(0,new string[]{"素材任务",note});
            }
            catch (Exception ex)
            {
                rows = new List<string[]>();
                rows.Add(new string[] { "读取失败", ex.Message });
            }
            BeginInvoke((Action)delegate
            {
                if (gen != detailGen) return;
                RenderDetailCards(d, rows);
                SetStatus("磁盘 " + d.NumberText + " · " + (d.Notice==""?d.Model:d.Notice));
            });
        });
        t.IsBackground = true;
        t.Start();
    }

    void RenderDetailCards(DiskItem d, List<string[]> rows)
    {
        if (detailHost == null) return;
        detailHost.SuspendLayout();
        try
        {
            Control[] old = new Control[detailHost.Controls.Count];
            detailHost.Controls.CopyTo(old, 0);
            detailHost.Controls.Clear();
            foreach (Control c in old) c.Dispose();


            Label head = new Label();
            head.AutoSize = true;
            head.Dock = DockStyle.None;
            head.UseMnemonic = false;
            head.Font = new Font("Microsoft YaHei UI", 8.5F);
            head.ForeColor = ThemeManager.SubText;
            head.Tag = "theme-muted";
            head.Margin = new Padding(2, 0, 10, 8);
            head.Text = "设备读取时间  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            AddCardRow(head);


            // 核心卡片重排：健康与寿命 / 使用情况 / 预期寿命 优先，基础与接口信息随后
            List<DetailSection> sections = SplitDetailSections(rows);
            foreach (DetailSection section in sections) AddDetailCard(section.Title, section.Lines);

            if (hero != null)
            {
                hero.SetDetails(d,
                    FindRowValue(rows, "健康评分"),
                    FindRowValue(rows, "风险等级"),
                    FindRowValue(rows, "温度"),
                    DateTime.Now.ToString("HH:mm:ss"),
                    FindRowError(rows));
            }


            txt.Visible = false;
            detailHost.Visible = true;

        }
        finally { detailHost.ResumeLayout(); }
        AdjustDetailHost();
    }

    sealed class DetailSection
    {
        public string Title = "";
        public List<string> Lines = new List<string>();
        public int Rank;
    }

    // 把原始 "── 分组 ──" 行拆成卡片，并稳定排序为工作台优先级
    static List<DetailSection> SplitDetailSections(List<string[]> rows)
    {
        List<DetailSection> sections = new List<DetailSection>();
        DetailSection current = null;
        foreach (string[] r in rows)
        {
            if (r == null || r.Length < 2) continue;
            if (r[1].Length == 0)
            {
                if (current != null && current.Lines.Count > 0) sections.Add(current);
                current = new DetailSection();
                current.Title = CleanSectionTitle(r[0]);
                current.Rank = SectionRank(current.Title);
                continue;
            }
            if (current == null)
            {
                current = new DetailSection();
                current.Title = "概览";
                current.Rank = SectionRank(current.Title);
            }
            current.Lines.Add(r[0].Length == 0 ? r[1] : r[0] + "：" + r[1]);
        }
        if (current != null && current.Lines.Count > 0) sections.Add(current);

        for (int i = 1; i < sections.Count; i++)
        {
            DetailSection item = sections[i];
            int j = i - 1;
            while (j >= 0 && sections[j].Rank > item.Rank)
            {
                sections[j + 1] = sections[j];
                j--;
            }
            sections[j + 1] = item;
        }
        return sections;
    }

    static string CleanSectionTitle(string raw)
    {
        if (raw == null) return "概览";
        string title = raw.Replace("──", " ").Trim();
        return title.Length == 0 ? "概览" : title;
    }

    static int SectionRank(string title)
    {
        if (title == null) return 5;
        if (title.StartsWith("健康")) return 0;
        if (title.StartsWith("使用情况")) return 1;
        if (title.StartsWith("预期寿命")) return 2;
        if (title.StartsWith("基本信息")) return 3;
        if (title.StartsWith("接口特性")) return 4;
        return 5;
    }

    static string FindRowValue(List<string[]> rows, string key)
    {
        foreach (string[] r in rows)
        {
            if (r == null || r.Length < 2) continue;
            if (r[0] == key && r[1].Length > 0) return r[1];
        }
        return "";
    }

    static string FindRowError(List<string[]> rows)
    {
        foreach (string[] r in rows)
        {
            if (r == null || r.Length < 2) continue;
            if (r[0] == "读取失败" && r[1].Length > 0) return r[1];
        }
        return "";
    }

    void AddCardRow(Control c)
    {
        c.Dock = DockStyle.None;
        int width = Math.Max(1, detailHost.ClientSize.Width - c.Margin.Horizontal);
        if (c is Label) c.MaximumSize = new Size(width, 0);
        else c.Width = width;
        detailHost.Controls.Add(c);
    }

    void AddDetailCard(string section, List<string> lines)
    {
        DiskDetailCard card = new DiskDetailCard(section, lines);
        card.Margin = new Padding(0, 0, 0, 10);
        card.ExpansionChanged += delegate { SyncDetailScrollExtent(); };
        AddCardRow(card);
    }

    // 按显示宽度折行（中文按 2 列），避免右侧被窗口裁切
    static string WrapLine(string s, int width, int indent)
    {
        if (s == null || s.Length == 0) return s;
        StringBuilder outp = new StringBuilder();
        int col = 0, start = 0, lastSpace = -1;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == ' ') lastSpace = i;
            col += (s[i] > 127 ? 2 : 1);
            if (col > width && i > start)
            {
                int cut = lastSpace > start ? lastSpace : i;
                outp.Append(s.Substring(start, cut - start)).Append("\r\n").Append(new string(' ', indent));
                start = cut;
                while (start < s.Length && s[start] == ' ') start++;
                col = indent;
                lastSpace = -1;
            }
        }
        outp.Append(s.Substring(start));
        return outp.ToString();
    }

    string BuildDetailText(DiskItem d)
    {
        List<string[]> rows = CollectDiskDetails(d);
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("  " + AppInfo.Banner + "    —    磁盘 " + d.Number);
        sb.AppendLine("  读取时间 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "    （点击左侧任意磁盘可自动切换）");
        sb.AppendLine("");
        foreach (string[] r in rows)
        {
            if (r[1].Length == 0) sb.AppendLine("  " + r[0]);
            else sb.AppendLine(WrapLine("  " + Pad(r[0] + "：", 24, false) + r[1], 54, 26));
        }
        return sb.ToString();
    }

    void ShowHistory()
    {
        detailGen++;
        List<DeviceRegistry.Dev> recs = DeviceRegistry.LoadDevices(true);
        using (HistoryForm f = new HistoryForm(AppInfo.Product + " " + AppInfo.Chinese + " - 设备插入历史", recs))
        {
            if (f.ShowDialog(this) == DialogResult.OK) ReloadTrust();
        }
    }

    void ShowActivity()
    {
        detailGen++;
        List<DeviceRegistry.Act> acts = DeviceRegistry.LoadActivity();
        using (ActivityForm f = new ActivityForm(AppInfo.Product + " " + AppInfo.Chinese + " - 设备行为记录", acts))
            f.ShowDialog(this);
    }

    // ---------- 详细信息 ----------
    void DoInfo()
    {
        detailGen++;
        DiskItem d = Selected;
        if (d == null) return;
        RunAsync("正在读取 " + d.Model + " 的详细信息 ...", delegate
        {
            List<string[]> rows = CollectDiskDetails(d);
            BeginInvoke((Action)delegate
            {
                using (DiskInfoForm f = new DiskInfoForm(
                    AppInfo.Product + " " + AppInfo.Chinese + " - 磁盘详细信息：磁盘 " + d.Number, rows))
                    f.ShowDialog(this);
            });
        }, null);
    }

    List<string[]> CollectDiskDetails(DiskItem d)
    {
        List<string[]> rows = new List<string[]>();

        if (!d.HasCurrentIdentity || !Program.IsAdmin()) {
            rows.Add(new string[]{"磁盘编号",d.NumberText});
            rows.Add(new string[]{"型号",d.Model});
            rows.Add(new string[]{"接口类型",d.BusText});
            rows.Add(new string[]{"容量",d.SizeText});
            rows.Add(new string[]{"盘符",d.DriveLabels});
            if(d.Notice!="") rows.Add(new string[]{"核对提示",d.Notice});
            if(d.HasCurrentIdentity) rows.Add(new string[]{"健康体检","选择健康体检后可单独授权读取 SMART / NVMe。"});
            return rows;
        }
        RequireCurrent(d);
        healthTarget=d;
        try {return ReadDetailedRows(d,rows);}
        finally {healthTarget=null;}
    }

    List<string[]> ReadDetailedRows(DiskItem d,List<string[]> rows)
    {
        uint bus; string vendor, product, serial, rev;
        GetDescriptor(d.Number, out bus, out vendor, out product, out serial, out rev);

        byte[] idp = d.Kind == 0 ? Ata(d.Number, 0xEC, 0, 1, 0, 0, 0, 0xA0, 512) : null;
        string model = d.Model;
        ushort rotation = 0, formFactor = 0, w76 = 0, w80 = 0, w169 = 0;
        long lba = 0;
        int logicalSector = 512, physicalSector = 512;
        if (idp != null)
        {
            string s = IdStr(idp, 27, 20); if (s.Length > 0) model = s;
            s = IdStr(idp, 10, 10); if (s.Length > 0) serial = s;
            s = IdStr(idp, 23, 4); if (s.Length > 0) rev = s;
            rotation = BitConverter.ToUInt16(idp, 217 * 2);
            formFactor = BitConverter.ToUInt16(idp, 168 * 2);
            for (int i = 0; i < 8; i++) lba |= (long)idp[200 + i] << (8 * i);
            if (lba == 0) lba = BitConverter.ToUInt32(idp, 60 * 2);
            ushort w106 = BitConverter.ToUInt16(idp, 106 * 2);
            logicalSector = ((w106 >> 12) & 0x3) == 1 ? 4096 : 512;
            physicalSector = (w106 & 0x0F) == 1 ? 4096 : 512;
            w76 = BitConverter.ToUInt16(idp, 76 * 2);
            w80 = BitConverter.ToUInt16(idp, 80 * 2);
            w169 = BitConverter.ToUInt16(idp, 169 * 2);
        }

        rows.Add(new string[] { "── 基本信息 ──", "" });
        rows.Add(new string[] { "磁盘编号", d.Number.ToString() });
        rows.Add(new string[] { "接口类型", d.BusText + InterfaceHint(bus) });
        rows.Add(new string[] { "厂商", VendorOf(model) });
        rows.Add(new string[] { "型号", model });
        rows.Add(new string[] { "序列号", string.IsNullOrEmpty(serial) ? "—" : serial });
        rows.Add(new string[] { "固件版本", string.IsNullOrEmpty(rev) ? "—" : rev });
        rows.Add(new string[] { "容量", DiskItem.FmtSize(d.Size) + "（" + d.Size.ToString("N0") + " 字节 / " +
            (d.Size / 1099511627776.0).ToString("F2") + " TiB）" });
        rows.Add(new string[] { "总扇区数", lba > 0 ? lba.ToString("N0") + "（LBA）" : (d.Size / 512).ToString("N0") + "（按 512 B 折算）" });
        rows.Add(new string[] { "扇区大小", "逻辑 " + logicalSector + " B / 物理 " + physicalSector + " B" });
        string rotText = rotation == 1 ? "SSD（无机械结构）"
            : (rotation > 1 ? rotation + " rpm" : (d.Kind == 1 ? "SSD（NVMe，无机械结构）" : "未知"));
        rows.Add(new string[] { "转速", rotText });
        rows.Add(new string[] { "外形尺寸", formFactor > 0 ? FormFactorText(formFactor)
            : (d.Kind == 1 ? "M.2 / 插卡式（固件未提供具体尺寸）" : "—") });
        rows.Add(new string[] { "出厂日期", "固件未提供（可用序列号到厂商官网查询生产/保修信息）" });

        if (idp != null)
        {
            rows.Add(new string[] { "── 接口特性 ──", "" });
            rows.Add(new string[] { "ATA 版本", AtaVersionText(w80) });
            rows.Add(new string[] { "SATA 速率", SataSpeedText(w76) });
            rows.Add(new string[] { "TRIM 支持", (w169 & 0x1) != 0 ? "支持" : "不支持/未知" });
            rows.Add(new string[] { "NCQ 支持", (w76 & 0x100) != 0 ? "支持" : "不支持/未知" });
        }

        rows.Add(new string[] { "── 使用情况 ──", "" });
        double usedTotal = 0, totalAll = 0;
        bool anyVol = false;
        foreach (string letter in d.Letters)
        {
            string root = letter + ":\\";
            ulong avail, total, free;
            if (!GetDiskFreeSpaceEx(root, out avail, out total, out free)) continue;
            string label = "", fmt = "";
            try { DriveInfo di = new DriveInfo(letter); label = di.VolumeLabel; fmt = di.DriveFormat; } catch { }
            double used = total - free;
            usedTotal += used;
            totalAll += total;
            anyVol = true;
            string line = (label.Length == 0 ? "（无卷标）" : label) + " / " + fmt +
                          " / 已用 " + SizeH((long)used) + " / 可用 " + SizeH((long)free) +
                          " / 使用率 " + (total > 0 ? (used * 100.0 / total).ToString("F1") : "0") + "%";
            rows.Add(new string[] { "卷 " + letter + ":", line });
        }
        if (!anyVol) rows.Add(new string[] { "卷", "无盘符（未分区或未挂载）" });
        else rows.Add(new string[] { "已用容量合计", SizeH((long)usedTotal) + " / " + SizeH((long)totalAll) +
            "（使用率 " + (totalAll > 0 ? (usedTotal * 100.0 / totalAll).ToString("F1") : "0") + "%）" });

        rows.Add(new string[] { "── 健康与寿命 ──", "" });
        if (d.Kind == 1)
        {
            byte[] h = NvmeHealth(d.Number);
            if (h == null)
            {
                rows.Add(new string[] { "健康数据", "不可用（可能由 RAID/VMD 驱动接管）" });
            }
            else
            {
                int tempK = BitConverter.ToUInt16(h, 1);
                rows.Add(new string[] { "温度", (tempK - 273).ToString() + " ℃" });
                rows.Add(new string[] { "寿命已用", h[5] + " %" });
                rows.Add(new string[] { "可用备用空间", h[3] + " %（阈值 " + h[4] + "%）" });
                rows.Add(new string[] { "通电时间", Read64(h, 128) + " 小时（约 " + (Read64(h, 128) / 24) + " 天）" });
                rows.Add(new string[] { "通电次数", Read64(h, 112) + " 次" });
                rows.Add(new string[] { "累计读取", (Read64(h, 32) * 512000.0 / 1e12).ToString("F1") + " TB" });
                rows.Add(new string[] { "累计写入", (Read64(h, 48) * 512000.0 / 1e12).ToString("F1") + " TB" });
                rows.Add(new string[] { "介质完整性错误", Read64(h, 160).ToString() });
            }
        }
        else
        {
            byte[] smart, thr; string err;
            if (!AtaSmart(d.Number, out smart, out thr, out err))
            {
                rows.Add(new string[] { "SMART", "不可读（" + err + "）" });
            }
            else
            {
                long hours = 0, cycles = 0, temp = 0;
                long a05 = 0, a197 = 0, a198 = 0, a199 = 0, a187 = 0;
                for (int i = 0; i < 30; i++)
                {
                    int off = 2 + i * 12;
                    int id = smart[off];
                    if (id == 0) continue;
                    long raw = 0;
                    for (int k = 5; k >= 0; k--) raw = (raw << 8) | smart[off + 5 + k];
                    if (id == 9) hours = raw & 0xFFFFFFFFL;
                    else if (id == 12) cycles = raw & 0xFFFFFFFFL;
                    else if (id == 194) temp = smart[off + 3];
                    else if (id == 5) a05 = raw;
                    else if (id == 197) a197 = raw;
                    else if (id == 198) a198 = raw;
                    else if (id == 199) a199 = raw;
                    else if (id == 187) a187 = raw;
                }
                rows.Add(new string[] { "温度", temp + " ℃" });
                rows.Add(new string[] { "通电时间", hours + " 小时（约 " + (hours / 24) + " 天）" });
                rows.Add(new string[] { "通电次数", cycles + " 次" });
                rows.Add(new string[] { "重映射 / 待映射 / 离线坏道", a05 + " / " + a197 + " / " + a198 });
                rows.Add(new string[] { "报告不可校正 / CRC 错误", a187 + " / " + a199 });
            }
        }
        LifeEstimate lifeInfo = Estimate(d);
        rows.Add(new string[] { "── 预期寿命（参考估算）──", "" });
        rows.Add(new string[] { "健康评分", lifeInfo.Score < 0 ? "—" : (lifeInfo.Score + " / 100") });
        rows.Add(new string[] { "风险等级", lifeInfo.Level });
        rows.Add(new string[] { "预估剩余", lifeInfo.Remaining });
        rows.Add(new string[] { "估算依据", lifeInfo.Basis });
        rows.Add(new string[] { "说明", "基于 SMART 使用情况与使用强度的参考估算，不代表厂商保修/寿命承诺" });
        return rows;
    }

    // ---------- 安全弹出 ----------
}
