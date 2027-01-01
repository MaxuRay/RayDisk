using System;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// 一次确认只对应一份现场设备快照和当时完整的素材提示。每次重试都要重新确认。
internal sealed class EjectConfirmation
{
    DiskItem target;
    readonly string notice;

    EjectConfirmation(DiskItem disk, string text)
    {
        target = disk;
        notice = text;
    }

    internal DiskItem TakeTarget()
    {
        return Interlocked.Exchange(ref target, null);
    }

    static string Read(DiskItem disk)
    {
        try
        {
            string text = PhotoJourney.Disk(disk.Letters);
            // 空串是核对后无待办。不能让读取失败提示或未知结果成为可确认的待办。
            if (text == "" || (text != null && text.StartsWith("仍有 ", StringComparison.Ordinal)
                && text.Contains(" 项素材未核验"))) return text;
        }
        catch (Exception) { }
        return null;
    }

    internal static EjectConfirmation Request(IWin32Window owner, DiskItem selected)
    {
        if (selected == null || !selected.CanRequestEject || MainForm.BuildEjectPayload(selected) == null)
        {
            MessageBox.Show(owner, EjectDiagnostics.TargetChanged, AppInfo.Product,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
        DiskItem disk = selected.EjectSnapshot();
        string text = Read(disk);
        if (text == null)
        {
            MessageBox.Show(owner, EjectDiagnostics.MaterialUnreadable, AppInfo.Product,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
        string prompt = FamilyTask.Risk("磁盘 " + disk.Number + " · " + disk.DriveLabels + " " +
            disk.VolumeLabel + "  " + disk.Model + " (" + disk.SizeText + ")",
            "尝试卸载卷，盘符将消失。收到成功确认之前请勿拔盘。");
        if (!disk.CanRemember) prompt += "\r\n仅本次识别，请核对设备编号、卷标和盘符。";
        if (text != "") prompt += "\r\n\r\n" + text +
            "\r\n\r\n继续只会请求系统卸载，素材仍未核验。是否仍要弹出？";
        if (MessageBox.Show(owner, prompt, "确认安全弹出", MessageBoxButtons.YesNo,
            text == "" ? MessageBoxIcon.Question : MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return null;
        return new EjectConfirmation(disk, text);
    }

    internal bool VerifyNotice(DiskItem current, StringBuilder log)
    {
        string latest = Read(current);
        if (latest == null) { log.AppendLine(EjectDiagnostics.MaterialUnreadable); return false; }
        // 共享提示包含所有待核验项的清单标识，不能截断为前三项或忽略变为空串。
        if (!String.Equals(latest, notice, StringComparison.Ordinal))
        {
            log.AppendLine(EjectDiagnostics.MaterialChanged);
            return false;
        }
        if (latest != "") log.AppendLine("已确认继续弹出，素材仍未核验。");
        return true;
    }
}
