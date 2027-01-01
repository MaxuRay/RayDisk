using System;
using System.IO;
using System.Text;

// MaDisX 运行日志（v3）：结构化字段 + 失败路径埋点 + 轮转保留 + JSONL 副本
// 文本行（保持旧前缀，MaCorX 可继续解析；P0-4 起补 app= / ver= 最小公共字段）：
//   2026-12-03 16:41:27 [INFO] [体检] ts=ISO8601 app=MaDisX ver=… action=health result=success
//   device=ab12cd34 model=… dur=1234ms code=0 session=… msg=…（msg 已做共享脱敏）
// JSONL 行（MaCorX 优先读取，schema=madisx.log/1）：
//   {"schema":"madisx.log/1","ts":"…","level":"INFO","module":"体检","action":"health","result":"success",
//    "device":"ab12cd34","model":"…","dur_ms":1234,"code":"0","session":"…","app":"RayDisk.Public","ver":"…","msg":"…"}
static class AppLog
{
    private static readonly object Sync = new object();

    public const string LevelDebug = "DEBUG";
    public const string LevelInfo = "INFO";
    public const string LevelWarn = "WARN";
    public const string LevelError = "ERROR";

    // 与 MaCorX 约定的 schema 版本（改字段需同步升版本）
    public const string Schema = "madisx.log/1";

    // 轮转与保留策略（启动时回显）
    public const long MaxFileBytes = 5L * 1024 * 1024;   // 单文件 5 MB
    public const int KeepDays = 14;                      // 保留 14 天

    public static string MinLevel = LevelInfo;
    public static string SessionId = "";
    public static string StartSource = "manual";
    public static bool FirstRun = false;

