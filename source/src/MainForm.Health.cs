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

// MaDisX 睿存 · 报告生成、判读与弹出/测速/扫描底层

partial class MainForm
{
    static string AppendAtaReport(StringBuilder sb, int disk, byte[] smart, byte[] thr)
    {
        byte[] idp = Ata(disk, 0xEC, 0, 1, 0, 0, 0, 0xA0, 512);
        sb.AppendLine("  ---- 硬盘信息 ----");
        if (idp != null)
        {
            sb.AppendLine("  型号      : " + IdStr(idp, 27, 20));
            sb.AppendLine("  序列号    : " + IdStr(idp, 10, 10));
            sb.AppendLine("  固件      : " + IdStr(idp, 23, 4));
            ushort rot = BitConverter.ToUInt16(idp, 217 * 2);
            sb.AppendLine("  转速      : " + (rot == 1 ? "SSD" : rot + " rpm"));
        }
        sb.AppendLine("");
        sb.AppendLine("  ---- SMART 指标 ----");
        sb.AppendLine("  " + Pad("ID", 3, true) + " " + Pad("指标", 22, false) + " " +
                      Pad("归一化", 6, true) + " " + Pad("阈值", 6, true) + " " +
                      Pad("原始值", 17, true) + " 判定");
        sb.AppendLine("  " + new string('-', 78));

        long hours = 0, tempC = 0;
        int warn = 0, bad = 0;
        for (int i = 0; i < 30; i++)
        {
            int off = 2 + i * 12;
            int id = smart[off];
            if (id == 0) continue;
            int val = smart[off + 3];
            long raw = 0;
            for (int k = 5; k >= 0; k--) raw = (raw << 8) | smart[off + 5 + k];
            int t = -1;
            if (thr != null) { int to = 2 + i * 12; if (thr[to] == id) t = thr[to + 1]; }
            if (id == 9) hours = raw & 0xFFFFFFFFL;
            if (id == 194) tempC = val;

            string level;
            string judge = Judge(id, val, t, raw, out level);
            if (level == "bad") bad++;
            else if (level == "warn") warn++;

            sb.AppendLine("  " + Pad(id.ToString(), 3, true) + " " + Pad(AttrName(id), 22, false) + " " +
                          Pad(val.ToString(), 6, true) + " " +
                          Pad(t > 0 ? t.ToString() : "-", 6, true) + " " +
                          Pad(raw.ToString(), 17, true) + " " +
                          (level == "bad" ? "[异常] " : level == "warn" ? "[注意] " : "") + judge);
        }
        sb.AppendLine("");
        sb.AppendLine("  注: 01/07/C3 原始值为厂商自定义编码, 会随读写增长, 判定看归一化值与 05/C5/C6/C7。");
        sb.AppendLine("");
        sb.AppendLine("  ---- 结论 ----");
        string verdict;
        if (bad > 0) { verdict = "异常"; sb.AppendLine("  [不合格] 发现 " + bad + " 项异常指标, 不建议存放重要数据。"); }
        else if (warn > 0) { verdict = "基本正常"; sb.AppendLine("  [基本正常] 无坏道类异常, 有 " + warn + " 项需留意。"); }
        else { verdict = "健康"; sb.AppendLine("  [健康] 关键指标全部正常。"); }
        sb.AppendLine("");
        sb.AppendLine("  关键项: 05重映射 / C5待映射 / C6离线坏道 / BB不可校正 / C7传输CRC");
        sb.AppendLine("  这 5 项必须一直为 0; 只要开始增长, 立刻备份并换盘。");
        if (hours == 0)
        {
            sb.AppendLine("  注意: 通电时间 0 小时 —— 若已在正常使用, 说明 SMART 可能被清过表;");
            sb.AppendLine("        若是全新库存, 也建议做一次全盘扫描确认表面质量。");
        }
        else
        {
            sb.AppendLine("  通电: " + hours + " 小时" + (hours > 30000 ? "  (超过 3 万小时, 已进入故障高发期)" : ""));
        }
        if (tempC > 0) sb.AppendLine("  温度: " + tempC + "℃  (长期应低于 50℃)");
        return verdict;
    }

