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

// MaDisX 睿存 · 窗体：磁盘选择、升级日志、详细信息、历史

// 统一使用设备历史标识。旧配置仅有“型号|容量”，只在唯一匹配时沿用。
internal static class DiskSelection
{
    internal static DiskItem FindUnique(List<DiskItem> disks, string key)
    {
        if (disks == null || string.IsNullOrWhiteSpace(key)) return null;
        DiskItem match = null;
        if(!key.StartsWith("SN:",StringComparison.OrdinalIgnoreCase))return null;
        DiskItem.MarkConflicts(disks);
        foreach (DiskItem d in disks)
        {
            if (d == null || !d.CanRemember || !String.Equals(d.HistoryKey,key,StringComparison.OrdinalIgnoreCase))continue;
            if (match != null) return null;
            match = d;
        }
        return match;
    }

    internal static string SingleNewDevice(List<DiskItem> previous, List<DiskItem> current)
    {
        string found = null;
        DiskItem.MarkConflicts(current);
        foreach (DiskItem d in current)
        {
            if (!d.CanEject) continue;
            if(!d.CanRemember) {
                if(!previous.Exists(delegate(DiskItem old){return old.ObservationKey==d.ObservationKey;}))return null;
                continue;
            }
            string key = d.HistoryKey;
            if (previous.Exists(delegate(DiskItem old) {
                return string.Equals(old.HistoryKey, key, StringComparison.OrdinalIgnoreCase);
            })) continue;
            if (found != null || FindUnique(current, key) != d) return null;
            found = key;
        }
        return found;
    }
}

// 旧版 -eject 多盘选择窗。此处只返回目标，由主窗再次确认。
class DiskPicker : Form
{
    readonly ListView lv = new ListView();
    readonly Label target = new Label();
    readonly Button ok = new Button();
    public DiskItem Chosen { get; private set; }

    public DiskPicker(List<DiskItem> items, DiskItem preselect, string title)
    {
        try { Icon = AppIconLoader.Get(); } catch { }
        Text = title;
        AutoScaleDimensions = new SizeF(6F, 13F);
        AutoScaleMode = AutoScaleMode.Font;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        UIUtil.FitToScreen(this);
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(600, 330);
        Font = new Font("Microsoft YaHei UI", 9f);

        lv.Dock = DockStyle.Fill;
        lv.View = View.Details;
        lv.FullRowSelect = true;
        lv.MultiSelect = false;
        lv.CheckBoxes = false;
        lv.ShowItemToolTips = true;
        lv.HideSelection = false;
        lv.Columns.Add("磁盘", 65);
        lv.Columns.Add("盘符", 90);
        lv.Columns.Add("型号", 290);
        lv.Columns.Add("容量", 110, HorizontalAlignment.Right);
        lv.ClientSizeChanged += delegate
        {
            lv.Columns[2].Width = Math.Max(90, lv.ClientSize.Width -
                lv.Columns[0].Width - lv.Columns[1].Width - lv.Columns[3].Width - 6);
        };

        ListViewItem preferred = null;
        DiskItem remembered = DiskSelection.FindUnique(items, preselect == null ? null : preselect.HistoryKey);
        foreach (DiskItem it in items)
        {
            ListViewItem row = new ListViewItem(it.Number.ToString());
            row.SubItems.Add(it.DriveLabels);
            row.SubItems.Add(it.Model);
            row.SubItems.Add(it.SizeText);
            row.Tag = it;
            row.ToolTipText = it.Model+(it.CanRemember?"":" · 身份待核对，请核实盘符与容量");
            lv.Items.Add(row);
            if (it == remembered) preferred = row;
        }

        target.Dock = DockStyle.Bottom;
        target.Height = Font.Height * 2 + 16;
        target.Padding = new Padding(12, 4, 12, 4);
        target.TextAlign = ContentAlignment.MiddleLeft;
        target.AutoEllipsis = true;
        target.UseMnemonic = false;

        FlowLayoutPanel actions = new FlowLayoutPanel();
        actions.Dock = DockStyle.Bottom;
        actions.FlowDirection = FlowDirection.RightToLeft;
        actions.WrapContents = false;
        actions.AutoSize = true;
        actions.Padding = new Padding(8, 0, 8, 8);
        ok.Text = "下一步：确认弹出(&O)";
        ok.AutoSize = true;
        ok.MinimumSize = new Size(136, 32);
        ok.Enabled = false;
        ok.Click += delegate { Accept(); };
        Button cancel = new Button();
        cancel.Text = "取消";
        cancel.AutoSize = true;
        cancel.MinimumSize = new Size(80, 32);
        cancel.DialogResult = DialogResult.Cancel;
        actions.Controls.Add(ok);
        actions.Controls.Add(cancel);
        Controls.Add(lv);
        Controls.Add(target);
        Controls.Add(actions);
        AcceptButton = ok;
        CancelButton = cancel;

        lv.SelectedIndexChanged += delegate { UpdateTarget(); };
        lv.MouseDoubleClick += delegate(object sender, MouseEventArgs e)
        {
            ListViewItem row = lv.GetItemAt(e.X, e.Y);
            if (e.Button == MouseButtons.Left && row != null && row.Selected) Accept();
        };
        Shown += delegate
        {
            if (preferred != null)
            {
                preferred.Selected = true;
                preferred.Focused = true;
                preferred.EnsureVisible();
            }
            UpdateTarget();
            lv.Focus();
        };
    }

