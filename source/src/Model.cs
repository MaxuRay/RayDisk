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

// MaDisX 睿存 · 基础模型（产品信息 / 设置 / 缓存 / 寿命估算 / 磁盘条目）

static class AppInfo
{
    public const string Product = "RayDisk";
    public const string Chinese = "睿存";
    public const string Short = "MD";
    public const string Tagline = "磁盘健康与安全管理";
    public static string Version = Application.ProductVersion;
    public static string Build = "20261201";
    public static string Released = "2026-12-01";
    public static string Description = "磁盘健康与安全管理工具（RayDisk 睿存）：SMART/NVMe 健康体检、安全弹出（认得出雷电 / USB4 外接盘，失败时定位占用进程）、速度测试、全盘扫描与结构化日志。可按盘回看本次会话的上次扫描报告，主窗口和快捷弹出都会核对未核验素材。设备历史支持单独核对待改设备并逐行撤销。";

    public static void Load(string exeDir)
    {
        try
        {
            string f = Path.Combine(exeDir, "version.json");
            if (!File.Exists(f)) return;
            string s = File.ReadAllText(f, Encoding.UTF8);
            Match m = Regex.Match(s, "\"version\"\\s*:\\s*\"([^\"]+)\"");
            if (m.Success) Version = m.Groups[1].Value;
            m = Regex.Match(s, "\"build\"\\s*:\\s*\"([^\"]+)\"");
            if (m.Success) Build = m.Groups[1].Value;
            m = Regex.Match(s, "\"released\"\\s*:\\s*\"([^\"]+)\"");
            if (m.Success) Released = m.Groups[1].Value;
            m = Regex.Match(s, "\"description\"\\s*:\\s*\"([^\"]*)\"");
            if (m.Success && m.Groups[1].Value.Length > 0) Description = m.Groups[1].Value;
        }
        catch { }
    }

    public static string FullTitle { get { return Product + " " + Chinese + " v" + Version; } }
    public static string Banner { get { return Product + " " + Chinese + " v" + Version + " (build " + Build + ")"; } }
}

// 记住上次选择的磁盘，用于"智能勾选"
static class Settings
{
    static string filePath;
    static string lastEject = "";
    static string lastSelected = "";
    static string logLevel = "INFO";

    // 日志级别：DEBUG / INFO / WARN / ERROR，默认 INFO
    public static string LogLevel
    {
        get { return logLevel; }
        set
        {
            string v = (value == null ? "" : value.Trim().ToUpperInvariant());
            if (v != "DEBUG" && v != "WARN" && v != "ERROR") v = "INFO";
            if (v == logLevel) return;
            if(Save(lastEject,lastSelected,v)) logLevel = v;
        }
    }

    public static string LastEject
    {
        get { return lastEject; }
        set { string v=value??""; if(v!=lastEject && Save(v,lastSelected,logLevel)) lastEject=v; }
    }

    public static string LastSelected
    {
        get { return lastSelected; }
        set { string v=value??""; if(v!=lastSelected && Save(lastEject,v,logLevel)) lastSelected=v; }
    }

    static string FilePath
    {
        get
        {
            if (filePath == null)
            {
                try
                {
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RayDisk.Public");
                    filePath = Path.Combine(dir, "settings.json");
                }
                catch { filePath = ""; }
            }
            return filePath;
        }
    }

    // 首次启动判断：配置文件尚不存在即为首次
    public static bool ConfigExists()
    {
        try { return File.Exists(FilePath); } catch { return false; }
    }

