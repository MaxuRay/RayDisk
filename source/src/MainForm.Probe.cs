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

// MaDisX 睿存 · 底层读取：描述符、枚举、NVMe 与 ATA

partial class MainForm
{
    // 一次打开磁盘，读取 总线类型 / 厂商 / 产品 / 序列号 / 固件
    internal static bool GetDescriptor(int disk, out uint bus, out string vendor, out string product, out string serial, out string rev)
    {
        bus = 0; vendor = ""; product = ""; serial = ""; rev = "";
        SafeFileHandle h = CreateFileW(@"\\.\PhysicalDrive" + disk, Program.IsAdmin()?GENERIC_READ:0u, 3,
            IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return false;
        try
        {
            byte[] desc = new byte[1024];
            uint ret = 0;
            byte[] q = new byte[12];
            BitConverter.GetBytes(StorageDeviceProperty).CopyTo(q, 0);
            BitConverter.GetBytes(PropertyStandardQuery).CopyTo(q, 4);
            if (!IoCtlA(h, IOCTL_STORAGE_QUERY_PROPERTY, q, 12, desc, 1024, out ret, IntPtr.Zero))
                return false;
            bus = BitConverter.ToUInt32(desc, 28);
            vendor = AnsiStr(desc, BitConverter.ToInt32(desc, 12));
            product = AnsiStr(desc, BitConverter.ToInt32(desc, 16));
            rev = AnsiStr(desc, BitConverter.ToInt32(desc, 20));
            serial = AnsiStr(desc, BitConverter.ToInt32(desc, 24));
            return true;
        }
        finally { h.Close(); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetDiskFreeSpaceEx(string directoryName, out ulong freeBytesAvailable,
        out ulong totalNumberOfBytes, out ulong totalNumberOfFreeBytes);

    static string SizeH(long bytes) { return DiskItem.FmtSize(bytes); }

    static string VendorOf(string model)
    {
        if (string.IsNullOrEmpty(model)) return "未知";
        string m = model.ToUpperInvariant();
        if (m.StartsWith("ST")) return "Seagate（希捷）";
        if (m.StartsWith("WD") || m.StartsWith("WDC")) return "Western Digital（西部数据）";
        if (m.StartsWith("HDS") || m.StartsWith("HGST")) return "Hitachi / HGST";
        if (m.StartsWith("MZ") || m.Contains("SAMSUNG")) return "Samsung（三星）";
        if (m.StartsWith("CT")) return "Crucial（英睿达）";
        if (m.StartsWith("SD") || m.Contains("SANDISK")) return "SanDisk（闪迪）";
        if (m.Contains("SK HYNIX") || m.StartsWith("HFS")) return "SK hynix（海力士）";
        if (m.Contains("KIOXIA") || m.Contains("TOSHIBA") || m.StartsWith("KBG")) return "KIOXIA（铠侠）";
        if (m.StartsWith("ZHITAI")) return "致钛 ZHITAI（长江存储）";
        if (m.Contains("YMTC")) return "长江存储 YMTC";
        if (m.Contains("INTEL")) return "Intel（英特尔）";
        if (m.Contains("MICRON") || m.StartsWith("MTFD")) return "Micron（美光）";
        if (m.Contains("KIOXIA-EXCERIA")) return "KIOXIA（铠侠）";
        return "未知（按型号前缀判断）";
    }

    static string FormFactorText(ushort ff)
    {
        switch (ff)
        {
            case 1: return "5.25 英寸";
            case 2: return "3.5 英寸";
            case 3: return "2.5 英寸";
            case 4: return "1.8 英寸";
            case 5: return "小于 1.8 英寸";
            default: return "—";
        }
    }

    static string AtaVersionText(ushort w80)
    {
        if (w80 == 0) return "—";
        int max = 0;
        for (int bit = 0; bit < 16; bit++) if ((w80 & (1 << bit)) != 0) max = bit + 1;
        return max > 0 ? ("ATA-" + max) : "—";
    }

    static string SataSpeedText(ushort w76)
    {
        if (w76 == 0) return "—";
        if ((w76 & 0x4) != 0) return "SATA 6 Gb/s（Gen3）";
        if ((w76 & 0x2) != 0) return "SATA 3 Gb/s（Gen2）";
        return "SATA 1.5 Gb/s（Gen1）";
    }

    static string InterfaceHint(uint bus)
    {
        switch (bus)
        {
            case 7: return "（USB 外接）";
            case 17: return "（PCIe NVMe）";
            case 11: return "（SATA）";
            case 3: return "（ATA）";
            default: return "";
        }
    }

    static string AnsiStr(byte[] b, int off)
    {
        if (off <= 0 || off >= b.Length) return "";
        int i = off;
        while (i < b.Length && b[i] != 0) i++;
        return Encoding.ASCII.GetString(b, off, i - off).Trim();
    }

    // 一次遍历 A~Z，建立 磁盘号 -> 盘符 映射（替代「每块盘扫 26 个盘符」）
    internal static Dictionary<int, List<string>> EnumerateLetters()
    {
        Dictionary<int, List<string>> map = new Dictionary<int, List<string>>();
        for (char c = 'A'; c <= 'Z'; c++)
        {
            SafeFileHandle h = CreateFileW(@"\\.\" + c + ":", 0, 7, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) continue;
            try
            {
                byte[] buf = new byte[12];
                uint ret = 0;
                if (!IoCtlA(h, IOCTL_STORAGE_GET_DEVICE_NUMBER, new byte[0], 0, buf, 12, out ret, IntPtr.Zero)) continue;
                // 光驱等设备也会返回编号，不能把它们的盘符关联到同号物理磁盘。
                if (ret < 12 || BitConverter.ToUInt32(buf, 0) != 7) continue; // FILE_DEVICE_DISK
                int dev = BitConverter.ToInt32(buf, 4);
                if (dev < 0) continue;
                List<string> list;
                if (!map.TryGetValue(dev, out list))
                {
                    list = new List<string>();
                    map[dev] = list;
                }
                list.Add(c.ToString());
            }
            finally { h.Close(); }
        }
        return map;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr device, ref Guid guid,
        uint index, ref SP_DEVICE_INTERFACE_DATA iface);

    [DllImport("setupapi.dll", SetLastError = true, ExactSpelling = true)]
    static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA iface,
        IntPtr detail, int size, out int required, ref SP_DEVINFO_DATA device);

    static List<DiskInterface> PresentDiskInterfaces(Action failed=null)
    {
        List<DiskInterface> nodes = new List<DiskInterface>();
        Guid guid = new Guid("53f56307-b6bf-11d0-94f2-00a0c91efb8b"); // GUID_DEVINTERFACE_DISK
        IntPtr set = SetupDiGetClassDevsW(ref guid, null, IntPtr.Zero, 0x12); // PRESENT | DEVICEINTERFACE
        if (set == IntPtr.Zero || set == new IntPtr(-1)) { if(failed!=null) failed(); return nodes; }
        try
        {
            SP_DEVICE_INTERFACE_DATA iface = new SP_DEVICE_INTERFACE_DATA();
            iface.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref iface); i++)
            {
                SP_DEVINFO_DATA device = new SP_DEVINFO_DATA();
                device.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                int size;
                SetupDiGetDeviceInterfaceDetailW(set, ref iface, IntPtr.Zero, 0, out size, ref device);
                if (size < 8) { if(failed!=null) failed(); continue; }
                IntPtr detail = Marshal.AllocHGlobal(size);
                try
                {
                    // Unicode 结构的 cbSize 随位数变化，路径始终紧跟在首个 DWORD 后。
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    int needed;
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref iface, detail, size, out needed, ref device)) { if(failed!=null) failed(); continue; }
                    string path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4));
                    nodes.Add(new DiskInterface(path, device.DevInst));
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
            if (Marshal.GetLastWin32Error()!=259 && failed!=null) failed();
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return nodes;
    }