    DiskItem Selection
    {
        get { return lv.SelectedItems.Count == 1 ? lv.SelectedItems[0].Tag as DiskItem : null; }
    }

    void UpdateTarget()
    {
        DiskItem disk = Selection;
        ok.Enabled = disk != null;
        target.Text = disk == null
            ? (lv.Items.Count == 0 ? "没有可选磁盘" : "请选择一块磁盘，核对盘符和型号后继续。")
            : "弹出目标：磁盘 " + disk.Number + "  ·  " + disk.DriveLabels + "  ·  " +
                disk.SizeText + "  ·  " + disk.Model;
    }

    void Accept()
    {
        DiskItem disk = Selection;
        if (disk == null) return;
        Chosen = disk;
        DialogResult = DialogResult.OK;
        Close();
    }
}

class UpgradeLogForm : FamilyChangelogDialog
{
    public UpgradeLogForm(string path, string version) : base(path, "RayDisk 睿存", version)
    {
        try { Icon = AppIconLoader.Get(); } catch { }
        UIUtil.FitToScreen(this);
    }
}

// 磁盘详细信息窗口
class DiskInfoForm : Form
{
    public DiskInfoForm(string title, List<string[]> rows)
    {
        Text = title;
        AutoScaleDimensions = new SizeF(6F, 13F);
        AutoScaleMode = AutoScaleMode.Font;
        Size = new Size(800, 680);
        MinimumSize = new Size(640, 460);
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
        lv.MultiSelect = true;
        lv.CheckBoxes = true;
        lv.ShowItemToolTips = true;
        lv.GridLines = false;
        lv.Columns.Add("项目", 200, HorizontalAlignment.Left);
        lv.Columns.Add("值", 560, HorizontalAlignment.Left);
        foreach (string[] r in rows)
        {
            ListViewItem it = new ListViewItem(r[0]);
            it.SubItems.Add(r[1]);
            it.ToolTipText = r[0] + "  " + r[1];
            if (r[1].Length == 0)
            {
                it.Font = new Font(lv.Font, FontStyle.Bold);
            }
            lv.Items.Add(it);
        }
        // 保留标题的粗体，文字颜色继承列表，确保深浅色切换后可读。
        UIUtil.AutoFit(lv, 820);

        Panel bottom = new Panel();
        bottom.Dock = DockStyle.Bottom;
        bottom.Height = 46;
        bottom.BackColor = ThemeManager.Surface;

        Button copy = new Button();
        copy.Text = "复制全部";
        copy.Size = new Size(100, 28);
        copy.Location = new Point(12, 9);
        copy.Click += delegate
        {
            StringBuilder sb = new StringBuilder();
            foreach (string[] r in rows)
                sb.AppendLine(r[1].Length == 0 ? r[0] : (r[0] + "：" + r[1]));
            FamilyClipboard.CopyButton(copy,sb.ToString());
        };
        bottom.Controls.Add(copy);

        Label hint = new Label();
        hint.Text = "出厂日期由厂商写入标签，固件通常不提供；可用序列号到官网查询。";
        hint.ForeColor = ThemeManager.SubText;
        hint.Tag = "theme-muted";
        hint.AutoSize = true;
        hint.Location = new Point(124, 16);
        bottom.Controls.Add(hint);

        Button close = new Button();
        close.Text = "关闭";
        close.Size = new Size(84, 28);
        close.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        close.DialogResult = DialogResult.Cancel;
        bottom.Controls.Add(close);
        UIUtil.FitFooter(bottom, hint, copy, close);
        CancelButton = close;

        Controls.Add(lv);
        Controls.Add(bottom);
    }
}

