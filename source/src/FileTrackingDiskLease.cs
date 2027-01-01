using System;
using System.Text;
using System.Threading;
using System.Collections.Generic;

// Uninstalled or closed MaSynX does not block standalone disk management.
internal sealed class MaLinkXDiskLease:IDisposable {
    const string Bus=@"Local\MaLinkX.Public.1.";
    EventWaitHandle hold,parked;
    static string previous;
    static readonly object monitorLock=new object();
    internal bool Allowed;
    internal static void NotifyChange(List<DiskItem> disks){
        try{
            var keys=new List<string>();
            foreach(var disk in disks)keys.Add(disk.ObservationKey+"/"+disk.LettersText);
            keys.Sort(StringComparer.Ordinal);
            string now=String.Join("|",keys);
            lock(monitorLock){if(previous==now)return;previous=now;}
            Signal();
        }catch{}
    }
    static void Signal(){
        try{using(var e=EventWaitHandle.OpenExisting(Bus+"Device"))e.Set();}catch{}
    }
    bool requested;
    // 未启动睿序时仍支持独立弹出。只有一端信号可用或追踪正启动时不能视作已释放。
    internal static bool Absent(bool holdExists,bool parkedExists,bool hostExists)
    {
        return !holdExists && !parkedExists && !hostExists;
    }
    static bool TrackingAbsent()
    {
        EventWaitHandle signal;
        if (EventWaitHandle.TryOpenExisting(Bus+"Hold",out signal) ||
            EventWaitHandle.TryOpenExisting(Bus+"Parked",out signal))
        {
            signal.Dispose();
            return Absent(true,false,false);
        }
        Mutex host;
        if (!Mutex.TryOpenExisting(@"Local\PhotoPathGuard.Public_v2",out host)) return Absent(false,false,false);
        host.Dispose();
        return false;
    }

    internal MaLinkXDiskLease(StringBuilder log)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(Bus+"Hold",out hold))
            {
                Allowed=TrackingAbsent();
                return;
            }
            if (!EventWaitHandle.TryOpenExisting(Bus+"Parked",out parked) ||
                hold.WaitOne(0) || parked.WaitOne(0)) return;
            requested=hold.Set();
            Allowed=requested && parked.WaitOne(6000);
            log.AppendLine(Allowed?"睿序文件追踪已暂停扫描，允许继续弹出。":"等待睿序释放文件超时，本次未弹出。");
        }
        catch(Exception ex){Allowed=false;log.AppendLine("睿序文件追踪暂停失败："+ex.GetType().Name);}
    }

    internal bool StillReleased()
    {
        try { return Allowed && (hold == null ? TrackingAbsent() : hold.WaitOne(0) && parked.WaitOne(0)); }
        catch (Exception) { return false; }
    }

    public void Dispose()
    {
        if (hold != null)
        {
            try { if (requested) { hold.Reset(); Signal(); } }
            finally { hold.Dispose(); }
        }
        if (parked != null) parked.Dispose();
    }
}