    sealed class DiskInterface
    {
        internal readonly string Path;
        internal readonly uint Node;

        internal DiskInterface(string path, uint node)
        {
            Path = path;
            Node = node;
        }

        internal int GetNumber()
        {
            using (SafeFileHandle handle = CreateFileW(Path, 0, 7, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
            {
                byte[] buffer = new byte[12];
                uint count;
                if (handle.IsInvalid || !IoCtlA(handle, IOCTL_STORAGE_GET_DEVICE_NUMBER, new byte[0], 0,
                    buffer, 12, out count, IntPtr.Zero) || count < 12 || BitConverter.ToUInt32(buffer, 0) != 7)
                    return -1;
                return BitConverter.ToInt32(buffer, 4);
            }
        }
    }

    static readonly object probeGate = new object();
    internal static Inventory EnumerateDisks()
    {
        lock (probeGate) return ReadCurrentDisks();
    }

    static string ReadInstanceId(uint node)
    {
        StringBuilder id = new StringBuilder(512);
        return CM_Get_Device_IDW(node, id, id.Capacity, 0) == 0 ? id.ToString() : "";
    }

    internal sealed class EjectDevice
    {
        internal readonly string Name;
        internal readonly string Id;
        internal int Number = -1;
        readonly string path;

        internal EjectDevice(string name, string id, string path)
        {
            Name = name;
            Id = id;
            this.path = path;
        }

        public override string ToString()
        {
            return Number < 0 ? Name : "磁盘 " + Number + " · " + Name;
        }

        internal DiskItem Check()
        {
            uint node;
            if (CM_Locate_DevNodeW(out node, Id, 0) != 0) return null;
            DiskInterface device = PresentDiskInterfaces().Find(delegate (DiskInterface item)
            {
                return item.Node == node && string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase);
            });
            if (device == null) return null;
            int number = device.GetNumber();
            if (number < 0 || (Number >= 0 && Number != number)) return null;
            DiskItem disk=EnumerateDisks().Find(x=>x.Number==number);
            if (disk==null || !disk.CanRequestEject || device.GetNumber()!=number ||
                !String.Equals(disk.InstanceId,Id,StringComparison.OrdinalIgnoreCase)) return null;
            return disk;
        }
    }

