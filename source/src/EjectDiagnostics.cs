using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

// ===================== 弹出失败诊断（P0-4） =====================
// 1) 集中错误码字典 EjectErrorInfo：Code / Title / Advice / IsRetryable
//    - vetoed（含 CR=23、各 VetoType 细化建议）
//    - open_volume_failed / unmount_failed（含 Win32 错误码 2 / 5 / 19 / 32 等）
//    - no_device_node / no_usb_node / remove_node_failed / failed / unknown
// 2) 结构化失败明细 EjectFailureDetail：从弹出日志提取 code / 否决类型 / CR / 占用进程 / 耗时
// 安全约束：本文件只产出「诊断信息 + 建议动作」，不包含任何自动强制卸载、
//           不结束占用进程、不自动重试的逻辑；重试一律由用户在诊断卡片上手动触发。

/// <summary>弹出失败码字典条目（集中维护，UI 卡片与日志共用）。</summary>
sealed class EjectErrorInfo
{
    public readonly string Code;
    public readonly string Title;
    public readonly string Advice;
    public readonly bool IsRetryable;

    public EjectErrorInfo(string code, string title, string advice, bool retryable)
    {
        Code = code == null ? "" : code;
        Title = title == null ? "" : title;
        Advice = advice == null ? "" : advice;
        IsRetryable = retryable;
    }
}

/// <summary>一次弹出失败的结构化明细（供诊断卡片、日志、headless 复用）。</summary>
sealed class EjectFailureDetail
{
    public string Code = "unknown";
    public string Title = "";
    public int VetoType = -1;
    public string VetoTypeText = "";
    public string VetoOwner = "";
    public int CrCode = -1;
    public int Win32Code = -1;
    public List<string> Holders = new List<string>();
    public string HoldersText = "";
    public long DurationMs;
    public string Model = "";
    public string DeviceText = "";
    public string DeviceKey = "";
    public string Advice = "";
    public string Summary = "";
    public string Log = "";
    public bool IsRetryable = true;
    public int Attempts = 1;

    public string DurationText()
    {
        return DurationMs + " ms";
    }

    public string VetoLine()
    {
        if (VetoTypeText.Length == 0 && VetoType < 0) return "—";
        if (VetoType >= 0 && VetoTypeText.Length > 0)
            return VetoTypeText + "（VetoType=" + VetoType + "）";
        if (VetoTypeText.Length > 0) return VetoTypeText;
        return "VetoType=" + VetoType;
    }

    public string CrLine()
    {
        if (CrCode < 0) return "—";
        return "CR=" + CrCode + " " + EjectDiagnostics.CrText(CrCode);
    }

    public string Win32Line()
    {
        if (Win32Code < 0) return "—";
        return Win32Code + " " + EjectDiagnostics.Win32Text(Win32Code);
    }

    public string HoldersLine()
    {
        if (HoldersText.Length > 0) return HoldersText;
        return "未识别到（可能是系统服务或本程序已释放的句柄）";
    }
}

// 安全弹出失败原因提取：从弹出日志里挑出真正有用的几行，避免把分隔线当成原因
static class EjectDiagnostics
{
    // ---------- 失败码常量（日志 code= 字段与 UI 共用） ----------
    public const string CodeVetoed = "vetoed";
    public const string CodeOpenVolumeFailed = "open_volume_failed";
    public const string CodeUnmountFailed = "unmount_failed";
    public const string CodeNoDeviceNode = "no_device_node";
    public const string CodeNoUsbNode = "no_usb_node";
    public const string CodeRemoveNodeFailed = "remove_node_failed";
    public const string TargetChanged = "无法确认仍是所选设备，已停止弹出。请刷新列表并重新核对磁盘和盘符。";
    public const string CodeTargetChanged = "target_changed";
    public const string MaterialUnreadable = "暂时无法核对本盘素材任务，本次未弹出。请稍后重试。";
    public const string MaterialChanged = "素材任务已变化，本次未弹出。请重新核对并确认。";
    public const string NotReleased = "尚未确认文件追踪或卷监视已释放，本次未弹出。请保持连接，稍后重试。";
    public const string CodeFailed = "failed";
    public const string Unconfirmed="弹出结果未确认，请保持连接并刷新设备列表，勿重复提交。";
    public const string CodeUnconfirmed="result_unconfirmed";
    public const string CodeDenied="policy_denied";
    public const string CodeUnknown = "unknown";

    // ---------- 集中字典 ----------
    static readonly Dictionary<string, EjectErrorInfo> Catalog = BuildCatalog();

