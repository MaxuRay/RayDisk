using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Management;
using Microsoft.Win32.SafeHandles;

// MaDisX 睿存 · 窗体：新设备提醒、白名单、行为记录

class TrustForm : Form
{
    public List<DeviceRegistry.Dev> Selected = new List<DeviceRegistry.Dev>();
    CheckedListBox box = new CheckedListBox();

    public TrustForm(string title, List<DeviceRegistry.Dev> fresh)
    {
        try { Icon = AppIconLoader.Get(); } catch { }
        Text = title;
        AutoScaleMode = AutoScaleMode.None;
        Size = new Size(560, 340);
        MinimumSize = new Size(460, 260);
        StartPosition = FormStartPosition.CenterParent;
        UIUtil.FitToScreen(this);
        MinimizeBox = false;
        ShowInTaskbar = false;
        Font = new Font("Microsoft YaHei UI", 9f);

        Label tip = new Label();
        tip.Text = "勾选可信设备，点击“加入白名单”。\n睿存会在后台记录未加入白名单设备的文件改动。";
        tip.AutoSize = false;
        tip.Dock = DockStyle.Top;
        tip.Height = Font.Height * 2 + 22;
        tip.Padding = new Padding(10, 8, 10, 0);

        Action fitTip = delegate {
            int width = Math.Max(80, ClientSize.Width - tip.Padding.Horizontal - 8);
            int h = TextRenderer.MeasureText(tip.Text, tip.Font, new Size(width, Int32.MaxValue), TextFormatFlags.WordBreak).Height;
            tip.Height = h + tip.Padding.Vertical + 10;
        };
        ClientSizeChanged += delegate { fitTip(); };
        tip.FontChanged += delegate { fitTip(); };
        fitTip();
        box.HorizontalScrollbar = true;
        box.Dock = DockStyle.Fill;
        box.CheckOnClick = true;
        foreach (DeviceRegistry.Dev r in fresh)
            box.Items.Add((r.Name.Length == 0 ? "（无卷标）" : r.Name) + "  |  " + r.Model + "  |  " + DiskItem.FmtSize(r.Size), false);

        Panel bottom = new Panel();
        bottom.Dock = DockStyle.Bottom;
        bottom.Height = 50;
        Button ok = new Button();
        ok.Text = "加入白名单";
        ok.Size = new Size(110, 30);
        ok.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        Button skip = new Button();
        skip.Text = "暂不处理";
        skip.Size = new Size(94, 30);
        skip.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        skip.DialogResult = DialogResult.Cancel;
        bottom.Controls.Add(ok);
        bottom.Controls.Add(skip);
        UIUtil.FitFooter(bottom, null, null, skip, ok);
        CancelButton = skip;
        ok.Click += delegate
        {
            Selected.Clear();
            for (int i = 0; i < box.Items.Count; i++)
                if (box.GetItemChecked(i)) Selected.Add(fresh[i]);
            DialogResult = DialogResult.OK;
        };

        Controls.Add(box);
        Controls.Add(bottom);
        Controls.Add(tip);
    }
}

// 白名单管理（独立窗口，可从历史设备中勾选）
class WhitelistForm : Form
{
    ListView lv = new ListView();
    List<DeviceRegistry.Dev> recs;
    ToolStripStatusLabel lbl = new ToolStripStatusLabel();