    static string DeviceName(uint node, int property)
    {
        DevPropKey key = new DevPropKey { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = (uint)property };
        byte[] data = new byte[1024];
        uint size = (uint)data.Length, type;
        if (CM_Get_DevNode_PropertyW(node, ref key, out type, data, ref size, 0) != 0 || type != 18)
            return "";
        return Encoding.Unicode.GetString(data, 0, (int)size).TrimEnd('\0').Trim();
    }

    // 只查询候选设备的属性和物理编号。盘符、容量仍在选中后核对。
    internal static List<EjectDevice> EjectDevices()
    {
        List<EjectDevice> result = new List<EjectDevice>();
        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (DiskInterface disk in PresentDiskInterfaces())
        {
            StringBuilder id = new StringBuilder(512);
            if (CM_Get_Device_IDW(disk.Node, id, id.Capacity, 0) != 0) continue;
            string instance = id.ToString();
            if (RemovalPolicyOf(disk.Node) < 2 && FindUsbParent(instance) == null) continue;
            if (!seen.Add(instance)) continue;
            string name = DeviceName(disk.Node, 14); // DEVPKEY_Device_FriendlyName
            if (name.Length == 0) name = DeviceName(disk.Node, 2); // DEVPKEY_Device_DeviceDesc
            if (name.Length == 0) continue;
            result.Add(new EjectDevice(name, instance, disk.Path) { Number = disk.GetNumber() });
        }
        result.Sort(delegate (EjectDevice a, EjectDevice b)
        {
            int byNumber = a.Number.CompareTo(b.Number);
            return byNumber != 0 ? byNumber : StringComparer.CurrentCulture.Compare(a.Name, b.Name);
        });
        return result;
    }

    // ===== 可移除判定：识别雷电/USB4 硬盘盒 =====
    // 这类硬盘盒走 PCIe 隧道，STORAGE_BUS_TYPE 会报成 NVMe(17)，与内置 NVMe 盘无法区分；
    // 唯一可靠的是 PnP 的可移除策略 DEVPKEY_Device_RemovalPolicy（1=不可移除 / 2=需有序移除 / 3=可随时移除）。
    static readonly Guid RemovalPolicyFmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0");
    const int RemovalPolicyPid = 33;

    [StructLayout(LayoutKind.Sequential)]
    struct DevPropKey { public Guid fmtid; public uint pid; }

    [DllImport("cfgmgr32.dll")]
    static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DevPropKey key,
        out uint propType, byte[] buffer, ref uint size, uint flags);

    // 1=不可移除 2=需有序移除 3=可随时移除；读不到按不可移除处理
    static int RemovalPolicyOf(uint dev)
    {
        try
        {
            DevPropKey key = new DevPropKey();
            key.fmtid = RemovalPolicyFmtid;
            key.pid = RemovalPolicyPid;
            byte[] buf = new byte[8];
            uint size = 8, type = 0;
            if (CM_Get_DevNode_PropertyW(dev, ref key, out type, buf, ref size, 0) != 0) return 1;
            return (int)BitConverter.ToUInt32(buf, 0);
        }
        catch { return 1; }
    }

    // 可安全移除 = 没有系统卷占用 + PnP 策略允许
    static bool IsRemovableDisk(uint dev, List<string> letters)
    {
        if (letters == null || letters.Count == 0) return false;   // 无盘符的盘不参与移除
        if (HasSystemVolume(letters)) return false;                // 系统盘一律不标可移除
        return RemovalPolicyOf(dev) >= 2;
    }