    static Dictionary<string, EjectErrorInfo> BuildCatalog()
    {
        Dictionary<string, EjectErrorInfo> m = new Dictionary<string, EjectErrorInfo>(StringComparer.OrdinalIgnoreCase);

        Add(m,new EjectErrorInfo(CodeUnconfirmed,"等待系统确认",Unconfirmed,false));
        Add(m,new EjectErrorInfo(CodeDenied,"设备策略不允许弹出","请核对系统盘和设备可移除策略，勿直接拔盘。",false));
        Add(m, new EjectErrorInfo(CodeTargetChanged, "设备身份或盘符未通过复核", TargetChanged, false));
        Add(m, new EjectErrorInfo("material_unreadable", "无法核对素材任务", MaterialUnreadable, true));
        Add(m, new EjectErrorInfo("material_changed", "素材任务已变化", MaterialChanged, true));
        Add(m, new EjectErrorInfo("not_released", "磁盘仍在等待释放", NotReleased, true));
        Add(m, new EjectErrorInfo(CodeVetoed, "Windows 否决了移除请求",
            "先关闭占用该设备的程序/窗口后重试；仍被否决时注销并重新登录当前用户会话再试。",
            true));
        Add(m, new EjectErrorInfo(CodeOpenVolumeFailed, "无法打开卷",
            "确认盘符仍然存在；以管理员身份运行本程序；关闭独占该卷的备份/镜像/杀毒程序后重试。",
            true));
        Add(m, new EjectErrorInfo(CodeUnmountFailed, "卷卸载失败",
            "关闭该盘上打开的文件，暂停写入任务（复制/解压/同步/杀毒扫描）后重试。",
            true));
        Add(m, new EjectErrorInfo(CodeNoDeviceNode, "无法打开设备节点",
            "设备可能刚被拔出或驱动异常：重新插拔一次再试；仍失败请重启系统后重试。",
            true));
        Add(m, new EjectErrorInfo(CodeNoUsbNode, "未能追溯到 USB 设备节点",
            "该设备可能不是标准 USB 存储（读卡器/虚拟盘/扩展坞）：改用系统托盘的「安全删除硬件」或关闭写入后直接拔出。",
            false));
        Add(m, new EjectErrorInfo(CodeRemoveNodeFailed, "设备节点删除失败",
            "盘符通常已消失，可以直接拔出；若设备仍出现在资源管理器，请重新插拔一次。",
            false));
        Add(m, new EjectErrorInfo(CodeFailed, "弹出过程出错",
            "查看完整日志确认失败环节；关闭占用程序后重试。",
            true));
        Add(m, new EjectErrorInfo(CodeUnknown, "未能识别失败原因",
            "点「查看完整日志」查看细节；关闭占用程序后重试。",
            true));

        // vetoed 细化：CONFIGRET 错误码
        Add(m, new EjectErrorInfo("vetoed/cr23", "CR=23 移除被否决（仍有句柄或服务占用）",
            "CR=23 说明还有句柄没关：先关闭资源管理器预览窗格/播放器/编辑器/网盘同步，再点「重试弹出」。",
            true));
        Add(m, new EjectErrorInfo("vetoed/cr24", "CR=24 APM 否决移除（电源管理未响应）",
            "电源管理/驱动未及时响应：等待 5–10 秒后再重试，或暂停节能策略后重试。",
            true));
        Add(m, new EjectErrorInfo("vetoed/cr13", "CR=13 设备节点已不存在",
            "设备可能已经拔出：刷新磁盘列表即可，无需继续重试。",
            false));
        Add(m, new EjectErrorInfo("vetoed/cr31", "CR=31 设备仍有未完成的请求",
            "设备正忙：等待 5–10 秒、停止写入后再重试。",
            true));
        Add(m, new EjectErrorInfo("vetoed/cr32", "CR=32 设备未就绪",
            "设备尚未就绪：稍等几秒后重试。",
            true));

        // vetoed 细化：VetoType
        Add(m, new EjectErrorInfo("vetoed/veto1", "旧式设备拒绝移除",
            "该设备使用旧式（PnP 之前）驱动：关闭所有访问后重试，或注销当前用户会话后再试。",
            true));
        Add(m, new EjectErrorInfo("vetoed/veto2", "仍有待关闭的句柄",
            "还有文件句柄未关闭：关闭该盘上打开的文件/窗口（含资源管理器预览窗格、缩略图缓存）后再重试。",
            true));
        Add(m, new EjectErrorInfo("vetoed/veto3", "有应用程序阻止",
            "有应用程序阻止移除：关闭资源管理器预览、播放器、编辑器、终端、网盘同步、备份任务后再重试。",
            true));
        Add(m, new EjectErrorInfo("vetoed/veto4", "有系统服务阻止",
            "暂停 Windows Search 索引、卷影复制（VSS）、杀毒实时扫描后再重试。",
            true));
        Add(m, new EjectErrorInfo("vetoed/veto5", "有未关闭的打开句柄",
            "关闭所有打开该盘文件的程序后再重试。",
            true));
        Add(m, new EjectErrorInfo("vetoed/veto6", "设备/卷本身拒绝移除",
            "卷仍被挂载或存储栈占用：先让卷卸载完成，再重试；必要时注销当前用户会话。",
            true));
        Add(m, new EjectErrorInfo("vetoed/veto7", "驱动程序阻止移除",
            "驱动层拒绝移除：更新或退出该设备厂商工具后重试；不建议强行拔出。",
            true));
        Add(m, new EjectErrorInfo("vetoed/veto8", "非法的设备请求",
            "设备状态异常：重新插拔设备后再试。",
            true));
        Add(m, new EjectErrorInfo("vetoed/veto9", "USB 供电不足",
            "换用带独立供电的 USB 口/集线器后重试。",
            true));
        Add(m, new EjectErrorInfo("vetoed/veto10", "设备不可禁用（不支持热移除）",
            "该设备不支持热移除，请不要强行拔出。",
            false));
        Add(m, new EjectErrorInfo("vetoed/veto11", "旧式驱动阻止移除",
            "旧式驱动阻止移除：重启系统后再试。",
            true));
        Add(m, new EjectErrorInfo("vetoed/veto12", "权限不足",
            "权限不足：以管理员身份运行 RayDisk 后重试。",
            true));

        // open_volume_failed 细化：Win32 错误码
        Add(m, new EjectErrorInfo("open_volume_failed/2", "打开卷失败：找不到该卷（Win32=2）",
            "盘符可能已经消失或设备已掉线：刷新磁盘列表后重新选择设备。",
            true));
        Add(m, new EjectErrorInfo("open_volume_failed/5", "打开卷失败：拒绝访问（Win32=5）",
            "权限不足或被安全策略拦截：以管理员身份运行 RayDisk 后重试。",
            true));
        Add(m, new EjectErrorInfo("open_volume_failed/32", "打开卷失败：共享冲突（Win32=32）",
            "卷被其他程序独占打开（备份、镜像、杀毒、虚拟机）：关闭后重试。",
            true));
        Add(m, new EjectErrorInfo("open_volume_failed/19", "打开卷失败：介质写保护（Win32=19）",
            "该介质处于写保护状态：无需弹出，关闭写入后可直接拔出。",
            false));

        // unmount_failed 细化：Win32 错误码
        Add(m, new EjectErrorInfo("unmount_failed/5", "卸载卷失败：拒绝访问（Win32=5）",
            "有程序以独占方式占用卷：关闭后重试。",
            true));
        Add(m, new EjectErrorInfo("unmount_failed/32", "卸载卷失败：共享冲突（Win32=32）",
            "卷上有打开的文件或被其他进程锁定：关闭后重试。",
            true));
        Add(m, new EjectErrorInfo("unmount_failed/19", "卸载卷失败：介质写保护（Win32=19）",
            "介质写保护：关闭所有写入后可安全拔出。",
            false));
        Add(m, new EjectErrorInfo("unmount_failed/1117", "卸载卷失败：I/O 设备错误（Win32=1117）",
            "设备可能已掉线或接触不良：重新插拔后重试。",
            true));

        return m;
    }