    public static void Load()
    {
        try
        {
            string p = FilePath;
            if (p.Length == 0 || !File.Exists(p)) return;
            string s = File.ReadAllText(p, Encoding.UTF8);
            Match m = Regex.Match(s, "\"lastEject\"\\s*:\\s*\"([^\"]*)\"");
            if (m.Success) lastEject = m.Groups[1].Value.Replace("\\\\", "\\");
            m = Regex.Match(s, "\"lastSelected\"\\s*:\\s*\"([^\"]*)\"");
            if (m.Success) lastSelected = m.Groups[1].Value.Replace("\\\\", "\\");
            m = Regex.Match(s, "\"logLevel\"\\s*:\\s*\"([^\"]*)\"");
            if (m.Success && m.Groups[1].Value.Length > 0) logLevel = m.Groups[1].Value.ToUpperInvariant();
        }
        catch { }
    }

    public static string LastError="";
    static bool Save(string lastEject,string lastSelected,string logLevel)
    {
        try
        {
            string p = FilePath;
            if(p.Length==0) throw new IOException("未保存 · 无法定位设置目录");
            
            string body = "{\r\n  \"lastEject\": \"" + Esc(lastEject) + "\",\r\n  \"lastSelected\": \"" +
                Esc(lastSelected) + "\",\r\n  \"logLevel\": \"" + Esc(logLevel) + "\"\r\n}";
            FamilyWrite.Text(p, body, Encoding.UTF8);
            LastError="";return true;
        }
        catch(Exception ex){LastError=ex.Message; AppLog.Warn("保存",LastError); return false;}
    }

    static string Esc(string s)
    {
        if (s == null) return "";
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}


// 磁盘列表缓存：启动时先秒显上次结果，随后后台刷新
static class DiskCache
{
    static string filePath;

    static string FilePath
    {
        get
        {
            if (filePath == null)
            {
                try
                {
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RayDisk.Public");
                    filePath = Path.Combine(dir, "diskcache.json");
                }
                catch { filePath = ""; }
            }
            return filePath;
        }
    }

    public static string LastError="";
    public static bool Save(List<DiskItem> list)
    {
        try
        {
            string p = FilePath;
            if(p.Length==0) throw new IOException("未保存 · 无法定位设置目录");
            
            StringBuilder sb = new StringBuilder();
            sb.Append("[");
            for (int i = 0; i < list.Count; i++)
            {
                DiskItem d = list[i];
                if (i > 0) sb.Append(",");
                sb.Append("{\"n\":" + d.Number + ",\"m\":\"" + Esc(d.Model) + "\",\"b\":" + d.Bus +
                          ",\"s\":" + d.Size + ",\"l\":\"" + Esc(string.Join(",", d.Letters.ToArray())) + "\"}");
            }
            sb.Append("]");
            FamilyWrite.Text(p, sb.ToString(), Encoding.UTF8);
            LastError="";return true;
        }
        catch(Exception ex){LastError=ex.Message; AppLog.Warn("保存",LastError); return false;}
    }

    public static List<DiskItem> Load()
    {
        List<DiskItem> list = new List<DiskItem>();
        try
        {
            string p = FilePath;
            if (p.Length == 0 || !File.Exists(p)) return list;
            string s = File.ReadAllText(p, Encoding.UTF8);
            foreach (Match m in Regex.Matches(s, "\\{\"n\":(\\d+),\"m\":\"([^\"]*)\",\"b\":(\\d+),\"s\":(\\d+),\"l\":\"([^\"]*)\"\\}"))
            {
                DiskItem d = new DiskItem();
                d.Number = int.Parse(m.Groups[1].Value);
                d.Model = Unesc(m.Groups[2].Value);
                d.Bus = uint.Parse(m.Groups[3].Value);
                d.Size = long.Parse(m.Groups[4].Value);
                string letters = Unesc(m.Groups[5].Value);
                if (letters.Length > 0)
                    foreach (string l in letters.Split(','))
                        if (l.Length > 0) d.Letters.Add(l);
                d.Kind = d.Bus == 17 ? 1 : ((d.Bus == 3 || d.Bus == 7 || d.Bus == 8 || d.Bus == 10 || d.Bus == 11 || d.Bus == 1) ? 0 : 2);
                d.Health = "缓存";
                list.Add(d);
            }
        }
        catch { }
        return list;
    }

