using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

// All sources describe one refresh only. Never fill holes from the last refresh.
internal sealed class Inventory : List<DiskItem>
{
    internal bool Partial;
    internal bool CompleteSources;
    internal bool Failed { get { return Partial && Count == 0; } }
    internal bool CanPersist { get { return !Partial && !Exists(d => !d.CanRemember); } }
    internal string Summary {
        get {
            if (Failed) return "枚举失败，无法确认连接状态。请刷新或检查设备管理器。";
            if (Count == 0) return "未检测到物理磁盘";
            return "发现 " + Count + " 个设备" + (Partial ? " · 部分信息不可用，仅核准设备可操作" : "");
        }
    }
    internal sealed class Source
    {
        internal int Number = -1;
        internal string Id = "", Model = "", Serial = "";
        internal long Size;
        internal uint Bus;
        internal bool Native, Bound, Removable, Empty;
        internal List<string> Letters = new List<string>();
    }

    internal static Inventory Merge(List<Source> rows, bool incomplete, string system)
    {
        var result = new Inventory { Partial = incomplete, CompleteSources=!incomplete };
        foreach(var row in rows) {
            if (!row.Native || row.Number>=0 || row.Id=="") continue;
            var matches=rows.FindAll(x=>!x.Native && x.Number>=0 && String.Equals(x.Id,row.Id,StringComparison.OrdinalIgnoreCase));
            if (matches.Count==1) { row.Number=matches[0].Number; row.Bound=false; }
        }
        var indexes = new Dictionary<int,DiskItem>();
        var instances = new Dictionary<string,DiskItem>(StringComparer.OrdinalIgnoreCase);
        var letters = new Dictionary<string,DiskItem>();
        // Prefer the handle descriptor over WMI. A WMI size can be cylinder-rounded.
        foreach (bool native in new bool[]{true,false})
        foreach (Source s in rows)
        {
            if (s.Native != native) continue;
            DiskItem d = null, idMatch = null;
            if (s.Number >= 0) indexes.TryGetValue(s.Number,out d);
            if (!String.IsNullOrWhiteSpace(s.Id)) instances.TryGetValue(s.Id,out idMatch);
            if (d == null) d = idMatch;
            if (d == null) {
                d = new DiskItem { Number=s.Number, InstanceId=s.Id };
                result.Add(d);
            }
            if (idMatch != null && idMatch != d) idMatch.Conflict = d.Conflict = true;
            if (d.Number < 0) d.Number = s.Number;
            if (d.InstanceId == "") d.InstanceId = s.Id;
            if (native && d.Verified && s.Bound && d.Model!=s.Model) d.Conflict=true;
            if ((s.Number >= 0 && d.Number != s.Number) ||
                (s.Id != "" && !String.Equals(d.InstanceId,s.Id,StringComparison.OrdinalIgnoreCase)) ||
                (d.Serial!="" && s.Serial!="" && !String.Equals(d.Serial,s.Serial,StringComparison.OrdinalIgnoreCase)) ||
                (d.Size>0 && s.Size>0 && (native ? d.Size!=s.Size : Math.Abs(d.Size-s.Size)>16777216)) ||
                (d.Empty && s.Size>0) || (d.Size>0 && s.Empty)) d.Conflict = true;
            if (s.Number>=0) indexes[s.Number]=d;
            if (s.Id!="") instances[s.Id]=d;
            if (d.Model=="") d.Model=s.Model;
            if (native && d.Bus!=0 && s.Bus!=0 && d.Bus!=s.Bus) d.Conflict=true;
            if (d.Serial=="") d.Serial=s.Serial;
            if (d.Size<=0 && s.Size>0) d.Size=s.Size;
            if (d.Bus==0) d.Bus=s.Bus;
            d.Empty |= s.Empty;
            d.Removable |= s.Removable;
            d.Verified |= native && s.Bound && s.Number>=0 && s.Size>0 && s.Id!="" &&
                s.Model!="" && s.Serial!="" && s.Bus!=0;
            foreach (string l in s.Letters) {
                if (l==null || l.Length!=1 || l[0]<'A' || l[0]>'Z') continue;
                DiskItem other;
                if (letters.TryGetValue(l,out other) && other!=d) other.Conflict=d.Conflict=true;
                letters[l]=d;
                if(!d.Letters.Contains(l)) d.Letters.Add(l);
                if(!native && !d.NativeLetters.Contains(l)) d.MappingUncertain=true;
                if(native && !d.NativeLetters.Contains(l)) d.NativeLetters.Add(l);
            }
        }
        DiskItem.MarkConflicts(result);
        DiskItem sys;
        bool known = !String.IsNullOrEmpty(system) && letters.TryGetValue(system,out sys)
            && sys.NativeLetters.Contains(system) && !sys.Conflict && sys.Number>=0;
        foreach(DiskItem d in result) {
            d.Letters.Sort(StringComparer.Ordinal);
            d.SystemMapped=known && !d.MappingUncertain && !d.Letters.Contains(system);
            d.Kind=d.Bus==17?1:(d.Bus==0?2:0);
            if (d.Model=="") d.Model="型号未知";
            if (!d.CanRemember || d.MappingUncertain) result.Partial=true;
        }
        result.Sort((a,b)=>a.Number.CompareTo(b.Number));
        return result;
    }
}

