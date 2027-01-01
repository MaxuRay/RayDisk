using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Collections.Generic;

// Shared by MaCorX, MaSynX, MaFamily and MaDisX. No global renderer or theme configuration.
internal static class NumberStyle
{
    private static readonly float Scale = ReadScale();
    private static float ReadScale() { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f; }
    internal static int S(int n) { return (int)Math.Round(n * Scale); }
    internal static bool HC { get { return SystemInformation.HighContrast; } }
    internal static Color Ink { get { return HC ? SystemColors.WindowText : ThemeManager.Text; } }
    internal static Color Muted { get { return HC ? Ink : ThemeManager.IsDark ? Color.FromArgb(190,199,212) : ThemeManager.SubText; } }
    internal static Color Face { get { return HC ? SystemColors.Window : ThemeManager.Surface; } }
    internal static Color Base { get { return HC ? SystemColors.Window : ThemeManager.FormBack; } }
    internal static Color Input { get { return HC ? Face : ThemeManager.InputBack; } }
    internal static Color Edge { get { return HC ? Ink : ThemeManager.Mix(Face, Ink, 50); } }
    internal static Color Accent { get { return HC ? SystemColors.Highlight : ThemeManager.Accent; } }
    internal static void Box(Graphics g, Rectangle r, int radius, Color fill, Color edge)
    {
        if (r.Width<2 || r.Height<2) return;
        int d = Math.Min(2*radius, Math.Min(r.Width,r.Height));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (GraphicsPath path = new GraphicsPath())
        using (SolidBrush b = new SolidBrush(fill))
        using (Pen p = new Pen(edge))
        {
            path.AddArc(r.Left,r.Top,d,d,180,90);
            path.AddArc(r.Right-d,r.Top,d,d,270,90);
            path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);
            path.AddArc(r.Left,r.Bottom-d,d,d,90,90);
            path.CloseFigure();
            g.FillPath(b,path);
            g.DrawPath(p,path);
        }
    }
    internal static void Field(Graphics g, Rectangle rect, Color fill, bool focus, bool hover)
    {
        if (focus) Box(g,Rectangle.Inflate(rect,S(2),S(2)),S(11),Accent,Accent);
        Box(g,rect,S(9),fill,focus ? Base : hover ? Accent : Edge);
    }
}