    static string Esc(string s)
    {
        if (s == null) return "";
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    static string Unesc(string s)
    {
        if (s == null) return "";
        return s.Replace("\\\"", "\"").Replace("\\\\", "\\");
    }
}

// 预期寿命参考估算结果
class LifeEstimate
{
    public int Score = -1;
    public string Level = "无法评估";
    public string Remaining = "";
    public string Basis = "";
}

// 设备插入历史：按序列号识别，改名/换盘符不会丢记录
class DiskItem
{
    public int Number = -1;
    internal bool Verified, Empty, Conflict, SystemMapped, MappingUncertain;
    internal readonly List<string> NativeLetters=new List<string>();
    internal string NumberText { get {return Number<0?"?":Number.ToString();} }
    internal string Notice {
        get {
            if (Health=="缓存") return "上次记录，等待重新核验";
            if (Conflict || SerialCollision) return "身份冲突，已暂停操作和历史更新";
            if (Empty) return "设备未装入介质";
            if (Size<=0) return "容量未知，驱动或权限限制";
            if (!Verified) return "部分设备信息来自系统清单，无法核准身份";
            if (SerialKey=="") return "缺少可靠序列号，仅供查看";
            if (MappingUncertain) return "系统盘符映射待核对，禁止弹出";
            if (Letters.Count==0) return "无盘符或未挂载，禁止弹出";
            if (!SystemMapped) return "系统卷保护或映射未知，禁止弹出";
            return "";
        }
    }
    // 只用于本次核对，不能用上次运行的磁盘号或缓存记录发起弹出。
    internal string InstanceId = "";
    public string Model = "";
    public uint Bus;
    public long Size;
    public int Kind;
    public List<string> Letters = new List<string>();
    public string Health = "未体检";
    public string Serial = "";
    public bool White = false;

    internal static void CheckHistory(List<DiskItem> disks,List<DeviceRegistry.Dev> history)
    {
        foreach (DiskItem d in disks) {
            if (!d.CanRemember) continue;
            int count=0;
            foreach(var r in history) {
                if (!String.Equals(r.Key,d.SerialKey,StringComparison.OrdinalIgnoreCase)) continue;
                if (++count>1 || r.Size!=d.Size || r.Model!=d.Model ||
                    !String.Equals(r.Serial,d.Serial,StringComparison.OrdinalIgnoreCase))
                    d.Conflict=true;
            }
        }
    }

    // 系统把这块盘标记为「可安全移除」（PnP RemovalPolicy ≥ 2）。
    // 雷电/USB4 硬盘盒走的是 PCIe 隧道，BusType 会报成 NVMe，只按 Bus 判断会把它当成内置盘。
    public bool Removable = false;

    public bool IsUsb { get { return Bus == 7; } }

    internal DiskItem EjectSnapshot()
    {
        DiskItem snapshot = (DiskItem)MemberwiseClone();
        snapshot.Letters = new List<string>(Letters);
        return snapshot;
    }

    // 能否做「安全弹出」：USB 总线，或系统认定可移除（雷电/USB4 外接盘）
    public bool CanEject { get { return HasCurrentIdentity && SystemMapped && Letters.Count>0 && (IsUsb || Removable) && !MainForm.HasSystemVolume(Letters); } }
    // Persistent identity may be unavailable. Explicit selection still requires a live device instance.
    internal bool HasCurrentIdentity { get { return CanRemember && Number >= 0 && Size > 0 && !String.IsNullOrWhiteSpace(InstanceId) && !String.IsNullOrWhiteSpace(Model); } }
    internal bool CanRequestEject { get { return HasCurrentIdentity && CanEject; } }
    public string BusText
    {
        get
        {
            switch (Bus)
            {
                case 3: return "ATA";
                case 7: return "USB";
                case 8: return "RAID";
                case 10: return "SAS";
                case 11: return "SATA";
                case 17: return Removable ? "NVMe · 可移除" : "NVMe";
                case 1: return "SCSI";
                case 0: return "未知";
                default: return "Bus" + Bus;
            }
        }
    }
    public string SizeText { get { return Empty?"无介质":Size<=0?"容量未知":FmtSize(Size); } }

