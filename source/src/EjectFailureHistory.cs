using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

// ===================== 同设备 5 分钟内弹出失败合并展示（P0-4） =====================
// 目的：用户短时间连续重试时，不再机械地重复同一个报错，而是在诊断卡片里合并展示
//       「5 分钟内已连续失败 N 次（附时间点与错误码变化）」并给出退避提示。
// 说明：
//   · 每次失败仍 100% 写入 AppLog.ErrorAction 明细日志，不丢任何一次尝试记录；
//   · 本类只做「内存 + 轻量状态文件」的计数与展示，不做任何设备操作、不自动重试。

/// <summary>一次弹出失败的历史条目（只保存脱敏后的展示字段）。</summary>
sealed class EjectFailureEntry
{
    public DateTime When = DateTime.Now;
    public string Code = "unknown";
    public string VetoTypeText = "";
    public int CrCode = -1;
    public int Win32Code = -1;
    public long DurationMs;
    public string Summary = "";
    public string HoldersText = "";

    public string TimeText()
    {
        return When.ToString("HH:mm:ss");
    }

    // 时间点 + 错误码（用于「错误码变化」展示）
    public string Brief()
    {
        StringBuilder sb = new StringBuilder();
        sb.Append(TimeText()).Append("  ").Append(Code);
        if (CrCode >= 0) sb.Append("  CR=").Append(CrCode);
        if (Win32Code >= 0) sb.Append("  Win32=").Append(Win32Code);
        if (VetoTypeText.Length > 0) sb.Append("  ").Append(VetoTypeText);
        return sb.ToString();
    }

    public string ToStateLine(string key)
    {
        return Clean(key) + "|" +
            When.ToString("yyyy-MM-ddTHH:mm:ss") + "|" +
            Clean(Code) + "|" +
            Clean(VetoTypeText) + "|" +
            CrCode + "|" + Win32Code + "|" + DurationMs + "|" +
            Clean(Summary) + "|" + Clean(HoldersText);
    }

