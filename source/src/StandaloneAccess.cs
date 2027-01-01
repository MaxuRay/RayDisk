
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Diagnostics;
using System.Text;
using System.Windows.Forms;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;

// Compatibility stub only. No service, IPC helper or installation fallback.
static class RayFamilyElevation {
    public static bool IsAvailable(){return false;}
    public static bool TryCall(string op,string args,out string data,out string error){
        data=null;error="请为所选操作单独授权";return false;
    }
    public static bool TryCall(string op,string args,int timeout,out string data,out string error){
        return TryCall(op,args,out data,out error);
    }
}

partial class MainForm
{
    readonly Dictionary<string,string> remoteScans=new Dictionary<string,string>();
    internal static string Caption(string op)
    {
        switch(op) {
            case "health":return "健康体检";
            case "scan":return "全盘只读扫描";
            case "speed":return "只读测速";
            case "eject":return "安全弹出";
            case "session":return "临时授权会话";
            default:return "";
        }
    }

    // This is a match key, never authorization. Every child asks again.
    internal static string TargetId(string op,DiskItem d)
    {
        if (Caption(op)=="" || d==null || !d.HasCurrentIdentity ||
            (op=="eject" && !d.CanRequestEject)) return "";
        string scope="";
        if (op=="eject") using(var id=WindowsIdentity.GetCurrent()) scope=id.User.Value;
        string value=op+"\0"+scope+"\0"+d.Number+"\0"+d.ScanIdentity+"\0"+d.LettersText;
        using(var sha=SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","");
    }

    internal static DiskItem Match(List<DiskItem> list,string op,string token)
    {
        if (String.IsNullOrEmpty(token) || token.Length!=64) return null;
        DiskItem found=null;
        foreach(DiskItem d in list) if(TargetId(op,d)==token) {
            if(found!=null) return null;
            found=d;
        }
        return found;
    }

    static void RequireCurrent(DiskItem expected)
    {
        if(Match(EnumerateDisks(),"health",TargetId("health",expected))==null)
            throw new IOException("设备身份、容量或盘符无法核对，请刷新后重新选择。");
    }

    bool AccessFor(string op,DiskItem d)
    {
        if(busy || d==null || !disks.Contains(d) || TargetId(op,d)=="") {
            SetStatus("设备身份无法核对，请刷新列表。");return false;
        }
        if(Program.IsAdmin() && op!="session") return true;
        string report=null,actual="";
        RunAsync("等待授权 · "+Caption(op),delegate {
            if(op=="eject") ActivityLogger.SuspendForEject(d.HistoryKey);
            LaunchOnce(op,d,(kind,body)=>{actual=kind;report=body;});
        },delegate {
            if(!String.IsNullOrEmpty(report)) {
                if(actual=="scan") remoteScans[d.ScanIdentity]=report;
                ShowReport(report,false);
            }
            SetStatus(report==null?"授权窗口已关闭，未收到报告":"已收到报告 · "+Caption(actual));
            if(op=="eject") LoadDisks();
        });
        return false;
    }

    internal static int LaunchOnce(string op,DiskItem d,Action<string,string> receive)
    {
        string key=TargetId(op,d);
        if(key=="") return 1;
        Guid id=Guid.NewGuid();
        MemoryMappedFile memory=null;
        try {
            if(receive!=null && op!="eject") {
                try {memory=ReportChannel.Create(id);}
                catch(Exception) {id=Guid.Empty;}
            }
            using(memory) {
                var start=new ProcessStartInfo(Application.ExecutablePath) {
                    UseShellExecute=true,Verb="runas",Arguments="-once "+op+" "+key+" "+id.ToString("N")
                };
                using(var child=Process.Start(start)) {
                    if(child==null)return 1;
                    child.WaitForExit();
                    if(memory!=null && child.ExitCode==0) {
                        using(var view=memory.CreateViewStream(0,ReportChannel.Capacity,MemoryMappedFileAccess.Read)) {
                            string actual;
                            string body=ReportChannel.Read(view,op,out actual);
                            if(body!=null)receive(actual,body);
                        }
                    }
                    return child.ExitCode;
                }
            }
        } catch(System.ComponentModel.Win32Exception ex) {
            if(ex.NativeErrorCode==1223)return 3;
            MessageBox.Show(ex.Message,AppInfo.Product);return 1;
        }
    }

    internal static void RunAuthorized(string op,string token,string id)
    {
        Guid guid;
        if(Caption(op)=="" || !Guid.TryParseExact(id,"N",out guid) || token.Length!=64) return;
        try {
            DiskItem d=Match(EnumerateDisks(),op,token);
            if(d==null) throw new IOException("无法重新核对目标，请刷新。安全弹出须使用同一 Windows 账户以核对素材提醒。");
            if(op=="eject") {
                Environment.ExitCode=1;
                EjectGate.Run(true,true,delegate { Environment.ExitCode=EjectHeadless.RunTarget(d,null); });
                return;
            }
            AuthorizedWindow(d,op,guid);
        } catch(Exception ex) {MessageBox.Show(ex.Message,AppInfo.Product);}
    }

    internal static bool LogMatches(string line,string keyword,string level)
    {
        if(line.IndexOf(keyword,StringComparison.OrdinalIgnoreCase)<0)return false;
        if(level=="")return true;
        return line.StartsWith("{",StringComparison.Ordinal)
            ? line.Contains("\"level\":\""+level+"\"")
            : line.IndexOf(" ["+level+"] [",StringComparison.Ordinal)==19;
    }

    void ShowLocalLogs()
    {
        using(var dialog=new Form{Text="睿存 · 本地运行日志",Width=850,Height=530,StartPosition=FormStartPosition.CenterParent})
        using(var files=new ComboBox{Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList})
        using(var filter=new TextBox{Dock=DockStyle.Top})
        using(var content=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,Text="暂无运行日志"}) {
            var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=42};
            var refresh=new Button{Text="刷新",AutoSize=true};
            var export=new Button{Text="导出筛选结果…",AutoSize=true};
            var level=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};
            level.Items.AddRange(new object[]{"全部级别","ERROR","WARN","INFO","DEBUG"});level.SelectedIndex=0;
            buttons.Controls.AddRange(new Control[]{level,refresh,export});
            string[] logs=new string[0],lines=new string[0];
            Action show=delegate {
                content.Text=String.Join(Environment.NewLine,Array.FindAll(lines,
                    line=>LogMatches(line,filter.Text,level.SelectedIndex==0?"":level.Text)));
                export.Enabled=content.TextLength>0;
            };
            filter.TextChanged+=delegate{show();};
            level.SelectedIndexChanged+=delegate{show();};
            files.SelectedIndexChanged+=delegate {
                if(files.SelectedIndex<0)return;
                try {
                    using(var stream=new FileStream(logs[files.SelectedIndex],FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                    using(var reader=new StreamReader(stream,Encoding.UTF8)) {
                        if(stream.Length>524288) {stream.Position=stream.Length-524288;reader.ReadLine();}
                        lines=reader.ReadToEnd().Split(new[]{"\r\n","\n"},StringSplitOptions.None);
                    }
                } catch(Exception ex){lines=new[]{ex.Message};}
                show();
            };
            Action reload=delegate {
                string old=files.Text;
                files.Items.Clear();
                var list=new List<string>();
                if(Directory.Exists(AppLog.LogDir))foreach(var path in Directory.GetFiles(AppLog.LogDir,"MaDisX-*"))
                    if(System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path),@"^MaDisX-\d{8}\.(log|jsonl)$") &&
                        (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0)list.Add(path);
                list.Sort(StringComparer.OrdinalIgnoreCase);list.Reverse();logs=list.ToArray();
                foreach(var file in logs)files.Items.Add(Path.GetFileName(file));
                if(logs.Length>0)files.SelectedIndex=Math.Max(0,files.Items.IndexOf(old));
                else {lines=new string[0];content.Text="暂无运行日志";export.Enabled=false;}
            };
            refresh.Click+=delegate {try{reload();}catch(Exception ex){MessageBox.Show(dialog,ex.Message);}};
            export.Click+=delegate{Exchange.ExportText(dialog,content.Text,false);};
            reload();
            dialog.Controls.Add(buttons);
            dialog.Controls.Add(content);dialog.Controls.Add(filter);
            dialog.Controls.Add(new Label{Dock=DockStyle.Top,Text="筛选关键词或级别 · 显示所选文件末尾 512 KiB"});
            dialog.Controls.Add(files);
            dialog.ShowDialog(this);
        }
    }
}