    public WhitelistForm(string title)
    {

        Text = title;
        AutoScaleMode = AutoScaleMode.None;
        Size = new Size(1180, 720);
        MinimumSize = new Size(880, 480);
        StartPosition = FormStartPosition.CenterParent;
        UIUtil.FitToScreen(this);
        MinimizeBox = false;
        ShowInTaskbar = false;
        Font = new Font("Microsoft YaHei UI", 9f);
        try { Icon = AppIconLoader.Get(); } catch { }

        recs = DeviceRegistry.LoadDevices();

        Label tip = new Label();
        tip.Dock = DockStyle.Top;
        tip.UseMnemonic = false;
        tip.ClientSizeChanged += delegate
        {
            if (tip.Width < 100) return;
            int h = tip.GetPreferredSize(new Size(tip.Width, 0)).Height + 10;
            if (tip.Height != h) tip.Height = h;
        };
        tip.Padding = new Padding(12, 8, 12, 0);
        tip.Text = "在设置中开启本次设备历史后，可在此选择可信设备。文件活动记录需单独开启，可信盘不记录。在线状态以上次记录为准。先保存信任，再选中单行导出在线设备。";

        lv.Dock = DockStyle.Fill;
        lv.View = View.Details;
        lv.FullRowSelect = true;
        lv.ShowItemToolTips = true;
        lv.CheckBoxes = true;
        lv.Columns.Add("设备名称", 130, HorizontalAlignment.Left);
        lv.Columns.Add("型号", 200, HorizontalAlignment.Left);
        lv.Columns.Add("容量", 80, HorizontalAlignment.Right);
        lv.Columns.Add("状态", 60, HorizontalAlignment.Center);
        lv.Columns.Add("最近插入", 135, HorizontalAlignment.Left);
        lv.Columns.Add("累计时长", 85, HorizontalAlignment.Right);
        lv.Columns.Add("次数", 56, HorizontalAlignment.Right);
        var onlineRows = new List<ListViewItem>();
        foreach (DeviceRegistry.Dev r in recs)
        {
            if(!CanEdit(recs,r)) continue;
            ListViewItem it = new ListViewItem(r.Name.Length == 0 ? "（无卷标）" : r.Name);
            it.SubItems.Add(r.Model);
            it.SubItems.Add(DiskItem.FmtSize(r.Size));
            it.SubItems.Add(r.Present ? "在线" : "离线");
            it.SubItems.Add(r.LastIn.Length == 0 ? "—" : r.LastIn);
            it.SubItems.Add(Dur(r.TotalSec));
            it.SubItems.Add(r.Count.ToString());
            it.Checked = r.White;
            it.Tag = r;
            it.ToolTipText = r.Name + "  " + r.Model + Environment.NewLine + "序列号：" + (r.Serial.Length == 0 ? "（无）" : r.Serial);
            if (r.Present)
            {
                onlineRows.Add(it);
                if (!SystemInformation.HighContrast) it.ForeColor = MainForm.GoodTone();
            }
            lv.Items.Add(it);
        }
        lv.ForeColorChanged += delegate
        {
            if (lv.IsDisposed || lv.Disposing) return;
            foreach (ListViewItem row in onlineRows)
                row.ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : MainForm.GoodTone();
        };
        lv.ItemChecked += delegate { UpdateCount(); };

        Panel bottom = new Panel();
        bottom.Dock = DockStyle.Bottom;
        bottom.Height = 56;

        Button all = new Button();
        all.Text = "全选";
        all.Size = new Size(64, 28);
        all.Anchor = AnchorStyles.Top | AnchorStyles.Right;

        Button none = new Button();
        none.Text = "全不选";
        none.Size = new Size(70, 28);
        none.Anchor = AnchorStyles.Top | AnchorStyles.Right;

        Button save = new Button();
        save.Text = "保存";
        save.Size = new Size(84, 28);
        save.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        save.DialogResult = DialogResult.None;

        Button close = new Button();
        close.Text = "关闭";
        close.Size = new Size(84, 28);
        close.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        close.DialogResult = DialogResult.Cancel;

        bottom.Controls.Add(all);
        bottom.Controls.Add(none);
        bottom.Controls.Add(save);
        bottom.Controls.Add(close);

        StatusStrip st = new StatusStrip();
        st.Dock = DockStyle.Bottom;
        lbl.Text = "";
        st.Items.Add(lbl);

        var export=new Button{Text="导出可信设备…",Enabled=false};
        bottom.Controls.Add(export);
        Action updateExport=delegate {
            var item=lv.SelectedItems.Count==1?lv.SelectedItems[0]:null;
            var owner=Owner as MainForm;
            var d=item==null?null:item.Tag as DeviceRegistry.Dev;
            export.Enabled=owner!=null && d!=null && item.Checked && Exchange.Trusted(recs,d) &&
                Exchange.Device(recs,d,owner.CurrentInventory)!=null;
        };
        var availability=new System.Windows.Forms.Timer{Interval=1200};
        availability.Tick+=delegate{updateExport();};
        Shown+=delegate{availability.Start();updateExport();};
        Disposed+=delegate{availability.Dispose();};
        lv.SelectedIndexChanged+=delegate{updateExport();};
        lv.ItemChecked+=delegate{updateExport();};
        export.Click+=delegate {
            if(lv.SelectedItems.Count!=1)return;
            var row=lv.SelectedItems[0];
            var selected=row.Tag as DeviceRegistry.Dev;
            if(!row.Checked || !Exchange.Trusted(recs,selected))return;
            try {
                var path=Exchange.Choose(this,"向睿序导出所选可信设备的唯一序列号（敏感）","RayDisk-device.json","json");
                if(path==null)return;
                var live=MainForm.EnumerateDisks();
                byte[] data=Exchange.Device(DeviceRegistry.LoadDevices(true),selected,live);
                if(data==null)throw new IOException("设备未连接、身份冲突、信息不完整或信任已变化。请刷新后重新核对。");
                Exchange.SaveNew(path,data);
                MessageBox.Show(this,"已保存。请在睿序中手动选择此文件，导入后妥善保管或删除。",AppInfo.Product);
            } catch(Exception ex) {MessageBox.Show(this,"未导出。"+ex.Message,AppInfo.Product);}
        };
        UIUtil.FitFooter(bottom, null, export, close, save, none, all);
        UIUtil.AutoFit(lv, 520);
        save.Tag = "theme-primary";
        CancelButton = close;
        AcceptButton = save;

        all.Click += delegate { SetAll(true); };
        none.Click += delegate { SetAll(false); };
        save.Click += delegate { Apply(); };

        Controls.Add(lv);
        Controls.Add(st);
        Controls.Add(bottom);
        Controls.Add(tip);
        UpdateCount();
    }