    public static EjectFailureEntry FromStateLine(string line)
    {
        if (string.IsNullOrEmpty(line)) return null;
        string[] p = line.Split('|');
        if (p.Length < 9) return null;
        EjectFailureEntry e = new EjectFailureEntry();
        DateTime when;
        if (!DateTime.TryParseExact(p[1], "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out when)) return null;
        e.When = when;
        e.Code = p[2];
        e.VetoTypeText = p[3];
        int cr, w32;
        if (int.TryParse(p[4], out cr)) e.CrCode = cr;
        if (int.TryParse(p[5], out w32)) e.Win32Code = w32;
        long ms;
        if (long.TryParse(p[6], out ms)) e.DurationMs = ms;
        e.Summary = p[7];
        e.HoldersText = p[8];
        return e;
    }

    static string Clean(string s)
    {
        if (s == null) return "";
        return s.Replace("|", "/").Replace("\r", " ").Replace("\n", " ").Trim();
    }
}

/// <summary>按设备（HistoryKey 哈希）跟踪 5 分钟窗口内的弹出失败记录。</summary>
static class EjectFailureHistory
{
    public const int WindowMinutes = 5;
    public const int MaxPerDevice = 12;

    static readonly object Sync = new object();
    static readonly Dictionary<string, List<EjectFailureEntry>> Recent =
        new Dictionary<string, List<EjectFailureEntry>>(StringComparer.Ordinal);
    static bool loaded;

    /// <summary>轻量状态文件（跨 GUI / headless 进程共享计数）；写入失败一律忽略。</summary>
    public static string StatePath
    {
        get
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RayDisk.Public", "eject-failures.state");
        }
    }

    static string KeyOf(string deviceKey)
    {
        if (string.IsNullOrEmpty(deviceKey)) return "unknown";
        try { return AppLog.Hash(deviceKey); }
        catch { return "unknown"; }
    }

    static DateTime Cutoff()
    {
        return DateTime.Now.AddMinutes(-WindowMinutes);
    }

    /// <summary>记录一次失败，返回该设备窗口内的全部失败（含本次，按时间升序）。</summary>
    public static List<EjectFailureEntry> Add(string deviceKey, EjectFailureDetail detail)
    {
        List<EjectFailureEntry> snapshot = new List<EjectFailureEntry>();
        string key = KeyOf(deviceKey);
        lock (Sync)
        {
            try
            {
                EnsureLoadedLocked();
                PruneLocked();

                List<EjectFailureEntry> list;
                if (!Recent.TryGetValue(key, out list))
                {
                    list = new List<EjectFailureEntry>();
                    Recent[key] = list;
                }

                EjectFailureEntry e = new EjectFailureEntry();
                e.When = DateTime.Now;
                if (detail != null)
                {
                    e.Code = string.IsNullOrEmpty(detail.Code) ? "unknown" : detail.Code;
                    e.VetoTypeText = detail.VetoTypeText == null ? "" : detail.VetoTypeText;
                    e.CrCode = detail.CrCode;
                    e.Win32Code = detail.Win32Code;
                    e.DurationMs = detail.DurationMs;
                    e.Summary = detail.Summary == null ? "" : detail.Summary;
                    e.HoldersText = detail.HoldersText == null ? "" : detail.HoldersText;
                }
                list.Add(e);
                if (list.Count > MaxPerDevice) list.RemoveRange(0, list.Count - MaxPerDevice);

                snapshot.AddRange(list);
                SaveLocked();
            }
            catch { }
        }
        if (snapshot.Count == 0) snapshot.Add(new EjectFailureEntry());
        return snapshot;
    }

    /// <summary>取该设备 5 分钟窗口内的失败记录（不含新增）。</summary>
    public static List<EjectFailureEntry> Get(string deviceKey)
    {
        List<EjectFailureEntry> snapshot = new List<EjectFailureEntry>();
        string key = KeyOf(deviceKey);
        lock (Sync)
        {
            try
            {
                EnsureLoadedLocked();
                PruneLocked();
                List<EjectFailureEntry> list;
                if (Recent.TryGetValue(key, out list)) snapshot.AddRange(list);
            }
            catch { }
        }
        return snapshot;
    }

    /// <summary>弹出成功后清空该设备的连续失败计数。</summary>
    public static void Reset(string deviceKey)
    {
        string key = KeyOf(deviceKey);
        lock (Sync)
        {
            try
            {
                EnsureLoadedLocked();
                if (Recent.Remove(key)) SaveLocked();
            }
            catch { }
        }
    }

    /// <summary>
    /// 生成合并展示文本：5 分钟内已连续失败 N 次 + 时间点 + 错误码变化 + 退避提示。
    /// entries 少于 2 条时返回空串（不显示汇总区）。
    /// </summary>
    public static string Describe(List<EjectFailureEntry> entries)
    {
        if (entries == null || entries.Count < 2) return "";
        StringBuilder sb = new StringBuilder();
        sb.Append("5 分钟内已连续失败 ").Append(entries.Count).Append(" 次（同一设备）");
        sb.AppendLine();
        int start = entries.Count > 6 ? entries.Count - 6 : 0;
        if (start > 0) sb.Append("… 更早 ").Append(start).Append(" 次已省略").AppendLine();
        for (int i = start; i < entries.Count; i++)
        {
            sb.Append("· ").Append(entries[i].Brief()).AppendLine();
        }

        // 错误码变化：去重后按出现顺序列出
        List<string> codes = new List<string>();
        for (int i = 0; i < entries.Count; i++)
        {
            string c = entries[i].Code;
            if (c.Length == 0) continue;
            if (!codes.Contains(c)) codes.Add(c);
        }
        if (codes.Count <= 1)
        {
            sb.Append("错误码：").Append(codes.Count == 0 ? "unknown" : codes[0]).Append("（保持一致）").AppendLine();
        }
        else
        {
            sb.Append("错误码变化：").Append(string.Join(" → ", codes.ToArray())).AppendLine();
        }
        sb.Append("建议先等待 5–10 秒或关闭占用程序，再点「重试弹出」；本工具不会自动强制卸载。");
        return sb.ToString();
    }

    // ---------- 状态文件（可选轻量状态，失败静默） ----------
    static void EnsureLoadedLocked()
    {
        if (loaded) return;
        loaded = true;
        try
        {
            string p = StatePath;
            if (!File.Exists(p)) return;
            string[] lines = FamilyIo.ReadAllLinesShared(p, 2);
            DateTime cut = Cutoff();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrEmpty(line)) continue;
                int bar = line.IndexOf('|');
                if (bar <= 0) continue;
                string key = line.Substring(0, bar);
                EjectFailureEntry e = EjectFailureEntry.FromStateLine(line);
                if (e == null || e.When < cut) continue;
                List<EjectFailureEntry> list;
                if (!Recent.TryGetValue(key, out list))
                {
                    list = new List<EjectFailureEntry>();
                    Recent[key] = list;
                }
                list.Add(e);
            }
            foreach (KeyValuePair<string, List<EjectFailureEntry>> kv in Recent)
                kv.Value.Sort(delegate (EjectFailureEntry a, EjectFailureEntry b) { return a.When.CompareTo(b.When); });
        }
        catch { }
    }

    static void PruneLocked()
    {
        DateTime cut = Cutoff();
        List<string> dead = new List<string>();
        foreach (KeyValuePair<string, List<EjectFailureEntry>> kv in Recent)
        {
            List<EjectFailureEntry> list = kv.Value;
            for (int i = list.Count - 1; i >= 0; i--)
                if (list[i].When < cut) list.RemoveAt(i);
            if (list.Count == 0) dead.Add(kv.Key);
        }
        for (int i = 0; i < dead.Count; i++) Recent.Remove(dead[i]);
    }

    static void SaveLocked()
    {
        try
        {
            string p = StatePath;
            string dir = Path.GetDirectoryName(p);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            StringBuilder sb = new StringBuilder();
            DateTime cut = Cutoff();
            foreach (KeyValuePair<string, List<EjectFailureEntry>> kv in Recent)
            {
                List<EjectFailureEntry> list = kv.Value;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].When < cut) continue;
                    sb.AppendLine(list[i].ToStateLine(kv.Key));
                }
            }
            string tmp = p + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
            if (File.Exists(p)) File.Delete(p);
            File.Move(tmp, p);
        }
        catch { }
    }
}
