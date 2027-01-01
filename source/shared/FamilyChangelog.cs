using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Entry = FamilyRelease.Entry;

// The four standalone readers and the embedded portal share one history view.
internal class FamilyChangelogDialog : Form
{
    public FamilyChangelogDialog(string file, string product, string version)
    {
        Text = product + " 升级日志 v" + version;
        Font = new Font("Microsoft YaHei UI", 9F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(720, 650);
        MinimumSize = new Size(520, 380);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = ShowInTaskbar = false;
        ThemeManager.Prepare(this);
        var close = new Button { Text = "关闭", DialogResult = DialogResult.Cancel, Size = new Size(88, 32) };
        close.Click += delegate { Close(); };
        var open = new Button { Text = "用记事本打开", Enabled = File.Exists(file), Size = new Size(132, 32) };
        open.Click += delegate {
            try { System.Diagnostics.Process.Start("notepad.exe", "\"" + file + "\""); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "升级日志"); }
        };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 50,
            FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8, 4, 8, 4) };
        footer.Controls.AddRange(new Control[] { close, open });
        Controls.Add(new FamilyChangelog(file, product, version));
        Controls.Add(footer);
        CancelButton = close;
        Shown += delegate { ThemeManager.Apply(this); };
    }
}

internal sealed class FamilyChangelog : Panel
{
    private sealed class Group
    {
        public string Key;
        public bool Open;
        public int Start, End;
        public readonly List<Entry> Items = new List<Entry>();
    }
    private readonly List<Group> groups = new List<Group>();
    private readonly List<Group> headers = new List<Group>();
    private readonly Button fold = new Button { Text = "展开全部版本" };
    private readonly TextBox query = new TextBox { Width = 160, AccessibleName = "查找升级日志" };
    private readonly Label count = new Label { AutoSize = true, Tag = "theme-muted" };
    private readonly Pane box = new Pane();
    private string warning;
    private int offset;

    private sealed class Pane : RichTextBox, IThemeAware
    {
        public Action RefreshContent;
        public void ApplyTheme(bool dark)
        {
            BackColor = SystemInformation.HighContrast ? SystemColors.Window : ThemeManager.Surface;
            ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : ThemeManager.Text;
            RefreshContent();
        }
    }