internal sealed class NumberButton : Button, IThemeAware
{
    private bool hot, down;
    private readonly bool main;
    internal NumberButton(string label, bool primary)
    {
        Text = label;
        main = primary;
        DoubleBuffered = ResizeRedraw = true;
        Cursor = Cursors.Hand;
        UseMnemonic = false;
    }
    public void ApplyTheme(bool dark)
    {
        BackColor = Parent == null || Parent.BackColor.A < 255 ? NumberStyle.Face : Parent.BackColor;
        Invalidate();
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot=true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot=false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); down=e.Button==MouseButtons.Left; Invalidate(); }
    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); down=false; Invalidate(); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if(e.KeyCode==Keys.Space) {down=true; Invalidate();} }
    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); down=false; Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); down=false; Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width < 8 || Height < 8) return;
        e.Graphics.Clear(Parent is NumberCard ? NumberStyle.Face : BackColor);
        if (Parent != null && Parent.Tag as string == "theme-card" && !NumberStyle.HC)
        {
            // WinForms ButtonBase does not paint its transparent corners during WM_PRINT.
            GraphicsState saved=e.Graphics.Save();
            try
            {
                e.Graphics.TranslateTransform(-Left,-Top);
                using(var background=new PaintEventArgs(e.Graphics,Bounds)) InvokePaint(Parent,background);
            }
            finally { e.Graphics.Restore(saved); }
        }
        bool primary = main || Tag as string == "theme-primary";
        bool hc = NumberStyle.HC;
        Color ink = primary ? (hc ? SystemColors.HighlightText : ThemeManager.IsDark ? NumberStyle.Base : Color.White) : NumberStyle.Ink;
        Color fill = primary ? NumberStyle.Accent : hc ? NumberStyle.Face : ThemeManager.Refined ? ThemeManager.ButtonBack :
            ThemeManager.Mix(NumberStyle.Face,NumberStyle.Accent,ThemeManager.IsDark ? 13 : 8);
        if (!Enabled) {
            ink = hc ? SystemColors.GrayText : NumberStyle.Muted;
            fill = hc ? NumberStyle.Face : ThemeManager.ButtonBack;
        }
        else if (!hc && (hot || down))
            fill = ThemeManager.Mix(fill, primary ? (ThemeManager.IsDark ? Color.White : Color.Black) : NumberStyle.Accent, down ? 17 : 8);
        int pad = Math.Min(3, Math.Max(1,(Height-Font.Height-2)/2));
        Rectangle r = Rectangle.Inflate(ClientRectangle,-pad,-pad);
        r.Width--; r.Height--;
        int radius = Math.Min(NumberStyle.S(10), r.Height/3);
        Color edge = hc ? NumberStyle.Ink : hot && Enabled ? NumberStyle.Accent : primary && Enabled ? fill : ThemeManager.Mix(fill,NumberStyle.Ink,14);
        if (Focused && ShowFocusCues) {
            NumberStyle.Box(e.Graphics,Rectangle.Inflate(r,pad,pad),radius+pad,NumberStyle.Accent,NumberStyle.Accent);
            edge = NumberStyle.Base;
        }
        NumberStyle.Box(e.Graphics,r,radius,fill,edge);
        if (Text=="+" || Text=="−")
        {
            int cx=Width/2, cy=Height/2, l=NumberStyle.S(5);
            using (var p=new Pen(ink,Math.Max(1,NumberStyle.S(1))))
            {
                p.StartCap=p.EndCap=LineCap.Round;
                e.Graphics.DrawLine(p,cx-l,cy,cx+l,cy);
                if (Text=="+") e.Graphics.DrawLine(p,cx,cy-l,cx,cy+l);
            }
        }
        else TextRenderer.DrawText(e.Graphics,Text,Font,r,ink,TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding|TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
    }
}

// Leave parsing, keyboard input, range validation and mouse wheel to NumericUpDown.
// Clip only its stock arrow column, preserving the original editor and events.
internal sealed class NumberStep : Panel, IThemeAware
{
    internal readonly NumericUpDown ValueBox = new NumericUpDown();
    private readonly Panel clip = new Panel { TabIndex=0 };
    private readonly NumberButton minus = new NumberButton("−",false) { TabIndex=1 };
    private readonly NumberButton plus = new NumberButton("+",false) { TabIndex=2 };
    internal NumberStep(string title,int min,int max,int value)
    {
        AccessibleName=ValueBox.AccessibleName=title;
        minus.AccessibleName=title+"，减少"; plus.AccessibleName=title+"，增加";
        ValueBox.BorderStyle=BorderStyle.None;
        ValueBox.Minimum=min; ValueBox.Maximum=max;
        ValueBox.Value=Math.Max(min,Math.Min(max,value));
        ValueBox.TextAlign=HorizontalAlignment.Center;
        clip.Controls.Add(ValueBox);
        Controls.AddRange(new Control[]{clip,minus,plus});
        minus.Click+=delegate { if(ValueBox.Value>ValueBox.Minimum) ValueBox.DownButton(); };
        plus.Click+=delegate { if(ValueBox.Value<ValueBox.Maximum) ValueBox.UpButton(); };
        ValueBox.Enter+=delegate {Invalidate();};
        ValueBox.Leave+=delegate {Invalidate();};
        DoubleBuffered=ResizeRedraw=true;
        Size=GetPreferredSize(Size.Empty);
        ApplyTheme(ThemeManager.IsDark);
    }
    private static int S(int n) {return NumberStyle.S(n);}
    public override Size GetPreferredSize(Size available)
    {
        int h=Math.Max(S(34),Font.Height+S(15));
        int w=TextRenderer.MeasureText(ValueBox.Maximum.ToString(),Font).Width;
        return new Size(2*h+Math.Max(S(60),w+S(20)),h);
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (Width<=2*Height+S(20) || clip==null) return;
        minus.SetBounds(0,0,Height,Height);
        plus.SetBounds(Width-Height,0,Height,Height);
        int h=ValueBox.PreferredHeight;
        clip.SetBounds(Height+S(9),(Height-h)/2,Width-2*Height-S(18),h);
        int arrow=SystemInformation.VerticalScrollBarWidth;
        foreach(Control c in ValueBox.Controls) if (!(c is TextBoxBase)) arrow=c.Width;
        ValueBox.SetBounds(0,0,clip.Width+arrow,h);
    }
    public void ApplyTheme(bool dark)
    {
        BackColor=NumberStyle.Face;
        ValueBox.ForeColor=NumberStyle.Ink;
        clip.BackColor=ValueBox.BackColor=NumberStyle.Input;
        minus.ApplyTheme(dark);plus.ApplyTheme(dark);
        Invalidate(true);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var rect=new Rectangle(Height+S(3),S(3),Width-2*Height-S(6)-1,Height-S(6)-1);
        NumberStyle.Field(e.Graphics,rect,NumberStyle.Input,ValueBox.ContainsFocus,false);
    }
}