    private bool volumeLoaded;
    private string volumeLabel = "";
    private long volumeSize;
    private long volumeFree;

    private void LoadVolume()
    {
        if (volumeLoaded) return;
        volumeLoaded = true;
        try
        {
            if (Letters.Count == 0 || Conflict || Empty || Health=="缓存") return;
            DriveInfo di = new DriveInfo(Letters[0] + ":\\");
            if (!di.IsReady) return;
            volumeLabel = di.VolumeLabel;
            volumeSize = di.TotalSize;
            volumeFree = di.AvailableFreeSpace;
        }
        catch { }
    }

    public string VolumeLabel { get { LoadVolume(); return volumeLabel; } }
    public long VolumeSize { get { LoadVolume(); return volumeSize; } }
    public long VolumeFree { get { LoadVolume(); return volumeFree; } }
    public string FreeText { get { LoadVolume(); return volumeFree > 0 ? FmtSize(volumeFree) : ""; } }

    // 优先显示卷标（资源管理器里的名称），没有卷标再退回控制器/型号
    public string DisplayName
    {
        get
        {
            string label = VolumeLabel;
            return label.Length > 0 ? label : Model;
        }
    }

    // 自适应单位：与 Windows 资源管理器一致，按 1024 进制显示 GB/TB
    public static string FmtSize(long bytes)
    {
        if (bytes <= 0) return "0 B";
        if (bytes >= 1099511627776L) return Num(bytes / 1099511627776.0) + " TB";
        if (bytes >= 1073741824L) return Num(bytes / 1073741824.0) + " GB";
        if (bytes >= 1048576L) return Num(bytes / 1048576.0) + " MB";
        if (bytes >= 1024L) return Num(bytes / 1024.0) + " KB";
        return bytes + " B";
    }
    static string Num(double v)
    {
        if (v >= 100) return v.ToString("F1");
        if (v >= 10) return v.ToString("F1");
        return v.ToString("F2");
    }

    // Weak devices have only an ephemeral observation ID. Neither drive letters
    // nor model/capacity combinations may authorize a later connection.
    private readonly string observationId="TEMP:"+Guid.NewGuid().ToString("N");
    internal bool SerialCollision;
    // 临时身份、序列号冲突或实例缺失时，报告只属于这条现场记录。
    internal string ScanIdentity
    {
        get
        {
            string identity = CanRemember && HasCurrentIdentity ? SerialKey : observationId;
            return identity + "\0" + (InstanceId ?? "").ToUpperInvariant() + "\0" + Bus + "\0" + Size + "\0" + Model;
        }
    }
    internal string SerialKey
    {
        get {
            string sn=(Serial??"").Trim().ToUpperInvariant();
            if(sn.Length>128 || Regex.IsMatch(sn,@"[\p{C}|]") || sn.Length<6 || sn.Trim('0',' ','-','F').Length==0 || sn=="UNKNOWN" ||
               sn=="DEFAULT STRING" || sn=="TO BE FILLED BY O.E.M." || sn=="NO SERIAL" ||
               sn=="123456789" || sn=="1234567890" || sn=="0123456789")return "";
            return "SN:"+sn;
        }
    }
    internal bool CanRemember {get{return Verified && !Empty && !Conflict && !SerialCollision && SerialKey.Length>0;}}
    public string HistoryKey { get {return CanRemember?SerialKey:observationId;} }
    internal string ObservationKey { get {return CanRemember?SerialKey:"TEMP:"+Number+"|"+InstanceId+"|"+Key;} }
    internal static void MarkConflicts(System.Collections.Generic.List<DiskItem> items)
    {
        var seen=new System.Collections.Generic.Dictionary<string,DiskItem>(StringComparer.OrdinalIgnoreCase);
        foreach(DiskItem d in items){
            if(d==null || d.SerialKey.Length==0)continue;
            DiskItem previous;
            if(seen.TryGetValue(d.SerialKey,out previous)){previous.SerialCollision=true;d.SerialCollision=true;}
            else seen.Add(d.SerialKey,d);
        }
    }
    // 界面为每个盘符单独加冒号。日志、设备变更签名和睿序文件追踪通知保留原格式。
    public string DriveLabels
    {
        get { return Letters.Count == 0 ? "无盘符" : string.Join(":、", Letters.ToArray()) + ":"; }
    }