// 列表列宽自适应（避免出现大量省略号）
static class UIUtil
{
    // 在 WinForms 完成字体自动缩放后重新约束弹窗，避免底栏落在任务栏下方。
    public static void FitToScreen(Form dialog)
    {
        dialog.Load += delegate
        {
            Rectangle wa = Screen.FromControl(dialog).WorkingArea;
            dialog.MinimumSize = new Size(Math.Min(dialog.MinimumSize.Width, wa.Width), Math.Min(dialog.MinimumSize.Height, wa.Height));
            int w = Math.Min(dialog.Width, wa.Width), h = Math.Min(dialog.Height, wa.Height);
            dialog.Bounds = new Rectangle(Math.Max(wa.Left, Math.Min(dialog.Left, wa.Right - w)),
                Math.Max(wa.Top, Math.Min(dialog.Top, wa.Bottom - h)), w, h);
        };
    }

    // 说明区和右侧操作区按实际字体分配空间，优先保留按钮的完整文字。
    public static void FitFooter(Panel bar, Label hint, Button left, params Button[] actions)
    {
        if (hint != null)
        {
            hint.AutoSize = false;
            hint.UseMnemonic = false;
            hint.TextAlign = ContentAlignment.MiddleLeft;
        }
        bool arranging = false;
        EventHandler arrange = delegate
        {
            if (arranging || bar.ClientSize.Width < 320) return;
            arranging = true;
            try
            {
                int start = 12, end = bar.ClientSize.Width - 12;
                int line = Math.Max(36, bar.Font.Height + 14);
                if (left != null)
                {
                    left.SetBounds(start, 0, Math.Max(left.Width, TextRenderer.MeasureText(left.Text, left.Font).Width + 24), line);
                    start = left.Right + 12;
                }
                foreach (Button b in actions)
                {
                    int w = Math.Max(b.Width, TextRenderer.MeasureText(b.Text, b.Font).Width + 24);
                    b.SetBounds(end - w, 0, w, line);
                    end = b.Left - 8;
                }
                int room = end - start;
                bool above = hint != null && room < bar.Font.Height * 12;
                if (above) room = bar.ClientSize.Width - 24;
                int textH = hint == null ? 0 : hint.GetPreferredSize(new Size(Math.Max(1, room), 0)).Height + 4;
                int h = (above ? textH + 6 + line : Math.Max(textH, line)) + 16;
                if (bar.Height != h)
                {
                    bar.Height = h;
                    // 改高可能发生在父窗体的一次 Dock 布局内，结束后再对齐底边。
                    if (bar.IsHandleCreated) bar.BeginInvoke((Action)delegate
                    {
                        if (!bar.IsDisposed && bar.Parent != null) bar.Parent.PerformLayout();
                    });
                }
                int top = above ? h - line - 8 : (h - line) / 2;
                if (left != null) left.Top = top;
                foreach (Button b in actions) b.Top = top;
                if (hint != null) hint.SetBounds(above ? 12 : start, 8, room, above ? textH : h - 16);
            }
            finally { arranging = false; }
        };
        bar.ClientSizeChanged += arrange;
        bar.FontChanged += arrange;
        arrange(bar, EventArgs.Empty);
    }

