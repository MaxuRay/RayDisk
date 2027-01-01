using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

// 设备注册表：白名单、插拔会话、累计连接时长、行为记录
static class DeviceRegistry
{
    static readonly object Sync = new object();
    public class Dev
    {
        public string Key = "", Model = "", Name = "", Serial = "";
        public long Size;
        public string First = "", Last = "";
        public int Count;
        public string Run = "";
        public bool White;
        public string LastIn = "", LastOut = "";
        public long LastSec, TotalSec;
        public long CompletedSec;   // 已完成会话的累计秒数（不含当前会话）
        public bool Open;           // 当前是否存在进行中的会话
        public bool Present;
        public bool Ack;
    }

    public class Session
    {
        public string Key = "", Model = "", In = "", Out = "";
        public long Sec;
    }

    public class Act
    {
        public string Time = "", Key = "", Model = "", Action = "", Ext = "", Path = "";
        public long Size;
    }

    static string dir, devFile, sessFile, actFile;
    static string runId;

    public static string RunId
    {
        get
        {
            if (runId == null) runId = DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + Process.GetCurrentProcess().Id;
            return runId;
        }
    }

    static void InitPaths()
    {
        if (dir != null) return;
        try
        {
            dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RayDisk.Public");
            Directory.CreateDirectory(dir);
            devFile = Path.Combine(dir, "devices.tsv");
            sessFile = Path.Combine(dir, "sessions.tsv");
            actFile = Path.Combine(dir, "activity.tsv");
        }
        catch { dir = ""; devFile = ""; sessFile = ""; actFile = ""; }
    }

    // ---------------- 设备表 ----------------
    private sealed class FailedRead : List<Dev> {}
    public static string LastError="";
    public static List<Dev> LoadDevices(bool includeLegacy=false)
    {
        InitPaths();
        List<Dev> list = new List<Dev>();
        try
        {
            if (devFile.Length == 0 || !File.Exists(devFile)) return list;
            foreach (string line in File.ReadAllLines(devFile, Encoding.UTF8))
            {
                if (line.Length == 0) continue;
                string[] f = line.Split('\t');
                if (f.Length < 12) throw new InvalidDataException();
                Dev d = new Dev();
                d.Key = f[0]; d.Model = f[1]; d.Name = f[2];
                long sz; long.TryParse(f[3], out sz); d.Size = sz;
                d.First = f[4]; d.Last = f[5];
                int c; int.TryParse(f[6], out c); d.Count = c;
                d.Run = f[7];
                if (f.Length > 8) d.Serial = f[8];
                if (f.Length > 9) d.White = f[9] == "1";
                if (f.Length > 10) long.TryParse(f[10], out d.TotalSec);
                if (f.Length > 11) long.TryParse(f[11], out d.LastSec);
                if (f.Length > 12) d.LastIn = f[12];
                if (f.Length > 13) d.LastOut = f[13];
                if (f.Length > 14) d.Present = f[14] == "1";
                if (f.Length > 15) d.Ack = f[15] == "1";
                if (f.Length > 16) d.Open = f[16] == "1";
                if (f.Length > 17) long.TryParse(f[17], out d.CompletedSec);
                list.Add(d);
            }
        }
        catch (Exception ex) {AppLog.Warn("设备列表",ex.GetType().Name);return new FailedRead();}
        if(includeLegacy)return list;
        List<Dev> clean = new List<Dev>();
        foreach (Dev d0 in list)
        {
            if (d0.Key.StartsWith("M:"))
            {
                bool dup = false;
                foreach (Dev x0 in list)
                    if (x0.Key.StartsWith("SN:") && x0.Model == d0.Model && x0.Size == d0.Size) { dup = true; break; }
                if (dup) continue;
            }
            clean.Add(d0);
        }
        return clean;
    }