    static void Add(Dictionary<string, EjectErrorInfo> m, EjectErrorInfo info)
    {
        if (info == null || info.Code.Length == 0) return;
        m[info.Code] = info;
    }

    /// <summary>按失败码取字典条目；未收录时回退到 unknown。</summary>
    public static EjectErrorInfo Info(string code)
    {
        EjectErrorInfo info;
        if (!string.IsNullOrEmpty(code) && Catalog.TryGetValue(code, out info)) return info;
        if (Catalog.TryGetValue(CodeUnknown, out info)) return info;
        return new EjectErrorInfo(CodeUnknown, "未能识别失败原因", "", true);
    }

    /// <summary>按「失败码/细化键」取条目，未收录返回 null。</summary>
    public static EjectErrorInfo Find(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        EjectErrorInfo info;
        return Catalog.TryGetValue(key, out info) ? info : null;
    }

    // ---------- 结构化失败码（保持向后兼容） ----------
    public static string Code(string log)
    {
        if (string.IsNullOrEmpty(log)) return CodeUnknown;
        if(log.Contains(Unconfirmed))return CodeUnconfirmed;
        if(log.Contains("已拒绝弹出"))return CodeDenied;
        if (log.Contains(TargetChanged)) return CodeTargetChanged;
        if (log.Contains(MaterialUnreadable)) return "material_unreadable";
        if (log.Contains(MaterialChanged)) return "material_changed";
        if (log.Contains(NotReleased)) return "not_released";
        if (log.IndexOf("Windows 拒绝移除请求") >= 0) return CodeVetoed;
        if (log.IndexOf("卸载卷失败") >= 0) return CodeUnmountFailed;
        if (log.IndexOf("打开卷失败") >= 0) return CodeOpenVolumeFailed;
        if (log.IndexOf("打开设备节点") >= 0 || log.IndexOf("无法打开设备节点") >= 0) return CodeNoDeviceNode;
        if (log.IndexOf("未能追溯到 USB") >= 0) return CodeNoUsbNode;
        if (log.IndexOf("删除设备节点") >= 0) return CodeRemoveNodeFailed;
        if (log.IndexOf("失败") >= 0) return CodeFailed;
        return CodeUnknown;
    }

