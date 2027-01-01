using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Only a registered main form in this installation receives activation.
// No command, path or pointer is accepted from the sender.
internal sealed class FamilyWake : NativeWindow
{
    private delegate bool Visitor(IntPtr hwnd, IntPtr unused);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visitor fn, IntPtr data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder b,int n);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder b,int n);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool SetProp(IntPtr h,string key,IntPtr value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetProp(IntPtr h,string key);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int RegisterWindowMessage(string key);
    [DllImport("user32.dll")] static extern bool ChangeWindowMessageFilterEx(IntPtr h,int msg,int action,IntPtr filter);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,int m,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h,int how);
    [DllImport("user32.dll")] static extern IntPtr GetLastActivePopup(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access,bool inherit,int pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process,int flags,StringBuilder name,ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    static readonly string exe=Path.GetFullPath(Application.ExecutablePath);
    static readonly string id="OneRay.Public.Activate.v1."+Path.GetFileNameWithoutExtension(exe);
    static readonly int message=RegisterWindowMessage(id);
    static Mutex gate;
    readonly Form form;
    readonly Action restore;

    static bool SameImage(int pid)
    {
        IntPtr p=OpenProcess(0x1000,false,pid);
        if(p==IntPtr.Zero) return false;
        try {
            int n=32768;
            var path=new StringBuilder(n);
            if(QueryFullProcessImageName(p,0,path,ref n) &&
                string.Equals(exe,path.ToString(),StringComparison.OrdinalIgnoreCase)) return true;
            // ReplaceFile moves a running image into the rollback directory.
            // The process loader retains its launch path. Never match by basename alone.
            try {
                using(var app=Process.GetProcessById(pid))
                    return string.Equals(exe,app.MainModule.FileName,StringComparison.OrdinalIgnoreCase);
            } catch(System.ComponentModel.Win32Exception) { return false; }
              catch(InvalidOperationException) { return false; }
              catch(ArgumentException) { return false; }
        } finally { CloseHandle(p); }
    }

    // Retain support for an earlier build still running during a rolling update.
    internal static bool Forward(string legacyCaption)
    {
        bool sent=false;
        EnumWindows(delegate(IntPtr h,IntPtr unused) {
            bool known=message!=0 && GetProp(h,id)==new IntPtr(1);
            if(!known) {
                if(legacyCaption==null) return true;
                var b=new StringBuilder(256);
                if(GetWindowText(h,b,b.Capacity)==0 || !b.ToString().StartsWith(legacyCaption,StringComparison.Ordinal)) return true;
                if(GetClassName(h,b,b.Capacity)==0 || !b.ToString().StartsWith("WindowsForms10.Window.",StringComparison.Ordinal)) return true;
            }
            int pid;
            if(GetWindowThreadProcessId(h,out pid)==0 || !SameImage(pid)) return true;
            AllowSetForegroundWindow(pid);
            if(known) sent=PostMessage(h,message,IntPtr.Zero,IntPtr.Zero);
            else if(legacyCaption.StartsWith("RayOrder ") || legacyCaption.StartsWith("RayGuard "))
                sent=PostMessage(h,0x8001,IntPtr.Zero,IntPtr.Zero);
            else {
                if(IsIconic(h)) ShowWindowAsync(h,9);
                else if(!IsWindowVisible(h)) ShowWindowAsync(h,5);
                SetForegroundWindow(IsWindowEnabled(h)?h:GetLastActivePopup(h));
                sent=true;
            }
            return !sent;
        },IntPtr.Zero);
        return sent;
    }

    internal static void Retry(string caption)
    {
        for(int i=0;i<100;i++) {
            if(Forward(caption)) return;
            Thread.Sleep(60);
        }
    }

    // Keep explicit maintenance, tab and test commands independent.
    internal static bool Start(string caption)
    {
        if(Forward(caption)) return false;
        bool first;
        gate=new Mutex(false,@"Local\"+id+"."+exe.ToUpperInvariant().GetHashCode().ToString("X8"),out first);
        if(!first) { Retry(caption); return false; }
        return true;
    }

    internal static void Run(Form main,Action show)
    {
        var receiver=new FamilyWake(main,show);
        Application.Run(main);
        GC.KeepAlive(receiver);
        GC.KeepAlive(gate);
    }

    FamilyWake(Form target,Action show) {
        form=target; restore=show;
        form.HandleCreated+=delegate { Bind(); };
        if(form.IsHandleCreated) Bind();
    }
    void Bind() {
        if(Handle!=IntPtr.Zero) ReleaseHandle();
        AssignHandle(form.Handle);
        if(message==0) return;
        if(id.EndsWith(".RayDisk",StringComparison.OrdinalIgnoreCase))
            ChangeWindowMessageFilterEx(Handle,message,1,IntPtr.Zero);
        SetProp(Handle,id,new IntPtr(1));
    }
    protected override void WndProc(ref Message m)
    {
        if(message!=0 && m.Msg==message) {
            if(!form.IsDisposed && !form.Disposing) form.BeginInvoke((MethodInvoker)BringForward);
            return;
        }
        base.WndProc(ref m);
    }
    void BringForward()
    {
        if(form.IsDisposed || form.Disposing) return;
        if(!IsWindowEnabled(form.Handle)) {
            IntPtr popup=GetLastActivePopup(form.Handle);
            if(popup!=form.Handle && IsWindowVisible(popup)) {
                if(IsIconic(popup)) ShowWindowAsync(popup,9);
                SetForegroundWindow(popup);
            }
            return;
        }
        if(restore!=null) restore();
        else if(!form.Visible) form.Show();
        if(form.WindowState==FormWindowState.Minimized) ShowWindowAsync(form.Handle,9);
        form.Activate();
        SetForegroundWindow(form.Handle);
    }
}