    public static bool SaveDevices(List<Dev> list)
    {
        InitPaths();
        try
        {
            if(devFile.Length==0 || list is FailedRead) throw new IOException("设备列表未保存，请检查权限后重新打开。");
            StringBuilder sb = new StringBuilder();
            foreach (Dev d in list)
            {
                sb.Append(Clean(d.Key)).Append('\t')
                  .Append(Clean(d.Model)).Append('\t')
                  .Append(Clean(d.Name)).Append('\t')
                  .Append(d.Size).Append('\t')
                  .Append(Clean(d.First)).Append('\t')
                  .Append(Clean(d.Last)).Append('\t')
                  .Append(d.Count).Append('\t')
                  .Append(Clean(d.Run)).Append('\t')
                  .Append(Clean(d.Serial)).Append('\t')
                  .Append(d.White ? "1" : "0").Append('\t')
                  .Append(d.TotalSec).Append('\t')
                  .Append(d.LastSec).Append('\t')
                  .Append(Clean(d.LastIn)).Append('\t')
                  .Append(Clean(d.LastOut)).Append('\t')
                  .Append(d.Present ? "1" : "0").Append('\t')
                  .Append(d.Ack ? "1" : "0").Append('\t')
                  .Append(d.Open ? "1" : "0").Append('\t')
                  .Append(d.CompletedSec).Append('\n');
            }
            FamilyWrite.Text(devFile,sb.ToString(),Encoding.UTF8);
            LastError="";return true;
        }
        catch(Exception ex){LastError=ex.Message; AppLog.Warn("设备列表",LastError);return false;}
    }

    public static Dev Find(List<Dev> list, string key)
    {
        foreach (Dev d in list) if (d.Key == key) return d;
        return null;
    }

    // ---------------- 会话表 ----------------
    public static void AppendSession(string key, string model, DateTime start, DateTime end, long sec)
    {
        InitPaths();
        if (sessFile.Length == 0) return;
        try
        {
            lock (typeof(DeviceRegistry))
            {
                File.AppendAllText(sessFile,
                    Clean(key) + "\t" + Clean(model) + "\t" +
                    start.ToString("yyyy-MM-dd HH:mm:ss") + "\t" +
                    end.ToString("yyyy-MM-dd HH:mm:ss") + "\t" + sec + "\n", Encoding.UTF8);
                try
                {
                    int n2;
                    SessCounts.TryGetValue(key, out n2);
                    SessCounts[key] = n2 + 1;
                }
                catch { }
                PruneSessions();
            }
        }
        catch { }
    }

    public static List<Session> LoadSessions()
    {
        InitPaths();
        List<Session> list = new List<Session>();
        try
        {
            if (sessFile.Length == 0 || !File.Exists(sessFile)) return list;
            foreach (string line in File.ReadAllLines(sessFile, Encoding.UTF8))
            {
                if (line.Length == 0) continue;
                string[] f = line.Split('\t');
                if (f.Length < 5) continue;
                Session s = new Session();
                s.Key = f[0]; s.Model = f[1]; s.In = f[2]; s.Out = f[3];
                long v; long.TryParse(f[4], out v); s.Sec = v;
                list.Add(s);
            }
        }
        catch { }
        return list;
    }