    static void AppendNvmeUnsupported(StringBuilder sb)
    {
        sb.AppendLine("  [无法读取] NVMe 健康日志不可用。");
        sb.AppendLine("");
        sb.AppendLine("  该盘很可能挂在 Intel RST / VMD 控制器下, 这类驱动不向 Windows");
        sb.AppendLine("  提供 NVMe SMART 日志, 属系统限制, 不是磁盘故障。");
        sb.AppendLine("");
        sb.AppendLine("  替代办法:");
        sb.AppendLine("    1. 新版 CrystalDiskInfo / HWiNFO 尝试读取");
        sb.AppendLine("    2. Intel 快速存储技术(Intel RST) 界面查看状态");
        sb.AppendLine("    3. BIOS 中改用 AHCI 而非 RAID/VMD (改动前先备份)");
    }

    static string AppendNvmeReport(StringBuilder sb, byte[] h)
    {
        int tempK = BitConverter.ToUInt16(h, 1);
        double tempC = tempK == 0xFFFF ? -1 : Math.Round(tempK - 273.15, 0);
        int spare = h[3], spareThr = h[4], used = h[5];
        byte crit = h[0];
        ulong powerOn = Read64(h, 128);
        ulong powerCyc = Read64(h, 112);
        ulong unsafeSd = Read64(h, 144);
        ulong mediaErr = Read64(h, 160);
        ulong errLog = Read64(h, 176);
        double readTB = Read64(h, 32) * 512000.0 / 1000000000000.0;
        double writeTB = Read64(h, 48) * 512000.0 / 1000000000000.0;

        int warn = 0, bad = 0;
        sb.AppendLine("  ---- NVMe 健康信息 ----");
        sb.AppendLine("  " + Pad("严重警告位", 16, false) + ": 0x" + crit.ToString("X2") + "  " + CritText(crit));
        if (crit != 0) bad++;
        sb.AppendLine("  " + Pad("温度", 16, false) + ": " + (tempC < 0 ? "不支持" : tempC + " ℃") +
                      (tempC > 70 ? "  [偏热]" : ""));
        if (tempC > 70) warn++;
        sb.AppendLine("  " + Pad("可用备用空间", 16, false) + ": " + spare + " %  (阈值 " + spareThr + "%)" +
                      (spare < spareThr ? "  [低于阈值]" : ""));
        if (spare < spareThr) bad++;
        sb.AppendLine("  " + Pad("寿命已用", 16, false) + ": " + used + " %" +
                      (used >= 90 ? "  [接近耗尽]" : used >= 80 ? "  [已用较多]" : ""));
        if (used >= 90) bad++; else if (used >= 80) warn++;
        sb.AppendLine("  " + Pad("累计读取", 16, false) + ": " + readTB.ToString("F1") + " TB");
        sb.AppendLine("  " + Pad("累计写入", 16, false) + ": " + writeTB.ToString("F1") + " TB");
        sb.AppendLine("  " + Pad("通电时间", 16, false) + ": " + powerOn + " 小时" +
                      (powerOn > 0 ? " ≈ " + (powerOn / 24) + " 天" : ""));
        sb.AppendLine("  " + Pad("通电次数", 16, false) + ": " + powerCyc + " 次");
        sb.AppendLine("  " + Pad("不安全关机", 16, false) + ": " + unsafeSd + " 次" + (unsafeSd > 100 ? "  [偏多]" : ""));
        if (unsafeSd > 100) warn++;
        sb.AppendLine("  " + Pad("介质完整性错误", 16, false) + ": " + mediaErr + (mediaErr == 0 ? "  [正常]" : "  [异常!]"));
        if (mediaErr != 0) bad++;
        sb.AppendLine("  " + Pad("错误日志条数", 16, false) + ": " + errLog);
        sb.AppendLine("");
        sb.AppendLine("  ---- 结论 ----");
        string verdict;
        if (bad > 0) { verdict = "异常"; sb.AppendLine("  [不合格] 发现 " + bad + " 项异常, 建议尽快备份并换盘。"); }
        else if (warn > 0) { verdict = "基本正常"; sb.AppendLine("  [基本正常] 有 " + warn + " 项需留意。"); }
        else { verdict = "健康"; sb.AppendLine("  [健康] NVMe 各项指标正常。"); }
        sb.AppendLine("");
        sb.AppendLine("  要点: 介质完整性错误必须为 0; 寿命已用 <80% 可放心; 温度长期 <70℃。");
        return verdict;
    }