    // ---------- 面向用户的一句话原因（保持向后兼容，最多 3 行） ----------
    public static string Summary(string log)
    {
        if (string.IsNullOrEmpty(log)) return "未知原因（日志为空）";
        string[] lines = log.Replace("\r", "").Split('\n');
        List<string> picked = new List<string>();

        for (int i = 0; i < lines.Length; i++)
        {
            string s = lines[i].Trim();
            if (s.Length == 0) continue;

            if (s.IndexOf("Windows 拒绝移除请求") >= 0)
            {
                picked.Add(s);
                for (int k = i + 1; k < lines.Length && picked.Count < 3; k++)
                {
                    string n = lines[k].Trim();
                    if (n.StartsWith("否决类型") || n.StartsWith("否决方")) picked.Add(n);
                    else if (n.Length > 0 && !n.StartsWith("否决")) break;
                }
                break;
            }

            if (s.IndexOf("失败") >= 0 && s.IndexOf("提示") < 0)
            {
                picked.Add(s);
                if (picked.Count >= 2) break;
            }
        }

        if (picked.Count == 0) return "未知原因（请查看右侧日志）";
        return string.Join("\r\n", picked.ToArray());
    }

    // ---------- 结构化提取 ----------
    /// <summary>
    /// 把一次弹出失败日志解析成结构化明细（code / 否决类型 / CR / Win32 / 占用进程 / 耗时 / 建议 / 摘要）。
    /// 只读解析，不做任何设备操作。
    /// </summary>
    public static EjectFailureDetail Parse(string log, string model, string deviceKey, long durationMs)
    {
        EjectFailureDetail d = new EjectFailureDetail();
        d.Log = log == null ? "" : log;
        d.Model = model == null ? "" : model;
        d.DeviceKey = deviceKey == null ? "" : deviceKey;
        d.DurationMs = durationMs;
        d.Code = Code(d.Log);
        d.Title = Info(d.Code).Title;

        string[] lines = d.Log.Replace("\r", "").Split('\n');
        string firstFail = "";
        for (int i = 0; i < lines.Length; i++)
        {
            string s = lines[i].Trim();
            if (s.Length == 0) continue;

            if (s.IndexOf("Windows 拒绝移除请求") >= 0)
            {
                d.CrCode = MatchInt(s, @"CR\s*=\s*(-?\d+)", d.CrCode);
                if (firstFail.Length == 0) firstFail = s;
                continue;
            }
            if (s.StartsWith("否决类型"))
            {
                d.VetoTypeText = AfterColon(s);
                d.VetoType = VetoNumber(d.VetoTypeText);
                continue;
            }
            if (s.StartsWith("否决方"))
            {
                d.VetoOwner = Mask(AfterColon(s));
                continue;
            }
            if (s.StartsWith("占用进程"))
            {
                string v = AfterColon(s);
                if (v.StartsWith("未识别到"))
                {
                    d.HoldersText = "";
                    d.Holders.Clear();
                }
                else
                {
                    d.HoldersText = Mask(v);
                    d.Holders = SplitHolders(d.HoldersText);
                }
                continue;
            }
            if (s.IndexOf("打开卷失败") >= 0 || s.IndexOf("卸载卷失败") >= 0)
            {
                d.Win32Code = MatchInt(s, @"错误码\s*(\d+)", d.Win32Code);
                if (firstFail.Length == 0) firstFail = s;
                continue;
            }
            if (firstFail.Length == 0 && s.IndexOf("失败") >= 0 && s.IndexOf("提示") < 0)
                firstFail = s;
        }

        d.IsRetryable = Info(d.Code).IsRetryable;
        if (d.Code == CodeNoUsbNode || d.Code == CodeRemoveNodeFailed) d.IsRetryable = false;

        d.Summary = BuildSummary(d, firstFail);
        ApplyAdvice(d, 1);
        return d;
    }

