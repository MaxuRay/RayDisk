using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// One fixed-size, per-request, local user-owned section, never a command channel.
// Length is committed last. Parent treats every returned byte as untrusted text.
internal static class ReportChannel
{
    internal const int Limit=8*1024*1024;
    const int Header=4+1+32;
    internal const int Capacity=Limit+Header;
    internal static string Name(Guid id){return @"Local\RayDisk.Public.Result."+id.ToString("N");}
    internal static bool SameOwner(string user,string owner) {
        return !String.IsNullOrWhiteSpace(user) && String.Equals(user,owner,StringComparison.Ordinal);
    }
    internal static bool PrivateTo(string user,RawSecurityDescriptor descriptor)
    {
        if(descriptor==null || descriptor.Owner==null || !SameOwner(user,descriptor.Owner.Value) ||
            descriptor.DiscretionaryAcl==null || descriptor.DiscretionaryAcl.Count!=1)return false;
        var rule=descriptor.DiscretionaryAcl[0] as CommonAce;
        return rule!=null && rule.AceQualifier==AceQualifier.AccessAllowed &&
            SameOwner(user,rule.SecurityIdentifier.Value);
    }
    internal static MemoryMappedFile Create(Guid id)
    {
        using(var me=WindowsIdentity.GetCurrent()) {
            var security=new MemoryMappedFileSecurity();
            security.SetAccessRuleProtection(true,false);
            security.SetOwner(me.User);
            security.AddAccessRule(new AccessRule<MemoryMappedFileRights>(me.User,MemoryMappedFileRights.FullControl,AccessControlType.Allow));
            return MemoryMappedFile.CreateNew(Name(id),Capacity,MemoryMappedFileAccess.ReadWrite,
                MemoryMappedFileOptions.None,security,HandleInheritability.None);
        }
    }

    internal static bool Accepts(string requested,string actual) {
        return (actual=="health" || actual=="speed" || actual=="scan") && (requested=="session" || requested==actual);
    }

    internal static void Write(Stream output,string op,string report)
    {
        if(!Accepts(op,op) || String.IsNullOrEmpty(report) || report.IndexOf('\0')>=0 ||
            Exchange.Utf8.GetByteCount(report)>Limit) throw new InvalidDataException("报告超过自动传回限制或内容无效。");
        byte[] bytes=Exchange.Utf8.GetBytes(report);
        using(var writer=new BinaryWriter(output,Encoding.UTF8,true))
        using(var sha=SHA256.Create()) {
            output.Position=0;
            writer.Write(0);
            writer.Write((byte)(op=="health"?1:op=="speed"?2:3));
            writer.Write(sha.ComputeHash(bytes));
            writer.Write(bytes);
            writer.Flush();
            output.Position=0;
            writer.Write(bytes.Length);
        }
    }

    internal static string Read(Stream input,string requested,out string actual)
    {
        actual="";
        input.Position=0;
        using(var reader=new BinaryReader(input,Encoding.UTF8,true))
        using(var sha=SHA256.Create()) {
            int n=reader.ReadInt32();
            if(n==0)return null;
            if(n<0 || n>Limit || input.Length<Header+n)throw new InvalidDataException();
            int type=reader.ReadByte();
            string op=type==1?"health":type==2?"speed":type==3?"scan":"";
            if(!Accepts(requested,op))throw new InvalidDataException();
            byte[] expected=reader.ReadBytes(32),bytes=reader.ReadBytes(n);
            if(bytes.Length!=n || !Convert.ToBase64String(expected).Equals(Convert.ToBase64String(sha.ComputeHash(bytes))))
                throw new InvalidDataException();
            string result=Exchange.Utf8.GetString(bytes);
            if(result.IndexOf('\0')>=0)throw new InvalidDataException();
            actual=op;
            return result;
        }
    }

    internal static bool Send(Guid id,string op,string report)
    {
        if(id==Guid.Empty)return false;
        try {return SendChecked(id,op,report);} catch(Exception){return false;}
    }

    internal static bool SendChecked(Guid id,string op,string report)
    {
            using(var me=WindowsIdentity.GetCurrent())
            using(var map=MemoryMappedFile.OpenExisting(Name(id),MemoryMappedFileRights.Write|MemoryMappedFileRights.ReadPermissions)) {
                var acl=new RawSecurityDescriptor(map.GetAccessControl().GetSecurityDescriptorBinaryForm(),0);
                if(!PrivateTo(me.User.Value,acl))return false;
                using(var view=map.CreateViewStream(0,Capacity,MemoryMappedFileAccess.Write))Write(view,op,report);
                return true;
            }
    }
}

partial class MainForm
{
    internal static bool Expired(bool running,TimeSpan idle)
    {
        return !running && idle>=TimeSpan.FromMinutes(5);
    }