internal sealed class NumberCard : Panel, IThemeAware
{
    private readonly List<NumberStep> fields=new List<NumberStep>();
    private readonly List<Rectangle> labels=new List<Rectangle>();
    private readonly bool split;
    private readonly Font heading;
    private int rowHeight, columns;
    private static int S(int n) {return NumberStyle.S(n);}
    internal NumberCard(string title, bool twoColumns)
    {
        AccessibleRole=AccessibleRole.Grouping; AccessibleName=Text=title;
        split=twoColumns; DoubleBuffered=ResizeRedraw=true;
        heading=new Font("Microsoft YaHei UI",10.5f,FontStyle.Bold);
    }
    internal NumericUpDown Add(string title,int min,int max,int value)
    {
        var step=new NumberStep(title,min,max,value){TabIndex=fields.Count};
        fields.Add(step);Controls.Add(step);
        return step.ValueBox;
    }
    internal int Place(int x,int top,int width)
    {
        int pad=S(14), gap=S(28), head=Math.Max(S(36),heading.Height+S(10));
        int inner=width-2*pad;
        var size=fields[0].GetPreferredSize(Size.Empty);
        int nameWidth=0;
        foreach(var item in fields) nameWidth=Math.Max(nameWidth,TextRenderer.MeasureText(item.AccessibleName,Font).Width);
        columns=split && inner>=2*(size.Width+nameWidth+S(12))+gap ? 2 : 1;
        int col=(inner-(columns-1)*gap)/columns;
        int rows=(fields.Count+columns-1)/columns;
        bool stack=col<nameWidth+size.Width+S(10);
        rowHeight=size.Height+(stack ? Font.Height+S(10) : S(8));
        labels.Clear();
        for(int i=0;i<fields.Count;i++)
        {
            int l=pad+(i/rows)*(col+gap), y=head+(i%rows)*rowHeight;
            labels.Add(new Rectangle(l,y,stack ? col : col-size.Width-S(6),stack ? Font.Height+S(4) : rowHeight));
            fields[i].SetBounds(stack ? l : l+col-size.Width, y+rowHeight-size.Height-S(4),size.Width,size.Height);
        }
        SetBounds(x,top,width,head+rowHeight*rows+S(6));
        Invalidate();
        return Bottom;
    }
    public void ApplyTheme(bool dark)
    {
        BackColor=NumberStyle.Base;
        foreach(Control child in Controls)
        {
            var themed=child as IThemeAware;
            if(themed!=null) themed.ApplyTheme(dark);
            if(child is Label) {
                child.BackColor=NumberStyle.Face;
                child.ForeColor=(child.Tag as string)=="theme-muted"?NumberStyle.Muted:NumberStyle.Ink;
            }
        }
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        
        var g=e.Graphics;
        NumberStyle.Box(g,new Rectangle(1,1,Width-3,Height-3),S(14),NumberStyle.Face,NumberStyle.HC?NumberStyle.Ink:ThemeManager.Border);
        int h=labels.Count==0 ? S(36) : labels[0].Top;
        NumberStyle.Box(g,new Rectangle(S(15),(h-S(14))/2,S(3),S(14)),S(3),NumberStyle.Accent,NumberStyle.Accent);
        const TextFormatFlags flags=TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g,Text,heading,new Rectangle(S(24),0,Width-S(38),h),NumberStyle.Ink,flags);
        using (Pen pen=new Pen(ThemeManager.Mix(NumberStyle.Face,NumberStyle.Ink,11)))
        {
            for(int i=0;i<labels.Count;i++)
            {
                var r=labels[i];
                if (r.Top!=h) g.DrawLine(pen,r.Left,r.Top,fields[i].Right,r.Top);
                TextRenderer.DrawText(g,fields[i].AccessibleName,Font,r,NumberStyle.Ink,flags);
            }
        }
    }
    protected override void Dispose(bool disposing) { if(disposing)heading.Dispose(); base.Dispose(disposing); }
}
internal sealed class NumberRail : Control
{
    private readonly Panel view; private readonly Control content;
    private int grip=-1;
    private bool hot;
    internal NumberRail(Panel viewport, Control body)
    {
        view=viewport; content=body;
        TabStop=false; AccessibleRole=AccessibleRole.ScrollBar; AccessibleName="设置内容滚动条";
        DoubleBuffered=ResizeRedraw=true;
        body.LocationChanged += delegate { Invalidate(); };
        body.SizeChanged += delegate { Invalidate(); };
    }
    private int Limit { get { return Math.Max(0,content.Height-view.ClientSize.Height); } }
    private int Gap { get { return NumberStyle.S(7); } }
    private int Track { get { return Math.Max(1,Height-2*Gap); } }
    private int Thumb { get { return Math.Min(Track, Math.Max(NumberStyle.S(32),Track*view.ClientSize.Height/Math.Max(1,content.Height))); } }
    private int TopY { get { return Gap+(int)Math.Round((Track-Thumb)*(-content.Top/(double)Math.Max(1,Limit))); } }
    private void Go(int value) { view.AutoScrollPosition=new Point(0,Math.Max(0,Math.Min(Limit,value))); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button!=MouseButtons.Left) return;
        if (e.Y>=TopY && e.Y<TopY+Thumb) { grip=e.Y-TopY; Capture=true; Invalidate(); }
        else Go(-content.Top+(e.Y<TopY ? -1 : 1)*view.ClientSize.Height);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (grip>=0 && Capture)
            Go((int)Math.Round((e.Y-Gap-grip)*(double)Limit/Math.Max(1,Track-Thumb)));
    }
    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); grip=-1; Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot=true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot=false; Invalidate(); }
    protected override void OnMouseWheel(MouseEventArgs e) { Go(-content.Top-e.Delta*NumberStyle.S(48)/120); }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Limit==0) return;
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        int w=NumberStyle.S(hot || grip>=0 ? 7 : 5);
        int x=(Width-w)/2;
        Color rail=ThemeManager.Mix(BackColor,NumberStyle.Ink,10);
        Color thumb=grip>=0 ? NumberStyle.Accent : ThemeManager.Mix(BackColor,NumberStyle.Ink,hot ? 70 : 52);
        NumberStyle.Box(e.Graphics,new Rectangle(x,Gap,w,Track),w,rail,rail);
        NumberStyle.Box(e.Graphics,new Rectangle(x,TopY,w,Thumb),w,thumb,thumb);
    }
}



