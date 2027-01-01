using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

/// <summary>
/// Ma Software Family 共享基础设施：
/// 1) 共享读与快照复制（消除并发写读 IOException）
/// 2) 统一敏感信息脱敏（路径/用户名/主机名/邮箱/MAC/IP/序列号）
/// 3) 统一日志最小公共字段格式化（ts/level/app/version/module/action/result/code/session/message）
/// </summary>
public static class FamilyIo
{
    public static string[] ReadAllLinesShared(string path, int maxRetries)
    {
        bool usedSnapshot;
        return ReadAllLinesShared(path, maxRetries, out usedSnapshot);
    }

    public static string[] ReadAllLinesShared(string path, int maxRetries, out bool usedSnapshot)
    {
        usedSnapshot = false;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return new string[0];
        if (maxRetries < 1) maxRetries = 1;

        Exception lastEx = null;
        int delayMs = 20;
        for (int attempt = 0; attempt < maxRetries; attempt++)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, true))
                {
                    List<string> lines = new List<string>();
                    string line;
                    while ((line = sr.ReadLine()) != null)
                        lines.Add(line);
                    return lines.ToArray();
                }
            }
            catch (IOException ex)
            {
                lastEx = ex;
                if (attempt + 1 < maxRetries)
                {
                    Thread.Sleep(delayMs);
                    delayMs = Math.Min(320, delayMs * 2);
                }
            }
        }

        // 回退：复制到临时快照后读取（应对其他进程未开放 FileShare.Read 的短暂锁）
        string snap = Path.Combine(Path.GetTempPath(), "masuite-snap-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Copy(path, snap, true);
            usedSnapshot = true;
            return File.ReadAllLines(snap, Encoding.UTF8);
        }
        catch (Exception)
        {
            if (lastEx != null) throw lastEx;
            throw;
        }
        finally
        {
            try { if (File.Exists(snap)) File.Delete(snap); } catch { }
        }
    }

    public static string ReadAllTextShared(string path, int maxRetries)
    {
        bool usedSnapshot;
        string[] lines = ReadAllLinesShared(path, maxRetries, out usedSnapshot);
        return string.Join(Environment.NewLine, lines);
    }
}

public static class FamilyMask
{
    public static string Apply(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string s = text;
        try
        {
            s = Regex.Replace(s, @"[A-Za-z]:\\Users\\[^\\\s""'<>]+", @"C:\Users\<用户>", RegexOptions.IgnoreCase);
            string user = Environment.UserName;
            if (!string.IsNullOrEmpty(user) && user.Length > 1)
                s = Regex.Replace(s, Regex.Escape(user), "<用户>", RegexOptions.IgnoreCase);
            string host = Environment.MachineName;
            if (!string.IsNullOrEmpty(host) && host.Length > 1)
                s = Regex.Replace(s, Regex.Escape(host), "<主机>", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"[\w.+-]+@[\w-]+\.[\w.-]+", "<邮箱>");
            s = Regex.Replace(s, @"\b([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", "<MAC>");
            s = Regex.Replace(s, @"\b(\d{1,3}\.\d{1,3}\.\d{1,3})\.\d{1,3}\b", "$1.x");
            // 脱敏盘序列号等敏感标识（如 serial=XXXX / 序列号：XXXX）
            s = Regex.Replace(s, @"(serial(?:_number)?\s*[=:]\s*)([A-Za-z0-9_-]{6,})", "$1<SN>", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"(序列号\s*[：:]\s*)([A-Za-z0-9_-]{6,})", "$1<SN>");
        }
        catch { }
        return s;
    }

    public static string HashShort(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        unchecked
        {
            uint h = 2166136261u;
            for (int i = 0; i < raw.Length; i++)
            {
                h ^= raw[i];
                h *= 16777619u;
            }
            return h.ToString("x8");
        }
    }
}

public static class FamilyLogFormat
{
    public static string CleanToken(string value)
    {
        if (string.IsNullOrEmpty(value)) return "na";
        return value.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Replace(" ", "_").Trim();
    }

    public static string CleanMessage(string message)
    {
        if (string.IsNullOrEmpty(message)) return "";
        string s = message.Replace("\r", " ").Replace("\n", " | ").Trim();
        return FamilyMask.Apply(s);
    }