    public static void AutoFit(ListView lv, int maxCol)
    {
        if (!lv.IsHandleCreated)
        {
            lv.HandleCreated += delegate { AutoFit(lv, maxCol); };
            return;
        }
        foreach (ColumnHeader c in lv.Columns)
        {
            int w = Math.Max(c.Width, TextRenderer.MeasureText(c.Text, lv.Font).Width + 30);
            int lead = lv.CheckBoxes && c.Index == 0 ? 24 : 0;
            foreach (ListViewItem it in lv.Items)
            {
                if (c.Index >= it.SubItems.Count) continue;
                int tw = TextRenderer.MeasureText(it.SubItems[c.Index].Text, lv.Font).Width + 24 + lead;
                if (tw > w) w = tw;
            }
            if (w > maxCol) w = maxCol;
            c.Width = w;
        }
    }
}

// A selected row is never a trust decision. Only an exact unique D02 identity is editable.
class HistoryForm : Form
{
    readonly ListView lv=new ListView{HideSelection=false,AccessibleName="设备历史，选中行后按空格切换信任"};
    readonly List<DeviceRegistry.Dev> recs;
    readonly HashSet<string> eligible=new HashSet<string>(StringComparer.Ordinal);
    readonly Dictionary<string,bool> pending=new Dictionary<string,bool>();
    readonly HashSet<DeviceRegistry.Dev> chosen=new HashSet<DeviceRegistry.Dev>();
    readonly TextBox search=new TextBox{AccessibleName="按名称、型号、在线或离线查找"};
    readonly Label summary=new Label{AutoSize=true,Padding=new Padding(6,6,0,0)};
    readonly Button add=new Button(),remove=new Button(),save=new Button();
    bool filtering,onlyPending;
    readonly Button pendingView=new Button(),undo=new Button();
    readonly Label changes=new Label{AutoSize=true,Padding=new Padding(6,6,0,0)};
    readonly HashSet<string> repeated=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    string ReadOnlyReason(DeviceRegistry.Dev d){
        if(repeated.Contains(d.Key))return "重复身份";
        if((d.Key??"").StartsWith("TEMP:",StringComparison.OrdinalIgnoreCase))return "临时身份";
        if(!(d.Key??"").StartsWith("SN:",StringComparison.OrdinalIgnoreCase))return "旧记录";
        return "序列号待核对";
    }

