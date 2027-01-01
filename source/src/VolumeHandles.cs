using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

// 查询「谁占着这块盘」：用重启管理器（Restart Manager）列出持有该卷资源的进程
static class VolumeHandles
{
    const int CCH_RM_SESSION_KEY = 32;
    const int CCH_RM_MAX_APP_NAME = 255;
    const int CCH_RM_MAX_SVC_NAME = 63;
    const int ERROR_MORE_DATA = 234;
    const int ERROR_SUCCESS = 0;

    [StructLayout(LayoutKind.Sequential)]
    struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCH_RM_MAX_APP_NAME + 1)]
        public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCH_RM_MAX_SVC_NAME + 1)]
        public string strServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, StringBuilder strSessionKey);

    [DllImport("rstrtmgr.dll")]
    static extern int RmEndSession(uint pSessionHandle);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFilenames,
        uint nApplications, RM_UNIQUE_PROCESS[] rgApplications, uint nServices, string[] rgsServiceNames);

    [DllImport("rstrtmgr.dll")]
    static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo,
        [In, Out] RM_PROCESS_INFO[] rgAffectedApps, ref uint lpdwRebootReasons);

    // 返回占用该盘符的进程名（去重）；查不到返回空表
    public static List<string> WhoHolds(string letter)
    {
        List<string> names = new List<string>();
        if (string.IsNullOrEmpty(letter)) return names;
        string[] resources = new string[] { letter + ":\\" };

        uint handle;
        StringBuilder key = new StringBuilder(CCH_RM_SESSION_KEY + 1);
        int rc = RmStartSession(out handle, 0, key);
        if (rc != ERROR_SUCCESS) return names;
        try
        {
            rc = RmRegisterResources(handle, (uint)resources.Length, resources, 0, null, 0, null);
            if (rc != ERROR_SUCCESS) return names;

            uint needed = 0, count = 0, reasons = 0;
            rc = RmGetList(handle, out needed, ref count, null, ref reasons);
            if (rc == ERROR_SUCCESS) return names;               // 没有进程占用
            if (rc != ERROR_MORE_DATA || needed == 0) return names;

            RM_PROCESS_INFO[] infos = new RM_PROCESS_INFO[needed];
            count = needed;
            rc = RmGetList(handle, out needed, ref count, infos, ref reasons);
            if (rc != ERROR_SUCCESS) return names;

            for (int i = 0; i < count && i < infos.Length; i++)
            {
                string app = (infos[i].strAppName ?? "").Trim();
                if (app.StartsWith("\\")) app = app.Substring(1);
                if (app.Length == 0) app = "PID " + infos[i].Process.dwProcessId;
                else app = app + " (PID " + infos[i].Process.dwProcessId + ")";
                if (!names.Contains(app)) names.Add(app);
            }
        }
        catch { }
        finally { try { RmEndSession(handle); } catch { } }
        return names;
    }

    // 汇总多盘符的占用者，形如 "Chrome.exe (PID 1234)、Explorer.EXE (PID 5678)"
    public static string Describe(List<string> letters)
    {
        List<string> all = new List<string>();
        if (letters != null)
        {
            foreach (string l in letters)
                foreach (string n in WhoHolds(l))
                    if (!all.Contains(n)) all.Add(n);
        }
        if (all.Count == 0) return "";
        return string.Join("、", all.ToArray());
    }
}