    public FamilyChangelog(string file, string product, string version)
    {
        Dock = DockStyle.Fill;
        TabStop = false;
        Font = new Font("Microsoft YaHei UI", 9F);
        Padding = new Padding(16, 10, 16, 6);
        var entries = LoadEntries(file, ref product, ref version);
        string title = product + " v" + version + "  ·  共 " + entries.Length + " 次迭代";
        Group last = null;
        foreach (Entry e in entries)
        {
            string key = RevisionKey(e);
            if (key == null || last == null || last.Key != key)
            {
                last = new Group { Key = key };
                groups.Add(last);
            }
            last.Items.Add(e);
        }
        var heading = new Label { Dock = DockStyle.Top, Text = title,
            Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold) };
        heading.Height = Math.Max(32, heading.Font.Height + 4);
        var summary = new Label { Dock = DockStyle.Top, Height = 30,
            Text = "0 代为早期独立软件，1 代为首次家族体系化，2 代为 OneRay 睿。", Tag = "theme-muted" };
        summary.SizeChanged += delegate {
            summary.Height = Math.Max(30, TextRenderer.MeasureText(summary.Text, summary.Font,
                new Size(Math.Max(120, summary.Width), int.MaxValue), TextFormatFlags.WordBreak).Height + 8);
        };
        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 6) };
        fold.Size = new Size(132, 32);
        fold.Visible = groups.Exists(g => g.Key != null);
        fold.Click += delegate { SetAll(groups.Exists(g => g.Key != null && !g.Open)); };
        var find = new Button { Text = "查找", Size = new Size(66, 32), AccessibleName = "查找下一处 (F3)" };
        find.Click += delegate { FindNext(false); };
        query.Margin = new Padding(10, 7, 4, 0);
        query.Font = new Font("Microsoft YaHei UI", 10.5F);
        count.Margin = new Padding(6, 10, 0, 0);
        query.TextChanged += delegate { FindNext(true); };
        tools.Controls.AddRange(new Control[] { fold, query, find, count });
        box.Dock = DockStyle.Fill;
        box.BorderStyle = BorderStyle.None;
        box.ReadOnly = true;
        box.HideSelection = false;
        box.DetectUrls = false;
        box.ScrollBars = RichTextBoxScrollBars.Vertical;
        box.AccessibleName = "升级日志正文";
        box.AccessibleDescription = "点击修订组或按回车展开和收起，Ctrl+F 查找";
        box.RefreshContent = Render;
        box.TabIndex = 2;
        tools.TabIndex = 0;
        query.TabIndex = 1;
        find.TabIndex = 2;
        box.MouseUp += delegate(object sender, MouseEventArgs e) {
            if (e.Button == MouseButtons.Left && box.SelectionLength == 0 && e.Y <= box.GetPositionFromCharIndex(box.TextLength).Y + box.Font.Height)
                Toggle(box.GetCharIndexFromPosition(e.Location));
        };
        box.MouseMove += delegate(object sender, MouseEventArgs e) {
            box.Cursor = HeaderAt(box.GetCharIndexFromPosition(e.Location)) != null ? Cursors.Hand : Cursors.IBeam;
        };
        Controls.AddRange(new Control[] { box, tools, summary, heading });
        box.ApplyTheme(false);
    }

    private Entry[] LoadEntries(string file, ref string product, ref string version)
    {
        try
        {
            var data = FamilyRelease.Read(Path.Combine(Path.GetDirectoryName(file), "version.json"));
            if (data == null || data.history == null || data.history.Length == 0 ||
                Array.Exists(data.history, e => e == null || string.IsNullOrWhiteSpace(e.version)))
                throw new InvalidDataException("版本记录为空或不完整");
            if (!string.IsNullOrWhiteSpace(data.name)) product = (data.name + " " + data.displayNameZh).Trim();
            version = data.version ?? data.history[0].version;
            return data.history;
        }
        catch (Exception ex)
        {
            warning = "无法读取 version.json：" + ex.Message;
        }
        // Older installations can have just the generated Markdown file.
        var entries = new List<Entry>();
        try
        {
            Entry current = null;
            var changes = new List<string>();
            foreach (string row in File.ReadLines(file, Encoding.UTF8))
            {
                var m = Regex.Match(row, @"^## \[([^\]]+)\] - (.+)$");
                if (m.Success)
                {
                    if (current != null) current.changes = changes.ToArray();
                    changes.Clear();
                    current = new Entry { version = m.Groups[1].Value, time = m.Groups[2].Value };
                    entries.Add(current);
                }
                else if (current != null && row.StartsWith("**类型：**"))
                    {
                    current.type = Regex.Match(row, "major|minor|patch|initial").Value;
                    current.isRename = row.Contains("改名");
                }
                else if (current != null && row.StartsWith("- ")) changes.Add(row.Substring(2));
            }
            if (current != null) current.changes = changes.ToArray();
            warning = entries.Count > 0 ? "正在显示 CHANGELOG.md 中的历史记录。" : warning + "\n未识别到升级日志。";
        }
        catch (Exception ex) { warning += "\n无法读取升级日志：" + ex.Message; }
        return entries.ToArray();
    }

    private static string RevisionKey(Entry e)
    {
        return e.version.Split('-')[0];
    }

    private void SetAll(bool open)
    {
        foreach (Group g in groups) if (g.Key != null) g.Open = open;
        Render();
        box.Select(0, 0);
        box.ScrollToCaret();
    }

    private Group HeaderAt(int index)
    {
        return headers.Find(g => g.Start <= index && index <= g.End);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr ScrollLines(IntPtr window, int message, IntPtr horizontal, IntPtr vertical);

    private void Toggle(int index)
    {
        Group group = HeaderAt(index);
        if (group == null) return;
        int firstLine = box.GetLineFromCharIndex(box.GetCharIndexFromPosition(Point.Empty));
        group.Open = !group.Open;
        Render();
        box.Select(group.Start, 0);
        int current = box.GetLineFromCharIndex(box.GetCharIndexFromPosition(Point.Empty));
        ScrollLines(box.Handle, 0x00B6, IntPtr.Zero, new IntPtr(firstLine - current));
    }

    internal bool HandleReadingKey(Keys key)
    {
        if (key == Keys.PageDown || key == Keys.PageUp)
        {
            // EM_SCROLL addresses the RichEdit viewport even when the navigation rail has focus.
            ScrollLines(box.Handle, 0x00B5, new IntPtr(key == Keys.PageDown ? 3 : 2), IntPtr.Zero);
            return true;
        }
        if (key == (Keys.Control | Keys.F)) { query.Focus(); query.SelectAll(); return true; }
        if (key == Keys.F3 || (key == Keys.Enter && query.Focused)) { FindNext(false); return true; }
        if (key == Keys.Escape && query.Focused) { query.Clear(); box.Focus(); return true; }
        if (key == Keys.Enter && box.Focused) { Toggle(box.SelectionStart); return true; }
        return false;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        return HandleReadingKey(key) || base.ProcessCmdKey(ref msg, key);
    }

    private void FindNext(bool first)
    {
        string term = query.Text;
        if (term.Length == 0) { count.Text = ""; if (!first) query.Focus(); return; }
        if (groups.Exists(g => g.Key != null && !g.Open)) SetAll(true);
        string text = box.Text;
        var hits = new List<int>();
        for (int i = 0; (i = text.IndexOf(term, i, StringComparison.OrdinalIgnoreCase)) >= 0; i += term.Length)
            hits.Add(i);
        if (hits.Count == 0) { count.Text = "无匹配"; box.Select(0, 0); return; }
        int n = first ? 0 : hits.FindIndex(i => i >= box.SelectionStart + box.SelectionLength);
        if (n < 0) n = 0;
        box.Select(hits[n], term.Length);
        box.ScrollToCaret();
        count.Text = (n + 1) + " / " + hits.Count;
    }

    // Build once per toggle. Escaping every non-ASCII UTF-16 unit keeps RTF independent of the system code page.
    private void Write(StringBuilder b, string text)
    {
        foreach (char c in text ?? "")
        {
            if (c == '\r') continue;
            offset++;
            if (c == '\n') b.Append(@"\line ");
            else if (c < 32 || c > 126) b.Append(@"\u").Append((short)c).Append('?');
            else { if (c == '\\' || c == '{' || c == '}') b.Append('\\'); b.Append(c); }
        }
    }

    private void Render()
    {
        int start = box.SelectionStart, length = box.SelectionLength;
        count.Text = "";
        headers.Clear();
        offset = 0;
        fold.Text = groups.Exists(g => g.Key != null && !g.Open) ? "展开全部版本" : "折叠全部版本";
        var b = new StringBuilder(@"{\rtf1\ansi\uc1{\fonttbl{\f0 Microsoft YaHei UI;}}{\colortbl;");
        foreach (var color in new[] { box.ForeColor, ThemeManager.SubText, ThemeManager.Accent })
        {
            Color c = SystemInformation.HighContrast ? SystemColors.WindowText : color;
            b.Append(@"\red").Append(c.R).Append(@"\green").Append(c.G).Append(@"\blue").Append(c.B).Append(';');
        }
        b.Append("}");
        if (warning != null) { b.Append(@"\pard\cf2\fs19 "); Write(b, warning); b.Append(@"\par "); offset++; }
        foreach (Group g in groups)
        {
            if (g.Key != null)
            {
                g.Start = offset;
                headers.Add(g);
                b.Append(@"\pard\sb110\sa110\cf3\b\fs22 ");
                Write(b, g.Open ? "－" : "＋");
                Write(b, "  v" + g.Key);
                b.Append(@"\b0\cf2\fs18 ");
                Write(b, "     " + g.Items.Count + " 项修订 · 最新 " + g.Items[0].time);
                b.Append(@"\par "); offset++;
                g.End = offset - 1;
                if (!g.Open) continue;
            }
            foreach (Entry e in g.Items)
            {
                int indent = g.Key == null ? 0 : 270;
                b.Append(@"\pard\sb130\sa60\li").Append(indent).Append(@"\cf1\b\fs22 ");
                Write(b, "v" + e.version);
                b.Append(@"\b0\cf3\fs18 ");
                string kind = e.isRename ? "改名 · 主版本" : e.type == "major" ? "主版本" : e.type == "initial" ? "初始版本" : e.type == "minor" ? "新功能" : e.version.Contains("-rc.") ? "候选" : g.Key != null ? "正式" : "";
                if (kind.Length != 0) Write(b, "    " + kind);
                b.Append(@"\cf2 ");
                Write(b, "    " + e.time);
                b.Append(@"\par "); offset++;
                foreach (string change in e.changes ?? new string[0])
                {
                    if (string.IsNullOrWhiteSpace(change)) continue;
                    b.Append(@"\pard\li").Append(indent + 240).Append(@"\fi-220\sa75\cf1\fs19 ");
                    Write(b, "·  " + change);
                    b.Append(@"\par "); offset++;
                }
            }
        }
        box.Rtf = b.Append("}").ToString();
        box.Select(Math.Min(start, box.TextLength), length);
    }
}