    /// <summary>按连续失败次数补全处理建议（第 2 次起附加退避提示）。</summary>
    public static void ApplyAdvice(EjectFailureDetail d, int attempts)
    {
        if (d == null) return;
        if (attempts < 1) attempts = 1;
        d.Attempts = attempts;

        List<string> parts = new List<string>();
        AddUnique(parts, Info(d.Code).Advice);
        if (d.Code == CodeVetoed)
        {
            EjectErrorInfo vetoInfo = Find("vetoed/veto" + d.VetoType);
            if (vetoInfo != null) AddUnique(parts, vetoInfo.Advice);
            EjectErrorInfo crInfo = Find("vetoed/cr" + d.CrCode);
            if (crInfo != null) AddUnique(parts, crInfo.Advice);
        }
        else if (d.Win32Code >= 0)
        {
            EjectErrorInfo w = Find(d.Code + "/" + d.Win32Code);
            if (w != null) AddUnique(parts, w.Advice);
        }
        if (attempts >= 2 && d.IsRetryable)
        {
            AddUnique(parts, "退避提示：5 分钟内已连续失败 " + attempts +
                " 次，建议先等待 5–10 秒、关闭占用程序后再点「重试弹出」。");
        }
        d.Advice = string.Join("\r\n", parts.ToArray());
    }

    /// <summary>供 AppLog.ErrorAction 使用的一行明细（含 code / 否决 / CR / 耗时 / 脱敏占用说明）。</summary>
    public static string LogDetail(EjectFailureDetail d)
    {
        if (d == null) return "安全弹出失败";
        StringBuilder sb = new StringBuilder();
        sb.Append("安全弹出失败: code=").Append(d.Code);
        if (d.Title.Length > 0) sb.Append(" title=").Append(d.Title);
        if (d.VetoTypeText.Length > 0 || d.VetoType >= 0)
        {
            sb.Append(" veto=").Append(d.VetoTypeText.Length == 0 ? "未知" : d.VetoTypeText);
            if (d.VetoType >= 0) sb.Append("(VetoType=").Append(d.VetoType).Append(")");
        }
        if (d.CrCode >= 0) sb.Append(" cr=").Append(d.CrCode);
        if (d.Win32Code >= 0) sb.Append(" win32=").Append(d.Win32Code);
        if (d.VetoOwner.Length > 0) sb.Append(" veto_owner=").Append(d.VetoOwner);
        sb.Append(" dur=").Append(d.DurationMs).Append("ms");
        sb.Append(" model=").Append(d.Model);
        if (d.DeviceText.Length > 0) sb.Append(" letters=").Append(d.DeviceText);
        sb.Append(" holders=").Append(d.HoldersText.Length == 0 ? "未识别到" : d.HoldersText);
        if (d.Attempts > 1) sb.Append(" attempt=").Append(d.Attempts).Append("_in_5min");
        if (d.Advice.Length > 0)
            sb.Append(" advice=").Append(d.Advice.Replace("\r\n", " / ").Replace("\n", " / ").Replace("\r", " "));
        return Mask(sb.ToString());
    }

    // ---------- 否决类型 / CR / Win32 文案与建议 ----------
    public static string VetoText(int veto)
    {
        switch (veto)
        {
            case 0: return "无";
            case 1: return "旧式设备拒绝";
            case 2: return "仍有待关闭的句柄";
            case 3: return "有应用程序阻止";
            case 4: return "有系统服务阻止";
            case 5: return "有未关闭的打开句柄";
            case 6: return "设备/卷本身拒绝 (常见: 卷仍被挂载或存储栈占用)";
            case 7: return "驱动程序阻止";
            case 8: return "非法的设备请求";
            case 9: return "电源不足";
            case 10: return "设备不可禁用";
            case 11: return "旧式驱动阻止";
            case 12: return "权限不足";
            default: return "未知(" + veto + ")";
        }
    }