    static string CritText(byte c)
    {
        if (c == 0) return "[正常]";
        StringBuilder sb = new StringBuilder("[");
        if ((c & 1) != 0) sb.Append("备用块低于阈值;");
        if ((c & 2) != 0) sb.Append("温度超阈值;");
        if ((c & 4) != 0) sb.Append("可靠性下降;");
        if ((c & 8) != 0) sb.Append("已只读;");
        if ((c & 16) != 0) sb.Append("掉电保护失效;");
        return sb.ToString().TrimEnd(';') + "]";
    }

    static ulong Read64(byte[] b, int off)
    {
        ulong v = 0;
        for (int i = 7; i >= 0; i--) v = (v << 8) | b[off + i];
        return v;
    }

    static string IdStr(byte[] d, int wordStart, int wordCount)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < wordCount; i++)
        {
            int off = (wordStart + i) * 2;
            sb.Append((char)d[off + 1]);
            sb.Append((char)d[off]);
        }
        return sb.ToString().Trim();
    }

    // ===================== 安全弹出 =====================
    // 弹出入口：先释放本程序对该盘的监视句柄（否则 Windows 会以「有未关闭的打开句柄」否决移除），
    // 失败时恢复监视，并把占用进程写进日志
    // 确认、等待睿序文件追踪和手动重试期间设备都可能改变。所有入口在取得租约后读取新快照。
    internal static bool SameEjectTarget(DiskItem expected, DiskItem current)
    {
        return expected != null && current != null && !ReferenceEquals(expected, current) &&
            expected.CanEject && current.CanEject && current.Number >= 0 && current.Size > 0 &&
            !string.IsNullOrWhiteSpace(expected.InstanceId) &&
            string.Equals(expected.InstanceId, current.InstanceId, StringComparison.OrdinalIgnoreCase) &&
            expected.Number == current.Number && expected.Bus == current.Bus &&
            expected.Size == current.Size && expected.Model == current.Model &&
            expected.Serial == current.Serial && expected.LettersText == current.LettersText;
    }

    static DiskItem RecheckTarget(DiskItem expected, EjectDevice device)
    {
        if (expected == null || !expected.CanRequestEject) return null;
        try
        {
            DiskItem current = null;
            if (device != null) current = device.Check();
            else
            {
                foreach (DiskItem item in EnumerateDisks())
                {
                    if (item.Number != expected.Number) continue;
                    if (current != null) return null;
                    current = item;
                }
            }
            return SameEjectTarget(expected, current) ? current : null;
        }
        catch (Exception) { return null; }
    }

    internal static bool EjectUsbDisk(EjectConfirmation confirmation, StringBuilder log, EjectDevice device)
    {
        DiskItem expected = confirmation == null ? null : confirmation.TakeTarget();
        if (expected == null) { log.AppendLine(EjectDiagnostics.TargetChanged); return false; }
        using (var lease = new MaLinkXDiskLease(log))
        {
            if (!lease.Allowed) { log.AppendLine(EjectDiagnostics.NotReleased); return false; }
            bool viaHelper = RayFamilyElevation.IsAvailable();
            // 先核对设备，不能因一次枚举失败就停掉原来正常的卷监视。
            DiskItem current = RecheckTarget(expected, device);
            if (current == null) { log.AppendLine(EjectDiagnostics.TargetChanged); return false; }
            bool wasWatching;
            try { wasWatching = ActivityLogger.SuspendForEject(expected.HistoryKey); }
            catch (Exception) { log.AppendLine(EjectDiagnostics.NotReleased); return false; }

            bool ok = false;
            try
            {
                // 停止卷监视需要等待句柄释放，等待期间也可能发生换盘。
                if (wasWatching) current = RecheckTarget(expected, device);
                if (current == null) { log.AppendLine(EjectDiagnostics.TargetChanged); return false; }
                if (!confirmation.VerifyNotice(current, log)) return false;
                if (!lease.StillReleased() || ActivityLogger.IsWatching(expected.HistoryKey))
                {
                    log.AppendLine(EjectDiagnostics.NotReleased);
                    return false;
                }
                ok = EjectUsbDiskCore(current, log, viaHelper);
            }
            finally
            {
                if (!ok && wasWatching && current != null)
                {
                    try { ActivityLogger.Start(expected.HistoryKey, current.Model, current.Letters); } catch { }
                }
            }
            if (!ok)
            {
                try
                {
                    string holders = VolumeHandles.Describe(current.Letters);
                    log.AppendLine("      占用进程: " + (holders.Length == 0 ? "未识别到（可能是系统服务或本程序已释放的句柄）" : holders));
                }
                catch { }
            }
            return ok;
        }
    }

    static bool EjectUsbDiskCore(DiskItem d, StringBuilder log, bool viaHelper)
    {
        log.AppendLine("-------- 安全弹出 --------");
        log.AppendLine("目标: " + d.LettersText + "  " + d.Model + " (" + DiskItem.FmtSize(d.Size) + ")");
        log.AppendLine("");

        // 助手在线时优先走受控管理员助手：只发送 磁盘号|盘符列表|PnP 实例 ID 纯数据，
        // 由受保护进程重新核对目标身份与可移除策略后执行固定安全弹出（卷刷新/锁定/卸载、
        // 设备移除、删除设备节点）。只有助手不可用才走直接实现，调用结果不确定时禁止重复提交。
        string payload=BuildEjectPayload(d);
        int index;string[] letters;string instance,reason;
        if(payload==null||!RayFamilyDiskEject.TryParsePayload(payload,out index,out letters,out instance,out reason))
        {log.AppendLine(EjectDiagnostics.TargetChanged);return false;}
        string reply="";
        if(viaHelper)
        {
            string error;
            if(!RayFamilyElevation.TryCall("DISK_EJECT",payload,120000,out reply,out error))
            {
                log.AppendLine(EjectDiagnostics.Unconfirmed+" "+error);
                return false;
            }
        }
        else
        {
            try {reply=RayFamilyDiskEject.ExecuteText(payload);}
            catch(Exception ex){log.AppendLine(EjectDiagnostics.Unconfirmed+" "+ex.GetType().Name);return false;}
        }
        return DecodeEject(reply,log);
    }
    internal static bool DecodeEject(string reply,StringBuilder log)
    {
        string status,body;
        if(!SplitEjectReply(reply,out status,out body)||String.IsNullOrWhiteSpace(body)||
            (status=="OK" && !body.Contains("已安全")))
        {log.AppendLine(EjectDiagnostics.Unconfirmed);return false;}
        int end=body.IndexOf("  处理建议:",StringComparison.Ordinal);
        if(end>=0)body=body.Substring(0,end);
        log.AppendLine(body.TrimEnd());
        if(status=="OK")return true;
        log.AppendLine("请保持设备连接，核对占用和权限后再操作。");
        return false;
    }

    internal static string BuildEjectPayload(DiskItem d)
    {
        if (d == null || !d.CanRequestEject || d.Number < 0 || d.Number > 255) return null;
        if (d.Letters == null || d.Letters.Count == 0 || d.Letters.Count > 26) return null;
        if (string.IsNullOrEmpty(d.InstanceId)) return null;
        foreach (string letter in d.Letters)
            if (string.IsNullOrEmpty(letter) || letter.Length != 1 || letter[0] < 'A' || letter[0] > 'Z') return null;
        return d.Number + "|" + string.Join(",", d.Letters.ToArray()) + "|" + d.InstanceId;
    }

    static bool SplitEjectReply(string reply, out string status, out string body)
    {
        status = "";
        body = "";
        if (string.IsNullOrEmpty(reply)) return false;
        string normalized = reply.Replace("\r\n", "\n").Replace("\r", "\n");
        int nl = normalized.IndexOf('\n');
        if (nl < 0) { status = normalized.Trim(); return status == "OK" || status == "FAIL"; }
        status = normalized.Substring(0, nl).Trim();
        body = normalized.Substring(nl + 1);
        return status == "OK" || status == "FAIL";
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string enumerator, IntPtr hwndParent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, IntPtr required);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiSetClassInstallParamsW(IntPtr set, ref SP_DEVINFO_DATA data, ref SP_REMOVEDEVICE_PARAMS p, int size);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiCallClassInstaller(int installFunction, IntPtr set, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [StructLayout(LayoutKind.Sequential)]
    struct SP_CLASSINSTALL_HEADER { public int cbSize; public int InstallFunction; }
    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)]
    struct SP_REMOVEDEVICE_PARAMS { public SP_CLASSINSTALL_HEADER ClassInstallHeader; public int Scope; public int HwProfile; }

    static string BridgeInstanceId(int number)
    {
        try
        {
            foreach (ManagementObject o in new ManagementObjectSearcher(
                "SELECT Index,PNPDeviceID FROM Win32_DiskDrive").Get())
            {
                if (Convert.ToInt32(o["Index"]) == number)
                    return Convert.ToString(o["PNPDeviceID"]);
            }
        }
        catch { }
        return null;
    }

    static string FindUsbParent(string pnpId)
    {
        if (string.IsNullOrEmpty(pnpId)) return null;
        uint dev;
        if (CM_Locate_DevNodeW(out dev, pnpId, 0) != 0) return null;
        string fallback = null;
        for (int i = 0; i < 8; i++)
        {
            uint parent;
            if (CM_Get_Parent(out parent, dev, 0) != 0) break;
            StringBuilder sb = new StringBuilder(512);
            if (CM_Get_Device_IDW(parent, sb, 512, 0) != 0) break;
            string id = sb.ToString();
            if (id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) &&
                id.IndexOf("ROOT_HUB", StringComparison.OrdinalIgnoreCase) < 0)
            {
                if (id.IndexOf("&MI_", StringComparison.OrdinalIgnoreCase) < 0) return id;
                if (fallback == null) fallback = id;
            }
            dev = parent;
        }
        return fallback;
    }



    // ===================== 测速 / 扫描 =====================
    static void SpeedTest(DiskItem target,StringBuilder sb,out string summary)
    {
        summary="";
        long size=target.Size;
        int mb=(int)Math.Min(target.Kind==1?128L:16L,size>>20);
        if(mb<1) throw new IOException("设备容量不足 1 MiB，无法测速。");
        const int chunk = 1 << 20;
        byte[] buf = new byte[chunk];
        using (Stream fs = OpenSurfaceDisk(target))
        {
            double[] frac = { 0.0, 0.5, 0.999 };
            string[] nm = { "外圈(0%)  ", "中间(50%) ", "内圈(~100%)" };
            for (int r = 0; r < 3; r++)
            {
                long start = (long)(size * frac[r]) / chunk * chunk;
                if (start + (long)chunk * mb > size) start = size - (long)chunk * mb;
                fs.Seek(start, SeekOrigin.Begin);
                Stopwatch sw = Stopwatch.StartNew();
                int total = 0;
                while (total < mb * chunk)
                {
                    int n = fs.Read(buf, 0, chunk);
                    if (n <= 0) throw new IOException("读取提前结束，测速未完成。");
                    total += n;
                }
                sw.Stop();
                double mbps = total / 1048576.0 / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                sb.AppendLine("  " + nm[r] + " : " + mbps.ToString("F1") + " MB/s");
                summary += (summary.Length == 0 ? "" : ";") + "p" + r + "=" + mbps.ToString("F1") + "MB/s";
            }
        }
        sb.AppendLine("  参考: 机械盘 100-200MB/s, SATA SSD 400-550MB/s, NVMe 通常 >1000MB/s。");
    }

    static Stream OpenSurfaceDisk(DiskItem expected)
    {
        RequireCurrent(expected);
        SafeFileHandle handle = CreateFileW(@"\\.\PhysicalDrive" + expected.Number, GENERIC_READ, 3,
            IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        try
        {
            if (handle.IsInvalid)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            uint bus;
            string model, serial;
            if (QuerySize(handle) != expected.Size ||
                !QueryDescriptorAll(handle, out bus, out model, out serial) || bus != expected.Bus ||
                serial != expected.Serial || (model.Length == 0 ? "磁盘 " + expected.Number : model) != expected.Model)
                throw new IOException("容量或设备信息已变化，请刷新磁盘列表。");
            if (!String.IsNullOrWhiteSpace(expected.InstanceId))
            {
                DiskInterface current = PresentDiskInterfaces().Find(delegate(DiskInterface disk)
                {
                    return disk.GetNumber() == expected.Number;
                });
                string id = current != null ? ReadInstanceId(current.Node) : BridgeInstanceId(expected.Number);
                if (!String.Equals(id, expected.InstanceId, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("无法核对设备身份，请刷新磁盘列表。");
            }
            // 由 FileStream 接管句柄。禁用预读，盘尾只请求剩余字节。
            return new FileStream(handle, FileAccess.Read, 1, false);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

}