    // 该物理盘是否承载 Windows 系统卷（按盘符与系统目录根比较）
    internal static bool HasSystemVolume(List<string> letters)
    {
        try
        {
            string root = Path.GetPathRoot(Environment.SystemDirectory);
            if (string.IsNullOrEmpty(root) || root.Length < 2) return false;
            string sys = root.Substring(0, 1).ToUpperInvariant();
            foreach (string l in letters)
                if (!string.IsNullOrEmpty(l) && l.Substring(0, 1).ToUpperInvariant() == sys) return true;
        }
        catch { }
        return false;
    }
    static bool QueryBusAndModel(SafeFileHandle h, out uint bus, out string model)
    {
        string serial;
        return QueryDescriptorAll(h, out bus, out model, out serial);
    }

    // 一次查询：总线类型 / 型号 / 序列号
    static bool QueryDescriptorAll(SafeFileHandle h, out uint bus, out string model, out string serial)
    {
        bus = 0; model = ""; serial = "";
        byte[] desc = new byte[1024];
        uint ret = 0;
        byte[] q = new byte[12];
        BitConverter.GetBytes(StorageDeviceProperty).CopyTo(q, 0);
        BitConverter.GetBytes(PropertyStandardQuery).CopyTo(q, 4);
        if (!IoCtlA(h, IOCTL_STORAGE_QUERY_PROPERTY, q, 12, desc, 1024, out ret, IntPtr.Zero) || ret < 32)
            return false;
        bus = BitConverter.ToUInt32(desc, 28);
        int vOff = BitConverter.ToInt32(desc, 12);
        int pOff = BitConverter.ToInt32(desc, 16);
        model = (AnsiStr(desc, vOff) + " " + AnsiStr(desc, pOff)).Trim();
        if (model.StartsWith("NVMe ")) model = model.Substring(5).Trim();
        serial = AnsiStr(desc, BitConverter.ToInt32(desc, 24));
        return true;
    }

    static long QuerySize(SafeFileHandle h)
    {
        byte[] buf = new byte[8];
        uint ret = 0;
        if (!IoCtlA(h, IOCTL_DISK_GET_LENGTH_INFO, new byte[0], 0, buf, 8, out ret, IntPtr.Zero))
            return 0;
        return BitConverter.ToInt64(buf, 0);
    }

    [ThreadStatic] static DiskItem healthTarget;

    static void VerifyHealthHandle(SafeFileHandle handle,int disk)
    {
        var d=healthTarget;
        uint bus; string model,serial;
        if(d==null || !d.HasCurrentIdentity || disk!=d.Number || QuerySize(handle)!=d.Size ||
            !QueryDescriptorAll(handle,out bus,out model,out serial) || bus!=d.Bus ||
            model!=d.Model || serial!=d.Serial)
            throw new IOException("体检设备已变更，停止读取。");
    }

