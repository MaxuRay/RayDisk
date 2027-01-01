using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

// 扫描只读到设备报告的物理长度。进度、报告和日志共用这一次读取的计数和结论。
internal sealed class SurfaceScan
{
    internal enum Result { Completed, Failed, Cancelled, Incomplete }
    internal const int BlockSize = 4 << 20;
    readonly string historyKey, model;
    internal readonly string Target;
    internal readonly string DeviceKey;
    internal readonly long Total;
    internal long BytesRead { get; private set; }
    internal long SlowBlocks { get; private set; }
    internal int ReadErrors { get; private set; }
    internal Result Outcome { get; private set; }
    internal string Code { get; private set; }
    internal string Reason { get; private set; }
    DateTime started, finished;
    TimeSpan elapsed;
    int stopState; // 0 可停止，1 已请求停止，2 已结算

    internal SurfaceScan(DiskItem disk)
    {
        DeviceKey = disk.ScanIdentity;
        historyKey = disk.HistoryKey;
        model = disk.Model;
        Target = "磁盘 " + disk.Number + " · " + model + " · " + disk.DriveLabels;
        Total = disk.Size;
    }

    internal bool Cancel()
    {
        return Interlocked.CompareExchange(ref stopState, 1, 0) == 0;
    }

    internal bool Stopping { get { return Volatile.Read(ref stopState) == 1; } }

    // 向下截断，差一个字节也不显示 100%。先转 decimal 避免大容量乘法溢出。
    internal static decimal Coverage(long done, long total)
    {
        return total > 0 ? Decimal.Truncate(10000m * done / total) / 100m : 0m;
    }

    internal void Run(Func<Stream> open, Action<long, long, int> progress)
    {
        started = DateTime.Now;
        Stopwatch timer = Stopwatch.StartNew();
        string stage = "open_failed";
        Outcome = Result.Incomplete;
        try
        {
            if (Total <= 0)
                Stop(Result.Failed, "invalid_size", "无法确认物理容量，未开始读取。");
            else if (!Stopping)
            {
                using (Stream input = open())
                {
                    stage = "exception";
                    ReadBlocks(input, progress);
                }
            }
        }
        catch (Exception ex)
        {
            Stop(Result.Failed, stage, (stage == "open_failed" ? "打开磁盘失败，" : "扫描异常，") + ex.Message);
        }
        // 最后一块读取或释放句柄时也可能按下停止。结算之后的点击不能改写已生成的报告。
        bool cancelled = Interlocked.Exchange(ref stopState, 2) == 1;
        if (Outcome != Result.Failed && cancelled)
            Stop(Result.Cancelled, "cancelled", "用户已停止扫描。");
        else if (Outcome != Result.Failed && BytesRead == Total && Total > 0)
            Stop(Result.Completed, SlowBlocks > 0 ? "slow_blocks" : "0", "");
        timer.Stop();
        elapsed = timer.Elapsed;
        finished = DateTime.Now;
        bool failed = Outcome == Result.Failed;
        bool clean = Outcome == Result.Completed && SlowBlocks == 0;
        AppLog.Action(failed ? AppLog.LevelError : clean ? AppLog.LevelInfo : AppLog.LevelWarn,
            "扫描", "surface_scan", failed ? "fail" : clean ? "success" : "warn",
            historyKey, model, timer.ElapsedMilliseconds, Code,
            "outcome=" + Outcome + " bytes=" + BytesRead + " total=" + Total +
            " slow=" + SlowBlocks + " errors=" + ReadErrors + (Reason == "" ? "" : " " + Reason));
    }

    void Stop(Result outcome, string code, string reason)
    {
        Outcome = outcome;
        Code = code;
        Reason = reason;
    }

    void ReadBlocks(Stream input, Action<long, long, int> progress)
    {
        byte[] buffer = new byte[BlockSize];
        Stopwatch block = new Stopwatch();
        int lastPercent = -1;
        while (BytesRead < Total && !Stopping)
        {
            int requested = (int)Math.Min(BlockSize, Total - BytesRead);
            int read;
            block.Restart();
            try
            {
                read = input.Read(buffer, 0, requested);
                if (read < 0 || read > requested) throw new IOException("返回的字节数无效。");
            }
            catch (Exception ex)
            {
                ReadErrors++;
                Stop(Result.Failed, "read_failed", "在偏移 " + BytesRead + " 字节处读取失败，" + ex.Message);
                return;
            }
            block.Stop();
            if (read == 0)
            {
                Stop(Result.Incomplete, "zero_read", "未到盘尾就读到 0 字节，已停止。");
                return;
            }
            BytesRead += read;
            if (block.ElapsedMilliseconds > 3000) SlowBlocks++;
            int percent = (int)Coverage(BytesRead, Total);
            if (percent != lastPercent)
            {
                lastPercent = percent;
                progress(BytesRead, Total, percent);
            }
            if (read < requested)
            {
                Stop(Result.Incomplete, "short_read", "发生短读，本块请求 " + requested + " 字节，只读到 " + read + " 字节。");
                return;
            }
        }
    }

    internal string Status
    {
        get
        {
            switch (Outcome)
            {
                case Result.Completed: return SlowBlocks > 0 ? "扫描完成 · 发现慢块" : "扫描完成";
                case Result.Failed: return "扫描失败";
                case Result.Cancelled: return "扫描已取消";
                default: return "扫描未完整覆盖";
            }
        }
    }

    internal string Report(bool previous)
    {
        StringBuilder text = new StringBuilder();
        if (previous) text.AppendLine("上次扫描报告 · 本次会话的历史记录，不代表磁盘当前状态");
        text.AppendLine("全盘表面扫描（只读） · " + Status);
        text.AppendLine("扫描时的设备　" + Target);
        text.AppendLine("开始时间　" + started.ToString("yyyy-MM-dd HH:mm:ss"));
        text.AppendLine("结束时间　" + finished.ToString("yyyy-MM-dd HH:mm:ss") + "　用时 " +
            (elapsed.Days > 0 ? elapsed.Days + " 天 " : "") + elapsed.ToString(@"hh\:mm\:ss"));
        text.AppendLine("已读字节　" + BytesRead + " / " + (Total > 0 ? Total.ToString() : "未知"));
        text.AppendLine("覆盖比例　" + (Total > 0 ? Coverage(BytesRead, Total).ToString("F2") + "%" : "未知"));
        text.AppendLine("慢块　" + SlowBlocks + "　　读错误　" + ReadErrors);
        if (Outcome != Result.Completed)
            text.AppendLine("中止原因　" + Reason);
        else if (SlowBlocks == 0)
            text.AppendLine("本次扫描已覆盖全盘，未发现读错误或异常慢块。");
        if (SlowBlocks > 0) text.AppendLine("[注意] 存在耗时超过 3 秒的慢块，建议复核。");
        if (ReadErrors > 0) text.AppendLine("建议用 HD Tune 或 Victoria 复核读错误位置。");
        return text.ToString();
    }
}
