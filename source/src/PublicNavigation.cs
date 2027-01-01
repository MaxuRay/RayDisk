using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Only fixed UI destinations cross the instance boundary. No command line data.
internal static class PublicNavigation
{
    internal static string Resolve(string arg)
    {
        if(arg=="") return "main";
        if(String.Equals(arg,"-whitelist",StringComparison.OrdinalIgnoreCase))return "whitelist";
        if(String.Equals(arg,"-changelog",StringComparison.OrdinalIgnoreCase))return "changelog";
        return "";
    }

    internal static string Name()
    {
        using(var identity=WindowsIdentity.GetCurrent())
        using(var sha=SHA256.Create()) {
            string key=identity.User.Value+"\0"+Path.GetFullPath(Application.ExecutablePath).ToUpperInvariant();
            return @"Local\RayDisk.Public.Nav."+BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-","");
        }
    }

    internal sealed class Router:IDisposable
    {
        readonly string[] routes={"main","whitelist","changelog"};
        readonly EventWaitHandle[] signals=new EventWaitHandle[3];
        readonly Queue<string> pending=new Queue<string>();
        Mutex gate;
        internal bool Primary;
        internal bool Forwarded;

        internal Router(string name,string arg)
        {
            string page=Resolve(arg);
            if(page=="") return;
            bool first;
            gate=new Mutex(false,name,out first);
            try {
                if(first) {
                    for(int i=0;i<routes.Length;i++)
                        signals[i]=new EventWaitHandle(false,EventResetMode.AutoReset,name+"."+routes[i]);
                    pending.Enqueue(page);
                    Primary=true;
                } else {
                    for(int i=0;i<60;i++) {
                        EventWaitHandle target;
                        if(EventWaitHandle.TryOpenExisting(name+"."+page,System.Security.AccessControl.EventWaitHandleRights.Modify,out target)) {
                            using(target) Forwarded=target.Set();
                            return;
                        }
                        Thread.Sleep(50);
                    }
                }
            } catch { Dispose(); throw; }
        }

        internal string Next(bool enabled)
        {
            if(!Primary)return "";
            for(int i=0;i<signals.Length;i++) if(signals[i].WaitOne(0) && !pending.Contains(routes[i]))
                pending.Enqueue(routes[i]);
            return enabled && pending.Count!=0 ? pending.Dequeue() : "";
        }

        internal void Run(MainForm window)
        {
            using(var timer=new System.Windows.Forms.Timer{Interval=160}) {
                timer.Tick+=delegate {
                    if(window.IsDisposed || !window.IsHandleCreated)return;
                    string next=Next(window.CanNavigate);
                    if(next!="") window.Navigate(next);
                };
                window.Shown+=delegate{timer.Start();};
                Application.Run(window);
            }
        }

        public void Dispose()
        {
            foreach(var h in signals) if(h!=null) h.Dispose();
            if(gate!=null) gate.Dispose();
        }
    }
}

partial class MainForm
{
    internal bool CanNavigate {get{return !busy && Enabled && !Disposing;}}
    internal void Navigate(string page)
    {
        if(!Visible)Show();
        if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
        BringToFront();Activate();
        if(page=="whitelist")ShowWhitelist();
        else if(page=="changelog")ShowChangelog();
    }
}
