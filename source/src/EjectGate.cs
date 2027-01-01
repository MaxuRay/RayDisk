using System;
using System.Security.AccessControl;
using System.Threading;

// 只约束快捷方式流程。普通入口持启动门跨过 UAC，管理员进程独立持流程门，
// 即使启动器中途退出，工作进程也不会失去保护。两道门均随会话隔离。
static class EjectGate
{
    const string Launch = @"Local\MaDisX.Public.Eject.Launch";
    const string Flow = @"Local\MaDisX.Public.Eject.Flow";

    internal static void Run(bool admin, bool relaunched, Action action)
    {
        if (relaunched)
        {
            // 只有已验证权限的子进程才会到这里。不能跳过工作进程锁。
            RunOnce(Flow, action);
            return;
        }

        RunOnce(Launch, delegate
        {
            if (admin) RunOnce(Flow, action);
            else if (!FlowExists()) action();
        });
    }

    // 仅探测，普通权限不得创建或持有管理员工作进程的互斥量。
    static bool FlowExists()
    {
        try
        {
            using (Mutex.OpenExisting(Flow, MutexRights.Synchronize)) return true;
        }
        catch (WaitHandleCannotBeOpenedException) { return false; }
        catch (UnauthorizedAccessException) { return true; }
    }

    static void RunOnce(string name, Action action)
    {
        // 先创建事件，避免并发启动时第一次重复信号丢失。同一轮只写一次日志。
        EventWaitHandle repeated;
        try { repeated = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Repeated"); }
        catch (UnauthorizedAccessException) { return; }
        using (repeated)
        {
            Mutex gate;
            try { gate = new Mutex(false, name); }
            catch (UnauthorizedAccessException) { return; }
            using (gate)
            {
                try
                {
                    if (!gate.WaitOne(0))
                    {
                        repeated.Set();
                        return;
                    }
                }
                catch (AbandonedMutexException) { } // 上一持有者异常退出，本线程已取得所有权
                try { action(); }
                finally
                {
                    gate.ReleaseMutex();
                    if (repeated.WaitOne(0))
                    {
                        if (name == Launch && AppLog.StartSource == "manual")
                        {
                            AppInfo.Load(AppDomain.CurrentDomain.BaseDirectory);
                            Settings.Load();
                            AppLog.MinLevel = Settings.LogLevel;
                        }
                        AppLog.Action("弹出", "eject_duplicate", "ignored", "", 0, "busy", "src=" + Program.StartSource);
                    }
                }
            }
        }
    }
}