internal sealed class NumberViewport : Panel
{
    private readonly Panel clip=new Panel();
    internal readonly Panel View=new NumberCanvas { AutoScroll=true };
    private readonly NumberRail rail;
    private readonly Control body;
    private readonly Func<int,int> arrange;
    private bool busy;
    internal NumberViewport(Control content, Func<int,int> layout)
    {
        body=content; arrange=layout;
        body.Margin=Padding.Empty;
        rail=new NumberRail(View,body);
        View.Controls.Add(body); clip.Controls.Add(View);
        Controls.AddRange(new Control[] {clip,rail});
        View.Scroll+=delegate {rail.Invalidate();};
        body.SizeChanged+=delegate {Reflow();};
        VisibleChanged+=delegate {Reflow();};
        SizeChanged+=delegate {Reflow();};
        FontChanged+=delegate {Reflow();};
    }
    internal void Reflow()
    {
        if(busy || Width<120 || Height<60) return;
        busy=true;
        try
        {
            int bar=SystemInformation.VerticalScrollBarWidth;
            View.SetBounds(0,0,Width,Height);
            int total=arrange(Width);
            int room=total>Height ? Width-bar : Width;
            if(room!=Width) total=arrange(room);
            body.Size=new Size(room,total);
            clip.SetBounds(0,0,NumberStyle.HC ? Width : room,Height);
            rail.SetBounds(room,0,Width-room,Height);
            rail.Visible=room<Width && !NumberStyle.HC;
        }
        finally {busy=false;}
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData==Keys.PageDown || keyData==Keys.PageUp) && View.VerticalScroll.Visible)
        {
            int distance=Math.Max(1,Height-NumberStyle.S(24));
            View.AutoScrollPosition=new Point(0,Math.Max(0,-body.Top+(keyData==Keys.PageDown ? distance : -distance)));
            return true;
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }
}