    internal static byte[] NvmeHealth(int disk)
    {
        SafeFileHandle h = CreateFileW(@"\\.\PhysicalDrive" + disk, GENERIC_READ, 3,
            IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        try
        {
            VerifyHealthHandle(h,disk);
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
            if (!IoCtlA(h, IOCTL_STORAGE_QUERY_PROPERTY, inBuf, (uint)inBuf.Length,
                    outBuf, (uint)outBuf.Length, out ret, IntPtr.Zero))
                return null;
            int dataOff = qSize + BitConverter.ToInt32(outBuf, qSize + 16);
            if (dataOff < 0 || dataOff + 512 > outBuf.Length) return null;
            byte[] data = new byte[512];
            Array.Copy(outBuf, dataOff, data, 0, 512);
            return data;
        }
        finally { h.Close(); }
    }

    static byte[] Ata(int disk, byte cmd, byte feat, byte count,
        byte lbaLow, byte lbaMid, byte lbaHigh, byte dev, int len)
    {
        SafeFileHandle h = CreateFileW(@"\\.\PhysicalDrive" + disk,
            GENERIC_READ | GENERIC_WRITE, 3, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        using (h)
        {
            VerifyHealthHandle(h,disk);
            byte[] r = Send(h, 12, cmd, feat, count, lbaLow, lbaMid, lbaHigh, dev, len);
            if (r != null) return r;
            return Send(h, 16, cmd, feat, count, lbaLow, lbaMid, lbaHigh, dev, len);
        }
    }

    static byte[] Send(SafeFileHandle h, int cdbLen, byte cmd, byte feat, byte count,
        byte lbaLow, byte lbaMid, byte lbaHigh, byte dev, int len)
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
                cdb[0] = 0x85;
                cdb[3] = 0; cdb[4] = feat;
                cdb[5] = 0; cdb[6] = count;
                cdb[7] = 0; cdb[8] = lbaLow; cdb[9] = 0;
                cdb[10] = lbaMid; cdb[11] = 0; cdb[12] = lbaHigh;
                cdb[13] = cmd;
            }
            else
            {
                cdb[0] = 0xA1;
                cdb[3] = feat; cdb[4] = count;
                cdb[5] = lbaLow; cdb[6] = lbaMid; cdb[7] = lbaHigh;
                cdb[8] = dev; cdb[9] = cmd;
            }
            cdb[1] = (byte)(4 << 1);
            cdb[2] = (byte)((1 << 3) | (1 << 2) | 2);

            SPT spt = new SPT();
            spt.Length = (ushort)sptSize;
            spt.CdbLength = (byte)cdbLen;
            spt.SenseInfoLength = (byte)senseLen;
            spt.DataIn = 1;
            spt.DataTransferLength = (uint)len;
            spt.TimeOutValue = 20;
            spt.DataBuffer = gh.AddrOfPinnedObject();
            spt.SenseInfoOffset = (uint)sptSize;
            spt.Cdb = cdb;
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

    internal static bool AtaSmart(int disk, out byte[] smart, out byte[] thr, out string err)
    {
        smart = null; thr = null; err = "";
        smart = Ata(disk, 0xB0, 0xD0, 1, 0x01, 0x4F, 0xC2, 0xA0, 512);
        if (smart == null) { err = "ATA 直通无响应"; return false; }
        thr = Ata(disk, 0xB0, 0xD1, 1, 0x01, 0x4F, 0xC2, 0xA0, 512);
        return true;
    }

    // ===================== 报告 =====================
    static string AttrName(int id)
    {
        switch (id)
        {
            case 1: return "读错误率";
            case 2: return "综合性能";
            case 3: return "起转时间";
            case 4: return "起停次数";
            case 5: return "重映射扇区";
            case 7: return "寻道错误率";
            case 9: return "通电时间(小时)";
            case 10: return "起转重试次数";
            case 12: return "通电次数";
            case 183: return "运行期坏块";
            case 184: return "端到端错误";
            case 187: return "报告不可校正";
            case 188: return "命令超时";
            case 189: return "高飞写";
            case 190: return "气流温度";
            case 191: return "冲击错误";
            case 192: return "断电回缩";
            case 193: return "加载/卸载次数";
            case 194: return "温度(℃)";
            case 195: return "硬件ECC";
            case 197: return "待映射扇区";
            case 198: return "离线不可校正";
            case 199: return "UDMA CRC错误";
            case 240: return "磁头飞行时间";
            default: return "属性" + id;
        }
    }

    static string Judge(int id, int val, int thr, long raw, out string level)
    {
        level = "ok";
        if ((id == 5 || id == 197 || id == 198 || id == 187 || id == 199 || id == 10) && thr > 0 && val <= thr)
        { level = "bad"; return "已达阈值"; }
        switch (id)
        {
            case 5: if (raw == 0) return "无重映射"; level = "bad"; return "已重映射 " + raw + " 扇区";
            case 183: if (raw == 0) return ""; level = "bad"; return "坏块 " + raw;
            case 184: if (raw == 0) return ""; level = "bad"; return "端到端错误 " + raw;
            case 187: if (raw == 0) return ""; level = "bad"; return "不可校正 " + raw;
            case 197: if (raw == 0) return "无待映射"; level = "bad"; return "待映射 " + raw + " 扇区";
            case 198: if (raw == 0) return "无离线坏道"; level = "bad"; return "离线坏道 " + raw;
            case 199: if (raw == 0) return "传输无误"; level = "warn"; return "CRC错误 " + raw;
            case 10: if (raw == 0) return ""; level = "warn"; return "起转重试 " + raw;
            case 9:
                if (raw == 0) { level = "warn"; return "0小时(疑似清零/库存)"; }
                return raw + " h ≈ " + (raw / 24) + " 天";
            case 194: if (val > 50) { level = "warn"; return "偏热 " + val + "℃"; } return val + "℃";
            case 4: return "起停 " + raw + " 次";
            case 12: return "通电 " + raw + " 次";
            case 193: return "加载 " + raw + " 次";
            case 1: if (val <= 30) { level = "warn"; return "归一化值低"; } return "";
            case 7: if (val <= 30) { level = "warn"; return "归一化值低"; } return "";
            default: return "";
        }
    }

    static int DispLen(string s)
    {
        int n = 0;
        foreach (char ch in s) n += (ch > 127) ? 2 : 1;
        return n;
    }

    static string Pad(string s, int w, bool right)
    {
        int n = DispLen(s);
        if (n >= w) return s;
        string pad = new string(' ', w - n);
        return right ? pad + s : s + pad;
    }

}