    /// <summary>
    /// 生成兼容现有正则且包含最小公共字段的标准日志行：
    /// yyyy-MM-dd HH:mm:ss [LEVEL] [module] ts=... app=... ver=... action=... result=... code=... session=... msg=...
    /// </summary>
    public static string FormatLine(
        string level,
        string app,
        string version,
        string module,
        string action,
        string result,
        string code,
        string session,
        string message)
    {
        DateTime now = DateTime.Now;
        string lvl = string.IsNullOrEmpty(level) ? "INFO" : level.Trim().ToUpperInvariant();
        string mod = string.IsNullOrEmpty(module) ? "通用" : module.Replace("\r", " ").Replace("\n", " ").Replace("]", "").Trim();
        StringBuilder sb = new StringBuilder();
        sb.Append(now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.Append(" [").Append(lvl).Append("] [").Append(mod).Append("] ");
        sb.Append("ts=").Append(now.ToString("yyyy-MM-ddTHH:mm:sszzz"));
        sb.Append(" app=").Append(CleanToken(app));
        sb.Append(" ver=").Append(CleanToken(version));
        sb.Append(" module=").Append(CleanToken(mod));
        sb.Append(" action=").Append(CleanToken(action));
        sb.Append(" result=").Append(CleanToken(result));
        if (!string.IsNullOrEmpty(code)) sb.Append(" code=").Append(CleanToken(code));
        if (!string.IsNullOrEmpty(session)) sb.Append(" session=").Append(CleanToken(session));
        sb.Append(" msg=").Append(CleanMessage(message));
        return sb.ToString();
    }
}

// MaDesK（基于 DeskPanel）保留独立进程。宿主只发命令，不读取侧栏配置或写入侧栏日志。
public static class PhotoJourney
{
    static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OneRay.Public","MaterialTasks","v1");
    const string Gate=@"Local\OneRay.Public.MaterialTasks.v1";
    static readonly StringComparer CI=StringComparer.OrdinalIgnoreCase;
    // Match the embedded photo scanner. XMP files need the user's sidecar option.
    static readonly HashSet<string> Trackable=new HashSet<string>(
        ".jpg .jpeg .png .tif .tiff .psd .psb .dng .nef .nrw .cr2 .cr3 .crw .arw .raf .rw2 .orf .pef .heic .heif .avif .webp .raw .srw .3fr .iiq .rwl .jxl .bmp .xmp".Split(' '),CI);
    public static bool SupportsTracking(string path)
    {
        return !String.IsNullOrWhiteSpace(path) && Trackable.Contains(Path.GetExtension(path));
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    static extern bool GetVolumeInformation(string root,IntPtr name,int size,out uint serial,out uint max,out uint flags,IntPtr fs,int len);
    static string Volume(string path)
    {
        uint id,m,f;
        if(!GetVolumeInformation(Path.GetPathRoot(path),IntPtr.Zero,0,out id,out m,out f,IntPtr.Zero,0))
            throw new IOException("无法读取素材卷标识");
        return id.ToString("X8");
    }
    public sealed class Lease:IDisposable
    {
        readonly Mutex mutex=new Mutex(false,Gate);
        public Lease()
        {
            try { if (!mutex.WaitOne(5000)) { mutex.Dispose(); throw new IOException("素材核验中，请稍后重试"); } }
            catch(AbandonedMutexException) {}
        }
        public void Dispose() { mutex.ReleaseMutex();mutex.Dispose(); }
    }
    static string Key(Stream input)
    {
        using(var hash=System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(input)).Replace("-","");
    }
    static string Key(string value) { using(var stream=new MemoryStream(Encoding.UTF8.GetBytes(value)))return Key(stream); }
    // Only the creator of a task can attach its plan. A missing plan (including
    // interruption between the writes) always keeps the original two checks.
    static bool Save(string file,string value)
    {
        if(File.Exists(file))return false;
        string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                byte[] b=Encoding.UTF8.GetBytes(value);
                stream.Write(b,0,b.Length);stream.Flush(true);
            }
            try { File.Move(tmp,file); return true; }
            catch(IOException) { if(!File.Exists(file))throw; return false; }
        }
        finally { if(File.Exists(tmp))File.Delete(tmp); }
    }
    public sealed class Receipt
    {
        internal readonly string FileBase,Hash,FromVol,ToVol,From;
        public readonly string Target,Batch,Started;
        internal readonly bool HasPlan,RequireTrack=true,RequireBackup=true;
        internal static string PlanText(string id,string proof,bool track,bool backup)
        {
            string choice="1|"+(track?"1":"0")+"|"+(backup?"1":"0");
            return choice+"\n"+Key(id+"\n"+proof+"\n"+choice);
        }
        internal Receipt(string path)
        {
            string[] a=File.ReadAllLines(path,Encoding.UTF8);
            if(a.Length!=9 || Key(String.Join("\n",a,0,8))!=a[8] || !Regex.IsMatch(a[6],"^[A-F0-9]{64}$"))
                throw new InvalidDataException("素材索引不完整，暂停移出");
            Started=a[0];Batch=a[1];From=a[2];Target=a[3];FromVol=a[4];ToVol=a[5];Hash=a[6];
            FileBase=Path.ChangeExtension(path,null);
            if(Path.GetFileName(FileBase)!=Key(a[7]+"\n"+From+"\n"+Target+"\n"+Hash))
                throw new InvalidDataException("素材标识不符");
            string plan;
            try { plan=File.ReadAllText(FileBase+".plan",Encoding.UTF8); }
            catch(FileNotFoundException){return;}
            if(!Regex.IsMatch(plan,@"\A1\|[01]\|[01]\n[A-F0-9]{64}\z") ||
               plan!=PlanText(Path.GetFileName(FileBase),a[8],plan[2]=='1',plan[4]=='1'))
                throw new InvalidDataException("素材核验要求不完整，请核对原始任务");
            HasPlan=true;
            RequireTrack=plan[2]=='1';
            RequireBackup=plan[4]=='1';
        }
        internal string Status(string step)
        {
            string file=FileBase+"."+step;
            if(!File.Exists(file))return "";
            string[] a=File.ReadAllLines(file);
            if(a.Length!=2 || Key(Path.GetFileName(file)+Hash+a[0])!=a[1])throw new InvalidDataException("素材回执不完整");
            return a[0];
        }
        internal void Mark(string step)
        {
            if((step=="track"&&!RequireTrack)||(step=="backup"&&!RequireBackup))
                throw new InvalidOperationException("本次归档未安排该项核验");
            string now=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            string file=FileBase+"."+step;
            Save(file,now+"\n"+Key(Path.GetFileName(file)+Hash+now));
        }
        internal bool Pending { get { return Status("copy")=="" || (RequireTrack&&Status("track")=="") || (RequireBackup&&Status("backup")==""); } }
        internal string PendingIdentity()
        {
            bool copy=Status("copy")=="",track=RequireTrack&&Status("track")=="",backup=RequireBackup&&Status("backup")=="";
            if(!copy&&!track&&!backup)return "";
            return Path.GetFileName(FileBase)+(copy?"C":"-")+(track?"T":"-")+(backup?"B":"-");
        }
        internal bool Matches()
        {
            if(Volume(Target)!=ToVol || (File.GetAttributes(Target)&FileAttributes.ReparsePoint)!=0)return false;
            using(var stream=File.Open(Target,FileMode.Open,FileAccess.Read,FileShare.Read))return Key(stream)==Hash;
        }
        public void Backup()
        {
            if(RequireBackup && Status("copy")!="" && Status("backup")=="" && Matches())Mark("backup");
        }
        internal string Describe()
        {
            var b=new StringBuilder();
            foreach(string step in new[]{"copy","track","backup"})
            {
                bool optional=(step=="track"&&!RequireTrack)||(step=="backup"&&!RequireBackup);
                string state=optional?(step=="track"&&!SupportsTracking(Target)?"不适用":"未安排"):Status(step);
                if(state=="")state="待核验";
                if(step=="track"&&state=="待核验"&&CI.Equals(Path.GetExtension(Target),".xmp"))
                    state+="（请核对旁车文件选项）";
                b.Append("   ").Append(step=="copy"?"归档":step=="track"?"路径追踪":"备份核验").Append(" · ").Append(state);
            }
            return Started+"   "+Batch+(HasPlan?"":"   原有任务，保留双项核验")+"\r\n["+FromVol+"] "+From+"\r\n→ ["+ToVol+"] "+Target+"\r\n"+b;
        }
    }
    public static Receipt Begin(string batch,string source,string target,string stamp,string hash)
    {
        return BeginCore(batch,source,target,stamp,hash,false,true,true);
    }
    public static Receipt Begin(string batch,string source,string target,string stamp,string hash,bool requireTrack,bool requireBackup)
    {
        return BeginCore(batch,source,target,stamp,hash,true,requireTrack&&SupportsTracking(target),requireBackup);
    }
    static Receipt BeginCore(string batch,string source,string target,string stamp,string hash,bool explicitPlan,bool track,bool backup)
    {
        using(new Lease())
        {
            Directory.CreateDirectory(Home);
            if((File.GetAttributes(Home)&FileAttributes.ReparsePoint)!=0)throw new IOException("素材目录异常");
            string id=Key(stamp+"\n"+source+"\n"+target+"\n"+hash);
            string file=Path.Combine(Home,id+".task"),plan=Path.Combine(Home,id+".plan");
            if(!File.Exists(file)&&File.Exists(plan))throw new IOException("素材任务缺少原始记录，保留原件");
            string v=String.Join("\n",new[]{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),batch,source,target,Volume(source),Volume(target),hash,stamp});
            string proof=Key(v);
            bool created=Save(file,v+"\n"+proof);
            if(created&&explicitPlan&&!Save(plan,Receipt.PlanText(id,proof,track,backup)))
                throw new IOException("素材核验要求冲突，保留原件");
            var r=new Receipt(file);
            if(r.FromVol!=Volume(source)||r.ToVol!=Volume(target))throw new IOException("素材卷已变化，保留原件");
            if(explicitPlan&&r.HasPlan&&(r.RequireTrack!=track||r.RequireBackup!=backup))
                throw new IOException("与原任务核验要求不一致，请按原要求续办");
            return r;
        }
    }
    static IEnumerable<Receipt> List()
    {
        string[] files;
        try { files=Directory.GetFiles(Home,"*.task"); }
        catch(DirectoryNotFoundException) {yield break;}
        foreach(string file in files)yield return new Receipt(file);
    }
    static bool Under(string path,string root) { return path.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase); }
    public static bool Protect(string root)
    {
        foreach(var r in List())if((Under(r.From,root)||Under(r.Target,root)) && r.Pending)return true;
        return false;
    }
    internal static IEnumerable<Receipt> ForReview(){return List();}
    public static Receipt[] Waiting(string root)
    {
        var list=new List<Receipt>();
        foreach(var r in List())if(r.RequireBackup&&Under(r.Target,root)&&r.Status("copy")!=""&&r.Status("backup")=="")list.Add(r);
        return list.ToArray();
    }
    internal static void Track(IEnumerable<string> observed)
    {
        var tasks=new Dictionary<string,List<Receipt>>(CI);
        foreach(var r in List())if(r.RequireTrack&&r.Status("copy")!=""&&r.Status("track")=="")
        {
            if(!tasks.ContainsKey(r.Target))tasks.Add(r.Target,new List<Receipt>());
            tasks[r.Target].Add(r);
        }
        if(tasks.Count==0)return;
        IOException pending=null;
        foreach(string path in observed)
        {
            List<Receipt> items;
            if(tasks.TryGetValue(path,out items))
                foreach(var r in items)try{if(r.Matches())r.Mark("track");}catch(IOException ex){pending=ex;}
        }
        if(pending!=null)throw new IOException("部分素材回执写入失败，保留待核验",pending);
    }
    public static string Disk(IEnumerable<string> letters)
    {
        try
        {
            var pending=new List<string>();
            var keys=new List<string>();
            var ids=new HashSet<string>(CI);
            foreach(string l in letters)ids.Add(Volume(l.TrimEnd(':','\\')+@":\"));
            foreach(var r in List())if(ids.Contains(r.FromVol)||ids.Contains(r.ToVol))
            {
                string identity=r.PendingIdentity();
                if(identity=="")continue;
                keys.Add(identity);
                pending.Add(r.Batch+" · "+Path.GetFileName(r.Target));
            }
            if(pending.Count==0)return "";
            // The confirmation also covers rows outside the three-line preview.
            keys.Sort(StringComparer.Ordinal);
            pending.Sort(StringComparer.Ordinal);
            string token=Key(String.Join("\n",keys.ToArray())).Substring(0,16);
            return "仍有 "+pending.Count+" 项素材未核验，详见睿核「素材任务」\r\n清单 "+token+"\r\n"+
                String.Join("\r\n",pending.GetRange(0,Math.Min(3,pending.Count)).ToArray());
        }
        catch(Exception){return "暂时无法核对本盘素材任务，请稍后重试";}
    }
    public static string Timeline()
    {
        return Timeline("",false);
    }
    public static string Timeline(string query,bool pendingOnly)
    {
        string term=(query??"").Trim();
        var lines=new List<string>();
        foreach(var r in List())
        {
            if(pendingOnly&&!r.Pending)continue;
            if(term.Length>0 && r.Batch.IndexOf(term,StringComparison.OrdinalIgnoreCase)<0 &&
               r.From.IndexOf(term,StringComparison.OrdinalIgnoreCase)<0 && r.Target.IndexOf(term,StringComparison.OrdinalIgnoreCase)<0 &&
               Path.GetFileName(r.FileBase).IndexOf(term,StringComparison.OrdinalIgnoreCase)<0)continue;
            lines.Add(r.Describe());
        }
        lines.Sort(StringComparer.Ordinal);lines.Reverse();
        if(lines.Count==0 && term.Length>0)return "没有匹配的素材任务，请核对任务号或文件路径。";
        if(lines.Count==0 && pendingOnly)return "暂无待核验的素材任务。";
        return lines.Count==0?"暂无任务。睿管开始归档后，这里会按任务号记录素材路径与各步核验时间。":String.Join("\r\n\r\n",lines.ToArray());
    }
}