partial class MainForm
{
    // IOCTL_DISK_GET_DRIVE_GEOMETRY_EX uses FILE_ANY_ACCESS. DiskSize is
    // the 64-bit value after DISK_GEOMETRY, not a product of CHS fields.
    internal static long GeometrySize(byte[] data, uint used)
    {
        return used>=32 && data.Length>=32 && used<=data.Length ? Math.Max(0,BitConverter.ToInt64(data,24)) : 0;
    }

    static Inventory.Source Inspect(DiskInterface disk, Dictionary<int,List<string>> map)
    {
        var s=new Inventory.Source { Native=true, Id=ReadInstanceId(disk.Node) };
        using (var h=CreateFileW(disk.Path,0,7,IntPtr.Zero,OPEN_EXISTING,0,IntPtr.Zero)) {
            if (!h.IsInvalid) {
                uint n;
                var buf=new byte[1024];
                if (IoCtlA(h,IOCTL_STORAGE_GET_DEVICE_NUMBER,new byte[0],0,buf,12,out n,IntPtr.Zero)
                    && n>=12 && BitConverter.ToUInt32(buf,0)==7) s.Number=BitConverter.ToInt32(buf,4);
                if (IoCtlA(h,0x000700A0,new byte[0],0,buf,(uint)buf.Length,out n,IntPtr.Zero))
                    s.Size=GeometrySize(buf,n);
                else s.Empty=Marshal.GetLastWin32Error()==1112;
                s.Bound=QueryDescriptorAll(h,out s.Bus,out s.Model,out s.Serial) &&
                    s.Id!="" && String.Equals(s.Id,ReadInstanceId(disk.Node),StringComparison.OrdinalIgnoreCase);
            }
        }
        if (s.Model=="") { s.Bound=false; s.Model=DeviceName(disk.Node,14); }
        List<string> found;
        if (s.Number>=0 && map.TryGetValue(s.Number,out found)) s.Letters.AddRange(found);
        s.Removable=IsRemovableDisk(disk.Node,s.Letters);
        return s;
    }

    static void QueryInventory(string query,Action<ManagementObject> visit)
    {
        using(var search=new ManagementObjectSearcher(@"root\cimv2",query)) {
            search.Options.Timeout=TimeSpan.FromSeconds(3);
            search.Options.ReturnImmediately=true;
            using(var list=search.Get())
                foreach(ManagementObject item in list) using(item) visit(item);
        }
    }

