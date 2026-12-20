// 字幕编辑器 SubtitleEditor —— 支持 SRT / ASS / SSA / VTT
// 编译: csc /target:winexe /out:SubtitleEditor.exe SubtitleEditor.cs
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace SubtitleEditor
{
    // 版本号：每次修改后运行 release.ps1 自动更新并同步 GitHub
    public static class AppInfo
    {
        public const string Version = "1.3.14";
    }

    // ---------------- 数据模型 ----------------

    public class Cue
    {
        public long Start;   // 毫秒
        public long End;     // 毫秒
        public string Text = "";
        // ASS/SSA 专用：保留原始 10 个字段（Layer,Start,End,Style,Name,MarginL,MarginR,MarginV,Effect,Text）
        public string[] AssFields; // null 表示非 ass
    }

    public class SubtitleFile
    {
        public string Format = "srt";      // srt / vtt / ass
        public string FilePath = null;
        public bool Dirty = false;
        public List<Cue> Cues = new List<Cue>();
        public string Header = "";          // ass/vtt 的原始头部（ass 含 [Script Info]/[V4+ Styles]/[Events]/Format 行）
        public Encoding Encoding = new UTF8Encoding(false);
        public bool HasBom = false;
    }

    // ---------------- 时间工具 ----------------

    static class T
    {
        public static string FmtSrt(long ms)
        {
            if (ms < 0) ms = 0;
            return string.Format("{0:00}:{1:00}:{2:00},{3:000}",
                ms / 3600000, (ms / 60000) % 60, (ms / 1000) % 60, ms % 1000);
        }

        public static string FmtVtt(long ms)
        {
            if (ms < 0) ms = 0;
            return string.Format("{0:00}:{1:00}:{2:00}.{3:000}",
                ms / 3600000, (ms / 60000) % 60, (ms / 1000) % 60, ms % 1000);
        }

        // ASS: h:mm:ss.cc
        public static string FmtAss(long ms)
        {
            if (ms < 0) ms = 0;
            long cs = (ms / 10) % 100;
            return string.Format("{0}:{1:00}:{2:00}.{3:00}",
                ms / 3600000, (ms / 60000) % 60, (ms / 1000) % 60, cs);
        }

        public static string Fmt(SubtitleFile f, long ms)
        {
            if (f.Format == "ass") return FmtAss(ms);
            if (f.Format == "vtt") return FmtVtt(ms);
            return FmtSrt(ms);
        }

        // 解析 srt/vtt 时间: [HH:]MM:SS,mmm 或 HH:MM:SS.mmm
        public static bool TryParseSrt(string s, out long ms)
        {
            ms = 0;
            s = s.Trim();
            Match m = Regex.Match(s, @"^(?:(\d{1,3}):)?(\d{1,2}):(\d{1,2})[,.](\d{1,3})$");
            if (!m.Success) return false;
            int h = m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : 0;
            int mi = int.Parse(m.Groups[2].Value);
            int sec = int.Parse(m.Groups[3].Value);
            string frac = m.Groups[4].Value.PadRight(3, '0').Substring(0, 3);
            ms = h * 3600000L + mi * 60000L + sec * 1000L + int.Parse(frac);
            return true;
        }

        // 解析 ass 时间: h:mm:ss.cc（1~3 位小数均接受）
        public static bool TryParseAss(string s, out long ms)
        {
            ms = 0;
            s = s.Trim();
            Match m = Regex.Match(s, @"^(\d{1,3}):(\d{1,2}):(\d{1,2})[.:](\d{1,3})$");
            if (!m.Success) return false;
            int h = int.Parse(m.Groups[1].Value);
            int mi = int.Parse(m.Groups[2].Value);
            int sec = int.Parse(m.Groups[3].Value);
            string frac = m.Groups[4].Value.PadRight(3, '0').Substring(0, 3);
            ms = h * 3600000L + mi * 60000L + sec * 1000L + int.Parse(frac);
            return true;
        }
    }

    // ---------------- 解析与保存 ----------------

    static class SubtitleIO
    {
        public static string DetectAndRead(string path, out Encoding enc, out bool bom)
        {
            byte[] bytes = File.ReadAllBytes(path);
            return Decode(bytes, out enc, out bom);
        }

        public static string Decode(byte[] bytes, out Encoding enc, out bool bom)
        {
            bom = false;
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                bom = true;
                enc = new UTF8Encoding(false);
                return enc.GetString(bytes, 3, bytes.Length - 3);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                bom = true;
                enc = Encoding.Unicode; // UTF-16 LE
                return enc.GetString(bytes, 2, bytes.Length - 2);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                bom = true;
                enc = Encoding.BigEndianUnicode;
                return enc.GetString(bytes, 2, bytes.Length - 2);
            }
            // 无 BOM：先试严格 UTF-8，失败则按 GB2312（中文常见 ANSI）
            try
            {
                UTF8Encoding strict = new UTF8Encoding(false, true);
                enc = strict;
                return strict.GetString(bytes);
            }
            catch
            {
                enc = Encoding.GetEncoding(936); // GB2312/GBK
                return enc.GetString(bytes);
            }
        }

        public static void WriteWithEncoding(string path, string text, Encoding enc, bool bom)
        {
            byte[] body = enc.GetBytes(text);
            List<byte> outBytes = new List<byte>();
            if (bom)
            {
                if (enc == Encoding.Unicode) { outBytes.Add(0xFF); outBytes.Add(0xFE); }
                else if (enc == Encoding.BigEndianUnicode) { outBytes.Add(0xFE); outBytes.Add(0xFF); }
                else { outBytes.Add(0xEF); outBytes.Add(0xBB); outBytes.Add(0xBF); }
            }
            outBytes.AddRange(body);
            File.WriteAllBytes(path, outBytes.ToArray());
        }

        public static SubtitleFile Parse(string path, string content)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            SubtitleFile f = new SubtitleFile();
            f.FilePath = path;
            if (ext == ".ass" || ext == ".ssa") f.Format = "ass";
            else if (ext == ".vtt") f.Format = "vtt";
            else f.Format = "srt";
            ParseContent(f, content);
            return f;
        }

        static void ParseContent(SubtitleFile f, string content)
        {
            content = content.Replace("\r\n", "\n").Replace("\r", "\n");
            if (f.Format == "ass") ParseAss(f, content);
            else ParseSrtVtt(f, content);
        }

        static void ParseSrtVtt(SubtitleFile f, string content)
        {
            string[] blocks = Regex.Split(content, @"\n[ \t]*\n");
            foreach (string block in blocks)
            {
                string[] lines = block.Split('\n');
                int arrow = -1;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].Contains("-->")) { arrow = i; break; }
                }
                if (arrow < 0) continue; // 无时间轴（WEBVTT/NOTE/空块）
                string head = lines[arrow].Trim();
                if (f.Format == "vtt")
                {
                    string first = head.Split(' ')[0];
                    if (first == "WEBVTT" || head.StartsWith("NOTE") || head.StartsWith("STYLE") || head.StartsWith("REGION"))
                        continue;
                }
                string[] parts = head.Split(new string[] { "-->" }, StringSplitOptions.None);
                if (parts.Length < 2) continue;
                string sPart = parts[0].Trim().Split(' ')[0];
                string ePart = parts[1].Trim().Split(' ')[0];
                long s, e;
                if (!T.TryParseSrt(sPart, out s) || !T.TryParseSrt(ePart, out e)) continue;
                List<string> textLines = new List<string>();
                for (int i = arrow + 1; i < lines.Length; i++) textLines.Add(lines[i]);
                Cue c = new Cue();
                c.Start = s; c.End = e;
                c.Text = string.Join("\n", textLines.ToArray()).TrimEnd('\n');
                f.Cues.Add(c);
            }
        }

        static void ParseAss(SubtitleFile f, string content)
        {
            string[] lines = content.Split('\n');
            int firstDialogue = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].TrimStart().StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
                { firstDialogue = i; break; }
            }
            if (firstDialogue < 0)
            {
                f.Header = content.TrimEnd('\n');
                return;
            }
            List<string> header = new List<string>();
            for (int i = 0; i < firstDialogue; i++) header.Add(lines[i].TrimEnd('\r'));
            f.Header = string.Join("\n", header.ToArray());

            for (int i = firstDialogue; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd('\r');
                string tr = line.TrimStart();
                if (!tr.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase)) continue;
                string body = tr.Substring(9);
                // Dialogue 共 10 段：前 9 个逗号切分，第 10 段为 Text（可含逗号）
                string[] fields = new string[10];
                int pos = 0;
                for (int k = 0; k < 9; k++)
                {
                    int idx = body.IndexOf(',', pos);
                    if (idx < 0) { fields[k] = body.Substring(pos); pos = body.Length; }
                    else { fields[k] = body.Substring(pos, idx - pos); pos = idx + 1; }
                }
                fields[9] = pos < body.Length ? body.Substring(pos) : "";
                for (int k = 0; k < 10; k++) if (fields[k] == null) fields[k] = "";
                for (int k = 0; k < 9; k++) fields[k] = fields[k].Trim();
                Cue c = new Cue();
                c.AssFields = fields;
                long s, e;
                if (!T.TryParseAss(fields[1], out s)) s = 0;
                if (!T.TryParseAss(fields[2], out e)) e = s + 2000;
                c.Start = s; c.End = e;
                c.Text = fields[9];
                f.Cues.Add(c);
            }
        }

        public static string Serialize(SubtitleFile f)
        {
            if (f.Format == "ass") return SerializeAss(f);
            if (f.Format == "vtt") return SerializeSrtVtt(f, ".");
            return SerializeSrtVtt(f, ",");
        }

        static string SerializeSrtVtt(SubtitleFile f, string sep)
        {
            StringBuilder sb = new StringBuilder();
            if (f.Header != null && f.Header.Trim().Length > 0)
            {
                sb.Append(f.Header.TrimEnd('\n')).Append("\n\n");
            }
            else if (f.Format == "vtt")
            {
                sb.Append("WEBVTT\n\n");
            }
            for (int i = 0; i < f.Cues.Count; i++)
            {
                Cue c = f.Cues[i];
                string text = c.Text.Replace("\\N", "\n").Replace("\\n", "\n");
                sb.Append(i + 1).Append('\n');
                sb.Append(FmtWith(f.Format, c.Start, sep)).Append(" --> ").Append(FmtWith(f.Format, c.End, sep)).Append('\n');
                sb.Append(text).Append("\n\n");
            }
            return sb.ToString();
        }

        static string FmtWith(string format, long ms, string sep)
        {
            if (ms < 0) ms = 0;
            return string.Format("{0:00}:{1:00}:{2:00}{3}{4:000}",
                ms / 3600000, (ms / 60000) % 60, (ms / 1000) % 60, sep, ms % 1000);
        }

        static string SerializeAss(SubtitleFile f)
        {
            StringBuilder sb = new StringBuilder();
            string header = (f.Header == null || f.Header.Trim().Length == 0)
                ? "[Script Info]\nTitle: SubtitleEditor\nScriptType: v4.00+\n\n[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\nStyle: Default,Microsoft YaHei,20,&H00FFFFFF,&H000000FF,&H00000000,&H80000000,0,0,0,0,100,100,0,0,1,2,2,2,10,10,10,1\n\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text"
                : f.Header.TrimEnd('\n');
            sb.Append(header).Append('\n');
            foreach (Cue c in f.Cues)
            {
                string[] fields;
                if (c.AssFields != null)
                {
                    fields = (string[])c.AssFields.Clone();
                    if (fields.Length < 10)
                    {
                        string[] padded = new string[10];
                        for (int k = 0; k < 10; k++) padded[k] = k < fields.Length ? fields[k] : "";
                        fields = padded;
                    }
                    fields[1] = T.FmtAss(c.Start);
                    fields[2] = T.FmtAss(c.End);
                    fields[9] = c.Text.Replace("\r\n", "\n").Replace("\n", "\\N").Replace("\r", "\\N");
                }
                else
                {
                    string text = c.Text.Replace("\r\n", "\n").Replace("\n", "\\N").Replace("\r", "\\N");
                    fields = new string[] { "0", T.FmtAss(c.Start), T.FmtAss(c.End), "Default", "", "0", "0", "0", "", text };
                }
                sb.Append("Dialogue: ").Append(string.Join(",", fields)).Append('\n');
            }
            return sb.ToString();
        }
    }

    // ---------------- 便携配置 ----------------

    // 绿色/便携版：设置保存在 exe 同目录的 subtitleeditor.ini，
    // 不写注册表、不写用户目录，可放 U 盘或任意文件夹直接使用。
    static class PortableConfig
    {
        static string IniPath
        {
            get { return Path.Combine(Application.StartupPath, "subtitleeditor.ini"); }
        }

        public static string Get(string key, string def)
        {
            try
            {
                if (!File.Exists(IniPath)) return def;
                foreach (string line in File.ReadAllLines(IniPath))
                {
                    int idx = line.IndexOf('=');
                    if (idx > 0 && line.Substring(0, idx).Trim() == key)
                        return line.Substring(idx + 1).Trim();
                }
            }
            catch { }
            return def;
        }

        public static void Set(string key, string value)
        {
            try
            {
                Dictionary<string, string> all = ReadAll();
                all[key] = value;
                WriteAll(all);
            }
            catch { }
        }

        static Dictionary<string, string> ReadAll()
        {
            Dictionary<string, string> dict = new Dictionary<string, string>();
            try
            {
                if (!File.Exists(IniPath)) return dict;
                foreach (string line in File.ReadAllLines(IniPath))
                {
                    int idx = line.IndexOf('=');
                    if (idx > 0)
                    {
                        string k = line.Substring(0, idx).Trim();
                        if (k.Length > 0 && !dict.ContainsKey(k))
                            dict[k] = line.Substring(idx + 1).Trim();
                    }
                }
            }
            catch { }
            return dict;
        }

        static void WriteAll(Dictionary<string, string> dict)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("; SubtitleEditor 便携版配置（自动生成，可安全删除）");
            foreach (KeyValuePair<string, string> kv in dict)
                sb.AppendLine(kv.Key + "=" + kv.Value);
            File.WriteAllText(IniPath, sb.ToString(), new UTF8Encoding(false));
        }
    }

    // ---------------- 主界面 ----------------

    public class MainForm : Form
    {
        private SubtitleFile _file = null;
        private bool _loading = false;

        private ListView lv;
        private ListView lv2;
        private DetailPane ed1, ed2;
        private NumericUpDown nudShift;
        private ToolStripStatusLabel lblStatus, lblFile;
        private MenuStrip menu;
        private ToolStrip toolstrip;
        private SplitContainer _split;
        private SplitContainer _cmp;
        private SplitContainer _split2;
        private int _activeSide = 1;
        private Label lblCompare, lblHint, lblMain;
        private SubtitleFile _file2 = null;
        private bool _syncGuard = false;
        private string _lastDir = null;

        public MainForm()
        {
            Text = "字幕编辑器 v" + AppInfo.Version;
            Size = new Size(1000, 700);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9F);
            KeyPreview = true;

            BuildMenu();
            BuildToolbar();
            BuildBody();
            BuildStatus();
            LoadConfig();

            KeyDown += MainForm_KeyDown;
            FormClosing += MainForm_FormClosing;
            RefreshList();
            Load += delegate
            {
                // 左右对比分栏初始为各占一半（此时控件已有尺寸，才能设最小宽度和分栏位置）
                if (_cmp != null && _cmp.Width > 520)
                {
                    _cmp.Panel1MinSize = 250;
                    _cmp.Panel2MinSize = 250;
                    _cmp.SplitterDistance = _cmp.Width / 2;
                }
                if (_split2 != null && _split2.Width > 520)
                {
                    _split2.SplitterDistance = _split2.Width / 2;
                }
            };

            // 支持从资源管理器拖拽字幕文件到窗口打开
            AllowDrop = true;
            DragEnter += Form_DragEnter;
            DragDrop += Form_DragDrop;
        }

        void Form_DragEnter(object sender, DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop)
                ? DragDropEffects.Copy : DragDropEffects.None;
        }

        // 校验拖入的文件：返回合法路径，否则提示并返回 null
        string GetDropFile(DragEventArgs e)
        {
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return null;
            if (files.Length > 1)
                MessageBox.Show(this, "一次只支持拖入一个字幕文件。", "字幕编辑器",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            string path = files[0];
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext != ".srt" && ext != ".ass" && ext != ".ssa" && ext != ".vtt")
            {
                MessageBox.Show(this, "只支持 SRT / ASS / SSA / WebVTT 字幕文件。", "字幕编辑器",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            return path;
        }

        void Form_DragDrop(object sender, DragEventArgs e)
        {
            string path = GetDropFile(e);
            if (path == null) return;
            if (!ConfirmDiscard()) return;
            OpenPath(path);
        }

        // ---------- 菜单 ----------
        void BuildMenu()
        {
            menu = new MenuStrip();
            ToolStripMenuItem mFile = new ToolStripMenuItem("文件(&F)");
            mFile.DropDownItems.Add(Mi("新建(&N)", Keys.Control | Keys.N, NewFile));
            mFile.DropDownItems.Add(Mi("打开...(&O)", Keys.Control | Keys.O, OpenFile));
            mFile.DropDownItems.Add(Mi("保存(&S)", Keys.Control | Keys.S, SaveFile));
            mFile.DropDownItems.Add(Mi("另存为...", Keys.Control | Keys.Shift | Keys.S, SaveFileAs));
            ToolStripMenuItem mConv = new ToolStripMenuItem("格式转换并另存为...");
            mConv.DropDownItems.Add(Mi("转存为 SRT...", Keys.None, delegate { DoSaveAs("srt"); }));
            mConv.DropDownItems.Add(Mi("转存为 ASS/SSA...", Keys.None, delegate { DoSaveAs("ass"); }));
            mConv.DropDownItems.Add(Mi("转存为 WebVTT...", Keys.None, delegate { DoSaveAs("vtt"); }));
            mFile.DropDownItems.Add(mConv);
            mFile.DropDownItems.Add(new ToolStripSeparator());
            mFile.DropDownItems.Add(Mi("打开对比字幕(&C)...", Keys.Control | Keys.Shift | Keys.O, OpenCompare));
            mFile.DropDownItems.Add(Mi("关闭对比字幕", Keys.None, CloseCompare));
            mFile.DropDownItems.Add(new ToolStripSeparator());
            mFile.DropDownItems.Add(Mi("退出(&X)", Keys.None, delegate { Close(); }));

            ToolStripMenuItem mEdit = new ToolStripMenuItem("编辑(&E)");
            mEdit.DropDownItems.Add(Mi("插入字幕行", Keys.Control | Keys.Enter, InsertCue));
            mEdit.DropDownItems.Add(Mi("删除选中行", Keys.Delete, DeleteCue));
            mEdit.DropDownItems.Add(Mi("在光标处拆分", Keys.None, SplitCue));
            mEdit.DropDownItems.Add(Mi("与下一行合并", Keys.None, MergeCue));
            mEdit.DropDownItems.Add(new ToolStripSeparator());
            mEdit.DropDownItems.Add(Mi("查找(&F)...", Keys.Control | Keys.F, OpenFind));
            mEdit.DropDownItems.Add(Mi("替换(&H)...", Keys.Control | Keys.H, OpenReplace));
            mEdit.DropDownItems.Add(new ToolStripSeparator());
            mEdit.DropDownItems.Add(Mi("按开始时间排序", Keys.None, SortCues));
            mEdit.DropDownItems.Add(Mi("检查时间重叠", Keys.None, CheckOverlap));

            ToolStripMenuItem mTime = new ToolStripMenuItem("时间(&T)");
            mTime.DropDownItems.Add(Mi("选中行前移", Keys.None, delegate { ShiftTime(-1); }));
            mTime.DropDownItems.Add(Mi("选中行后移", Keys.None, delegate { ShiftTime(1); }));

            ToolStripMenuItem mHelp = new ToolStripMenuItem("帮助(&H)");
            mHelp.DropDownItems.Add(Mi("关于", Keys.None, delegate
            {
                MessageBox.Show(this,
                    "字幕编辑器 v" + AppInfo.Version + "\n支持 SRT / ASS / SSA / VTT\n\n编辑：插入、删除、拆分、合并、排序、重叠检查、整体/选中时间平移、查找替换（Ctrl+F / Ctrl+H，范围区分主/对比）。\n对比：左右分栏打开两个字幕，独立滚动，自动定位时间最接近的行。\n保存时保持原文件编码（UTF-8 / GBK / UTF-16）。",
                    "关于", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }));

            menu.Items.Add(mFile);
            menu.Items.Add(mEdit);
            menu.Items.Add(mTime);
            menu.Items.Add(mHelp);
            MainMenuStrip = menu; // 菜单栏固定在第一行，工具栏在其下方第二行
            Controls.Add(menu);
        }

        ToolStripMenuItem Mi(string text, Keys keys, EventHandler handler)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(text);
            mi.ShortcutKeys = keys;
            mi.Click += handler;
            return mi;
        }

        // ---------- 工具栏 ----------
        void BuildToolbar()
        {
            toolstrip = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden };
            toolstrip.Items.Add(Tb("打开", OpenFile));
            toolstrip.Items.Add(Tb("保存", SaveFile));
            toolstrip.Items.Add(Tb("另存为", SaveFileAs));
            ToolStripDropDownButton conv = new ToolStripDropDownButton("格式转换");
            conv.DropDownItems.Add(new ToolStripMenuItem("转存为 SRT...", null, delegate { DoSaveAs("srt"); }));
            conv.DropDownItems.Add(new ToolStripMenuItem("转存为 ASS/SSA...", null, delegate { DoSaveAs("ass"); }));
            conv.DropDownItems.Add(new ToolStripMenuItem("转存为 WebVTT...", null, delegate { DoSaveAs("vtt"); }));
            toolstrip.Items.Add(conv);
            toolstrip.Items.Add(Tb("打开对比", OpenCompare));
            toolstrip.Items.Add(Tb("关闭对比", CloseCompare));
            toolstrip.Items.Add(new ToolStripSeparator());
            toolstrip.Items.Add(Tb("插入", InsertCue));
            toolstrip.Items.Add(Tb("删除", DeleteCue));
            toolstrip.Items.Add(Tb("拆分", SplitCue));
            toolstrip.Items.Add(Tb("合并", MergeCue));
            toolstrip.Items.Add(new ToolStripSeparator());
            toolstrip.Items.Add(Tb("排序", SortCues));
            toolstrip.Items.Add(Tb("查重叠", CheckOverlap));
            toolstrip.Items.Add(Tb("查找", OpenFind));
            toolstrip.Items.Add(new ToolStripSeparator());
            toolstrip.Items.Add(new ToolStripLabel(" 平移(ms):"));
            nudShift = new NumericUpDown { Minimum = 1, Maximum = 600000, Value = 500, Width = 70 };
            toolstrip.Items.Add(new ToolStripControlHost(nudShift));
            toolstrip.Items.Add(Tb("◀ 前移", delegate { ShiftTime(-1); }));
            toolstrip.Items.Add(Tb("后移 ▶", delegate { ShiftTime(1); }));
            // 工具栏在顶行、菜单栏在第二行：Top 停靠按索引倒序排列，
            Controls.Add(toolstrip);
            // Top 停靠按索引倒序排（索引大的靠上）：把工具栏索引设为 0，菜单索引更大，
            // 从而菜单栏在第一行、工具栏在第二行
            Controls.SetChildIndex(toolstrip, 0);
        }

        ToolStripButton Tb(string text, EventHandler handler)
        {
            ToolStripButton b = new ToolStripButton(text);
            b.Click += handler;
            return b;
        }

        // ---------- 主体 ----------
        void BuildBody()
        {
            SplitContainer split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterDistance = 380
            };
            split.Panel2MinSize = 140;
            _split = split;

            lv = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = true,
                GridLines = true,
                HideSelection = false
            };
            lv.Columns.Add("#", 55);
            lv.Columns.Add("开始", 100);
            lv.Columns.Add("结束", 100);
            lv.Columns.Add("文本", 600);
            lv.SelectedIndexChanged += Lv_SelectedIndexChanged;
            lv.KeyDown += Lv_KeyDown;

            // 上半部分：左右对比容器（两个列表各自独立滚动）
            _cmp = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical
            };
            split.Panel1.Controls.Add(_cmp);
            _cmp.Panel1.Controls.Add(lv);
            // 左栏顶部标题条：与右栏同样式，显示主字幕文件名和条数
            lblMain = new Label
            {
                Dock = DockStyle.Top,
                Height = 24,
                Text = "主：未打开（把字幕文件拖到本栏，或 Ctrl+O 打开）",
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(6, 0, 0, 0),
                BackColor = Color.FromArgb(235, 235, 235),
                ForeColor = Color.DimGray
            };
            _cmp.Panel1.Controls.Add(lblMain);

            Panel rightBox = new Panel { Dock = DockStyle.Fill };
            lblCompare = new Label
            {
                Dock = DockStyle.Top,
                Height = 24,
                Text = "对比：未打开（把字幕文件拖到本栏，或工具栏【打开对比】）",
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(6, 0, 0, 0),
                BackColor = Color.FromArgb(235, 235, 235),
                ForeColor = Color.DimGray
            };
            lblHint = new Label
            {
                Dock = DockStyle.Fill,
                Text = "把字幕文件从资源管理器拖到这里\n即可在此栏打开对比字幕\n\n左右两栏可分别上下滚动\n选中一行会自动定位另一栏时间最接近的行",
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.Gray
            };
            lv2 = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = true,
                GridLines = true,
                HideSelection = false,
                Visible = false
            };
            lv2.Columns.Add("#", 55);
            lv2.Columns.Add("开始", 100);
            lv2.Columns.Add("结束", 100);
            lv2.Columns.Add("文本", 600);
            lv2.SelectedIndexChanged += Lv2_SelectedIndexChanged;
            lv2.KeyDown += Lv2_KeyDown;
            rightBox.Controls.Add(lv2);
            rightBox.Controls.Add(lblCompare);
            rightBox.Controls.Add(lblHint);
            _cmp.Panel2.Controls.Add(rightBox);

            // 分栏拖拽：拖到左栏打开为主字幕，拖到右栏打开为对比字幕
            Color lvBack = lv.BackColor, rbBack = rightBox.BackColor;
            Color hot = Color.FromArgb(219, 233, 247);
            split.Panel1.AllowDrop = true;
            split.Panel1.DragEnter += delegate(object s, DragEventArgs ev)
            {
                ev.Effect = ev.Data.GetDataPresent(DataFormats.FileDrop)
                    ? DragDropEffects.Copy : DragDropEffects.None;
                lv.BackColor = hot;
            };
            split.Panel1.DragLeave += delegate { lv.BackColor = lvBack; };
            split.Panel1.DragDrop += delegate(object s, DragEventArgs ev)
            {
                lv.BackColor = lvBack;
                string path = GetDropFile(ev);
                if (path == null || !ConfirmDiscard()) return;
                OpenPath(path);
            };
            _cmp.Panel2.AllowDrop = true;
            _cmp.Panel2.DragEnter += delegate(object s, DragEventArgs ev)
            {
                ev.Effect = ev.Data.GetDataPresent(DataFormats.FileDrop)
                    ? DragDropEffects.Copy : DragDropEffects.None;
                rightBox.BackColor = hot;
            };
            _cmp.Panel2.DragLeave += delegate { rightBox.BackColor = rbBack; };
            _cmp.Panel2.DragDrop += delegate(object s, DragEventArgs ev)
            {
                rightBox.BackColor = rbBack;
                string path = GetDropFile(ev);
                if (path == null) return;
                LoadComparePath(path);
            };

            // 下方编辑面板：左右各一套（与上面两栏一一对应）
            _split2 = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical
            };
            ed1 = new DetailPane(this, 1, lv);
            ed2 = new DetailPane(this, 2, lv2);
            lv.DoubleClick += delegate { ed1.txtText.Focus(); };
            lv2.DoubleClick += delegate { ed2.txtText.Focus(); };
            _split2.Panel1.Controls.Add(ed1);
            _split2.Panel2.Controls.Add(ed2);
            split.Panel2.Controls.Add(_split2);

            Controls.Add(split);
            split.BringToFront();
        }

        void BuildStatus()
        {
            StatusStrip ss = new StatusStrip();
            lblFile = new ToolStripStatusLabel("未打开文件");
            lblStatus = new ToolStripStatusLabel("");
            ss.Items.Add(lblFile);
            ss.Items.Add(lblStatus);
            Controls.Add(ss);
        }

        // ---------- 特效预览 ----------
        private class PreviewStyle
        {
            public Color Color = Color.White;
            public bool Bold, Italic, Underline, Strike;
            public float Size = 20;
            public string FontName = "Microsoft YaHei";
            public int Blur = 0;
            public int Align = 2; // ASS \an 1-9，默认 2（下中）
        }

        // 由 DetailPane 调用：渲染某一栏选中字幕的特效预览
        void PaintPreview(Panel pv, int side, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            Rectangle clip = pv.ClientRectangle;
            using (SolidBrush cb = new SolidBrush(Color.FromArgb(110, 110, 110)))
                g.DrawString("特效预览", this.Font, cb, 6, 4);
            SubtitleFile pf = FileOf(side);
            if (pf == null) return;
            int idx = PaneOf(side).ShownIndex;
            if (idx < 0 || idx >= pf.Cues.Count) return;
            string raw = pf.Cues[idx].Text;
            if (string.IsNullOrEmpty(raw)) return;

            // 剧本分辨率（用于缩放字号/坐标）
            float prx = 640, pry = 480;
            if (!string.IsNullOrEmpty(pf.Header))
            {
                foreach (string hline in pf.Header.Replace("\r\n", "\n").Split('\n'))
                {
                    int p = hline.IndexOf(':');
                    if (p < 0) continue;
                    string key = hline.Substring(0, p).Trim();
                    float fv;
                    if (key == "PlayResX" && float.TryParse(hline.Substring(p + 1).Trim(), out fv) && fv > 0) prx = fv;
                    else if (key == "PlayResY" && float.TryParse(hline.Substring(p + 1).Trim(), out fv) && fv > 0) pry = fv;
                }
            }
            float scale = Math.Min(clip.Width / prx, clip.Height / pry);
            if (scale <= 0) scale = 0.2f;

            // 拆行并解析每行的覆盖标签
            string[] rawLines = raw.Replace("\r\n", "\n").Replace("\r", "\n")
                .Replace("\\N", "\n").Replace("\\n", "\n").Split('\n');
            List<PreviewStyle> styles = new List<PreviewStyle>();
            List<string> plains = new List<string>();
            foreach (string ln in rawLines)
            {
                PreviewStyle st = new PreviewStyle();
                StringBuilder plain = new StringBuilder();
                int i2 = 0;
                while (i2 < ln.Length)
                {
                    char ch = ln[i2];
                    if (ch == '{')
                    {
                        int close = ln.IndexOf('}', i2);
                        if (close < 0) { plain.Append(ln.Substring(i2)); break; }
                        ApplyAssTags(ln.Substring(i2 + 1, close - i2 - 1), st);
                        i2 = close + 1;
                    }
                    else if (ch == '\\' && i2 + 1 < ln.Length)
                    {
                        if (ln[i2 + 1] == 'h' || ln[i2 + 1] == 'H') plain.Append(' ');
                        else plain.Append(ln[i2 + 1]);
                        i2 += 2;
                    }
                    else { plain.Append(ch); i2++; }
                }
                styles.Add(st);
                plains.Add(plain.ToString());
            }

            // 字体与总高度
            int n = plains.Count;
            Font[] fonts = new Font[n];
            float[] heights = new float[n];
            float totalH = 0;
            for (int k = 0; k < n; k++)
            {
                float fs = styles[k].Size * scale;
                if (fs < 6) fs = 6;
                FontStyle fst = FontStyle.Regular;
                if (styles[k].Bold) fst |= FontStyle.Bold;
                if (styles[k].Italic) fst |= FontStyle.Italic;
                try { fonts[k] = new Font(styles[k].FontName, fs, fst); }
                catch { fonts[k] = new Font("Microsoft YaHei", fs, fst); }
                heights[k] = fs * 1.45f;
                totalH += heights[k];
            }

            // 垂直位置（按第一行的 \an 行）
            int row = (styles[0].Align - 1) / 3; // 0 下 1 中 2 上
            float pad = 10;
            float y;
            if (row == 0) y = clip.Height - totalH - pad;
            else if (row == 1) y = (clip.Height - totalH) / 2;
            else y = pad + 16;
            if (y < 20) y = 20;

            for (int k = 0; k < n; k++)
            {
                string text = plains[k];
                if (text.Length == 0) { y += heights[k]; continue; }
                SizeF sz = g.MeasureString(text, fonts[k], clip.Width - 8);
                float lx;
                int col = (styles[k].Align - 1) % 3; // 0 左 1 中 2 右
                if (col == 0) lx = 8;
                else if (col == 1) lx = (clip.Width - sz.Width) / 2;
                else lx = clip.Width - sz.Width - 8;
                if (lx < 2) lx = 2;
                DrawStyledText(g, text, fonts[k], styles[k], lx, y, sz.Width, scale);
                y += heights[k];
            }
        }

        void DrawStyledText(Graphics g, string text, Font font, PreviewStyle st, float x, float y, float w, float scale)
        {
            if (st.Blur > 0)
            {
                // 模糊近似：四周低透明度副本模拟光晕
                float r = Math.Min(st.Blur, 8) * scale * 0.6f;
                if (r < 1) r = 1;
                for (int a = 0; a < 8; a++)
                {
                    double ang = a * Math.PI / 4;
                    using (SolidBrush gb = new SolidBrush(Color.FromArgb(45, st.Color)))
                        g.DrawString(text, font, gb, x + (float)Math.Cos(ang) * r, y + (float)Math.Sin(ang) * r);
                }
            }
            using (SolidBrush b = new SolidBrush(st.Color))
                g.DrawString(text, font, b, x, y);
            float th = font.Size * 1.45f;
            using (Pen p = new Pen(st.Color))
            {
                if (st.Underline)
                    g.DrawLine(p, x, y + th - 1, x + w, y + th - 1);
                if (st.Strike)
                    g.DrawLine(p, x, y + th / 2, x + w, y + th / 2);
            }
        }

        void ApplyAssTags(string group, PreviewStyle st)
        {
            string[] tags = group.Split('\\');
            foreach (string t in tags)
            {
                if (t.Length < 2) continue;
                int iv;
                float fv;
                if (t.StartsWith("blur") && t.Length > 4 && int.TryParse(t.Substring(4), out iv)) st.Blur = iv;
                else if (t.StartsWith("be") && t.Length > 2 && int.TryParse(t.Substring(2), out iv)) st.Blur = iv;
                else if (t.StartsWith("an") && t.Length == 3 && int.TryParse(t.Substring(2), out iv) && iv >= 1 && iv <= 9) st.Align = iv;
                else if (t.StartsWith("fs") && t.Length > 2 && float.TryParse(t.Substring(2), out fv) && fv > 0) st.Size = fv;
                else if (t.StartsWith("fn") && t.Length > 2) st.FontName = t.Substring(2);
                else if (t.StartsWith("c&H") && t.Length >= 9)
                {
                    Color c = ParseAssColor(t, 3);
                    if (c != Color.Empty) st.Color = c;
                }
                else if (t.StartsWith("1c&H") && t.Length >= 10)
                {
                    Color c = ParseAssColor(t, 4);
                    if (c != Color.Empty) st.Color = c;
                }
                else if (t.StartsWith("b") && IsAssFlag(t, out iv)) st.Bold = iv != 0;
                else if (t.StartsWith("i") && IsAssFlag(t, out iv)) st.Italic = iv != 0;
                else if (t.StartsWith("u") && IsAssFlag(t, out iv)) st.Underline = iv != 0;
                else if (t.StartsWith("s") && IsAssFlag(t, out iv)) st.Strike = iv != 0;
                // 其余标签（\pos \move \fr \fad \t 等）预览中忽略
            }
        }

        static bool IsAssFlag(string t, out int v)
        {
            v = 0;
            if (t.Length < 2) return false;
            char c = t[1];
            if ((c >= '0' && c <= '9') || c == '-')
                return int.TryParse(t.Substring(1, 1), out v);
            return false;
        }

        static Color ParseAssColor(string t, int start)
        {
            // ASS 颜色格式 &HBBGGRR&
            try
            {
                string hex = t.Substring(start + 1, 6);
                int bb = Convert.ToInt32(hex.Substring(0, 2), 16);
                int gg = Convert.ToInt32(hex.Substring(2, 2), 16);
                int rr = Convert.ToInt32(hex.Substring(4, 2), 16);
                return Color.FromArgb(rr, gg, bb);
            }
            catch { return Color.Empty; }
        }

        // ---------- 列表刷新 ----------
        void RefreshList()
        {
            int sel = SelectedIndex();
            _loading = true;
            ed1.ResetShown();
            lv.BeginUpdate();
            lv.Items.Clear();
            if (_file != null)
            {
                for (int i = 0; i < _file.Cues.Count; i++)
                {
                    Cue c = _file.Cues[i];
                    ListViewItem it = new ListViewItem((i + 1).ToString());
                    it.SubItems.Add(T.Fmt(_file, c.Start));
                    it.SubItems.Add(T.Fmt(_file, c.End));
                    it.SubItems.Add(FirstLine(c.Text));
                    it.Tag = i;
                    lv.Items.Add(it);
                }
            }
            lv.EndUpdate();
            if (_file != null && sel >= 0 && sel < lv.Items.Count)
            {
                lv.Items[sel].Selected = true;
                lv.Items[sel].EnsureVisible();
            }
            if (ed1 != null) ed1.LoadDetail();
            _loading = false;
            UpdateMainHeader();
            UpdateStatus();
        }

        void UpdateMainHeader()
        {
            if (lblMain == null) return;
            if (_file == null)
            {
                lblMain.Text = "主：未打开（把字幕文件拖到本栏，或 Ctrl+O 打开）";
            }
            else
            {
                string name = string.IsNullOrEmpty(_file.FilePath)
                    ? "未命名" : Path.GetFileName(_file.FilePath);
                lblMain.Text = string.Format("主：{0}（{1} 条）", name, _file.Cues.Count);
            }
        }

        static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int idx = text.IndexOf('\n');
            return idx < 0 ? text : text.Substring(0, idx) + " …";
        }

        // ---------- 左右栏 / 编辑面板联动 ----------
        void SetActiveSide(int side) { _activeSide = side; }

        SubtitleFile FileOf(int side) { return side == 1 ? _file : _file2; }

        ListView ListOf(int side) { return side == 1 ? lv : lv2; }

        DetailPane PaneOf(int side) { return side == 1 ? ed1 : ed2; }

        int SelIndex(ListView l)
        {
            if (l.SelectedItems.Count == 0) return -1;
            object tag = l.SelectedItems[0].Tag;
            return tag is int ? (int)tag : -1;
        }

        int SelectedIndex() { return SelIndex(lv); }

        void Lv_SelectedIndexChanged(object sender, EventArgs e)
        {
            // 对比联动同步选中时不改变活动侧，否则删除/平移会作用到另一侧
            if (_syncGuard) return;
            _activeSide = 1;
            ed1.LoadDetail();
            SyncHighlight(1);
        }

        void Lv_KeyDown(object sender, KeyEventArgs e)
        {
            _activeSide = 1;
            if (e.KeyCode == Keys.Delete) { DeleteCue(null, null); e.Handled = true; }
            else if (e.KeyCode == Keys.Insert && e.Modifiers == Keys.Control) { InsertCue(null, null); e.Handled = true; }
        }

        void Lv2_KeyDown(object sender, KeyEventArgs e)
        {
            _activeSide = 2;
            if (e.KeyCode == Keys.Delete) { DeleteCue(null, null); e.Handled = true; }
            else if (e.KeyCode == Keys.Insert && e.Modifiers == Keys.Control) { InsertCue(null, null); e.Handled = true; }
        }

        void MainForm_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.S)
            {
                if (e.Shift) SaveFileAs(null, null); else SaveFile(null, null);
                e.Handled = true;
            }
        }

        public void OpenPath(string path)
        {
            try
            {
                Encoding enc; bool bom;
                string content = SubtitleIO.DetectAndRead(path, out enc, out bom);
                SubtitleFile f = SubtitleIO.Parse(path, content);
                f.Encoding = enc; f.HasBom = bom;
                _file = f;
                _lastDir = Path.GetDirectoryName(path);
                Text = "字幕编辑器 v" + AppInfo.Version + " - " + Path.GetFileName(path);
                lblFile.Text = path;
                RefreshList();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打开失败：" + ex.Message, "字幕编辑器",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        bool ConfirmDiscard() { return ConfirmDiscardFor(_activeSide); }

        bool ConfirmDiscardFor(int side)
        {
            SubtitleFile f = FileOf(side);
            if (f == null || !f.Dirty) return true;
            DialogResult r = MessageBox.Show(this, "当前字幕有未保存的修改，是否保存？", "字幕编辑器",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (r == DialogResult.Cancel) return false;
            if (r == DialogResult.Yes) return DoSave(side);
            return true;
        }

        // ---------- 文件操作 ----------
        void NewFile(object sender, EventArgs e)
        {
            if (!ConfirmDiscard()) return;
            _file = new SubtitleFile();
            _file.Format = "srt";
            Text = "字幕编辑器 v" + AppInfo.Version + " - 新建 (SRT)";
            lblFile.Text = "新建字幕";
            RefreshList();
        }

        // ---------- 对比功能 ----------
        void OpenCompare(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Filter = "字幕文件|*.srt;*.ass;*.ssa;*.vtt|所有文件|*.*";
                ofd.Title = "打开对比字幕";
                if (!string.IsNullOrEmpty(_lastDir) && Directory.Exists(_lastDir))
                    ofd.InitialDirectory = _lastDir;
                if (ofd.ShowDialog(this) != DialogResult.OK) return;
                LoadComparePath(ofd.FileName);
            }
        }

        // 加载文件到右栏（对比视图），菜单/工具栏/拖拽共用
        bool LoadComparePath(string path)
        {
            try
            {
                Encoding enc; bool bom;
                string content = SubtitleIO.DetectAndRead(path, out enc, out bom);
                SubtitleFile f = SubtitleIO.Parse(path, content);
                f.Encoding = enc; f.HasBom = bom;
                _file2 = f;
                _lastDir = Path.GetDirectoryName(path);
                FillList2();
                SyncFindDialog();
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打开对比字幕失败：" + ex.Message, "字幕编辑器",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        void CloseCompare(object sender, EventArgs e)
        {
            if (_file2 == null) return;
            _file2 = null;
            lv2.Items.Clear();
            FillList2();
            SyncFindDialog();
        }

        void FillList2()
        {
            bool has = _file2 != null;
            ed2.ResetShown();
            lv2.BeginUpdate();
            lv2.Items.Clear();
            if (has)
            {
                for (int i = 0; i < _file2.Cues.Count; i++)
                {
                    Cue c = _file2.Cues[i];
                    ListViewItem it = new ListViewItem((i + 1).ToString());
                    it.SubItems.Add(T.Fmt(_file2, c.Start));
                    it.SubItems.Add(T.Fmt(_file2, c.End));
                    it.SubItems.Add(FirstLine(c.Text));
                    it.Tag = i;
                    lv2.Items.Add(it);
                }
            }
            lv2.EndUpdate();
            lv2.Visible = has;
            lblHint.Visible = !has;
            lblCompare.Text = has
                ? string.Format("对比：{0}（{1} 条）", Path.GetFileName(_file2.FilePath), _file2.Cues.Count)
                : "对比：未打开（把字幕文件拖到本栏，或工具栏【打开对比】）";
            if (ed2 != null) ed2.LoadDetail();
            UpdateStatus();
        }

        void Lv2_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_syncGuard) return;
            _activeSide = 2;
            ed2.LoadDetail();
            SyncHighlight(2);
        }

        // 选中一栏时，另一栏自动定位到开始时间最接近的行
        void SyncHighlight(int from)
        {
            if (_file == null || _file2 == null) return;
            if (from == 1)
            {
                int i = SelectedIndex();
                if (i < 0) return;
                int j = NearestIn(_file2.Cues, _file.Cues[i].Start);
                if (j < 0) return;
                if (lv2.SelectedItems.Count == 1 && (int)lv2.SelectedItems[0].Tag == j) return;
                _syncGuard = true;
                ClearSelection(lv2);
                lv2.Items[j].Selected = true;
                lv2.Items[j].EnsureVisible();
                _syncGuard = false;
            }
            else
            {
                if (lv2.SelectedItems.Count != 1) return;
                object tag = lv2.SelectedItems[0].Tag;
                int j = tag is int ? (int)tag : -1;
                if (j < 0) return;
                int i = NearestIn(_file.Cues, _file2.Cues[j].Start);
                if (i < 0) return;
                if (lv.SelectedItems.Count == 1 && (int)lv.SelectedItems[0].Tag == i) return;
                _syncGuard = true;
                ClearSelection(lv);
                lv.Items[i].Selected = true;
                lv.Items[i].EnsureVisible();
                _syncGuard = false;
            }
        }

        static int NearestIn(List<Cue> list, long t)
        {
            int best = -1; long bestd = long.MaxValue;
            for (int k = 0; k < list.Count; k++)
            {
                long d = list[k].Start - t;
                if (d < 0) d = -d;
                if (d < bestd) { bestd = d; best = k; }
            }
            return best;
        }

        void OpenFile(object sender, EventArgs e)
        {
            if (!ConfirmDiscard()) return;
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Filter = "字幕文件|*.srt;*.ass;*.ssa;*.vtt|所有文件|*.*";
                ofd.Title = "打开字幕文件";
                if (!string.IsNullOrEmpty(_lastDir) && Directory.Exists(_lastDir))
                    ofd.InitialDirectory = _lastDir;
                if (ofd.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    Encoding enc; bool bom;
                    string content = SubtitleIO.DetectAndRead(ofd.FileName, out enc, out bom);
                    SubtitleFile f = SubtitleIO.Parse(ofd.FileName, content);
                    f.Encoding = enc; f.HasBom = bom;
                    _file = f;
                    _lastDir = Path.GetDirectoryName(ofd.FileName);
                    Text = "字幕编辑器 v" + AppInfo.Version + " - " + Path.GetFileName(ofd.FileName);
                    lblFile.Text = ofd.FileName;
                    RefreshList();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "打开失败：" + ex.Message, "字幕编辑器",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        bool DoSave() { return DoSave(_activeSide); }

        bool DoSave(int side)
        {
            SubtitleFile f = FileOf(side);
            if (f == null) return false;
            try
            {
                string path = f.FilePath;
                if (string.IsNullOrEmpty(path)) return DoSaveAs(side, null);
                string content = SubtitleIO.Serialize(f);
                SubtitleIO.WriteWithEncoding(path, content, f.Encoding, f.HasBom);
                f.Dirty = false;
                lblFile.Text = path;
                if (side == 1) RefreshList(); else FillList2();
                UpdateStatus();
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存失败：" + ex.Message, "字幕编辑器",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        void SaveFile(object sender, EventArgs e) { DoSave(); }

        bool DoSaveAs(string targetFormat) { return DoSaveAs(_activeSide, targetFormat); }

        // targetFormat: null=普通另存为；"srt"/"ass"/"vtt"=指定目标格式的转存
        bool DoSaveAs(int side, string targetFormat)
        {
            SubtitleFile f = FileOf(side);
            if (f == null) return false;
            string fmt = targetFormat ?? f.Format;
            string defExt = "." + fmt;
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                // 目标格式排在筛选列表最前，默认选中
                if (fmt == "ass")
                    sfd.Filter = "ASS/SSA 字幕|*.ass;*.ssa|SRT 字幕|*.srt|WebVTT 字幕|*.vtt|所有文件|*.*";
                else if (fmt == "vtt")
                    sfd.Filter = "WebVTT 字幕|*.vtt|SRT 字幕|*.srt|ASS/SSA 字幕|*.ass;*.ssa|所有文件|*.*";
                else
                    sfd.Filter = "SRT 字幕|*.srt|ASS/SSA 字幕|*.ass;*.ssa|WebVTT 字幕|*.vtt|所有文件|*.*";
                string baseName = string.IsNullOrEmpty(f.FilePath)
                    ? "subtitle" : Path.GetFileNameWithoutExtension(f.FilePath);
                sfd.FileName = baseName + defExt;
                sfd.Title = (targetFormat != null && targetFormat != f.Format)
                    ? "格式转换并另存为" : "另存为";
                if (!string.IsNullOrEmpty(_lastDir) && Directory.Exists(_lastDir))
                    sfd.InitialDirectory = _lastDir;
                if (sfd.ShowDialog(this) != DialogResult.OK) return false;
                try
                {
                    string ext = Path.GetExtension(sfd.FileName).ToLowerInvariant();
                    if (ext == ".ssa") ext = ".ass";
                    string oldFormat = f.Format;
                    if (ext == ".ass") f.Format = "ass";
                    else if (ext == ".vtt") f.Format = "vtt";
                    else f.Format = "srt";
                    // 转换格式时清空旧格式的文件头，避免残留（如 ASS 头混入 SRT）
                    if (f.Format != oldFormat) f.Header = "";
                    f.FilePath = sfd.FileName;
                    string content = SubtitleIO.Serialize(f);
                    Encoding outEnc = f.Encoding;
                    bool outBom = f.HasBom;
                    if (outEnc == Encoding.GetEncoding(936) && f.Format != "ass")
                    {
                        // 转换格式时默认输出 UTF-8 BOM，兼容性更好
                        outEnc = new UTF8Encoding(false);
                        outBom = true;
                    }
                    SubtitleIO.WriteWithEncoding(f.FilePath, content, outEnc, outBom);
                    f.Dirty = false;
                    _lastDir = Path.GetDirectoryName(f.FilePath);
                    if (side == 1)
                        Text = "字幕编辑器 v" + AppInfo.Version + " - " + Path.GetFileName(f.FilePath);
                    lblFile.Text = f.FilePath;
                    if (side == 1) RefreshList(); else FillList2();
                    return true;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "保存失败：" + ex.Message, "字幕编辑器",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }
            }
        }

        void SaveFileAs(object sender, EventArgs e) { DoSaveAs(null); }

        // ---------- 编辑操作（作用于当前活动栏：左=主字幕，右=对比字幕） ----------
        void RefreshSide(int side)
        {
            if (side == 1) RefreshList(); else FillList2();
        }

        void ClearSelection(ListView l)
        {
            foreach (ListViewItem it in l.Items) it.Selected = false;
        }

        void SelectInList(int side, int idx)
        {
            ListView l = ListOf(side);
            if (idx >= 0 && idx < l.Items.Count)
            {
                ClearSelection(l);
                l.Items[idx].Selected = true;
                l.Items[idx].EnsureVisible();
            }
        }

        // ---------- 查找 / 替换 ----------
        FindReplaceDialog _frd;

        // 主窗口开始退出（WinForms 会先触发被拥有窗体的 FormClosing，
        // 若对话框此时取消关闭，会连带中止主窗口关闭，导致“无法退出”）
        bool _appShuttingDown = false;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0010) _appShuttingDown = true;
            base.WndProc(ref m);
        }

        void OpenFind(object sender, EventArgs e)
        {
            if (_frd == null || _frd.IsDisposed) _frd = new FindReplaceDialog(this);
            // 关闭（X）只隐藏对话框，再次点查找必须重新显示，否则看似“没反应”
            if (!_frd.Visible) _frd.Show(this);
            _frd.SyncScope();
            _frd.BringToFront();
            _frd.txtFind.Focus();
        }

        void OpenReplace(object sender, EventArgs e)
        {
            OpenFind(sender, e);
            _frd.txtReplace.Focus();
        }

        void SyncFindDialog()
        {
            if (_frd != null && !_frd.IsDisposed) _frd.SyncScope();
        }

        void InsertCue(object sender, EventArgs e)
        {
            int side = _activeSide;
            SubtitleFile f = FileOf(side);
            if (f == null) return;
            int i = SelIndex(ListOf(side));
            Cue c;
            if (i >= 0)
            {
                Cue prev = i > 0 ? f.Cues[i - 1] : null;
                long start = prev != null ? prev.End : f.Cues[i].Start;
                long end = start + 1500;
                c = new Cue { Start = start, End = end, Text = "" };
                f.Cues.Insert(i + 1, c);
            }
            else
            {
                long start = f.Cues.Count > 0 ? f.Cues[f.Cues.Count - 1].End : 0;
                c = new Cue { Start = start, End = start + 1500, Text = "" };
                f.Cues.Add(c);
            }
            f.Dirty = true;
            RefreshSide(side);
            SelectInList(side, f.Cues.IndexOf(c));
            PaneOf(side).txtText.Focus();
        }

        void DeleteCue(object sender, EventArgs e)
        {
            int side = _activeSide;
            SubtitleFile f = FileOf(side);
            if (f == null) return;
            ListView l = ListOf(side);
            List<int> idxs = new List<int>();
            foreach (ListViewItem it in l.SelectedItems)
            {
                object tag = it.Tag;
                if (tag is int) idxs.Add((int)tag);
            }
            if (idxs.Count == 0) return;
            idxs.Sort();
            string msg = idxs.Count == 1
                ? "删除第 " + (idxs[0] + 1) + " 条字幕？"
                : "删除选中的 " + idxs.Count + " 条字幕？";
            if (MessageBox.Show(this, msg, "字幕编辑器",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            for (int k = idxs.Count - 1; k >= 0; k--) f.Cues.RemoveAt(idxs[k]);
            f.Dirty = true;
            RefreshSide(side);
        }

        void SplitCue(object sender, EventArgs e)
        {
            int side = _activeSide;
            SubtitleFile f = FileOf(side);
            if (f == null) return;
            int i = SelIndex(ListOf(side));
            if (i < 0) { MessageBox.Show(this, "请先选中一条字幕。", "字幕编辑器"); return; }
            Cue c = f.Cues[i];
            string text = c.Text;
            int caret = PaneOf(side).txtText.SelectionStart;
            if (caret <= 0 || caret >= text.Length) caret = text.Length / 2;
            string t1 = text.Substring(0, caret);
            string t2 = text.Substring(caret);
            if (t1.Trim().Length == 0 || t2.Trim().Length == 0)
            {
                MessageBox.Show(this, "无法在当前位置拆分（内容为空）。", "字幕编辑器");
                return;
            }
            long mid = (c.Start + c.End) / 2;
            Cue c2 = new Cue { Start = mid, End = c.End, Text = t2 };
            c.Text = t1;
            c.End = mid;
            f.Cues.Insert(i + 1, c2);
            f.Dirty = true;
            RefreshSide(side);
        }

        void MergeCue(object sender, EventArgs e)
        {
            int side = _activeSide;
            SubtitleFile f = FileOf(side);
            if (f == null) return;
            int i = SelIndex(ListOf(side));
            if (i < 0 || i + 1 >= f.Cues.Count)
            {
                MessageBox.Show(this, "请选中一条字幕（且后面还有下一条）。", "字幕编辑器");
                return;
            }
            Cue a = f.Cues[i], b = f.Cues[i + 1];
            a.Text = a.Text + "\n" + b.Text;
            a.End = Math.Max(a.End, b.End);
            f.Cues.RemoveAt(i + 1);
            f.Dirty = true;
            RefreshSide(side);
        }

        void SortCues(object sender, EventArgs e)
        {
            int side = _activeSide;
            SubtitleFile f = FileOf(side);
            if (f == null || f.Cues.Count < 2) return;
            f.Cues.Sort(delegate(Cue x, Cue y) { return x.Start.CompareTo(y.Start); });
            f.Dirty = true;
            RefreshSide(side);
        }

        void CheckOverlap(object sender, EventArgs e)
        {
            int side = _activeSide;
            SubtitleFile f = FileOf(side);
            if (f == null) return;
            List<Cue> sorted = new List<Cue>(f.Cues);
            sorted.Sort(delegate(Cue x, Cue y) { return x.Start.CompareTo(y.Start); });
            List<string> problems = new List<string>();
            for (int i = 0; i + 1 < sorted.Count && problems.Count < 5; i++)
            {
                if (sorted[i].End > sorted[i + 1].Start)
                {
                    problems.Add(string.Format("第 {0} 条结束于 {1}，与第 {2} 条（开始 {3}）重叠",
                        i + 1, T.Fmt(f, sorted[i].End), i + 2, T.Fmt(f, sorted[i + 1].Start)));
                }
            }
            if (problems.Count == 0)
                MessageBox.Show(this, "未发现时间重叠。", "检查重叠",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            else
                MessageBox.Show(this, string.Join("\n", problems.ToArray()) +
                    (problems.Count == 5 ? "\n…" : ""), "发现时间重叠",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        void ShiftTime(int dir)
        {
            int side = _activeSide;
            SubtitleFile f = FileOf(side);
            if (f == null) return;
            long delta = dir * (long)nudShift.Value;
            ListView l = ListOf(side);
            List<int> idxs = new List<int>();
            foreach (ListViewItem it in l.SelectedItems)
            {
                object tag = it.Tag;
                if (tag is int) idxs.Add((int)tag);
            }
            idxs.Sort();
            if (idxs.Count == 0)
            {
                // 未选中任何行：整体平移（沿用原有便利行为）
                foreach (Cue c in f.Cues)
                {
                    c.Start = Math.Max(0, c.Start + delta);
                    c.End = Math.Max(0, c.End + delta);
                }
            }
            else
            {
                // 与删除一致：选中哪行平移哪行，多选则平移全部选中行
                foreach (int i in idxs)
                {
                    Cue c = f.Cues[i];
                    c.Start = Math.Max(0, c.Start + delta);
                    c.End = Math.Max(0, c.End + delta);
                }
            }
            f.Dirty = true;
            RefreshSide(side);
            if (idxs.Count > 0)
            {
                ClearSelection(l);
                foreach (int i in idxs) if (i < l.Items.Count) l.Items[i].Selected = true;
            }
        }

        void UpdateStatus()
        {
            string main = "";
            if (_file != null)
                main = string.Format("{0} 条字幕  {1}  {2}",
                    _file.Cues.Count, _file.Format.ToUpper(), _file.Dirty ? "● 已修改" : "已保存");
            string cmp = _file2 != null
                ? string.Format("  |  对比：{0}（{1} 条）",
                    Path.GetFileName(_file2.FilePath), _file2.Cues.Count)
                : "";
            lblStatus.Text = main + cmp;
        }

        void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!ConfirmDiscardFor(1) || !ConfirmDiscardFor(2))
            {
                e.Cancel = true; _appShuttingDown = false; return;
            }
            // 随主窗口一起关掉查找对话框，避免残留窗口导致无法正常退出
            if (_frd != null && !_frd.IsDisposed)
            {
                _frd.AppClosing = true;
                try { _frd.Close(); } catch { }
            }
            SaveConfig();
        }

        // ---------- 下方编辑面板（左/右各一套，与上方两栏一一对应） ----------
        class DetailPane : Panel
        {
            public readonly MainForm Owner;
            public readonly int Side;
            public readonly ListView List;
            public TextBox txtStart, txtEnd, txtText;
            public Panel preview;
            Label lblDur;
            int _shown = -1;   // 当前详情显示的行号（可能来自查找跳转而非列表选中）

            public int ShownIndex { get { return _shown; } }

            // 列表重建后行号失效，重置详情指向，避免编辑误写
            public void ResetShown() { _shown = -1; }

            public DetailPane(MainForm owner, int side, ListView list)
            {
                Owner = owner;
                Side = side;
                List = list;
                Dock = DockStyle.Fill;
                Padding = new Padding(8, 6, 8, 6);

                Label l1 = new Label { Text = "开始:", Location = new Point(10, 12), AutoSize = true };
                txtStart = new TextBox { Location = new Point(55, 9), Width = 105 };
                Label l2 = new Label { Text = "结束:", Location = new Point(170, 12), AutoSize = true };
                txtEnd = new TextBox { Location = new Point(210, 9), Width = 105 };
                Label l3 = new Label { Text = "时长:", Location = new Point(325, 12), AutoSize = true };
                lblDur = new Label { Location = new Point(365, 12), AutoSize = true, ForeColor = Color.DimGray };
                Label l4 = new Label { Text = "字幕内容:", Location = new Point(10, 44), AutoSize = true };
                txtText = new MultilineTextBox
                {
                    Location = new Point(10, 64),
                    Multiline = true,
                    ScrollBars = ScrollBars.Vertical,
                    AcceptsTab = true,
                    WordWrap = true
                };
                // 特效预览（像播放器一样渲染 ASS/SSA 特效）
                preview = new Panel
                {
                    BackColor = Color.Black,
                    Size = new Size(240, 120)
                };
                preview.Paint += Preview_Paint;

                Controls.Add(l1); Controls.Add(txtStart);
                Controls.Add(l2); Controls.Add(txtEnd);
                Controls.Add(l3); Controls.Add(lblDur);
                Controls.Add(l4); Controls.Add(txtText);
                Controls.Add(preview);

                txtStart.TextChanged += Detail_TimeChanged;
                txtEnd.TextChanged += Detail_TimeChanged;
                txtText.TextChanged += Detail_TextChanged;
                Enter += delegate { Owner.SetActiveSide(Side); };
                Resize += delegate { LayoutControls(); };
                LayoutControls();
            }

            SubtitleFile F { get { return Owner.FileOf(Side); } }

            void LayoutControls()
            {
                int w = ClientSize.Width, h = ClientSize.Height;
                int pw = Math.Min(240, Math.Max(110, w / 3));
                int ph = Math.Max(40, h - 74);
                preview.Size = new Size(pw, ph);
                preview.Location = new Point(Math.Max(10, w - pw - 12), 64);
                txtText.Size = new Size(Math.Max(80, preview.Left - 20), ph);
            }

            public void LoadDetail(int? idx = null)
            {
                Owner._loading = true;
                SubtitleFile f = F;
                int i = idx.HasValue ? idx.Value : Owner.SelIndex(List);
                _shown = i;
                if (f == null || i < 0 || i >= f.Cues.Count)
                {
                    txtStart.Text = ""; txtEnd.Text = ""; txtText.Text = "";
                    txtStart.Enabled = txtEnd.Enabled = txtText.Enabled = false;
                }
                else
                {
                    Cue c = f.Cues[i];
                    txtStart.Enabled = txtEnd.Enabled = txtText.Enabled = true;
                    txtStart.Text = T.Fmt(f, c.Start);
                    txtEnd.Text = T.Fmt(f, c.End);
                    txtText.Text = c.Text;
                }
                UpdateDuration();
                Owner._loading = false;
                preview.Invalidate();
            }

            void UpdateDuration()
            {
                SubtitleFile f = F;
                int i = _shown;
                if (f == null || i < 0 || i >= f.Cues.Count) { lblDur.Text = ""; return; }
                Cue c = f.Cues[i];
                long d = c.End - c.Start;
                if (d < 0) d = 0;
                lblDur.Text = string.Format("{0:00}:{1:00}.{2:000}",
                    d / 60000 % 100, d / 1000 % 60, d % 1000);
            }

            void Detail_TimeChanged(object sender, EventArgs e)
            {
                if (Owner._loading) return;
                SubtitleFile f = F;
                if (f == null) return;
                int i = _shown;
                if (i < 0 || i >= f.Cues.Count) return;
                Cue c = f.Cues[i];
                bool changed = false;
                long s, en;
                if (T.TryParseSrt(txtStart.Text, out s) || T.TryParseAss(txtStart.Text, out s))
                {
                    if (s != c.Start) { c.Start = s; changed = true; }
                }
                if (T.TryParseSrt(txtEnd.Text, out en) || T.TryParseAss(txtEnd.Text, out en))
                {
                    if (en < c.Start) en = c.Start;
                    if (en != c.End) { c.End = en; changed = true; }
                }
                if (changed)
                {
                    f.Dirty = true;
                    ListViewItem it = List.Items[i];
                    it.SubItems[1].Text = T.Fmt(f, c.Start);
                    it.SubItems[2].Text = T.Fmt(f, c.End);
                    UpdateDuration();
                    Owner.UpdateStatus();
                }
            }

            void Detail_TextChanged(object sender, EventArgs e)
            {
                if (Owner._loading) return;
                SubtitleFile f = F;
                if (f == null) return;
                int i = _shown;
                if (i < 0 || i >= f.Cues.Count) return;
                f.Cues[i].Text = txtText.Text;
                f.Dirty = true;
                List.Items[i].SubItems[3].Text = MainForm.FirstLine(txtText.Text);
                preview.Invalidate();
            }

            void Preview_Paint(object sender, PaintEventArgs e)
            {
                Owner.PaintPreview(preview, Side, e);
            }
        }

        // ---------- 查找 / 替换对话框（非模态，范围区分主/对比） ----------
        class FindReplaceDialog : Form
        {
            public readonly MainForm Host;
            public TextBox txtFind, txtReplace;
            CheckBox chkCase;
            ComboBox cmbScope;
            Button btnPrev, btnNext, btnOne, btnAll, btnClose;
            Label lblResult;
            int _side = 1;
            // 主窗口退出时置 true，允许对话框真正关闭（平时 X 只隐藏）
            public bool AppClosing = false;



            public FindReplaceDialog(MainForm owner)
            {
                Host = owner;
                Text = "查找 / 替换";
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = false;
                MinimizeBox = false;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.CenterParent;
                ClientSize = new Size(430, 168);

                Label l0 = new Label { Text = "范围:", Location = new Point(10, 14), AutoSize = true };
                cmbScope = new ComboBox { Location = new Point(50, 10), Width = 66, DropDownStyle = ComboBoxStyle.DropDownList };
                cmbScope.Items.Add("主");
                cmbScope.Items.Add("对比");
                cmbScope.SelectedIndex = 0;
                chkCase = new CheckBox { Text = "区分大小写", Location = new Point(136, 12), AutoSize = true };

                Label l1 = new Label { Text = "查找:", Location = new Point(10, 46), AutoSize = true };
                txtFind = new TextBox { Location = new Point(60, 42), Width = 358 };
                Label l2 = new Label { Text = "替换为:", Location = new Point(10, 76), AutoSize = true };
                txtReplace = new TextBox { Location = new Point(60, 72), Width = 358 };

                btnPrev = new Button { Text = "上一个", Location = new Point(10, 102), Size = new Size(75, 26) };
                btnNext = new Button { Text = "下一个", Location = new Point(90, 102), Size = new Size(75, 26) };
                btnOne = new Button { Text = "替换", Location = new Point(175, 102), Size = new Size(60, 26) };
                btnAll = new Button { Text = "全部替换", Location = new Point(240, 102), Size = new Size(80, 26) };
                btnClose = new Button { Text = "关闭", Location = new Point(330, 102), Size = new Size(60, 26) };

                lblResult = new Label { Location = new Point(10, 138), AutoSize = true, ForeColor = Color.DimGray, Text = " " };

                Controls.Add(l0); Controls.Add(cmbScope); Controls.Add(chkCase);
                Controls.Add(l1); Controls.Add(txtFind);
                Controls.Add(l2); Controls.Add(txtReplace);
                Controls.Add(btnPrev); Controls.Add(btnNext); Controls.Add(btnOne);
                Controls.Add(btnAll); Controls.Add(btnClose);
                Controls.Add(lblResult);

                cmbScope.SelectedIndexChanged += delegate
                {
                    _side = cmbScope.SelectedIndex + 1;
                    ClearMark();
                    lblResult.Text = " ";
                };
                txtFind.KeyDown += delegate(object s, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; FindNext(1); }
                };
                txtReplace.KeyDown += delegate(object s, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ReplaceOne(); }
                };
                btnPrev.Click += delegate { FindNext(-1); };
                btnNext.Click += delegate { FindNext(1); };
                btnOne.Click += delegate { ReplaceOne(); };
                btnAll.Click += delegate { ReplaceAll(); };
                btnClose.Click += delegate { ClearMark(); Hide(); };
                // 点 X 只隐藏，保留已输入的查找/替换内容；主窗口退出时允许真正关闭
                FormClosing += delegate(object s, FormClosingEventArgs e)
                {
                    // 用户点 X：只隐藏、保留输入内容；主窗口退出时：放行真正关闭
                    if (AppClosing || Host._appShuttingDown) return;
                    e.Cancel = true; ClearMark(); Hide();
                };
            }

            string ScopeName { get { return _side == 1 ? "主" : "对比"; } }

            // 对比文件打开/关闭后同步范围：对比未打开时自动回到“主”
            public void SyncScope()
            {
                bool has2 = Host._file2 != null;
                if (!has2 && _side == 2) { _side = 1; cmbScope.SelectedIndex = 0; }
                else cmbScope.SelectedIndex = _side - 1;
            }

            SubtitleFile Target()
            {
                SubtitleFile f = Host.FileOf(_side);
                if (f == null) { lblResult.Text = ScopeName + "：未打开字幕文件"; return null; }
                if (txtFind.Text.Length == 0) { lblResult.Text = "请先输入查找内容"; return null; }
                return f;
            }

            List<int> Hits(SubtitleFile f)
            {
                List<int> r = new List<int>();
                bool cs = chkCase.Checked;
                for (int i = 0; i < f.Cues.Count; i++)
                {
                    string t = f.Cues[i].Text ?? "";
                    bool hit = cs
                        ? t.IndexOf(txtFind.Text, StringComparison.Ordinal) >= 0
                        : t.IndexOf(txtFind.Text, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (hit) r.Add(i);
                }
                return r;
            }

            Regex MakeRx()
            {
                return new Regex(Regex.Escape(txtFind.Text),
                    chkCase.Checked ? RegexOptions.None : RegexOptions.IgnoreCase);
            }

            // 命中行高亮：只在查找范围一侧的列表用黄色底标记
            static readonly Color HitColor = Color.FromArgb(255, 255, 236, 139);
            ListViewItem _hl1, _hl2;

            void ClearMark()
            {
                if (_hl1 != null) { _hl1.BackColor = Color.Empty; _hl1 = null; }
                if (_hl2 != null) { _hl2.BackColor = Color.Empty; _hl2 = null; }
            }

            void MarkHit(int side, int idx)
            {
                ClearMark();
                ListView l = Host.ListOf(side);
                if (idx < 0 || idx >= l.Items.Count) return;
                ListViewItem it = l.Items[idx];
                it.BackColor = HitColor;
                if (side == 1) _hl1 = it; else _hl2 = it;
            }

            void FindNext(int dir)
            {
                SubtitleFile f = Target();
                if (f == null) return;
                List<int> hits = Hits(f);
                if (hits.Count == 0) { lblResult.Text = ScopeName + "：未找到"; return; }
                int cur = Host.PaneOf(_side).ShownIndex;
                if (cur < 0) cur = Host.SelIndex(Host.ListOf(_side));
                int pos = -1;
                if (dir > 0)
                {
                    for (int k = 0; k < hits.Count; k++) if (hits[k] > cur) { pos = k; break; }
                    if (pos < 0) pos = 0; // 循环到开头
                }
                else
                {
                    for (int k = hits.Count - 1; k >= 0; k--) if (hits[k] < cur) { pos = k; break; }
                    if (pos < 0) pos = hits.Count - 1; // 循环到末尾
                }
                ListView l = Host.ListOf(_side);
                int idx = hits[pos];
                if (idx < l.Items.Count) l.Items[idx].EnsureVisible();
                Host.PaneOf(_side).LoadDetail(idx);
                MarkHit(_side, idx);
                lblResult.Text = ScopeName + "：第 " + (pos + 1) + " / " + hits.Count + " 处";
            }

            void ReplaceOne()
            {
                SubtitleFile f = Target();
                if (f == null) return;
                int i = Host.PaneOf(_side).ShownIndex;
                if (i < 0) i = Host.SelIndex(Host.ListOf(_side));
                if (i < 0 || i >= f.Cues.Count)
                {
                    lblResult.Text = ScopeName + "：请先选中一行，或先点“下一个”";
                    return;
                }
                Regex rx = MakeRx();
                int n = rx.Matches(f.Cues[i].Text).Count;
                if (n == 0) { lblResult.Text = ScopeName + "：当前行不含查找内容"; return; }
                f.Cues[i].Text = rx.Replace(f.Cues[i].Text, txtReplace.Text);
                f.Dirty = true;
                ClearMark();
                Host.RefreshSide(_side);
                Host.PaneOf(_side).LoadDetail(i);
                lblResult.Text = ScopeName + "：当前行已替换 " + n + " 处";
                FindNext(1);
            }

            void ReplaceAll()
            {
                SubtitleFile f = Target();
                if (f == null) return;
                List<int> hits = Hits(f);
                if (hits.Count == 0) { lblResult.Text = ScopeName + "：未找到"; return; }
                Regex rx = MakeRx();
                int total = 0;
                foreach (int i in hits) total += rx.Matches(f.Cues[i].Text).Count;
                DialogResult dr = MessageBox.Show(Owner,
                    string.Format("将在【{0}】中替换 {1} 处。\n查找：{2}\n替换为：{3}",
                        ScopeName, total, txtFind.Text, txtReplace.Text),
                    "全部替换", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (dr != DialogResult.Yes) return;
                foreach (int i in hits) f.Cues[i].Text = rx.Replace(f.Cues[i].Text, txtReplace.Text);
                f.Dirty = true;
                ClearMark();
                Host.RefreshSide(_side);
                Host.PaneOf(_side).LoadDetail(hits[0]);
                MarkHit(_side, hits[0]);
                lblResult.Text = ScopeName + "：共替换 " + total + " 处";
            }
        }

        // ---------- 便携配置（exe 同目录 ini） ----------
        void LoadConfig()
        {
            try
            {
                int x, y, w, h;
                if (int.TryParse(PortableConfig.Get("WinX", ""), out x) &&
                    int.TryParse(PortableConfig.Get("WinY", ""), out y) &&
                    int.TryParse(PortableConfig.Get("WinW", ""), out w) &&
                    int.TryParse(PortableConfig.Get("WinH", ""), out h))
                {
                    Rectangle vs = SystemInformation.VirtualScreen;
                    if (x >= vs.Left && x < vs.Right && y >= vs.Top && y < vs.Bottom &&
                        w >= 400 && h >= 300)
                    {
                        StartPosition = FormStartPosition.Manual;
                        Bounds = new Rectangle(x, y, w, h);
                    }
                }
                int sd;
                if (int.TryParse(PortableConfig.Get("SplitDist", ""), out sd) && _split != null)
                {
                    int max = _split.Height - _split.Panel2MinSize - 10;
                    _split.SplitterDistance = Math.Max(100, Math.Min(sd, max));
                }
                int shift;
                if (int.TryParse(PortableConfig.Get("ShiftMs", ""), out shift))
                {
                    nudShift.Value = Math.Min(nudShift.Maximum, Math.Max(nudShift.Minimum, shift));
                }
                string dir = PortableConfig.Get("LastDir", "");
                if (Directory.Exists(dir)) _lastDir = dir;
            }
            catch { }
        }

        void SaveConfig()
        {
            try
            {
                PortableConfig.Set("WinX", Left.ToString());
                PortableConfig.Set("WinY", Top.ToString());
                PortableConfig.Set("WinW", Width.ToString());
                PortableConfig.Set("WinH", Height.ToString());
                if (_split != null) PortableConfig.Set("SplitDist", _split.SplitterDistance.ToString());
                PortableConfig.Set("ShiftMs", ((int)nudShift.Value).ToString());
                if (!string.IsNullOrEmpty(_lastDir)) PortableConfig.Set("LastDir", _lastDir);
            }
            catch { }
        }
    }

    // 让 Multiline TextBox 支持 Ctrl+Enter 等（此处仅占位扩展）
    public class MultilineTextBox : TextBox { }

    // ---------------- 入口 ----------------

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // 测试模式：SubtitleEditor.exe /test 文件  → 解析并输出摘要到 <文件>.test.txt
            if (args.Length >= 2 && args[0] == "/test")
            {
                try
                {
                    Encoding enc; bool bom;
                    string content = SubtitleIO.DetectAndRead(args[1], out enc, out bom);
                    SubtitleFile f = SubtitleIO.Parse(args[1], content);
                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine("format=" + f.Format);
                    sb.AppendLine("encoding=" + enc.WebName + " bom=" + bom);
                    sb.AppendLine("cues=" + f.Cues.Count);
                    foreach (Cue c in f.Cues)
                        sb.AppendLine(string.Format("[{0} --> {1}] {2}",
                            T.Fmt(f, c.Start), T.Fmt(f, c.End), c.Text.Replace("\n", "\\n")));
                    sb.AppendLine("---- reserialize ----");
                    sb.AppendLine(SubtitleIO.Serialize(f));
                    File.WriteAllText(args[1] + ".test.txt", sb.ToString(), new UTF8Encoding(false));
                }
                catch (Exception ex)
                {
                    File.WriteAllText(args[1] + ".test.txt", "ERROR: " + ex);
                }
                return;
            }

            // 转换模式：SubtitleEditor.exe /convert 输入文件 输出文件（按输出扩展名转格式）
            if (args.Length >= 3 && args[0] == "/convert")
            {
                try
                {
                    Encoding enc; bool bom;
                    string content = SubtitleIO.DetectAndRead(args[1], out enc, out bom);
                    SubtitleFile f = SubtitleIO.Parse(args[1], content);
                    string ext = Path.GetExtension(args[2]).ToLowerInvariant();
                    if (ext == ".ssa") ext = ".ass";
                    if (ext == ".ass") f.Format = "ass";
                    else if (ext == ".vtt") f.Format = "vtt";
                    else f.Format = "srt";
                    f.Header = "";
                    SubtitleIO.WriteWithEncoding(args[2], SubtitleIO.Serialize(f), new UTF8Encoding(false), true);
                    File.WriteAllText(args[2] + ".ok", "OK");
                }
                catch (Exception ex)
                {
                    File.WriteAllText(args[2] + ".ok", "ERROR: " + ex);
                }
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                MainForm form = new MainForm();
                if (args.Length >= 1 && File.Exists(args[0]))
                    form.OpenPath(args[0]);
                Application.Run(form);
            }
            catch (Exception ex)
            {
                try
                {
                    File.WriteAllText(
                        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "startup-error.log"),
                        DateTime.Now.ToString("s") + "\r\n" + ex);
                }
                catch { }
                MessageBox.Show(ex.Message, "字幕编辑器启动失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}