    // 单次记录保留策略：最近 60 天，最多 5000 条
    static void PruneSessions()
    {
        try
        {
            if (!File.Exists(sessFile)) return;
            string[] lines = File.ReadAllLines(sessFile, Encoding.UTF8);
            if (lines.Length <= 400) return;
            DateTime cut = DateTime.Now.AddDays(-60);
            List<string> keep = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue;
                string[] f = lines[i].Split('\t');
                if (f.Length < 3) continue;
                DateTime t;
                if (!DateTime.TryParse(f[2], out t)) continue;
                if (t >= cut) keep.Add(lines[i]);
            }
            if (keep.Count > 5000) keep.RemoveRange(0, keep.Count - 5000);
            File.WriteAllLines(sessFile, keep.ToArray(), Encoding.UTF8);
        }
        catch { }
    }

    // 某设备的已完成会话数（sessions.tsv 里该 key 的行数）
    static Dictionary<string, int> sessCount;
    static Dictionary<string, int> SessCounts
    {
        get
        {
            if (sessCount != null) return sessCount;
            sessCount = new Dictionary<string, int>();
            try
            {
                if (sessFile.Length > 0 && File.Exists(sessFile))
                {
                    lock (Sync)
                    {
                        foreach (string line in File.ReadAllLines(sessFile, Encoding.UTF8))
                        {
                            if (line.Length == 0) continue;
                            string[] f = line.Split('\t');
                            if (f.Length < 1) continue;
                            int n;
                            sessCount.TryGetValue(f[0], out n);
                            sessCount[f[0]] = n + 1;
                        }
                    }
                }
            }
            catch { }
            return sessCount;
        }
    }

    public static int SessionCount(string key)
    {
        int n;
        SessCounts.TryGetValue(key, out n);
        return n;
    }

    // ---------------- 行为记录 ----------------
    public static void AppendActivity(string key, string model, string action, string path, long size)
    {
        InitPaths();
        if (actFile.Length == 0) return;
        try
        {
            lock (typeof(DeviceRegistry))
            {
                string ext = Path.GetExtension(path);
                File.AppendAllText(actFile,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\t" +
                    Clean(key) + "\t" + Clean(model) + "\t" + Clean(action) + "\t" +
                    Clean(ext) + "\t" + size + "\t" + Clean(path) + "\n", Encoding.UTF8);
                PruneActivity();
            }
        }
        catch { }
    }

    public static List<Act> LoadActivity()
    {
        InitPaths();
        List<Act> list = new List<Act>();
        try
        {
            if (actFile.Length == 0 || !File.Exists(actFile)) return list;
            foreach (string line in File.ReadAllLines(actFile, Encoding.UTF8))
            {
                if (line.Length == 0) continue;
                string[] f = line.Split('\t');
                if (f.Length < 7) continue;
                Act a = new Act();
                a.Time = f[0]; a.Key = f[1]; a.Model = f[2]; a.Action = f[3]; a.Ext = f[4];
                long v; long.TryParse(f[5], out v); a.Size = v;
                a.Path = f[6];
                list.Add(a);
            }
        }
        catch { }
        return list;
    }

    // 行为记录保留策略：最近 30 天
    static DateTime lastActPrune = DateTime.MinValue;
    static void PruneActivity()
    {
        try
        {
            if ((DateTime.Now - lastActPrune).TotalHours < 1) return;
            lastActPrune = DateTime.Now;
            if (!File.Exists(actFile)) return;
            string[] lines = File.ReadAllLines(actFile, Encoding.UTF8);
            if (lines.Length < 500) return;
            DateTime cut = DateTime.Now.AddDays(-30);
            List<string> keep = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue;
                DateTime t;
                string[] f = lines[i].Split('\t');
                if (f.Length < 1 || !DateTime.TryParse(f[0], out t)) continue;
                if (t >= cut) keep.Add(lines[i]);
            }
            if (keep.Count > 20000) keep.RemoveRange(0, keep.Count - 20000);
            File.WriteAllLines(actFile, keep.ToArray(), Encoding.UTF8);
        }
        catch { }
    }

    static string Clean(string s)
    {
        if (s == null) return "";
        return s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
    }

    // 名称：卷标优先
    public static string LabelOf(DiskItem d)
    {
        try
        {
            foreach (string l in d.Letters)
            {
                DriveInfo di = new DriveInfo(l);
                string v = di.VolumeLabel;
                if (!string.IsNullOrEmpty(v)) return v;
            }
        }
        catch { }
        return "";
    }
}

// 插入/拔出监控：会话时长、累计时长、新设备检测
static class DeviceMonitor
{
    static readonly HashSet<string> openNow = new HashSet<string>();   // 本进程内认定的在线设备

    static DateTime ParseTime(string s)
    {
        DateTime d;
        if (DateTime.TryParse(s, out d)) return d;
        return DateTime.Now;
    }