    internal static bool PartitionLetter(string partition,string volume,out int number,out string letter)
    {
        number=-1;letter="";
        var m=System.Text.RegularExpressions.Regex.Match(partition,@"^Win32_DiskPartition\.DeviceID=""Disk #(\d+), Partition #\d+""$",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var v=System.Text.RegularExpressions.Regex.Match(volume,@"^Win32_LogicalDisk\.DeviceID=""([A-Z]):""$",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if(!m.Success || !v.Success || !Int32.TryParse(m.Groups[1].Value,out number)) return false;
        letter=v.Groups[1].Value.ToUpperInvariant();
        return true;
    }

    static void ReadWmiInventory(List<Inventory.Source> rows, ref bool incomplete)
    {
        var drives=new List<Inventory.Source>();
        bool bad=false;
        try {
            QueryInventory("SELECT Index,Model,SerialNumber,PNPDeviceID,Size,InterfaceType FROM Win32_DiskDrive",delegate(ManagementObject item){
                int number;
                if (!Int32.TryParse(Convert.ToString(item["Index"]),out number) || number<0) {bad=true;return;}
                var s=new Inventory.Source{Number=number};
                drives.Add(s); rows.Add(s);
                s.Id=Convert.ToString(item["PNPDeviceID"]).Trim();
                s.Model=Convert.ToString(item["Model"]).Trim();
                s.Serial=Convert.ToString(item["SerialNumber"]).Trim();
                Int64.TryParse(Convert.ToString(item["Size"]),out s.Size);
                if (Convert.ToString(item["InterfaceType"])=="USB") s.Bus=7;
            });
        } catch {bad=true;}
        try {
            QueryInventory("SELECT Antecedent,Dependent FROM Win32_LogicalDiskToPartition",delegate(ManagementObject link){
                var part=new ManagementPath(Convert.ToString(link["Antecedent"]));
                var vol=new ManagementPath(Convert.ToString(link["Dependent"]));
                if (part.ClassName!="Win32_DiskPartition" || vol.ClassName!="Win32_LogicalDisk") return;
                int i;string l;
                if(!PartitionLetter(part.RelativePath,vol.RelativePath,out i,out l)) {bad=true;return;}
                foreach(var d in drives) if(d.Number==i) d.Letters.Add(l);
            });
        } catch {bad=true;}
        incomplete |= bad;
    }

    static void ReadNative(List<Inventory.Source> rows,Action fail)
    {
        var map=new Dictionary<int,List<string>>();
        try {map=EnumerateLetters();} catch {fail();}
        var devices=new List<DiskInterface>();
        try {devices=PresentDiskInterfaces(fail);} catch {fail();}
        foreach(var device in devices) {
            try { rows.Add(Inspect(device,map)); }
            catch {
                fail();
                var pending=new Inventory.Source{Native=true};
                try {pending.Id=ReadInstanceId(device.Node);} catch {}
                rows.Add(pending);
            }
        }
        foreach(var pair in map)
            if(!rows.Exists(s=>s.Number==pair.Key))
                rows.Add(new Inventory.Source{Native=true,Number=pair.Key,Letters=pair.Value});
    }

    internal delegate void Fallback(List<Inventory.Source> rows,ref bool partial);
    internal static Inventory Collect(string system,Action<List<Inventory.Source>,Action> native,Fallback fallback)
    {
        bool partial=false;
        var rows=new List<Inventory.Source>();
        try { native(rows,delegate {partial=true;}); } catch {partial=true;}
        if(partial || rows.Count==0 || rows.Exists(s=>!s.Bound || s.Size<=0 || s.Model=="" || s.Serial=="" || s.Letters.Count==0 || s.Number<0))
            try {fallback(rows,ref partial);} catch {partial=true;}
        return Inventory.Merge(rows,partial,system);
    }

    static Inventory ReadCurrentDisks()
    {
        string root=Path.GetPathRoot(Environment.SystemDirectory);
        string system=String.IsNullOrEmpty(root)?"":root.Substring(0,1).ToUpperInvariant();
        Inventory result=Collect(system,ReadNative,ReadWmiInventory);
        DiskItem.CheckHistory(result,DeviceRegistry.LoadDevices(true));
        if(result.Exists(d=>d.Conflict)) result.Partial=true;
        return result;
    }
}