    void SetAll(bool v)
    {
        foreach (ListViewItem it in lv.Items) it.Checked = v;
        UpdateCount();
    }

    void UpdateCount()
    {
        int on = 0, total = 0;
        foreach (ListViewItem it in lv.Items) { total++; if (it.Checked) on++; }
        lbl.Text = "已信任 " + on + " / " + total + " 台设备";
    }

    internal static bool CanEdit(List<DeviceRegistry.Dev> records,DeviceRegistry.Dev r)
    {
        var disk=new DiskItem{Serial=r.Serial};
        return disk.SerialKey!="" && disk.SerialKey==r.Key && r.Size>0 && !String.IsNullOrWhiteSpace(r.Model) &&
            records.FindAll(x=>String.Equals(x.Key,r.Key,StringComparison.OrdinalIgnoreCase)).Count==1;
    }

    void Apply()
    {
        List<DeviceRegistry.Dev> all = DeviceRegistry.LoadDevices();
        foreach (ListViewItem it in lv.Items)
        {
            DeviceRegistry.Dev r = it.Tag as DeviceRegistry.Dev;
            if (r == null) continue;
            DeviceRegistry.Dev x = DeviceRegistry.Find(all, r.Key);
            if(x==null || !CanEdit(all,x) || x.Model!=r.Model || x.Size!=r.Size || x.Serial!=r.Serial || x.White!=r.White) {
                MessageBox.Show(this,"记录已变化，未保存。请重新打开白名单核对。"); return;
            }
            x.White = it.Checked;
            x.Ack = true;
        }
        if(DeviceRegistry.SaveDevices(all))DialogResult=DialogResult.OK;
        else MessageBox.Show(this,DeviceRegistry.LastError,"未保存",MessageBoxButtons.OK,MessageBoxIcon.Warning);
    }

    static string Dur(long sec)
    {
        if (sec <= 0) return "—";
        long h = sec / 3600, m = (sec % 3600) / 60;
        if (h > 0) return h + " 时 " + m + " 分";
        if (m > 0) return m + " 分";
        return sec + " 秒";
    }
}
// 非白名单设备行为记录
class ActivityForm : Form
{
    public ActivityForm(string title, List<DeviceRegistry.Act> acts)
    {
        Text = title;
        AutoScaleMode = AutoScaleMode.None;
        Size = new Size(1280, 780);
        MinimumSize = new Size(820, 420);
        StartPosition = FormStartPosition.CenterParent;
        UIUtil.FitToScreen(this);
        MinimizeBox = false;
        ShowInTaskbar = false;
        Font = new Font("Microsoft YaHei UI", 9f);
        try { Icon = AppIconLoader.Get(); } catch { }

        ListView lv = new ListView();
        lv.Dock = DockStyle.Fill;
        lv.View = View.Details;
        lv.FullRowSelect = true;
        lv.ShowItemToolTips = true;
        lv.Columns.Add("时间", 140, HorizontalAlignment.Left);
        lv.Columns.Add("设备", 150, HorizontalAlignment.Left);
        lv.Columns.Add("动作", 60, HorizontalAlignment.Left);
        lv.Columns.Add("类型", 70, HorizontalAlignment.Left);
        lv.Columns.Add("大小", 80, HorizontalAlignment.Right);
        lv.Columns.Add("文件路径", 480, HorizontalAlignment.Left);
        foreach (DeviceRegistry.Act a in acts)
        {
            ListViewItem it = new ListViewItem(a.Time);
            it.SubItems.Add(a.Model);
            it.SubItems.Add(a.Action);
            it.SubItems.Add(a.Ext.Length == 0 ? "（无扩展名）" : a.Ext);
            it.SubItems.Add(DiskItem.FmtSize(a.Size));
            it.SubItems.Add(a.Path);
            it.ToolTipText = a.Path;
            lv.Items.Add(it);
        }

        Panel bottom = new Panel();
        bottom.Dock = DockStyle.Bottom;
        bottom.Height = 46;
        Label hint = new Label();
        hint.Text = "仅记录对设备的写入/改动（新建/修改/改名/删除）；读取/拷出方向需内核驱动，用户态无法捕获。";
        hint.ForeColor = Color.DimGray;
        hint.AutoSize = true;
        hint.Location = new Point(12, 15);
        bottom.Controls.Add(hint);
        Button close = new Button();
        close.Text = "关闭";
        close.Size = new Size(84, 28);
        close.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        close.DialogResult = DialogResult.Cancel;
        bottom.Controls.Add(close);
        UIUtil.FitFooter(bottom, hint, null, close);
        CancelButton = close;

        Controls.Add(lv);
        Controls.Add(bottom);
    }
}
// 桌面快捷方式创建（安全弹出入口），供界面按钮与 -makeshortcut 共用