    public static string LogDir
    {
        get
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RayDisk.Public", "logs");
        }
    }

    // ---------- 结构化写入 ----------

    public static void Write(string level, string module, string message)
    {
        Action(level, module, "na", "success", "", "", 0, "", message);
    }

    public static void Action(string module, string action, string result, string deviceKey, long durMs,
        string code, string message)
    {
        Action(LevelInfo, module, action, result, deviceKey, "", durMs, code, message);
    }

    // 常用重载：不带级别（默认 INFO）、带型号
    public static void Action(string module, string action, string result, string deviceKey, string model,
        long durMs, string code, string message)
    {
        Action(LevelInfo, module, action, result, deviceKey, model, durMs, code, message);
    }

    public static void Action(string level, string module, string action, string result, string deviceKey,
        string model, long durMs, string code, string message)
    {
        if (!LevelOn(level)) return;
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(LogDir);
                RollIfNeeded();
                File.AppendAllText(TextPath(), FormatText(level, module, action, result, deviceKey, model, durMs, code, message)
                    + Environment.NewLine, Encoding.UTF8);
                File.AppendAllText(JsonPath(), FormatJson(level, module, action, result, deviceKey, model, durMs, code, message)
                    + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch { }
    }

    static string FormatText(string level, string module, string action, string result, string deviceKey,
        string model, long durMs, string code, string message)
    {
        DateTime now = DateTime.Now;
        StringBuilder sb = new StringBuilder();
        sb.Append(now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.Append(" [").Append(level).Append("] [").Append(Clean(module)).Append("] ");
        sb.Append("ts=").Append(now.ToString("yyyy-MM-ddTHH:mm:sszzz"));
        // 最小公共字段：app / ver（与 FamilyLogFormat 对齐，方便家族日志统一解析）
        sb.Append(" app=MaDisX");
        sb.Append(" ver=").Append(Clean(AppInfoVersion()));
        sb.Append(" action=").Append(Clean(action));
        sb.Append(" result=").Append(Clean(result));
        if (!string.IsNullOrEmpty(deviceKey)) sb.Append(" device=").Append(Hash(deviceKey));
        if (!string.IsNullOrEmpty(model)) sb.Append(" model=").Append(Clean(model));
        sb.Append(" dur=").Append(durMs).Append("ms");
        if (!string.IsNullOrEmpty(code)) sb.Append(" code=").Append(Clean(code));
        if (!string.IsNullOrEmpty(SessionId)) sb.Append(" session=").Append(SessionId);
        sb.Append(" msg=").Append(Clean(message));
        return sb.ToString();
    }

    static string FormatJson(string level, string module, string action, string result, string deviceKey,
        string model, long durMs, string code, string message)
    {
        StringBuilder js = new StringBuilder();
        js.Append("{\"schema\":\"").Append(Schema).Append("\"");
        js.Append(",\"ts\":\"").Append(J(DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz"))).Append("\"");
        js.Append(",\"level\":\"").Append(J(level)).Append("\"");
        js.Append(",\"module\":\"").Append(J(module)).Append("\"");
        js.Append(",\"action\":\"").Append(J(action)).Append("\"");
        js.Append(",\"result\":\"").Append(J(result)).Append("\"");
        js.Append(",\"device\":\"").Append(J(string.IsNullOrEmpty(deviceKey) ? "" : Hash(deviceKey))).Append("\"");
        js.Append(",\"model\":\"").Append(J(Clean(model))).Append("\"");
        js.Append(",\"dur_ms\":").Append(durMs);
        js.Append(",\"code\":\"").Append(J(code)).Append("\"");
        js.Append(",\"session\":\"").Append(J(SessionId)).Append("\"");
        js.Append(",\"app\":\"MaDisX\",\"ver\":\"").Append(J(AppInfoVersion())).Append("\"");
        js.Append(",\"msg\":\"").Append(J(Clean(message))).Append("\"}");
        return js.ToString();
    }

    // 启动摘要：整个进程只写一条
    public static void Startup(string source, long startupMs, int modules)
    {
        MinLevel = LevelInfo;
        SessionId = DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + System.Diagnostics.Process.GetCurrentProcess().Id;
        StartSource = source == null ? "manual" : source;
        Action(LevelInfo, "启动", "start", "success", "", "",
            startupMs, "0",
            "src=" + StartSource + " first_run=" + (FirstRun ? "true" : "false") +
            " ver=" + AppInfoVersion() + " modules=" + modules +
            " level=" + MinLevel + " dir=" + LogDir +
            " rotate=" + (MaxFileBytes / 1024 / 1024) + "MB/" + KeepDays + "d schema=" + Schema);
        PruneOldFiles();
    }

    static string AppInfoVersion()
    {
        try { return AppInfo.Version; } catch { return "?"; }
    }

    public static void Info(string module, string message)
    {
        Action(LevelInfo, module, "na", "success", "", "", 0, "", message);
    }

    public static void Warn(string module, string message)
    {
        Action(LevelWarn, module, "na", "warn", "", "", 0, "", message);
    }

    public static void WarnAction(string module, string action, string deviceKey, string model, long durMs,
        string code, string message)
    {
        Action(LevelWarn, module, action, "warn", deviceKey, model, durMs, code, message);
    }

    public static void Error(string module, Exception ex)
    {
        string code = "";
        try
        {
            if (ex != null && ex.HResult != 0) code = "H" + ex.HResult.ToString("X8");
        }
        catch { }
        Action(LevelError, module, "exception", "fail", "", "",
            0, code, ex == null ? "未知错误" : ex.GetType().Name + ": " + ex.Message);
    }

    public static void ErrorAction(string module, string action, string deviceKey, string model, long durMs,
        string code, string message)
    {
        Action(LevelError, module, action, "fail", deviceKey, model, durMs, code, message);
    }

    // ---------- 路径与工具 ----------

    public static string TextPath()
    {
        return Path.Combine(LogDir, "MaDisX-" + DateTime.Now.ToString("yyyyMMdd") + ".log");
    }

    public static string JsonPath()
    {
        return Path.Combine(LogDir, "MaDisX-" + DateTime.Now.ToString("yyyyMMdd") + ".jsonl");
    }

    static bool LevelOn(string level)
    {
        return Rank(level) >= Rank(MinLevel);
    }

    static int Rank(string level)
    {
        if (level == LevelError) return 3;
        if (level == LevelWarn) return 2;
        if (level == LevelDebug) return 0;
        return 1;
    }

    // 设备标识脱敏：序列号等做 8 位哈希
    public static string Hash(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        uint h = 2166136261;
        foreach (char c in s)
        {
            h ^= c;
            h *= 16777619;
        }
        return h.ToString("x8");
    }

    // 统一脱敏：路径 / 用户名 / 主机名 / 邮箱 / MAC / IP / 序列号
    // （FamilyMask 由 shared/FamilyCommon.cs 提供，与家族其它产品保持一致）
    static string Mask(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        try { return FamilyMask.Apply(s); }
        catch { return s; }
    }

    static string Clean(string s)
    {
        if (s == null) return "";
        return Mask(s.Replace("\r", " ").Replace("\n", " | ").Replace("\t", " "));
    }

    // JSON 字符串转义（保证单行合法）
    static string J(string s)
    {
        if (s == null) return "";
        StringBuilder sb = new StringBuilder(s.Length + 8);
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < ' ') sb.Append(' ');
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    // 文本与 JSONL 同时按大小滚动
    static void RollIfNeeded()
    {
        Roll(TextPath());
        Roll(JsonPath());
    }

    static void Roll(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            FileInfo fi = new FileInfo(path);
            if (fi.Length < MaxFileBytes) return;
            for (int i = 2; i >= 1; i--)
            {
                string a = path + "." + i;
                string b = path + "." + (i + 1);
                if (File.Exists(a))
                {
                    if (File.Exists(b)) File.Delete(b);
                    File.Move(a, b);
                }
            }
            File.Move(path, path + ".1");
        }
        catch { }
    }

    // 保留最近 KeepDays 天（文本与 JSONL 一起清）
    public static void PruneOldFiles()
    {
        try
        {
            if (!Directory.Exists(LogDir)) return;
            DateTime cut = DateTime.Now.AddDays(-KeepDays).Date;
            foreach (string f in Directory.GetFiles(LogDir, "MaDisX-*"))
            {
                try
                {
                    string name = Path.GetFileName(f);
                    if (name.Length < 18) continue;
                    string day = name.Substring(7, 8);
                    DateTime dt;
                    if (!DateTime.TryParseExact(day, "yyyyMMdd", null,
                        System.Globalization.DateTimeStyles.None, out dt)) continue;
                    if (dt.Date < cut) File.Delete(f);
                }
                catch { }
            }
        }
        catch { }
    }
}