    public static void Tick(List<DiskItem> disks)
    {
        lock (typeof(DeviceMonitor))
        {
            List<DeviceRegistry.Dev> recs = DeviceRegistry.LoadDevices();
            DiskItem.MarkConflicts(disks);
            DiskItem.CheckHistory(disks,recs);
            var inventory=disks as Inventory;
            if (inventory!=null && !inventory.CompleteSources) return;
            bool canClose=!disks.Exists(x=>!x.CanRemember) && (inventory==null || inventory.CanPersist);
            string nowText = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            HashSet<string> present = new HashSet<string>();

            foreach (DiskItem d in disks)
            {
                if(!d.CanRemember){d.White=false;continue;}
                string key = d.HistoryKey;
                present.Add(key);
                DeviceRegistry.Dev r = DeviceRegistry.Find(recs, key);
                bool wasPresent = false;
                if (r == null)
                {
                    r = new DeviceRegistry.Dev();
                    r.Key = key;
                    r.First = nowText;
                    recs.Add(r);
                }
                else wasPresent = r.Present;

                r.Model = d.Model;
                r.Size = d.Size;
                r.Serial = d.Serial;
                string label = DeviceRegistry.LabelOf(d);
                if (label.Length > 0) r.Name = label;

                if (!r.Open)
                {
                    // 新会话：从这一刻开始计时
                    r.Open = true;
                    r.LastIn = nowText;
                    r.LastSec = 0;
                    if (!wasPresent || !openNow.Contains(key)) r.Count = r.Count + 1;
                    if (!wasPresent) r.Ack = false;
                }
                else
                {
                    // 会话延续（含程序重启后仍在线的设备）：实时刷新本次时长
                    DateTime st = ParseTime(r.LastIn);
                    double sec = (DateTime.Now - st).TotalSeconds;
                    r.LastSec = sec > 0 ? (long)sec : 0;
                }

                r.Present = true;
                r.TotalSec = r.CompletedSec + r.LastSec;
                openNow.Add(key);

                // 次数自愈：以会话记录为准（1 + 已完成会话数），避免历史脏数据
                int done = DeviceRegistry.SessionCount(key);
                int expect = done + (r.Open ? 1 : 0);
                if (expect < 1) expect = 1;
                if (r.Count != expect) r.Count = expect;
            }

            // 本次不在线的设备：结束会话
            List<string> gone = new List<string>();
            if(canClose) foreach (string k in openNow) if (!present.Contains(k)) gone.Add(k);
            foreach (string k in gone)
            {
                openNow.Remove(k);
                DeviceRegistry.Dev r = DeviceRegistry.Find(recs, k);
                if (r == null) continue;
                if (!r.Open) { r.Present = false; continue; }
                DateTime st = ParseTime(r.LastIn);
                DateTime en = DateTime.Now;
                long sec = (long)Math.Max(0, (en - st).TotalSeconds);
                r.Open = false;
                r.Present = false;
                r.LastOut = en.ToString("yyyy-MM-dd HH:mm:ss");
                r.LastSec = sec;
                r.CompletedSec += sec;
                r.TotalSec = r.CompletedSec;
                DeviceRegistry.AppendSession(k, r.Model, st, en, sec);
            }

            DeviceRegistry.SaveDevices(recs);
            if(canClose) MaLinkXDiskLease.NotifyChange(disks);
        }
    }

    // 退出前落盘：刷新时长但不当作「拔出」
    public static void Flush()
    {
        lock (typeof(DeviceMonitor))
        {
            List<DeviceRegistry.Dev> recs = DeviceRegistry.LoadDevices();
            bool changed = false;
            foreach (DeviceRegistry.Dev r in recs)
            {
                if (!r.Open) continue;
                DateTime st = ParseTime(r.LastIn);
                double sec = (DateTime.Now - st).TotalSeconds;
                r.LastSec = sec > 0 ? (long)sec : 0;
                r.TotalSec = r.CompletedSec + r.LastSec;
                changed = true;
            }
            if (changed) DeviceRegistry.SaveDevices(recs);
        }
    }

    public static void CloseAll()
    {
        Flush();
    }
}

// 非白名单设备的行为记录：监视其卷上的写入/改动（只读盘无法产生事件）
static class ActivityLogger
{
    static Dictionary<string, List<FileSystemWatcher>> watchers = new Dictionary<string, List<FileSystemWatcher>>();
    static Dictionary<string, int> budget = new Dictionary<string, int>();
    static DateTime budgetTime = DateTime.Now;
    static object sync = new object();
    static readonly object budgetSync = new object();
    const int MaxPerMinute = 120;

    static bool SameVolumes(string key, List<string> letters)
    {
        List<FileSystemWatcher> list;
        if (!watchers.TryGetValue(key, out list) || list.Count != letters.Count) return false;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string letter in letters) paths.Add(letter + @":\");
        foreach (var w in list)
            if (!w.EnableRaisingEvents || !paths.Remove(w.Path)) return false;
        return paths.Count == 0;
    }

    public static void StopMissing(HashSet<string> active)
    {
        lock (sync)
            foreach (string key in new List<string>(watchers.Keys))
                if (!active.Contains(key)) StopNoLock(key);
    }

