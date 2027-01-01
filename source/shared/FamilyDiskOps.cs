using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

/// <summary>
/// OneRay 睿家族 · 受控磁盘只读操作（ATA SMART / NVMe 健康日志 / 存储描述符）。
/// 仅由受控管理员助手与睿存在管理员模式复用；参数只接受磁盘号 0-255。
/// 保持 C# 5 兼容（.NET Framework 4.8）。
/// </summary>
public static class RayFamilyDiskOps
{
    private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    private const uint OPEN_EXISTING = 3;
    private const uint IOCTL_SCSI_PASS_THROUGH_DIRECT = 0x0004D014;
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    private const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405C;
    private const uint StorageDeviceProperty = 0;
    private const uint StorageDeviceProtocolSpecificProperty = 49;
    private const uint PropertyStandardQuery = 0;
    private static readonly IntPtr InvalidHandle = new IntPtr(-1);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share,
        IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
    private static extern bool IoCtlA(SafeFileHandle h, uint code, byte[] inBuf, uint inSize,
        byte[] outBuf, uint outSize, out uint ret, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
    private static extern bool IoCtlP(SafeFileHandle h, uint code, IntPtr inBuf, uint inSize,
        IntPtr outBuf, uint outSize, out uint ret, IntPtr ov);

    [StructLayout(LayoutKind.Sequential)]
    private struct SPT
    {
        public ushort Length;
        public byte ScsiStatus, PathId, TargetId, Lun, CdbLength, SenseInfoLength, DataIn;
        public uint DataTransferLength, TimeOutValue;
        public IntPtr DataBuffer;
        public uint SenseInfoOffset;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] Cdb;
    }

    public static bool ValidDisk(int disk) { return disk >= 0 && disk <= 255; }

    private static string B64(byte[] data) { return data == null ? "" : Convert.ToBase64String(data); }

    private static string ErrorText(string err)
    {
        return (err ?? "读取失败").Replace("\r", " ").Replace("\n", " ").Replace("|", "/");
    }

    public static string ReadAtaSmartText(int disk)
    {
        if (!ValidDisk(disk)) return "ERR|磁盘号无效";
        try
        {
            byte[] smart, thr;
            string err;
            if (!AtaSmart(disk, out smart, out thr, out err)) return "ERR|" + ErrorText(err);
            return "OK|" + B64(smart) + "|" + B64(thr);
        }
        catch (Exception ex) { return "ERR|" + ErrorText(ex.Message); }
    }

    public static string ReadNvmeHealthText(int disk)
    {
        if (!ValidDisk(disk)) return "ERR|磁盘号无效";
        try
        {
            byte[] health = NvmeHealth(disk);
            if (health == null) return "ERR|NVMe 健康日志不可用";
            return "OK|" + B64(health);
        }
        catch (Exception ex) { return "ERR|" + ErrorText(ex.Message); }
    }

    public static string ReadDescriptorText(int disk)
    {
        if (!ValidDisk(disk)) return "ERR|磁盘号无效";
        try
        {
            uint bus; string vendor, product, serial, rev;
            if (!GetDescriptor(disk, out bus, out vendor, out product, out serial, out rev)) return "ERR|无法读取存储描述符";
            UTF8Encoding u = new UTF8Encoding(false);
            return "OK|" + bus + "|" + B64(u.GetBytes(vendor ?? "")) + "|" + B64(u.GetBytes(product ?? "")) + "|" + B64(u.GetBytes(serial ?? "")) + "|" + B64(u.GetBytes(rev ?? ""));
        }
        catch (Exception ex) { return "ERR|" + ErrorText(ex.Message); }
    }