    /// <summary>把日志里的中文否决类型反查回 VetoType 编号（查不到返回 -1）。</summary>
    public static int VetoNumber(string text)
    {
        if (string.IsNullOrEmpty(text)) return -1;
        string t = VetoCore(text.Trim());
        if (t == "无") return 0;
        for (int i = 1; i <= 12; i++)
        {
            if (VetoCore(VetoText(i)) == t) return i;
        }
        return -1;
    }

    static string VetoCore(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        int i = s.IndexOf(" (");
        return i > 0 ? s.Substring(0, i).Trim() : s.Trim();
    }

    // CONFIGRET 错误码 -> 人话
    public static string CrText(int cr)
    {
        switch (cr)
        {
            case 23: return "移除被否决 CR_REMOVE_VETOED";
            case 24: return "APM 否决 CR_APM_VETOED";
            case 13: return "设备不存在 CR_NO_SUCH_DEVNODE";
            case 16: return "设备已存在 CR_ALREADY_SUCH_DEVNODE";
            case 21: return "创建设备被阻止 CR_CREATE_BLOCKED";
            case 31: return "设备请求冲突 CR_DEVNODE_HAS_REQS";
            case 32: return "设备不可用 CR_DEVICE_NOT_READY";
            default: return "错误码 " + cr;
        }
    }

    // Win32 错误码 -> 人话（弹出链路上常见的那几个）
    public static string Win32Text(int err)
    {
        switch (err)
        {
            case 2: return "找不到指定的文件（卷/盘符可能已消失）";
            case 5: return "拒绝访问（权限不足或被安全策略拦截）";
            case 19: return "介质处于写保护状态";
            case 21: return "设备未就绪";
            case 32: return "共享冲突（被其他进程独占）";
            case 33: return "锁定冲突（文件区域被锁定）";
            case 1117: return "I/O 设备错误（设备可能已掉线）";
            default: return "错误码 " + err;
        }
    }

    // ---------- 工具 ----------
    /// <summary>共享脱敏（路径/用户名/主机名/邮箱/MAC/IP/序列号）。</summary>
    public static string Mask(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        try { return FamilyMask.Apply(s); }
        catch { return s; }
    }

    static void AddUnique(List<string> list, string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        string v = value.Trim();
        if (v.Length == 0) return;
        if (list.Contains(v)) return;
        list.Add(v);
    }

    static string AfterColon(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        int i = s.IndexOf(':');
        int j = s.IndexOf('：');
        if (i < 0 || (j >= 0 && j < i)) i = j;
        if (i < 0 || i + 1 >= s.Length) return "";
        return s.Substring(i + 1).Trim();
    }

    static int MatchInt(string s, string pattern, int fallback)
    {
        try
        {
            Match m = Regex.Match(s, pattern);
            if (!m.Success) return fallback;
            int v;
            if (int.TryParse(m.Groups[1].Value, out v)) return v;
        }
        catch { }
        return fallback;
    }

    static List<string> SplitHolders(string text)
    {
        List<string> list = new List<string>();
        if (string.IsNullOrEmpty(text)) return list;
        string[] parts = text.Split(new char[] { '、', ',', ';', '|' });
        for (int i = 0; i < parts.Length; i++)
        {
            string s = parts[i].Trim();
            if (s.Length > 0 && !list.Contains(s)) list.Add(s);
        }
        return list;
    }

    static string BuildSummary(EjectFailureDetail d, string firstFail)
    {
        string head = Info(d.Code).Title;
        List<string> bits = new List<string>();
        if (d.Code == CodeVetoed)
        {
            if (d.CrCode >= 0) bits.Add("CR=" + d.CrCode);
            if (d.VetoTypeText.Length > 0) bits.Add(d.VetoTypeText);
            if (d.VetoOwner.Length > 0) bits.Add("否决方 " + d.VetoOwner);
        }
        else if (d.Win32Code >= 0)
        {
            bits.Add("Win32 " + d.Win32Code + " " + Win32Text(d.Win32Code));
        }
        else if (firstFail.Length > 0)
        {
            bits.Add(firstFail);
        }
        if (d.HoldersText.Length > 0) bits.Add("占用 " + d.HoldersText);
        if (bits.Count == 0) return head;
        return head + "（" + string.Join(" · ", bits.ToArray()) + "）";
    }
}