    static void OnWatcherError(string key, FileSystemWatcher w, Exception ex)
    {
        lock (sync)
        {
            List<FileSystemWatcher> list;
            if (!watchers.TryGetValue(key, out list) || !list.Contains(w)) return;
            if (!(ex is InternalBufferOverflowException))
            {
                list.Remove(w);
                if (list.Count == 0) watchers.Remove(key);
                w.Dispose();
            }
        }
        AppLog.Warn("ActivityLogger", "卷监视异常，本段记录可能不完整 " + ex.Message);
    }

    public static void Start(string key, string model, List<string> letters)
    {
        lock (sync)
        {
            if (SameVolumes(key, letters)) return;
            if (!StopNoLock(key)) return;
            List<FileSystemWatcher> list = new List<FileSystemWatcher>();
            foreach (string letter in letters)
            {
                FileSystemWatcher w = null;
                try
                {
                    w = new FileSystemWatcher(letter + ":\\");
                    w.IncludeSubdirectories = true;
                    w.InternalBufferSize = 64 * 1024;
                    w.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                                     NotifyFilters.LastWrite | NotifyFilters.Size;
                    w.Created += delegate (object s, FileSystemEventArgs e) { Log(key, model, "新建", e.FullPath); };
                    w.Changed += delegate (object s, FileSystemEventArgs e) { Log(key, model, "修改", e.FullPath); };
                    w.Deleted += delegate (object s, FileSystemEventArgs e) { Log(key, model, "删除", e.FullPath); };
                    w.Renamed += delegate (object s, RenamedEventArgs e) { Log(key, model, "改名", e.FullPath); };
                    w.Error += delegate(object sender, ErrorEventArgs e) { ThreadPool.QueueUserWorkItem(delegate { OnWatcherError(key, (FileSystemWatcher)sender, e.GetException()); }); };
                    w.EnableRaisingEvents = true;
                    list.Add(w);
                }
                catch (Exception ex) { if (w != null) w.Dispose(); AppLog.Warn("ActivityLogger", "监视启动失败 " + letter + " " + ex.Message); }
            }
            if (list.Count > 0) watchers[key] = list;
        }
    }

    public static bool IsWatching(string key)
    {
        lock (sync) return watchers.ContainsKey(key);
    }

    public static void Stop(string key)
    {
        lock (sync) StopNoLock(key);
    }

    // 弹出前调用：停掉监视并等待句柄释放，返回原本是否在监视
    public static bool SuspendForEject(string key)
    {
        bool was = false;
        lock (sync)
        {
            was = watchers.ContainsKey(key);
            if (was && !StopNoLock(key)) throw new IOException("未能释放卷监视句柄。");
        }
        if (was) Thread.Sleep(250);   // 给系统一点时间真正释放目录句柄
        return was;
    }

    static bool StopNoLock(string key)
    {
        List<FileSystemWatcher> list;
        if (!watchers.TryGetValue(key, out list)) return true;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            FileSystemWatcher w = list[i];
            try
            {
                try { w.EnableRaisingEvents = false; }
                finally { w.Dispose(); }
                list.RemoveAt(i);
            }
            catch (Exception) { } // 保留未确认释放的句柄，禁止弹出并允许下次重试。
        }
        if (list.Count != 0) return false;
        watchers.Remove(key);
        return true;
    }

    public static void StopAll()
    {
        lock (sync)
        {
            foreach (string k in new List<string>(watchers.Keys)) StopNoLock(k);
        }
    }

    static void Log(string key, string model, string action, string path)
    {
        try
        {
            if (path == null) return;
            string lower = path.ToLowerInvariant();
            if (lower.IndexOf("system volume information") >= 0) return;
            if (lower.IndexOf("$recycle.bin") >= 0) return;
            lock (budgetSync)
            {
                DateTime now = DateTime.Now;
                if ((now - budgetTime).TotalSeconds > 60) { budget.Clear(); budgetTime = now; }
                int n;
                budget.TryGetValue(key, out n);
                if (n >= MaxPerMinute) return;
                budget[key] = n + 1;
            }
            long size = 0;
            try { FileInfo fi = new FileInfo(path); if (fi.Exists) size = fi.Length; } catch { }
            DeviceRegistry.AppendActivity(key, model, action, path, size);
        }
        catch { }
    }
}