internal sealed class SettingToggle : CheckBox, IThemeAware
{
    private bool hot;
    private static int S(int x) {return NumberStyle.S(x);}
    internal SettingToggle()
    {
        DoubleBuffered=ResizeRedraw=true;
        Cursor=Cursors.Hand;
        UseMnemonic=false;
    }
    public void ApplyTheme(bool dark)
    {
        BackColor=Color.Transparent;
        ForeColor=NumberStyle.Ink;
        Invalidate();
    }
    public override Size GetPreferredSize(Size proposed)
    {
        int max=proposed.Width>1 ? proposed.Width : Int32.MaxValue;
        if (MaximumSize.Width>0) max=Math.Min(max,MaximumSize.Width);
        Size t=TextRenderer.MeasureText(Text,Font,new Size(Math.Max(1,max-S(60)),0),TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
        return new Size(Math.Min(max,t.Width+S(60)),Math.Max(S(31),t.Height+S(8)));
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot=true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot=false; Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width < 8 || Height < 8) return;
        // ButtonBase 设置了 ControlStyles.Opaque，WinForms 不会调用 OnPaintBackground。
        // 自绘控件必须自己铺底，否则双缓冲里会残留其他控件的文字（多行开关叠字）。
        base.OnPaintBackground(e);
        int w=S(40), h=S(22), pad=S(3), top=(Height-h)/2;
        Color fill = Checked ? NumberStyle.Accent : NumberStyle.Input;
        Color knob = Checked ? (NumberStyle.HC ? SystemColors.HighlightText : NumberStyle.Base) : NumberStyle.Muted;
        if (!Enabled) { fill=NumberStyle.Face; knob=NumberStyle.Muted; }
        var r=new Rectangle(S(4),top,w,h);
        if (Focused) NumberStyle.Box(e.Graphics,Rectangle.Inflate(r,pad,pad),h,NumberStyle.Accent,NumberStyle.Accent);
        NumberStyle.Box(e.Graphics,r,h,fill,Focused ? NumberStyle.Base : hot ? NumberStyle.Accent : NumberStyle.Edge);
        int d=h-2*pad;
        NumberStyle.Box(e.Graphics,new Rectangle(Checked ? r.Right-pad-d : r.Left+pad,top+pad,d,d),d,knob,knob);
        TextRenderer.DrawText(e.Graphics,Text,Font,new Rectangle(S(52),0,Width-S(52),Height),
            Enabled ? NumberStyle.Ink : NumberStyle.Muted,TextFormatFlags.WordBreak|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
    }
}

// Native password handling and editable ComboBox text stay with the original controls.
internal sealed class SettingField : Panel, IThemeAware
{
    private readonly Panel clip=new Panel();
    private readonly Control input;
    private readonly ComboBox combo;
    private static int S(int n) { return NumberStyle.S(n); }
    internal SettingField(Control editor,string label)
    {
        input=editor; input.AccessibleName=label;
        combo=input as ComboBox;
        if (combo!=null)
        {
            combo.FlatStyle=FlatStyle.Flat;
            combo.DrawMode=DrawMode.OwnerDrawFixed;
            combo.DrawItem+=DrawItem;
            combo.DropDownClosed+=delegate { Invalidate(); };
        }
        else ((TextBox)input).BorderStyle=BorderStyle.None;
        DoubleBuffered=ResizeRedraw=true;
        clip.Controls.Add(input); Controls.Add(clip);
        input.Enter+=delegate {Invalidate();};
        input.Leave+=delegate {Invalidate();};
        Height=GetPreferredSize(Size.Empty).Height;
        ApplyTheme(ThemeManager.IsDark);
    }
    private void DrawItem(object sender,DrawItemEventArgs e)
    {
        bool active=(e.State & DrawItemState.Selected)!=0 && (e.State & DrawItemState.ComboBoxEdit)==0;
        Color bg=active ? NumberStyle.Accent : NumberStyle.Input;
        Color fg=active ? (NumberStyle.HC ? SystemColors.HighlightText : NumberStyle.Base) : NumberStyle.Ink;
        using(var brush=new SolidBrush(bg)) e.Graphics.FillRectangle(brush,e.Bounds);
        string text=e.Index>=0 ? combo.GetItemText(combo.Items[e.Index]) : combo.Text;
        TextRenderer.DrawText(e.Graphics,text,combo.Font,e.Bounds,fg,TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis);
    }
    public void ApplyTheme(bool dark)
    {
        BackColor=NumberStyle.Face;
        input.BackColor=clip.BackColor=NumberStyle.Input;
        input.ForeColor=NumberStyle.Ink;
        Invalidate(true);
    }
    public override Size GetPreferredSize(Size sz) { return new Size(S(100),Math.Max(S(34),Font.Height+S(17))); }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (input==null || Width<S(60)) return;
        if (combo!=null) combo.ItemHeight=Font.Height+2;
        int h=combo==null ? input.PreferredSize.Height : combo.ItemHeight;
        clip.SetBounds(S(10),(Height-h)/2,Width-S(combo==null ? 20 : 40),h);
        if (combo==null) input.SetBounds(0,0,clip.Width,h);
        else
        {
            combo.Width=clip.Width+SystemInformation.VerticalScrollBarWidth+S(9);
            combo.Location=new Point(-3,(h-combo.Height)/2);
        }
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button!=MouseButtons.Left) return;
        input.Focus();
        if (combo!=null && (combo.DropDownStyle==ComboBoxStyle.DropDownList || e.X>=clip.Right))
            combo.DroppedDown=!combo.DroppedDown;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        int p=S(3);
        NumberStyle.Field(e.Graphics,new Rectangle(p,p,Width-2*p-1,Height-2*p-1),NumberStyle.Input,ContainsFocus,false);
        if (combo==null) return;
        int x=Width-S(17), y=Height/2, d=S(4);
        using (var pen=new Pen(NumberStyle.Ink,Math.Max(1,S(1))))
            e.Graphics.DrawLines(pen,new[]{new Point(x-d,y-d/2),new Point(x,y+d/2),new Point(x+d,y-d/2)});
    }
}

internal sealed class NumberCanvas : Panel
{
    internal NumberCanvas() { DoubleBuffered=true; ResizeRedraw=true; }
    protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(NumberStyle.Base); }
}

// Draw the collapsed, non-editable field even in nested WM_PRINT passes.
// The standard ComboBox still owns its popup, selection, keyboard and accessibility.
internal sealed class SettingChoice : ComboBox
{
    internal SettingChoice()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(NumberStyle.Input);
        TextRenderer.DrawText(e.Graphics,Text,Font,
            new Rectangle(4,0,Math.Max(1,Width-SystemInformation.VerticalScrollBarWidth-12),Height),
            Enabled ? NumberStyle.Ink : NumberStyle.Muted,
            TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
    }
}