    static HashSet<string> Unique(List<DeviceRegistry.Dev> records)
    {
        var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicates=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var d in records)if(!unique.Add(d.Key))duplicates.Add(d.Key);
        var result=new HashSet<string>();
        foreach(var d in records){
            var disk=new DiskItem{Serial=d.Serial};
            if(disk.SerialKey.Length>0&&disk.SerialKey==d.Key&&!duplicates.Contains(d.Key))result.Add(d.Key);
        }
        return result;
    }
    public HistoryForm(string title, List<DeviceRegistry.Dev> list)
    {
        recs=list;
        eligible=Unique(list);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var record in list)if(!seen.Add(record.Key))repeated.Add(record.Key);
        Text = title;
        AutoScaleMode = AutoScaleMode.None;
        Size = new Size(1320, 800);
        MinimumSize = new Size(860, 440);
        StartPosition = FormStartPosition.CenterParent;
        UIUtil.FitToScreen(this);
        MinimizeBox = false;
        ShowInTaskbar = false;
        Font = new Font("Microsoft YaHei UI", 9f);
        try { Icon = AppIconLoader.Get(); } catch { }

        lv.Dock = DockStyle.Fill;
        lv.View = View.Details;
        lv.FullRowSelect = true;
        lv.ShowItemToolTips = true;
        lv.Columns.Add("信任",100);
        lv.Columns.Add("设备名称",150);
        lv.Columns.Add("型号",162);
        lv.Columns.Add("状态",70);
        lv.Columns.Add("序列号 / 只读原因",157);
        lv.Columns.Add("容量",90);
        lv.Columns.Add("最近插入",165);
        lv.Columns.Add("最近拔出",165);
        lv.Columns.Add("本次时长",100);
        lv.Columns.Add("累计时长",110);
        lv.Columns.Add("次数",60);
        var top=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,Padding=new Padding(8)};
        search.Width=250;
        var clear=new Button{AutoSize=true,Text="清空"};
        clear.Click+=delegate{search.Clear();search.Focus();};
        top.Controls.AddRange(new Control[]{new Label{Text="名称、型号或在线状态",AutoSize=true,Padding=new Padding(0,6,4,0)},search,clear,summary});
        var scopeBar=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,Padding=new Padding(8,0,8,6)};
        pendingView.AutoSize=undo.AutoSize=true;
        undo.Text="撤销本行更改";
        scopeBar.Controls.AddRange(new Control[]{pendingView,undo,changes});
        pendingView.Click+=delegate{
            onlyPending=!onlyPending;
            search.Enabled=clear.Enabled=!onlyPending;
            Filter();
            if(onlyPending&&lv.Items.Count>0)lv.Focus();else if(onlyPending)pendingView.Focus();else search.Focus();
        };
        undo.Click+=delegate{
            if(lv.SelectedItems.Count!=1)return;
            var item=lv.SelectedItems[0];
            var record=(DeviceRegistry.Dev)item.Tag;
            Set(item,record.White);RefreshPending();
        };
        var bottom=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,Padding=new Padding(8),FlowDirection=FlowDirection.RightToLeft};
        var close=new Button{Text="取消",DialogResult=DialogResult.Cancel};
        save.Tag="theme-primary";
        foreach(Button b in new[]{close,save,remove,add}){b.AutoSize=true;b.Height=36;bottom.Controls.Add(b);}
        var hint=new Label{Text="点信任列或按空格切换。批量仅改可见选中行，保存包含全部待改。信任后停止行为记录。",AutoSize=true,Padding=new Padding(6,6,0,0)};
        bottom.Controls.Add(hint);
        CancelButton=close;KeyPreview=true;
        KeyDown+=delegate(object sender,KeyEventArgs e){
            if(e.KeyData==(Keys.Control|Keys.F)){if(onlyPending)pendingView.PerformClick();search.Focus();search.SelectAll();e.SuppressKeyPress=true;}
        };
        lv.ItemSelectionChanged+=delegate(object sender,ListViewItemSelectionChangedEventArgs e){
            if(filtering)return;
            var record=(DeviceRegistry.Dev)e.Item.Tag;
            if(e.IsSelected)chosen.Add(record);else chosen.Remove(record);
            Counts();
        };
        lv.MouseClick+=delegate(object sender,MouseEventArgs e){
            var hit=lv.HitTest(e.Location);
            if(e.Button==MouseButtons.Left&&hit.Item!=null&&hit.SubItem==hit.Item.SubItems[0])Flip(hit.Item);
        };
        lv.KeyDown+=delegate(object sender,KeyEventArgs e){
            if(e.KeyCode==Keys.Space){e.SuppressKeyPress=true;if(lv.FocusedItem!=null)Flip(lv.FocusedItem);}
        };
        search.TextChanged+=delegate{Filter();};
        add.Click+=delegate{Batch(true);};remove.Click+=delegate{Batch(false);};
        save.Click+=delegate{Apply();};
        Controls.Add(lv);Controls.Add(bottom);Controls.Add(scopeBar);Controls.Add(top);
        Shown+=delegate{Filter();search.Focus();};
    }
    bool Value(DeviceRegistry.Dev r){bool value;return pending.TryGetValue(r.Key,out value)?value:r.White;}
    string Mark(DeviceRegistry.Dev r){
        if(!eligible.Contains(r.Key))return "只读";
        return (Value(r)?"☑ 信任":"☐ 未信任")+(pending.ContainsKey(r.Key)?" *":"");
    }
    void Filter()
    {
        var words=search.Text.Split(new[]{' ','　','\t'},StringSplitOptions.RemoveEmptyEntries);
        var previous=lv.FocusedItem;
        int cursor=previous==null?0:previous.Index;
        object record=previous==null?null:previous.Tag;
        ListViewItem keep=null;
        filtering=true;lv.BeginUpdate();
        try{
            lv.Items.Clear();
            foreach(var d in recs){
                string status=d.Present?"在线":"离线";
                string text=d.Name+" "+d.Model+" "+d.Serial;
                if(onlyPending?!pending.ContainsKey(d.Key):Array.Exists(words,w=>(w=="在线"||w=="离线")?w!=status:text.IndexOf(w,StringComparison.OrdinalIgnoreCase)<0))continue;
                string sn=eligible.Contains(d.Key)?d.Serial:ReadOnlyReason(d);
                var row=new ListViewItem(new[]{Mark(d),d.Name.Length>0?d.Name:"（无卷标）",d.Model,status,sn,DiskItem.FmtSize(d.Size),
                    d.LastIn.Length==0?"—":d.LastIn,d.Open?"—":d.LastOut,Dur(d.LastSec),Dur(d.TotalSec),d.Count.ToString()});
                row.Tag=d;row.ToolTipText=d.Name+"  "+d.Model+"  "+sn+"  "+status;
                lv.Items.Add(row);row.Selected=chosen.Contains(d);if(d==record)keep=row;
            }
        }finally{lv.EndUpdate();filtering=false;}
        if(lv.Items.Count>0){
            var target=keep??lv.Items[Math.Max(0,Math.Min(cursor,lv.Items.Count-1))];
            target.Focused=true;target.EnsureVisible();
        }
        Counts();
    }
    void Counts()
    {
        int plus=0,minus=0;
        foreach(ListViewItem item in lv.SelectedItems){
            var d=(DeviceRegistry.Dev)item.Tag;
            if(eligible.Contains(d.Key)){if(Value(d))minus++;else plus++;}
        }
        changes.Text=String.Format("全部待改 {0}　当前隐藏 {1}",pending.Count,HiddenCount());
        pendingView.Text=onlyPending?(pending.Count==0?"无待改，恢复原筛选":"恢复原筛选"):"只看待改";
        pendingView.Enabled=onlyPending||pending.Count>0;
        undo.Enabled=lv.SelectedItems.Count==1&&pending.ContainsKey(((DeviceRegistry.Dev)lv.SelectedItems[0].Tag).Key);
        summary.Text=String.Format("显示 {0} / {1}　当前已选 {2}　可操作 {3}",lv.Items.Count,recs.Count,lv.SelectedItems.Count,plus+minus);
        add.Enabled=plus>0;remove.Enabled=minus>0;save.Enabled=pending.Count>0;
        add.Text="信任选中 "+plus+" 台";remove.Text="取消信任 "+minus+" 台";save.Text="核对并保存 "+pending.Count+" 台";
    }
    int HiddenCount(){
        int visible=0;
        foreach(ListViewItem row in lv.Items)if(pending.ContainsKey(((DeviceRegistry.Dev)row.Tag).Key))visible++;
        return pending.Count-visible;
    }
    protected override void OnFormClosing(FormClosingEventArgs e){
        base.OnFormClosing(e);
        if(e.Cancel||(e.CloseReason!=CloseReason.UserClosing&&e.CloseReason!=CloseReason.None)||DialogResult==DialogResult.OK||pending.Count==0)return;
        int hidden=HiddenCount();
        if(pending.Count==1&&hidden==0)return;
        using(var d=new Form{Name="discardTrust",Text="还有未保存的信任更改",Font=Font,
            FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false,
            StartPosition=FormStartPosition.CenterParent,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink}){
            var column=new TableLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Padding=new Padding(18),ColumnCount=1,RowCount=2};
            var message=new Label{Name="pendingCount",AutoSize=true,Margin=new Padding(6,6,6,18),Text=
                "待改 "+pending.Count+" 台，其中当前筛选隐藏 "+hidden+" 台。\r\n放弃后不会保存这些更改。"};
            var bar=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Anchor=AnchorStyles.Right};
            var stay=new Button{Name="stay",Text="继续核对",AutoSize=true,Tag="theme-primary",Padding=new Padding(12,5,12,5),DialogResult=DialogResult.Cancel};
            var leave=new Button{Name="discard",Text="放弃更改",AutoSize=true,Padding=new Padding(12,5,12,5),DialogResult=DialogResult.OK};
            bar.Controls.Add(stay);bar.Controls.Add(leave);
            column.Controls.Add(message,0,0);column.Controls.Add(bar,0,1);
            d.Controls.Add(column);d.CancelButton=stay;d.AcceptButton=stay;
            ThemeManager.Apply(d);
            if(d.ShowDialog(this)!=DialogResult.OK){
                e.Cancel=true;DialogResult=DialogResult.None;
            }
        }
    }
    void Set(ListViewItem item,bool value){
        var d=(DeviceRegistry.Dev)item.Tag;
        if(!eligible.Contains(d.Key))return;
        if(value==d.White)pending.Remove(d.Key);else pending[d.Key]=value;
        item.Text=Mark(d);
    }
    void RefreshPending(){
        if(!onlyPending){Counts();return;}
        Filter();
        if(lv.Items.Count==0)pendingView.Focus();else lv.Focus();
    }
    void Flip(ListViewItem item){Set(item,!Value((DeviceRegistry.Dev)item.Tag));RefreshPending();}
    void Batch(bool value){foreach(ListViewItem item in lv.SelectedItems)Set(item,value);RefreshPending();}
    string Review(){
        var plus=new List<string>();var minus=new List<string>();
        foreach(var d in recs)if(pending.ContainsKey(d.Key))
            (Value(d)?plus:minus).Add(d.Name+" · "+d.Model+" · "+d.Serial+" · "+(d.Present?"在线":"离线"));
        return "新增信任 "+plus.Count+" 台（停止行为记录）\r\n"+String.Join("\r\n",plus.ToArray())+
            "\r\n\r\n移除信任 "+minus.Count+" 台（恢复行为记录）\r\n"+String.Join("\r\n",minus.ToArray());
    }
    bool Confirm(string message){
        using(var dialog=new Form{Text="核对全部更改，含已筛掉的设备",Size=new Size(690,450),StartPosition=FormStartPosition.CenterParent,ShowInTaskbar=false}){
            var body=new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill,Text=message};
            var cancel=new Button{Text="取消",DialogResult=DialogResult.Cancel,AutoSize=true};
            var yes=new Button{Text="确认保存 "+pending.Count+" 台",DialogResult=DialogResult.OK,AutoSize=true};
            var bar=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,FlowDirection=FlowDirection.RightToLeft,Padding=new Padding(8)};
            bar.Controls.AddRange(new Control[]{cancel,yes});
            dialog.CancelButton=cancel;dialog.Controls.Add(body);dialog.Controls.Add(bar);
            ThemeManager.Apply(dialog);return dialog.ShowDialog(this)==DialogResult.OK;
        }
    }
    internal bool Commit(Func<string,bool> confirm,Func<List<DeviceRegistry.Dev>> load,Func<List<DeviceRegistry.Dev>,bool> write){
        if(pending.Count==0||!confirm(Review()))return false;
        var latest=load();var valid=Unique(latest);
        foreach(var d in recs)if(pending.ContainsKey(d.Key)){
            var current=DeviceRegistry.Find(latest,d.Key);
            if(!valid.Contains(d.Key)||current==null||current.White!=d.White||current.Serial!=d.Serial||current.Model!=d.Model||current.Size!=d.Size)
                throw new InvalidOperationException("设备记录已变化，请重新打开历史核对。");
        }
        foreach(var d in latest)if(pending.ContainsKey(d.Key)){d.White=pending[d.Key];d.Ack=true;}
        return write(latest);
    }
    void Apply(){
        try{
            if(Commit(Confirm,delegate{return DeviceRegistry.LoadDevices(true);},delegate(List<DeviceRegistry.Dev> list){
                if(!DeviceRegistry.SaveDevices(list))throw new InvalidOperationException(DeviceRegistry.LastError);
                return true;
            }))DialogResult=DialogResult.OK;
        }catch(InvalidOperationException ex){MessageBox.Show(this,ex.Message,"未保存",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
    }
    static string Dur(long sec)
    {
        if (sec <= 0) return "—";
        long h = sec / 3600, m = (sec % 3600) / 60, s = sec % 60;
        if (h > 0) return h + " 时 " + m + " 分";
        if (m > 0) return m + " 分 " + s + " 秒";
        return s + " 秒";
    }
}
// 新设备提醒：勾选要加入白名单的设备
