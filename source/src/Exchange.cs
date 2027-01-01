using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class Exchange
{
    internal static readonly Encoding Utf8=new UTF8Encoding(false,true);
    internal const int FileLimit=32*1024*1024;
    internal const string Heading="RayDisk.Public.Report/1\n";

    internal static bool Trusted(List<DeviceRegistry.Dev> history,DeviceRegistry.Dev selected)
    {
        if(selected==null || !selected.White || !WhitelistForm.CanEdit(history,selected))return false;
        var saved=DeviceRegistry.Find(history,selected.Key);
        return saved!=null && saved.White && saved.Serial==selected.Serial && saved.Size==selected.Size &&
            saved.Model==selected.Model && selected.Serial==selected.Serial.Trim() &&
            !System.Text.RegularExpressions.Regex.IsMatch(selected.Serial,@"^(.)\1+$|^(123456|012345|12345678|NONE|INVALID|NOT AVAILABLE|NO SERIAL NUMBER)$",System.Text.RegularExpressions.RegexOptions.IgnoreCase) &&
            !System.Text.RegularExpressions.Regex.IsMatch(selected.Serial,@"[\\/:""<>?*]");
    }

    internal static byte[] Device(List<DeviceRegistry.Dev> history,DeviceRegistry.Dev selected,Inventory current)
    {
        if(!Trusted(history,selected) || current==null || !current.CompleteSources)return null;
        DiskItem.MarkConflicts(current);
        var rows=current.FindAll(d=>d.SerialKey==selected.Key);
        if(rows.Count!=1 || !rows[0].HasCurrentIdentity || rows[0].Model!=selected.Model ||
            rows[0].Size!=selected.Size || rows[0].Serial!=selected.Serial)return null;
        var fields=new {schema=1,kind="OneRay.Public.Device",serial=selected.Serial};
        return Utf8.GetBytes(new JavaScriptSerializer().Serialize(fields));
    }

    internal static string Choose(IWin32Window owner,string title,string name,string extension)
    {
        if(MessageBox.Show(owner,title+"。文件可能含序列号、设备信息或路径。请保存到你控制的本地目录，避免共享和自动同步。继续？",
            AppInfo.Product,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return null;
        using(var save=new SaveFileDialog {Title=title,FileName=name,DefaultExt=extension,
            Filter=extension+"|*."+extension,RestoreDirectory=true,AddExtension=true,OverwritePrompt=true}) {
            if(save.ShowDialog(owner)!=DialogResult.OK)return null;
            if(!String.Equals(Path.GetExtension(save.FileName),"."+extension,StringComparison.OrdinalIgnoreCase) ||
                save.FileName.StartsWith(@"\\") || save.FileName.IndexOf(':',2)>=0)
                throw new IOException("请选择本地普通文件，并保留扩展名。");
            return save.FileName;
        }
    }

    internal static void SaveNew(string path,byte[] data)
    {
        if(data==null || data.Length==0 || data.Length>FileLimit)throw new IOException("内容为空或超过 32 MiB。");
        using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            output.Write(data,0,data.Length);
    }

    internal static void ExportText(IWin32Window owner,string body,bool report)
    {
        try {
            string path=Choose(owner,report?"导出只读报告":"导出当前筛选的日志",report?"RayDisk-report.txt":"RayDisk-log.txt","txt");
            if(path!=null)SaveNew(path,Utf8.GetBytes((report?Heading:"")+body));
        } catch(Exception ex) {MessageBox.Show(owner,"未导出，请使用新文件名。"+ex.Message,AppInfo.Product);}
    }

    internal static string ReadReport(Stream input)
    {
        if(input.Length<=Heading.Length || input.Length>FileLimit)throw new InvalidDataException("报告为空或超过 32 MiB。");
        byte[] bytes=new byte[(int)input.Length];
        for(int offset=0;offset<bytes.Length;) {
            int n=input.Read(bytes,offset,bytes.Length-offset);
            if(n==0)throw new EndOfStreamException();
            offset+=n;
        }
        string data=Utf8.GetString(bytes);
        if(!data.StartsWith(Heading,StringComparison.Ordinal) || data.IndexOf('\0')>=0)
            throw new InvalidDataException("请选择由睿存手动导出的 UTF-8 报告。");
        return data.Substring(Heading.Length);
    }
}

partial class MainForm
{
    internal Inventory CurrentInventory { get { return disks as Inventory; } }
    void ImportReport()
    {
        if(busy)return;
        using(var file=new OpenFileDialog{Title="导入报告（只读，不关联当前磁盘）",Filter="睿存报告|*.txt",RestoreDirectory=true}) {
            if(file.ShowDialog(this)!=DialogResult.OK)return;
            try {
                if(file.FileName.StartsWith(@"\\") || file.FileName.IndexOf(':',2)>=0 ||
                    !file.FileName.EndsWith(".txt",StringComparison.OrdinalIgnoreCase))throw new IOException("请选择本地报告文件。");
                using(var input=File.OpenRead(file.FileName)) {
                    string body=Exchange.ReadReport(input);
                    ++detailGen;
                    ShowReport("手动导入 · 来源未经验证，仅供查看，不代表当前磁盘状态\r\n\r\n"+body,false);
                }
            } catch(Exception ex){MessageBox.Show(this,ex.Message,AppInfo.Product);}
        }
    }
}