    /// <summary>枚举用：一次返回总线类型、厂商、产品、序列号、固件与容量（纯只读）。</summary>
    public static string ReadInfoText(int disk)
    {
        if (!ValidDisk(disk)) return "ERR|磁盘号无效";
        try
        {
            using (SafeFileHandle h = CreateFileW(@"\\.\PhysicalDrive" + disk, GENERIC_READ, 3, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
            {
                if (h.IsInvalid || h.DangerousGetHandle() == InvalidHandle) return "ERR|无法打开磁盘";
                byte[] desc = new byte[1024];
                uint ret = 0;
                byte[] q = new byte[12];
                BitConverter.GetBytes(StorageDeviceProperty).CopyTo(q, 0);
                BitConverter.GetBytes(PropertyStandardQuery).CopyTo(q, 4);
                if (!IoCtlA(h, IOCTL_STORAGE_QUERY_PROPERTY, q, 12, desc, 1024, out ret, IntPtr.Zero)) return "ERR|无法读取存储描述符";
                uint bus = BitConverter.ToUInt32(desc, 28);
                string vendor = AnsiStr(desc, BitConverter.ToInt32(desc, 12));
                string product = AnsiStr(desc, BitConverter.ToInt32(desc, 16));
                string rev = AnsiStr(desc, BitConverter.ToInt32(desc, 20));
                string serial = AnsiStr(desc, BitConverter.ToInt32(desc, 24));
                byte[] lenBuf = new byte[8];
                uint rl = 0;
                if (!IoCtlA(h, IOCTL_DISK_GET_LENGTH_INFO, new byte[0], 0, lenBuf, 8, out rl, IntPtr.Zero)) return "ERR|无法读取容量";
                long size = BitConverter.ToInt64(lenBuf, 0);
                UTF8Encoding u = new UTF8Encoding(false);
                return "OK|" + bus + "|" + B64(u.GetBytes(vendor ?? "")) + "|" + B64(u.GetBytes(product ?? "")) + "|" +
                    B64(u.GetBytes(serial ?? "")) + "|" + B64(u.GetBytes(rev ?? "")) + "|" + size;
            }
        }
        catch (Exception ex) { return "ERR|" + ErrorText(ex.Message); }
    }

    private static string AnsiStr(byte[] b, int off)
    {
        if (b == null || off <= 0 || off >= b.Length) return "";
        int n = 0;
        while (off + n < b.Length && b[off + n] != 0) n++;
        return Encoding.ASCII.GetString(b, off, n).Trim();
    }

    public static bool GetBusAndModel(int disk, out uint bus, out string model)
    {
        bus = 0; model = "";
        uint b; string vendor, product, serial, rev;
        if (!GetDescriptor(disk, out b, out vendor, out product, out serial, out rev)) return false;
        bus = b;
        model = ((vendor ?? "") + " " + (product ?? "")).Trim();
        if (model.StartsWith("NVMe ")) model = model.Substring(5).Trim();
        return true;
    }

    // 一次打开磁盘，读取 总线类型 / 厂商 / 产品 / 序列号 / 固件
    public static bool GetDescriptor(int disk, out uint bus, out string vendor, out string product, out string serial, out string rev)
    {
        bus = 0; vendor = ""; product = ""; serial = ""; rev = "";
        if (!ValidDisk(disk)) return false;
        using (SafeFileHandle h = CreateFileW(@"\\.\PhysicalDrive" + disk, GENERIC_READ, 3, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
        {
            if (h.IsInvalid || h.DangerousGetHandle() == InvalidHandle) return false;
            byte[] desc = new byte[1024];
            uint ret = 0;
            byte[] q = new byte[12];
            BitConverter.GetBytes(StorageDeviceProperty).CopyTo(q, 0);
            BitConverter.GetBytes(PropertyStandardQuery).CopyTo(q, 4);
            if (!IoCtlA(h, IOCTL_STORAGE_QUERY_PROPERTY, q, 12, desc, 1024, out ret, IntPtr.Zero)) return false;
            bus = BitConverter.ToUInt32(desc, 28);
            vendor = AnsiStr(desc, BitConverter.ToInt32(desc, 12));
            product = AnsiStr(desc, BitConverter.ToInt32(desc, 16));
            rev = AnsiStr(desc, BitConverter.ToInt32(desc, 20));
            serial = AnsiStr(desc, BitConverter.ToInt32(desc, 24));
            return true;
        }
    }

    public static byte[] NvmeHealth(int disk)
    {
        if (!ValidDisk(disk)) return null;
        using (SafeFileHandle h = CreateFileW(@"\\.\PhysicalDrive" + disk, GENERIC_READ, 3, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
        {
            if (h.IsInvalid || h.DangerousGetHandle() == InvalidHandle) return null;
            int qSize = 8, psdSize = 40;
            byte[] inBuf = new byte[qSize + psdSize];
            BitConverter.GetBytes(StorageDeviceProtocolSpecificProperty).CopyTo(inBuf, 0);
            BitConverter.GetBytes(PropertyStandardQuery).CopyTo(inBuf, 4);
            int p = qSize;
            BitConverter.GetBytes(3u).CopyTo(inBuf, p + 0);
            BitConverter.GetBytes(2u).CopyTo(inBuf, p + 4);
            BitConverter.GetBytes(0x02u).CopyTo(inBuf, p + 8);
            BitConverter.GetBytes((uint)psdSize).CopyTo(inBuf, p + 16);
            BitConverter.GetBytes(512u).CopyTo(inBuf, p + 20);
            byte[] outBuf = new byte[qSize + psdSize + 512];
            uint ret = 0;
            if (!IoCtlA(h, IOCTL_STORAGE_QUERY_PROPERTY, inBuf, (uint)inBuf.Length, outBuf, (uint)outBuf.Length, out ret, IntPtr.Zero)) return null;
            int dataOff = qSize + BitConverter.ToInt32(outBuf, qSize + 16);
            if (dataOff < 0 || dataOff + 512 > outBuf.Length) return null;
            byte[] data = new byte[512];
            Array.Copy(outBuf, dataOff, data, 0, 512);
            return data;
        }
    }

    public static bool AtaSmart(int disk, out byte[] smart, out byte[] thr, out string err)
    {
        smart = null; thr = null; err = "";
        if (!ValidDisk(disk)) { err = "磁盘号无效"; return false; }
        smart = Ata(disk, 0xB0, 0xD0, 1, 0x01, 0x4F, 0xC2, 0xA0, 512);
        if (smart == null) { err = "ATA 直通无响应"; return false; }
        thr = Ata(disk, 0xB0, 0xD1, 1, 0x01, 0x4F, 0xC2, 0xA0, 512);
        return true;
    }

    private static byte[] Ata(int disk, byte cmd, byte feat, byte count, byte lbaLow, byte lbaMid, byte lbaHigh, byte dev, int len)
    {
        using (SafeFileHandle h = CreateFileW(@"\\.\PhysicalDrive" + disk, GENERIC_READ | GENERIC_WRITE, 3, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
        {
            if (h.IsInvalid || h.DangerousGetHandle() == InvalidHandle) return null;
            byte[] r = Send(h, 12, cmd, feat, count, lbaLow, lbaMid, lbaHigh, dev, len);
            if (r != null) return r;
            return Send(h, 16, cmd, feat, count, lbaLow, lbaMid, lbaHigh, dev, len);
        }
    }

    private static byte[] Send(SafeFileHandle h, int cdbLen, byte cmd, byte feat, byte count, byte lbaLow, byte lbaMid, byte lbaHigh, byte dev, int len)
    {
        byte[] data = new byte[len];
        GCHandle gh = GCHandle.Alloc(data, GCHandleType.Pinned);
        int sptSize = Marshal.SizeOf(typeof(SPT));
        int senseLen = 32, total = sptSize + senseLen;
        IntPtr ip = Marshal.AllocHGlobal(total), op = Marshal.AllocHGlobal(total);
        try
        {
            for (int i = 0; i < total; i++) { Marshal.WriteByte(ip, i, 0); Marshal.WriteByte(op, i, 0); }
            byte[] cdb = new byte[16];
            if (cdbLen == 16)
            {
                cdb[0] = 0x85; cdb[3] = 0; cdb[4] = feat; cdb[5] = 0; cdb[6] = count; cdb[7] = 0;
                cdb[8] = lbaLow; cdb[9] = 0; cdb[10] = lbaMid; cdb[11] = 0; cdb[12] = lbaHigh; cdb[13] = cmd;
            }
            else
            {
                cdb[0] = 0xA1; cdb[3] = feat; cdb[4] = count; cdb[5] = lbaLow; cdb[6] = lbaMid; cdb[7] = lbaHigh;
                cdb[8] = dev; cdb[9] = cmd;
            }
            cdb[1] = (byte)(4 << 1);
            cdb[2] = (byte)((1 << 3) | (1 << 2) | 2);
            SPT spt = new SPT();
            spt.Length = (ushort)sptSize; spt.CdbLength = (byte)cdbLen; spt.SenseInfoLength = (byte)senseLen;
            spt.DataIn = 1; spt.DataTransferLength = (uint)len; spt.TimeOutValue = 20;
            spt.DataBuffer = gh.AddrOfPinnedObject(); spt.SenseInfoOffset = (uint)sptSize; spt.Cdb = cdb;
            Marshal.StructureToPtr(spt, ip, false);
            uint ret = 0;
            bool ok = IoCtlP(h, IOCTL_SCSI_PASS_THROUGH_DIRECT, ip, (uint)total, op, (uint)total, out ret, IntPtr.Zero);
            if (!ok) return null;
            SPT back = (SPT)Marshal.PtrToStructure(op, typeof(SPT));
            if (back.ScsiStatus != 0) return null;
            return data;
        }
        finally { Marshal.FreeHGlobal(ip); Marshal.FreeHGlobal(op); gh.Free(); }
    }
}

/// <summary>
/// 受控安全弹出：仅由受控管理员助手执行固定操作。
/// 请求负载只接受「磁盘号|盘符列表|PnP 实例 ID」纯数据；执行前在受保护进程内重新核对
/// 目标设备身份、可移除策略与系统卷保护，再执行卷刷新/锁定/卸载、CM_Request_Device_EjectW
/// 与设备节点删除，返回逐步日志。不接受任意路径、命令或原始 IOCTL。
/// 保持 C# 5 兼容（.NET Framework 4.8）。
/// </summary>
public static class RayFamilyDiskEject
{
    private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2;
    private const uint OPEN_EXISTING = 3;
    private const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;
    private const uint FSCTL_LOCK_VOLUME = 0x00090018;
    private const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;
    private const string TargetChanged = "无法确认仍是所选设备，已停止弹出。请刷新列表并重新核对磁盘和盘符。";
    private static readonly IntPtr InvalidHandle = new IntPtr(-1);
    private static readonly Regex PayloadRx = new Regex(@"^(\d{1,3})\|([A-Z](?:,[A-Z]){0,25})\|([A-Za-z0-9_\\&{}\.\-]{3,256})$", RegexOptions.Compiled);
    private static readonly Guid RemovalPolicyFmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0");
    private const int RemovalPolicyPid = 33;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
    private static extern bool IoCtlA(SafeFileHandle h, uint code, byte[] inBuf, uint inSize, byte[] outBuf, uint outSize, out uint ret, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FlushFileBuffers(SafeFileHandle h);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string devId, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Parent(out uint parent, uint devInst, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_IDW(uint devInst, StringBuilder buffer, int len, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Request_Device_EjectW(uint devInst, out int vetoType, StringBuilder vetoName, int nameLen, IntPtr hwnd);
    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DevPropKey key, out uint propType, byte[] buffer, ref uint size, uint flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string enumerator, IntPtr hwndParent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr device, ref Guid guid, uint index, ref SP_DEVICE_INTERFACE_DATA iface);
    [DllImport("setupapi.dll", SetLastError = true, ExactSpelling = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA iface, IntPtr detail, int size, out int required, ref SP_DEVINFO_DATA device);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, IntPtr required);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiSetClassInstallParamsW(IntPtr set, ref SP_DEVINFO_DATA data, ref SP_REMOVEDEVICE_PARAMS p, int size);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiCallClassInstaller(int installFunction, IntPtr set, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_CLASSINSTALL_HEADER { public int cbSize; public int InstallFunction; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SP_REMOVEDEVICE_PARAMS { public SP_CLASSINSTALL_HEADER ClassInstallHeader; public int Scope; public int HwProfile; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public uint Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey { public Guid fmtid; public uint pid; }

    private sealed class DiskRef
    {
        internal string InstanceId;
        internal uint Node;
        internal int Number;
    }

    /// <summary>校验「磁盘号|盘符列表|PnP 实例 ID」纯数据负载；仅接受大写盘符 A-Z、最多 26 个。</summary>
    public static bool TryParsePayload(string payload, out int disk, out string[] letters, out string instanceId, out string error)
    {
        disk = -1; letters = null; instanceId = ""; error = "";
        Match m = PayloadRx.Match((payload ?? "").Trim());
        if (!m.Success) { error = "弹出参数格式无效"; return false; }
        if (!int.TryParse(m.Groups[1].Value, out disk) || !RayFamilyDiskOps.ValidDisk(disk)) { error = "磁盘号无效"; return false; }
        string[] parts = m.Groups[2].Value.Split(',');
        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length != 1 || !seen.Add(parts[i])) { error = "盘符列表无效"; return false; }
        }
        letters = parts;
        instanceId = m.Groups[3].Value;
        return true;
    }

    /// <summary>执行固定安全弹出并返回「OK|FAIL + 换行 + 逐步日志」。负载无效时抛出异常（助手层拒绝）。</summary>
    public static string ExecuteText(string payload)
    {
        int disk;
        string[] letters;
        string instanceId, error;
        if (!TryParsePayload(payload, out disk, out letters, out instanceId, out error))
            throw new InvalidOperationException(error);
        StringBuilder log = new StringBuilder();
        bool ok = Execute(disk, letters, instanceId, log);
        string body = log.ToString().Replace("\r\n", "\n").Replace("\r", "\n");
        return (ok ? "OK" : "FAIL") + "\n" + body;
    }

    private static bool Execute(int disk, string[] letters, string instanceId, StringBuilder log)
    {
        string systemLetter = "";
        try
        {
            string root = Path.GetPathRoot(Environment.SystemDirectory);
            if (!string.IsNullOrEmpty(root) && root.Length >= 1) systemLetter = root.Substring(0, 1).ToUpperInvariant();
        }
        catch { }
        DiskRef target = null;
        foreach (DiskRef r in PresentDisks())
        {
            if (r.Number == disk && string.Equals(r.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase)) { target = r; break; }
        }
        if (target == null)
        {
            log.AppendLine("      失败: " + TargetChanged);
            return false;
        }
        if (RemovalPolicyOf(target.Node) < 2)
        {
            log.AppendLine("      失败: 该设备未被系统标记为可移除设备，已拒绝弹出。");
            return false;
        }
        for (int i = 0; i < letters.Length; i++)
        {
            if (string.Equals(letters[i], systemLetter, StringComparison.OrdinalIgnoreCase))
            {
                log.AppendLine("      失败: 该设备承载系统卷，已拒绝弹出。");
                return false;
            }
        }

        for (int i = 0; i < letters.Length; i++)
        {
            log.AppendLine("[1/3] 刷新缓存并卸载卷 " + letters[i] + " ...");
            if (!UnmountVolume(disk, instanceId, letters[i][0], log)) return false;
            log.AppendLine("      完成");
        }

        log.AppendLine("[2/3] 定位设备节点 ...");
        string pnp = PnpIdForDisk(disk);
        if (!string.Equals(pnp, instanceId, StringComparison.OrdinalIgnoreCase))
        {
            log.AppendLine("      失败: " + TargetChanged);
            return false;
        }
        string usbNode = FindUsbParent(pnp);
        if (usbNode == null)
        {
            uint bus = 0;
            string vendor, product, serial, rev;
            bool gotBus = false;
            try { gotBus = RayFamilyDiskOps.GetDescriptor(disk, out bus, out vendor, out product, out serial, out rev); }
            catch { }
            if (!gotBus || bus == 7)
            {
                log.AppendLine("      失败: 未能追溯到 USB 设备节点。");
                return false;
            }
            log.AppendLine("      该设备经雷电/USB4 通道接入，不在 USB 设备树上。");
            log.AppendLine("[3/3] 已刷新缓存并卸载卷，跳过设备节点移除。");
            log.AppendLine("");
            log.AppendLine("  ✔ 已安全卸载，现在可以拔掉数据线。");
            log.AppendLine("      （该类型设备 Windows 不会移除设备节点，盘符消失属正常）");
            return true;
        }
        log.AppendLine("      " + usbNode);

        log.AppendLine("[3/3] 请求 Windows 移除设备 ...");
        uint dev;
        if (CM_Locate_DevNodeW(out dev, usbNode, 0) != 0)
        {
            log.AppendLine("      失败: 无法打开设备节点。");
            return false;
        }
        int veto;
        StringBuilder vetoName = new StringBuilder(260);
        int cr = CM_Request_Device_EjectW(dev, out veto, vetoName, 260, IntPtr.Zero);
        if (cr == 0)
        {
            log.AppendLine("      完成");
            bool removed = false;
            try { removed = RemoveDeviceNode(pnp); } catch { }
            log.AppendLine("[4/4] 删除设备节点 " + (removed ? "完成（已从系统设备列表移除）" : "已随弹出移除"));
            log.AppendLine("");
            log.AppendLine("  ✔ 已安全弹出并移除设备, 现在可以拔掉数据线。");
            return true;
        }
        log.AppendLine("      Windows 拒绝移除请求 (CR=" + cr + " " + CrText(cr) + ")");
        log.AppendLine("      否决类型: " + VetoText(veto));
        if (vetoName.Length > 0) log.AppendLine("      否决方  : " + vetoName.ToString());
        log.AppendLine("");
        log.AppendLine("  处理建议:");
        log.AppendLine("    · 关闭该盘上所有程序/窗口后重试");
        log.AppendLine("    · 暂停杀毒扫描、网盘同步、索引服务后重试");
        log.AppendLine("    · 仍然不行就把盘拔了重插, 再试一次");
        return false;
    }

    private static bool UnmountVolume(int disk, string instanceId, char letter, StringBuilder log)
    {
        SafeFileHandle h = CreateFileW(@"\\.\" + letter + ":", GENERIC_READ | GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid || h.DangerousGetHandle() == InvalidHandle)
        {
            int code = Marshal.GetLastWin32Error();
            log.AppendLine("      失败: 打开卷失败 (错误码 " + code + ")");
            return false;
        }
        try
        {
            uint ret;
            byte[] number = new byte[12];
            bool matched = IoCtlA(h, IOCTL_STORAGE_GET_DEVICE_NUMBER, new byte[0], 0, number, 12, out ret, IntPtr.Zero) &&
                ret >= 12 && BitConverter.ToUInt32(number, 0) == 7 && BitConverter.ToInt32(number, 4) == disk;
            if (!matched || !string.Equals(PnpIdForDisk(disk), instanceId, StringComparison.OrdinalIgnoreCase))
            {
                log.AppendLine("      失败: " + TargetChanged);
                return false;
            }
            if (!FlushFileBuffers(h) || !IoCtlA(h, FSCTL_LOCK_VOLUME, null, 0, null, 0, out ret, IntPtr.Zero))
            {
                int code = Marshal.GetLastWin32Error();
                log.AppendLine("      失败: 卸载卷失败，无法刷新缓存或锁定卷 (错误码 " + code + ")");
                return false;
            }
            if (!IoCtlA(h, FSCTL_DISMOUNT_VOLUME, null, 0, null, 0, out ret, IntPtr.Zero))
            {
                int code = Marshal.GetLastWin32Error();
                log.AppendLine("      失败: 卸载卷失败 (错误码 " + code + ")");
                return false;
            }
            return true;
        }
        finally { h.Close(); }
    }

    private static int RemovalPolicyOf(uint node)
    {
        try
        {
            DevPropKey key = new DevPropKey();
            key.fmtid = RemovalPolicyFmtid;
            key.pid = RemovalPolicyPid;
            byte[] buf = new byte[8];
            uint size = 8, type = 0;
            if (CM_Get_DevNode_PropertyW(node, ref key, out type, buf, ref size, 0) != 0) return 1;
            return (int)BitConverter.ToUInt32(buf, 0);
        }
        catch { return 1; }
    }

    private static int DiskNumberFromPath(string path)
    {
        using (SafeFileHandle h = CreateFileW(path, 0, 7, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
        {
            if (h.IsInvalid || h.DangerousGetHandle() == InvalidHandle) return -1;
            byte[] buffer = new byte[12];
            uint count;
            if (!IoCtlA(h, IOCTL_STORAGE_GET_DEVICE_NUMBER, new byte[0], 0, buffer, 12, out count, IntPtr.Zero) ||
                count < 12 || BitConverter.ToUInt32(buffer, 0) != 7) return -1;
            return BitConverter.ToInt32(buffer, 4);
        }
    }

    private static List<DiskRef> PresentDisks()
    {
        List<DiskRef> list = new List<DiskRef>();
        Guid guid = new Guid("53f56307-b6bf-11d0-94f2-00a0c91efb8b"); // GUID_DEVINTERFACE_DISK
        IntPtr set = SetupDiGetClassDevsW(ref guid, null, IntPtr.Zero, 0x12); // PRESENT | DEVICEINTERFACE
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return list;
        try
        {
            SP_DEVICE_INTERFACE_DATA iface = new SP_DEVICE_INTERFACE_DATA();
            iface.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref iface); i++)
            {
                SP_DEVINFO_DATA dev = new SP_DEVINFO_DATA();
                dev.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                int size;
                SetupDiGetDeviceInterfaceDetailW(set, ref iface, IntPtr.Zero, 0, out size, ref dev);
                if (size < 8) continue;
                IntPtr detail = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    int needed;
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref iface, detail, size, out needed, ref dev)) continue;
                    string path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4));
                    int number = DiskNumberFromPath(path);
                    if (number < 0) continue;
                    StringBuilder id = new StringBuilder(512);
                    if (CM_Get_Device_IDW(dev.DevInst, id, id.Capacity, 0) != 0) continue;
                    DiskRef r = new DiskRef();
                    r.Node = dev.DevInst;
                    r.Number = number;
                    r.InstanceId = id.ToString();
                    list.Add(r);
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return list;
    }

    private static string PnpIdForDisk(int number)
    {
        foreach (DiskRef r in PresentDisks())
            if (r.Number == number) return r.InstanceId;
        return null;
    }

    private static string FindUsbParent(string pnpId)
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

    private static bool RemoveDeviceNode(string instanceId)
    {
        if (string.IsNullOrEmpty(instanceId)) return false;
        Guid guid = new Guid("53f56307-b6bf-11d0-94f2-00a0c91efb8b");
        IntPtr set = SetupDiGetClassDevsW(ref guid, null, IntPtr.Zero, 0x12);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return false;
        try
        {
            SP_DEVINFO_DATA data = new SP_DEVINFO_DATA();
            data.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                StringBuilder id = new StringBuilder(512);
                if (!SetupDiGetDeviceInstanceIdW(set, ref data, id, 512, IntPtr.Zero)) continue;
                if (!string.Equals(id.ToString(), instanceId, StringComparison.OrdinalIgnoreCase)) continue;
                SP_REMOVEDEVICE_PARAMS rp = new SP_REMOVEDEVICE_PARAMS();
                rp.ClassInstallHeader.cbSize = Marshal.SizeOf(typeof(SP_CLASSINSTALL_HEADER));
                rp.ClassInstallHeader.InstallFunction = 0x00000005;
                rp.Scope = 1;
                rp.HwProfile = 0;
                if (!SetupDiSetClassInstallParamsW(set, ref data, ref rp, Marshal.SizeOf(typeof(SP_REMOVEDEVICE_PARAMS)))) return false;
                return SetupDiCallClassInstaller(0x00000005, set, ref data);
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return false;
    }

    private static string CrText(int cr)
    {
        switch (cr)
        {
            case 23: return "移除被否决 CR_REMOVE_VETOED";
            case 24: return "APM 否决 CR_APM_VETOED";
            case 13: return "设备不存在 CR_NO_SUCH_DEVNODE";
            case 16: return "设备已存在 CR_ALREADY_SUCH_DEVNODE";
            case 21: return "创建设备被阻止 CR_CREATE_BLOCKED";
            case 31: return "设备请求冲突 CR_DEVNODE_HAS_REQS";
            case 32: return "设备不可用 CR_DEVICE_NOT_READY";
            default: return "错误码 " + cr;
        }
    }

    private static string VetoText(int veto)
    {
        switch (veto)
        {
            case 0: return "无";
            case 1: return "旧式设备拒绝";
            case 2: return "仍有待关闭的句柄";
            case 3: return "有应用程序阻止";
            case 4: return "有系统服务阻止";
            case 5: return "有未关闭的打开句柄";
            case 6: return "设备/卷本身拒绝 (常见: 卷仍被挂载或存储栈占用)";
            case 7: return "驱动程序阻止";
            case 8: return "非法的设备请求";
            case 9: return "电源不足";
            case 10: return "设备不可禁用";
            case 11: return "旧式驱动阻止";
            case 12: return "权限不足";
            default: return "未知(" + veto + ")";
        }
    }
}