    static void AuthorizedWindow(DiskItem d,string request,Guid id)
    {
        string target="磁盘 "+d.Number+" · "+d.Model+" · "+d.SizeText+" · "+d.DriveLabels;
        bool session=request=="session";
        using(var form=new Form{Text=Caption(request)+" · "+target,Width=870,Height=550,MinimumSize=new Size(680,400),
            StartPosition=FormStartPosition.CenterScreen})
        using(var timer=new System.Windows.Forms.Timer{Interval=1000}) {
            var actions=new FlowLayoutPanel{Dock=DockStyle.Top,Height=48,Padding=new Padding(6)};
            var status=new Label{Dock=DockStyle.Bottom,Height=46,Padding=new Padding(8),Text="仅此设备 · 空闲 5 分钟退出 · 关闭窗口结束授权"};
            var text=new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,Dock=DockStyle.Fill,
                Text=target+"\r\n选择要执行的只读操作。每次操作前均会重新核对设备。"};
            var stop=new Button{Text="停止扫描",AutoSize=true,Enabled=false};
            var save=new Button{Text="导出报告…",AutoSize=true,Enabled=false};
            var send=new Button{Text="传回普通窗口",AutoSize=true,Enabled=false};
            var close=new Button{Text="结束授权",AutoSize=true};
            var options=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=48,Padding=new Padding(6)};
            options.Controls.AddRange(new Control[]{stop,save,send,close});
            form.Controls.Add(text);form.Controls.Add(actions);form.Controls.Add(options);form.Controls.Add(status);
            SurfaceScan scan=null;
            string report=null, completed="";
            var idle=Stopwatch.StartNew();
            bool running=false,confirming=false;
            Action<string> run=delegate(string op) {
                if(running || confirming || !ReportChannel.Accepts(request,op))return;
                confirming=true;
                var answer=MessageBox.Show(form,Caption(op)+" · "+target+"\r\n"+
                    (op=="scan"?"扫描可能持续数小时，可中止。\r\n":"")+
                    "请确认目标，避免在故障或同步中的磁盘上操作。继续？",AppInfo.Product,
                    MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2);
                confirming=false;idle.Restart();
                if(answer!=DialogResult.Yes){if(!session)form.Close();return;}
                running=true;actions.Enabled=save.Enabled=send.Enabled=false;
                report=null;scan=op=="scan"?new SurfaceScan(d):null;
                stop.Enabled=scan!=null;
                status.Text="核对目标并读取中…";
                text.Text=target;
                ThreadPool.QueueUserWorkItem(delegate {
                    string result;
                    bool ok=false;
                    try {
                        RequireCurrent(d);
                        if(scan!=null) {
                            int last=-1;
                            scan.Run(()=>OpenSurfaceDisk(d),delegate(long done,long total,int pct) {
                                if(last==pct)return;
                                last=pct;
                                form.BeginInvoke((Action)delegate{status.Text="只读扫描 "+pct+"% · "+DiskItem.FmtSize(done);});
                            });
                            result=scan.Report(false);
                        } else if(op=="speed") {
                            string summary;
                            var log=new StringBuilder();
                            SpeedTest(d,log,out summary);
                            result=log.ToString();
                            AppLog.Action("测速","speed_test","success",d.HistoryKey,d.Model,0,"0",summary);
                        } else {
                            string verdict;
                            result=HealthReport(d,out verdict);
                        }
                        ok=true;
                    } catch(Exception ex) {result="已停止 · "+ex.Message;}
                    try {
                        form.BeginInvoke((Action)delegate {
                            running=false;idle.Restart();stop.Enabled=false;actions.Enabled=session;
                            text.Text=result;completed=op;
                            report=ok?result:null;
                            save.Enabled=ok;send.Enabled=ok && id!=Guid.Empty && Exchange.Utf8.GetByteCount(result)<=ReportChannel.Limit;
                            status.Text=!ok?"请核对设备后重试。":send.Enabled?
                                "可将本次报告传回同账户普通窗口。结束授权后显示最后一次传回的报告。":
                                "未建立安全通道或超过 8 MiB。可导出报告，再到普通窗口的设置中导入。";
                        });
                    } catch(InvalidOperationException){}
                });
            };
            foreach(string value in new[]{"health","speed","scan"}) {
                string op=value;
                if(!ReportChannel.Accepts(request,op))continue;
                var button=new Button{AutoSize=true,Text=Caption(op)};
                button.Click+=delegate{run(op);};
                actions.Controls.Add(button);
            }
            stop.Click+=delegate{if(scan!=null)scan.Cancel();stop.Enabled=false;};
            close.Click+=delegate{form.Close();};
            save.Click+=delegate {
                confirming=true;
                try {Exchange.ExportText(form,report,true);}
                finally {confirming=false;idle.Restart();}
            };
            send.Click+=delegate{
                idle.Restart();
                status.Text=ReportChannel.Send(id,completed,report)?"已传回。结束授权后在普通窗口显示。":
                    "跨账户或通道不可用，未传回。请导出报告，再到普通窗口的设置中导入。";
            };
            timer.Tick+=delegate{if(!confirming && Expired(running,idle.Elapsed))form.Close();};
            form.FormClosing+=(sender,e)=>{
                if(running && e.CloseReason==CloseReason.UserClosing) {
                    e.Cancel=true;
                    if(scan!=null)scan.Cancel();
                    status.Text="等待当前读取结束后，请再次关闭窗口。";
                }
            };
            form.Shown+=delegate{
                timer.Start();
                if(!session)form.BeginInvoke((Action)delegate{run(request);});
            };
            form.ShowDialog();
        }
    }
}