    public string LettersText
    {
        get { return Letters.Count == 0 ? "-" : string.Join(",", Letters.ToArray()) + ":"; }
    }

    // 稳定标识：型号 + 容量（盘符会变，序列号可通过 WMI 取但不总是可用）
    public string Key { get { return Model + "|" + Size; } }
}

/// <summary>启动时修复自身快捷方式的图标指向，避免被重建后退回 exe 主图标。</summary>
internal static class ShortcutRepair
{
    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

    private static readonly string[] ActionFlags = new string[] { @"-eject", @"--eject" };
    private static readonly string[] ActionIcons = new string[] { @"RayDisk-eject.ico", @"RayDisk-eject.ico" };

    public static int Run()
    {
        const System.Reflection.BindingFlags get = System.Reflection.BindingFlags.GetProperty;
        const System.Reflection.BindingFlags set = System.Reflection.BindingFlags.SetProperty;
        const System.Reflection.BindingFlags call = System.Reflection.BindingFlags.InvokeMethod;
        try
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string iconDir = Path.Combine(dir, "icons");
            string mainIcon = Path.Combine(iconDir, "RayDisk.ico");
            if (!File.Exists(mainIcon)) return 0;

            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return 0;
            object shell = Activator.CreateInstance(shellType);

            int repaired = 0;
            foreach (string folder in ShortcutFolders())
            {
                if (!Directory.Exists(folder)) continue;
                foreach (string lnk in Directory.GetFiles(folder, "*.lnk"))
                {
                    try
                    {
                        object sc = shellType.InvokeMember("CreateShortcut", call, null, shell, new object[] { lnk });
                        string target = (string)shellType.InvokeMember("TargetPath", get, null, sc, null);
                        if (string.IsNullOrEmpty(target)) continue;
                        if (!string.Equals(target, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)) continue;

                        string want = mainIcon;
                        string a = (string)shellType.InvokeMember("Arguments", get, null, sc, null);
                        if (!string.IsNullOrEmpty(a))
                        {
                            for (int i = 0; i < ActionFlags.Length; i++)
                            {
                                if (ActionFlags[i].Length > 0 && a.IndexOf(ActionFlags[i], StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    string alt = Path.Combine(iconDir, ActionIcons[i]);
                                    if (File.Exists(alt)) want = alt;
                                    break;
                                }
                            }
                        }

                        string cur = (string)shellType.InvokeMember("IconLocation", get, null, sc, null);
                        if (cur == want + ",0") continue;
                        shellType.InvokeMember("IconLocation", set, null, sc, new object[] { want + ",0" });
                        shellType.InvokeMember("Save", call, null, sc, null);
                        repaired++;
                    }
                    catch { }
                }
            }
            if (repaired > 0) SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero);
            return repaired;
        }
        catch { return 0; }
    }

    private static System.Collections.Generic.List<string> ShortcutFolders()
    {
        var list = new System.Collections.Generic.List<string>();
        try { list.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)); } catch { }
        try { list.Add(Environment.GetFolderPath(Environment.SpecialFolder.Programs)); } catch { }
        return list;
    }
}


