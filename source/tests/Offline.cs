using System;
using System.Collections.Generic;
using System.Text;
using Row=Inventory.Source;

// No app startup, device queries, user files, UAC or UI. IPC uses private ephemeral test names.
static class Offline
{
    static int count;
    static void Test(string name,bool ok) {
        if(!ok)throw new Exception(name);
        Console.WriteLine("PASS "+name); count++;
    }
    static Row Sample(int n=8,string letter="Q") {
        var row=new Row{Number=n,Native=true,Bound=true,Model="Sample USB",Serial="TESTDISK"+n,
            Bus=7,Size=1000000000000,Id="PNP-SAMPLE-"+n};
        if(letter!="")row.Letters.Add(letter);
        return row;
    }
    static Inventory Merge(params Row[] rows) {
        return Inventory.Merge(new List<Row>(rows),false,"S");
    }
    static void Denied(List<Row> rows,ref bool partial) {throw new UnauthorizedAccessException();}
    static void Wmi(List<Row> rows,ref bool partial) {
        var s=Sample();s.Native=false;s.Bound=false;rows.Add(s);
    }
    static bool Reject(Action action)
    {
        try{action();return false;}catch(System.IO.IOException){return true;}
        catch(System.IO.InvalidDataException){return true;}catch(ArgumentException){return true;}
    }
    static void SecondRound()
    {
        Test("resolve main",PublicNavigation.Resolve("")=="main");
        Test("resolve whitelist",PublicNavigation.Resolve("-whitelist")=="whitelist");
        Test("resolve changelog",PublicNavigation.Resolve("-changelog")=="changelog");
        Test("reject arbitrary navigation",PublicNavigation.Resolve("-whitelist -eject")=="" &&
            PublicNavigation.Resolve("-unknown")=="" && PublicNavigation.Resolve("-once")=="" && PublicNavigation.Resolve(null)=="");
        string name=@"Local\RayDisk.Offline."+Guid.NewGuid().ToString("N");
        using(var first=new PublicNavigation.Router(name,"-whitelist")) {
            Test("cold page",first.Primary && first.Next(true)=="whitelist" && first.Next(true)=="");
            using(var forward=new PublicNavigation.Router(name,"-changelog"))
                Test("running instance queued",!forward.Primary && forward.Forwarded && first.Next(false)=="" && first.Next(true)=="changelog");
            using(var forward=new PublicNavigation.Router(name,"-whitelist"))
                Test("running whitelist",forward.Forwarded && first.Next(true)=="whitelist");
            using(var forward=new PublicNavigation.Router(name,""))
                Test("running main",forward.Forwarded && first.Next(true)=="main");
            var child=new System.Diagnostics.ProcessStartInfo(typeof(Offline).Assembly.Location,"--nav-test "+name) {
                UseShellExecute=false,CreateNoWindow=true
            };
            using(var proc=System.Diagnostics.Process.Start(child))
                Test("separate process forwards",proc.WaitForExit(8000) && proc.ExitCode==0 && first.Next(true)=="changelog");
            using(var invalid=new PublicNavigation.Router(name,"-bad"))
                Test("unknown not forwarded",!invalid.Primary && !invalid.Forwarded && first.Next(true)=="");
        }
        using(var fresh=new PublicNavigation.Router(name,"-changelog"))
            Test("cold after exit",fresh.Primary && fresh.Next(true)=="changelog");
        var current=Merge(Sample());
        var item=current[0];
        var selected=new DeviceRegistry.Dev{White=true,Key=item.SerialKey,Serial=item.Serial,Model=item.Model,Size=item.Size};
        var saved=new List<DeviceRegistry.Dev>{selected};
        var device=Exchange.Device(saved,selected,current);
        string json=Exchange.Utf8.GetString(device);
        Test("device JSON exact fields",json=="{\"schema\":1,\"kind\":\"OneRay.Public.Device\",\"serial\":\""+item.Serial+"\"}");
        Test("absent disk not exportable",Exchange.Device(saved,selected,Merge())==null);
        selected.White=false;
        Test("untrusted cannot export",Exchange.Device(saved,selected,current)==null);
        selected.White=true;
        var weak=new DeviceRegistry.Dev{White=true,Key="SN:000000",Serial="000000",Model="Fixture",Size=10};
        Test("weak cannot export",!Exchange.Trusted(new List<DeviceRegistry.Dev>{weak},weak));
        saved.Add(selected);
        Test("history collision cannot export",Exchange.Device(saved,selected,current)==null);
        saved.RemoveAt(1);
        var duplicate=Sample(9,"T");duplicate.Serial=selected.Serial;
        Test("live collision cannot export",Exchange.Device(saved,selected,Merge(Sample(),duplicate))==null);
        var stale=Merge(Sample());stale.CompleteSources=false;
        Test("partial source cannot export",Exchange.Device(saved,selected,stale)==null);
        Test("trust withdrawn",Exchange.Device(new List<DeviceRegistry.Dev>(),selected,current)==null);
        Test("same owner",ReportChannel.SameOwner("fixture","fixture"));
        Test("foreign or unknown owner",!ReportChannel.SameOwner("fixture","other") && !ReportChannel.SameOwner("",""));
        Test("no session eject",!ReportChannel.Accepts("session","eject") && !ReportChannel.Accepts("session","unknown"));
        Test("no session escalation",!ReportChannel.Accepts("speed","scan"));
        Test("idle session expires",MainForm.Expired(false,TimeSpan.FromMinutes(5)) && !MainForm.Expired(true,TimeSpan.FromHours(2)));
        string big=new string('测',100000)+"end";
        string op;
        using(var wire=new System.IO.MemoryStream()) {
            ReportChannel.Write(wire,"scan",big);
            Test("large report roundtrip",ReportChannel.Read(wire,"session",out op)==big && op=="scan");
            Test("wrong operation blocked",Reject(delegate{ReportChannel.Read(wire,"health",out op);}));
            wire.Position=45;wire.WriteByte(0);
            Test("damaged payload",Reject(delegate{ReportChannel.Read(wire,"scan",out op);}));
            wire.SetLength(18);
            Test("truncated payload",Reject(delegate{ReportChannel.Read(wire,"scan",out op);}));
            Test("oversize declined",Reject(delegate{ReportChannel.Write(wire,"scan",new string('x',ReportChannel.Limit+1));}));
        }
        var ownerOnly=new System.Security.AccessControl.RawSecurityDescriptor("O:SYD:(A;;GA;;;SY)");
        var broad=new System.Security.AccessControl.RawSecurityDescriptor("O:SYD:(A;;GA;;;SY)(A;;GR;;;WD)");
        Test("owner only ACL",ReportChannel.PrivateTo(ownerOnly.Owner.Value,ownerOnly));
        Test("reject broadened ACL",!ReportChannel.PrivateTo(ownerOnly.Owner.Value,broad));
        Test("real severity field",MainForm.LogMatches("2000-01-01 00:00:00 [WARN] [Probe] ERROR","probe","WARN") &&
            !MainForm.LogMatches("2000-01-01 00:00:00 [WARN] [Probe] ERROR","","ERROR") &&
            MainForm.LogMatches("{\"level\":\"INFO\",\"msg\":\"demo\"}","DEMO","INFO"));
        var id=Guid.NewGuid();
        using(var memory=ReportChannel.Create(id)) {
            bool sent=false;
            try {sent=ReportChannel.SendChecked(id,"health",big);}
            catch(UnauthorizedAccessException) {
                Test("restricted channel denies safely",!ReportChannel.Send(id,"health",big));
                Console.WriteLine("LIMIT restricted token: owner-only mapping reopen denied; validate via creator handle");
                using(var local=memory.CreateViewStream(0,ReportChannel.Capacity,System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Write))
                    ReportChannel.Write(local,"health",big);
            }
            if(sent)Test("ephemeral local section send",true);
            using(var view=memory.CreateViewStream(0,ReportChannel.Capacity,System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read))
                Test("ephemeral local section receipt",ReportChannel.Read(view,"health",out op)==big);
        }
        Test("closed channel",!ReportChannel.Send(id,"health",big));
        Test("missing channel",!ReportChannel.Send(Guid.Empty,"health","fixture"));
        using(var file=new System.IO.MemoryStream(Exchange.Utf8.GetBytes(Exchange.Heading+big)))
            Test("manual report",Exchange.ReadReport(file)==big);
        using(var file=new System.IO.MemoryStream(device))
            Test("no device JSON as report",Reject(delegate{Exchange.ReadReport(file);}));
        using(var file=new System.IO.MemoryStream(Exchange.Utf8.GetBytes(Exchange.Heading+"fake\0data")))
            Test("no binary report",Reject(delegate{Exchange.ReadReport(file);}));
        using(var file=new System.IO.MemoryStream(Exchange.Utf8.GetBytes(Exchange.Heading+new string('x',ReportChannel.Limit+1))))
            Test("manual large fallback",Exchange.ReadReport(file).Length==ReportChannel.Limit+1);
    }
    static int Main(string[] args) {
        if(args.Length==2 && args[0]=="--nav-test" && args[1].StartsWith(@"Local\RayDisk.Offline.",StringComparison.Ordinal))
            using(var route=new PublicNavigation.Router(args[1],"-changelog"))return route.Forwarded?0:2;
        try {
            Test("original title",AppInfo.FullTitle=="RayDisk 睿存 v"+AppInfo.Version);
            Test("original banner",AppInfo.Banner.StartsWith("RayDisk 睿存 v",StringComparison.Ordinal));
            var about=new AboutModel();
            Test("rights notice",about.Copyright.Contains("自有部分") && about.Copyright.Contains("2026–2027 Maxr") && about.Copyright.Contains("源码可见，保留权利") && about.Copyright.Contains("不授权提取复用"));
            Test("unchanged import protocol",Exchange.Heading=="RayDisk.Public.Report/1\n");
            Test("edition zh",AboutModel.EditionZh=="2027 元旦 · OneRay Series 首发纪念版");
            Test("edition en",AboutModel.EditionEn=="OneRay Series · New Year’s Day 2027 · Commemorative Launch Edition");
            Test("stable status",AboutModel.ReleaseStatus=="正式版");
            var plain=Merge();
            Test("confirmed empty",!plain.Failed && plain.Count==0 && plain.Summary.Contains("未检测"));
            var failed=MainForm.Collect("S",delegate{throw new UnauthorizedAccessException();},Denied);
            Test("both sources denied",failed.Failed && !failed.CanPersist && failed.Summary.Contains("失败"));
            var recovered=MainForm.Collect("S",delegate{throw new UnauthorizedAccessException();},Wmi);
            Test("WMI fallback",recovered.Count==1 && recovered[0].Size>0 && recovered[0].DriveLabels=="Q:" && recovered[0].Model=="Sample USB");
            Test("WMI display only",!recovered[0].CanRequestEject && !recovered[0].HasCurrentIdentity && !recovered.CanPersist);
            var low=Sample();low.Size=0;low.Model="";low.Serial="";
            var mixed=MainForm.Collect("S",(rows,bad)=>rows.Add(low),Wmi);
            Test("length denied",mixed.Count==1 && mixed[0].Size>0 && !mixed[0].CanRemember);
            var unknown=MainForm.Collect("S",(rows,bad)=>rows.Add(low),Denied);
            Test("unknown size visible",unknown.Count==1 && unknown[0].SizeText=="容量未知" && !unknown.Failed);
            var empty=Sample();empty.Size=0;empty.Empty=true;
            Test("no media",Merge(empty)[0].SizeText=="无介质");
            var unnamed=Sample();unnamed.Number=-1;unnamed.Bound=false;
            Test("no number kept",Merge(unnamed)[0].NumberText=="?");
            var join=MainForm.Collect("S",(rows,bad)=>{rows.Add(unnamed);rows.Add(new Row{Number=8,Native=true});},Wmi);
            Test("unbound PNP joined with volume",join.Count==1 && !join[0].CanRemember);
            var noLetter=Merge(Sample(7,""))[0];
            Test("no drive letter",noLetter.Size>0 && noLetter.DriveLabels=="无盘符" && !noLetter.CanEject);
            var partial=MainForm.Collect("S",(rows,bad)=>{rows.Add(Sample());bad();},Denied);
            Test("one source fails after row",partial.Count==1 && !partial.CanPersist);
            Test("same device dedup",Merge(Sample(),Sample()).Count==1);
            var different=Sample();different.Id="REPLACED";
            Test("number reused",Merge(Sample(),different)[0].Conflict);
            var both=Sample(9,"R");both.Serial=Sample().Serial;
            var dup=Merge(Sample(),both);
            Test("serial collision",dup.Count==2 && !dup[0].CanRemember && !dup[1].CanRemember && !dup.CanPersist);
            Test("letter collision",Merge(Sample(),Sample(9))[0].Conflict);
            var sys=Sample(0,"S");
            var list=Merge(sys,Sample());
            Test("system volume protected",!list[0].CanRequestEject && MainForm.BuildEjectPayload(list[0])==null);
            Test("system mapping missing",!Merge(Sample())[0].CanRequestEject);
            var target=list[1];
            Test("verified snapshot",target.CanRemember && target.HasCurrentIdentity && list.CanPersist);
            Test("same selection",MainForm.SameEjectTarget(target,target.EjectSnapshot()));
            var changed=target.EjectSnapshot();changed.Serial="DIFFERENT";
            Test("swap after confirmation",!MainForm.SameEjectTarget(target,changed));
            var key=MainForm.TargetId("speed",target);
            Test("token matched",MainForm.Match(list,"speed",key)==target);
            Test("different operation",MainForm.Match(list,"scan",key)==null);
            Test("unknown operation",MainForm.TargetId("other",target)=="");
            Test("new disk same number",MainForm.Match(new List<DiskItem>{changed},"speed",key)==null);
            changed=target.EjectSnapshot();changed.InstanceId="NEW";
            Test("new instance",MainForm.Match(new List<DiskItem>{changed},"speed",key)==null);
            changed=target.EjectSnapshot();changed.Letters.Clear();
            Test("new mount",MainForm.Match(new List<DiskItem>{changed},"speed",key)==null);
            Test("unverified token",MainForm.TargetId("scan",unknown[0])=="");
            var record=new DeviceRegistry.Dev{Key=target.SerialKey,Serial=target.Serial,Size=target.Size,Model=target.Model,White=true};
            var history=new List<DeviceRegistry.Dev>{record};
            Test("unique whitelist",WhitelistForm.CanEdit(history,record));
            history.Add(record);
            Test("duplicate whitelist",!WhitelistForm.CanEdit(history,record));
            history.RemoveAt(1);record.Size++;
            DiskItem.CheckHistory(list,history);
            Test("history mismatch preserves old trust",!target.CanRemember && !target.CanEject && !list.CanPersist && record.White && record.Size!=target.Size);
            int index;string mount;
            Test("WMI volume association",MainForm.PartitionLetter("Win32_DiskPartition.DeviceID=\"Disk #12, Partition #2\"","Win32_LogicalDisk.DeviceID=\"R:\"",out index,out mount) && index==12 && mount=="R");
            Test("reject malformed link",!MainForm.PartitionLetter("Disk #2","R:",out index,out mount));
            var otherModel=Sample();otherModel.Model="Swapped";
            Test("descriptor conflict",Merge(Sample(),otherModel)[0].Conflict);
            var weak=Sample();weak.Serial="000000000000";
            Test("placeholder serial",!Merge(weak)[0].CanRemember);
            var geometry=new byte[64];BitConverter.GetBytes(8000000000000L).CopyTo(geometry,24);
            Test("64 bit geometry",MainForm.GeometrySize(geometry,32)==8000000000000L);
            Test("short response",MainForm.GeometrySize(geometry,31)==0);
            Test("tracker absent",MaLinkXDiskLease.Absent(false,false,false));
            Test("tracker present",!MaLinkXDiskLease.Absent(false,false,true) && !MaLinkXDiskLease.Absent(false,true,false));
            var log=new StringBuilder();
            Test("cancel without target",!MainForm.EjectUsbDisk(null,log,null) && log.ToString().Contains(EjectDiagnostics.TargetChanged));
            var reject=EjectDiagnostics.Parse("Windows 拒绝移除请求 CR=23\n否决类型: OutstandingOpen\n占用进程: Preview.exe (PID 42)","Sample","fixture",23);
            Test("veto and holder",reject.CrCode==23 && reject.HoldersLine().Contains("Preview.exe") && reject.Advice.Length>0);
            var deny=EjectDiagnostics.Parse("打开卷失败 错误码 5","Sample","fixture",7);
            Test("permission advice",deny.Win32Code==5 && deny.Advice.Length>0);
            Test("incomplete scan",SurfaceScan.Coverage(999,1000)<100);
            Test("scan cancelled before opening",new SurfaceScan(noLetter).Cancel());
            SecondRound();
            Console.WriteLine("TOTAL "+count);return 0;
        } catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
