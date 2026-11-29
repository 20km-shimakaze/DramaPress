using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DramaPress
{
    public class MainForm : Form
    {
        readonly Color ink = Color.FromArgb(31, 43, 63), muted = Color.FromArgb(99, 113, 134), accent = Color.FromArgb(43, 92, 218);
        readonly List<Media> media = new List<Media>();
        readonly HashSet<string> encoders = new HashSet<string>();
        readonly Dictionary<Control, Label> fieldLabels = new Dictionary<Control, Label>();
        readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        readonly object logLock = new object();
        readonly string settingsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json");
        readonly string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs", DateTime.Now.ToString("yyyy-MM-dd") + ".log");
        readonly string[] initialFiles;
        ListView files;
        ComboBox codec, device, container, mode, preset, resolution, audio;
        NumericUpDown quality, bitrate, target, audioRate, sampleStart;
        TextBox output, ffmpeg;
        CheckBox subtitles, sameFolder, recursive;
        Label environment, summary, estimate, current, overallText, sampleResult;
        ProgressBar fileProgress, overallProgress;
        Button start, preview, skip, stop, add, addFolder, remove, clear, check, locate;
        Control settingsPanel, importBar, destinationPanel;
        CancellationTokenSource job;
        bool busy, importing, checking, stopAll, closeAfter, loaded;
        string lastSample, lastOutput, sessionLog = "";

        public MainForm(string[] args)
        {
            initialFiles = args;
            Text = "剧藏 · DramaPress — 电视剧压缩";
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = Color.FromArgb(245, 247, 251); ForeColor = ink;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(1200, 810); MinimumSize = new Size(1050, 760);
            BuildUi(); LoadSettings(); loaded = true; RefreshEstimates();
            AllowDrop = true;
            DragEnter += delegate(object s, DragEventArgs e) { e.Effect = !busy && !importing && !checking && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
            DragDrop += async delegate(object s, DragEventArgs e) { await Import((string[])e.Data.GetData(DataFormats.FileDrop)); };
            Shown += async delegate { await CheckTools(); if (!IsDisposed && initialFiles.Length > 0) await Import(initialFiles); };
            FormClosing += OnClosing;
        }

        Label Label(string text, float size, bool bold)
        {
            return new Label { Text = text, AutoSize = true, Font = new Font(Font.FontFamily, size, bold ? FontStyle.Bold : FontStyle.Regular), ForeColor = ink, Margin = new Padding(0, 5, 0, 5) };
        }
        Button Button(string text, EventHandler handler, bool primary = false)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 34, MinimumSize = new Size(80, 34), Padding = new Padding(9, 3, 9, 3),
                FlatStyle = FlatStyle.Flat, BackColor = primary ? accent : Color.White, ForeColor = primary ? Color.White : ink, Cursor = Cursors.Hand, Margin = new Padding(0, 0, 8, 0) };
            b.FlatAppearance.BorderColor = primary ? accent : Color.FromArgb(213, 220, 232);
            b.Click += handler; return b;
        }
        ComboBox Combo(params string[] items)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3) };
            c.DrawMode = DrawMode.OwnerDrawFixed; c.ItemHeight = 22;
            c.DrawItem += delegate(object sender, DrawItemEventArgs e) {
                e.DrawBackground();
                if (e.Index >= 0) TextRenderer.DrawText(e.Graphics, c.Items[e.Index].ToString(), c.Font, new Rectangle(e.Bounds.X + 5, e.Bounds.Y, e.Bounds.Width - 7, e.Bounds.Height), e.ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                e.DrawFocusRectangle();
            };
            c.Items.AddRange(items); c.SelectedIndex = 0; c.SelectedIndexChanged += delegate { if (loaded) { RefreshEstimates(); SaveSettings(); } }; return c;
        }
        NumericUpDown Number(decimal min, decimal max, decimal value, int digits = 0)
        {
            var n = new NumericUpDown { Minimum = min, Maximum = max, Value = value, DecimalPlaces = digits, Increment = digits > 0 ? 0.1M : 1,
                Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3) };
            n.ValueChanged += delegate { if (loaded) { RefreshEstimates(); SaveSettings(); } }; return n;
        }
        void Field(TableLayoutPanel table, string label, Control c)
        {
            int row = table.RowCount++; table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var l = Label(label, 9, false); l.Margin = new Padding(0, 6, 8, 6); table.Controls.Add(l, 0, row); table.Controls.Add(c, 1, row);
            fieldLabels[c] = l;
        }
        void BuildUi()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22, 14, 22, 16), ColumnCount = 1, RowCount = 4 };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 82)); root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 91)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 129)); Controls.Add(root);

            var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.Controls.Add(Label("剧藏  /  DramaPress", 22, true), 0, 0);
            var tag = Label("让整季剧集，轻一点。", 10, false); tag.ForeColor = muted; header.Controls.Add(tag, 0, 1);
            var badge = Label("本地处理  ·  保留原片  ·  便携版", 9, false); badge.ForeColor = muted; badge.Anchor = AnchorStyles.Right; header.Controls.Add(badge, 1, 0);
            environment = Label("正在检测 FFmpeg 与显卡编码器…", 8.5F, false); environment.ForeColor = muted; environment.Anchor = AnchorStyles.Right; header.Controls.Add(environment, 1, 1); root.Controls.Add(header, 0, 0);

            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 350)); root.Controls.Add(body, 0, 1);
            var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = new Padding(0, 0, 15, 0) };
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 45)); left.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); left.RowStyles.Add(new RowStyle(SizeType.Absolute, 30)); left.RowStyles.Add(new RowStyle(SizeType.Absolute, 77)); body.Controls.Add(left, 0, 0);
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty }; importBar = toolbar;
            left.Controls.Add(toolbar, 0, 0);
            add = Button("添加视频", async delegate { using (var d = new OpenFileDialog { Multiselect = true, Filter = "视频文件|*.mkv;*.mp4;*.avi;*.mov;*.wmv;*.ts;*.m2ts;*.webm;*.m4v;*.flv;*.mpg;*.mpeg|所有文件|*.*" }) if (d.ShowDialog(this) == DialogResult.OK) await Import(d.FileNames); });
            addFolder = Button("添加文件夹", async delegate { using (var d = new FolderBrowserDialog { Description = "选择电视剧文件夹" }) if (d.ShowDialog(this) == DialogResult.OK) await Import(new [] { d.SelectedPath }); });
            remove = Button("移除选中", delegate { foreach (ListViewItem row in files.SelectedItems.Cast<ListViewItem>().ToArray()) { media.Remove((Media)row.Tag); files.Items.Remove(row); } RefreshEstimates(); });
            clear = Button("清空", delegate { media.Clear(); files.Items.Clear(); RefreshEstimates(); });
            toolbar.Controls.AddRange(new Control[] { add, addFolder, remove, clear });
            recursive = new CheckBox { Text = "含子文件夹", AutoSize = true, Margin = new Padding(0, 8, 0, 0) }; toolbar.Controls.Add(recursive);

            files = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true, GridLines = false, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White, ShowItemToolTips = true, Margin = Padding.Empty };
            foreach (var col in new [] { new { Name = "文件名", Width = 205 }, new { Name = "大小", Width = 85 }, new { Name = "时长", Width = 70 }, new { Name = "分辨率 / 编码", Width = 150 }, new { Name = "修改日期", Width = 135 }, new { Name = "预估大小", Width = 100 }, new { Name = "状态 / 结果", Width = 235 } }) files.Columns.Add(col.Name, col.Width);
            files.SelectedIndexChanged += delegate { RefreshEstimates(); };
            files.DoubleClick += delegate { var m = Selected(); if (m != null) OpenPath(m.Output ?? m.Path); };
            left.Controls.Add(files, 0, 1);
            summary = Label("拖入剧集，或点击「添加视频」开始。", 9, false); summary.ForeColor = muted; left.Controls.Add(summary, 0, 2);
            var sampleBox = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty, BackColor = Color.FromArgb(233, 239, 253), Padding = new Padding(10, 3, 10, 3) };
            sampleBox.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); sampleBox.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            sampleResult = new Label { Text = "先试压 20 秒画面与声音（试压不含字幕），再决定整季参数。\r\n画质模式无法预先精确计算大小，采样结果仅供参考。", Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = muted, Margin = new Padding(0, 4, 5, 0) };
            sampleBox.Controls.Add(sampleResult, 0, 0); sampleBox.SetRowSpan(sampleResult, 2);
            sampleBox.Controls.Add(Button("播放试压", delegate { if (lastSample != null) OpenPath(lastSample); else MessageBox.Show(this, "请先选中视频并进行片段试压。", "片段试压"); }), 1, 0);
            sampleBox.Controls.Add(Button("播放原片", delegate { var m = Selected(); if (m != null) OpenPath(m.Path); }), 1, 1); left.Controls.Add(sampleBox, 0, 3);

            var right = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.White, Padding = new Padding(16, 10, 16, 10), Margin = Padding.Empty }; settingsPanel = right; body.Controls.Add(right, 1, 0);
            var fields = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 0, Margin = Padding.Empty };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 102)); fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); right.Controls.Add(fields);
            var title = Label("压缩设置", 13, true); fields.Controls.Add(title, 0, fields.RowCount++); fields.SetColumnSpan(title, 2);
            codec = Combo("AV1 · 高压缩 / 默认", "H.265 / HEVC", "H.264 · 高兼容"); Field(fields, "视频编码", codec);
            device = Combo("NVIDIA 显卡", "CPU / 软件编码"); Field(fields, "编码设备", device);
            container = Combo("MKV · 保留多轨", "MP4 · 通用容器"); Field(fields, "输出格式", container);
            mode = Combo("画质优先", "指定视频码率", "目标大小 / 每集"); Field(fields, "压缩模式", mode);
            quality = Number(0, 51, 32); Field(fields, "画质值", quality);
            bitrate = Number(0.1M, 200, 2, 2); Field(fields, "视频 Mbps", bitrate);
            target = Number(1, 100000, 500); Field(fields, "每集目标 MB", target);
            preset = Combo("均衡 · P5", "更快 · P3", "更慢 · P7"); Field(fields, "显卡速度", preset);
            resolution = Combo("保持原分辨率", "最高 1080p", "最高 720p"); Field(fields, "分辨率", resolution);
            audio = Combo("保留全部原音轨", "全部转 AAC"); Field(fields, "音频", audio);
            audioRate = Number(32, 512, 128); Field(fields, "AAC kbps/轨", audioRate);
            subtitles = new CheckBox { Text = "保留全部字幕", AutoSize = true, Checked = true, Margin = new Padding(0, 5, 0, 5) }; Field(fields, "字幕", subtitles);
            subtitles.CheckedChanged += delegate { if (loaded) { RefreshEstimates(); SaveSettings(); } };
            sampleStart = Number(0, 999999, 60); Field(fields, "试压起点 / 秒", sampleStart);
            estimate = new Label { AutoSize = true, MaximumSize = new Size(300, 0), ForeColor = muted, Margin = new Padding(0, 12, 0, 8), Text = "" };
            fields.Controls.Add(estimate, 0, fields.RowCount++); fields.SetColumnSpan(estimate, 2);
            var help = new Label { AutoSize = true, MaximumSize = new Size(300, 0), ForeColor = muted, Font = new Font(Font.FontFamily, 8.5F), Margin = new Padding(0, 6, 0, 0),
                Text = "画质值越大，画质越低、文件通常越小。\r\nAV1 可先试 30–36；不同编码的数值不能直接比较。帧率保持原样。\r\nHDR / Dolby Vision 本版会跳过。" };
            fields.Controls.Add(help, 0, fields.RowCount++); fields.SetColumnSpan(help, 2);

            var destination = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, Margin = new Padding(0, 10, 0, 0) }; destinationPanel = destination;
            destination.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90)); destination.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); destination.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); destination.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            destination.Controls.Add(Label("保存位置", 9, true), 0, 0);
            output = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 10, 4) }; destination.Controls.Add(output, 1, 0);
            locate = Button("选择文件夹", delegate { using (var d = new FolderBrowserDialog { Description = "选择压缩后视频的保存位置" }) if (d.ShowDialog(this) == DialogResult.OK) { output.Text = d.SelectedPath; SaveSettings(); } }); destination.Controls.Add(locate, 2, 0);
            sameFolder = new CheckBox { Text = "原片旁边", AutoSize = true, Margin = new Padding(5, 7, 0, 0) }; destination.Controls.Add(sameFolder, 3, 0);
            sameFolder.CheckedChanged += delegate { output.Enabled = locate.Enabled = !sameFolder.Checked; SaveSettings(); };
            destination.Controls.Add(Label("FFmpeg", 9, false), 0, 1);
            ffmpeg = new TextBox { Dock = DockStyle.Fill, Text = Engine.FindExecutable("ffmpeg.exe"), Margin = new Padding(0, 4, 10, 4) }; destination.Controls.Add(ffmpeg, 1, 1);
            var toolButtons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            toolButtons.Controls.Add(Button("浏览", delegate { using (var d = new OpenFileDialog { Filter = "FFmpeg|ffmpeg.exe", Title = "选择 ffmpeg.exe（同目录应有 ffprobe.exe）" }) if (d.ShowDialog(this) == DialogResult.OK) ffmpeg.Text = d.FileName; }));
            check = Button("重新检测", async delegate { await CheckTools(); }); toolButtons.Controls.Add(check); destination.Controls.Add(toolButtons, 2, 1); destination.SetColumnSpan(toolButtons, 2); root.Controls.Add(destination, 0, 2);
            ffmpeg.TextChanged += delegate { if (loaded) { encoders.Clear(); environment.Text = "路径已改变，请重新检测"; SetEnabled(); } };

            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Margin = new Padding(0, 8, 0, 0) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 350));
            footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 27)); footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 34)); footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 51));
            current = new Label { Text = "准备就绪 · 原文件始终保留", Dock = DockStyle.Fill, AutoEllipsis = true, Margin = new Padding(0, 3, 15, 0) }; footer.Controls.Add(current, 0, 0);
            overallText = new Label { Text = "队列进度", Dock = DockStyle.Fill, ForeColor = muted, Margin = new Padding(15, 3, 0, 0) }; footer.Controls.Add(overallText, 1, 0);
            fileProgress = new ProgressBar { Dock = DockStyle.Top, Height = 12, Maximum = 1000, Margin = new Padding(0, 2, 15, 0) }; footer.Controls.Add(fileProgress, 0, 1);
            overallProgress = new ProgressBar { Dock = DockStyle.Top, Height = 12, Maximum = 1000, Margin = new Padding(15, 2, 0, 0) }; footer.Controls.Add(overallProgress, 1, 1);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            start = Button("开始批量压缩", async delegate { await RunQueue(false); }, true);
            preview = Button("试压选中 · 20 秒", async delegate { await RunQueue(true); });
            skip = Button("跳过当前", delegate { if (job != null) job.Cancel(); });
            stop = Button("停止队列", delegate { stopAll = true; if (job != null) job.Cancel(); });
            actions.Controls.AddRange(new Control[] { start, preview, skip, stop }); footer.Controls.Add(actions, 0, 2);
            var extras = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = Padding.Empty };
            extras.Controls.Add(Button("查看日志", delegate { ShowLog(); })); extras.Controls.Add(Button("打开输出", delegate { string p = lastOutput ?? output.Text; if (Directory.Exists(p)) OpenPath(p); })); footer.Controls.Add(extras, 1, 2); root.Controls.Add(footer, 0, 3);
            SetEnabled();
        }

        Media Selected() { return files.SelectedItems.Count > 0 ? files.SelectedItems[0].Tag as Media : null; }
        Options GetOptions()
        {
            string executable = ffmpeg.Text.Trim().Trim('"');
            string probe = Path.IsPathRooted(executable) ? Path.Combine(Path.GetDirectoryName(executable), "ffprobe.exe") : Engine.FindExecutable("ffprobe.exe");
            string code = new [] { "av1", "hevc", "h264" }[codec.SelectedIndex];
            return new Options { Ffmpeg = executable, Ffprobe = probe, Codec = code, Container = container.SelectedIndex == 0 ? "mkv" : "mp4",
                Encoder = device.SelectedIndex == 0 ? code + "_nvenc" : new [] { "libsvtav1", "libx265", "libx264" }[codec.SelectedIndex],
                Mode = new [] { "quality", "bitrate", "target" }[mode.SelectedIndex], Quality = (int)quality.Value,
                Mbps = (double)bitrate.Value, TargetMB = (double)target.Value, Preset = new [] { "p5", "p3", "p7" }[preset.SelectedIndex],
                Resolution = new [] { "original", "1080", "720" }[resolution.SelectedIndex], Audio = audio.SelectedIndex == 0 ? "copy" : "aac",
                AudioKbps = (int)audioRate.Value, Subtitles = subtitles.Checked };
        }
        void SetEnabled()
        {
            bool idle = !busy && !importing && !checking;
            if (start == null) return;
            start.Enabled = preview.Enabled = idle && encoders.Count > 0;
            skip.Enabled = stop.Enabled = busy;
            importBar.Enabled = settingsPanel.Enabled = destinationPanel.Enabled = idle;
        }
        void RefreshEstimates()
        {
            if (!loaded) return;
            var o = GetOptions(); quality.Enabled = mode.SelectedIndex == 0; bitrate.Enabled = mode.SelectedIndex == 1; target.Enabled = mode.SelectedIndex == 2;
            audioRate.Enabled = audio.SelectedIndex == 1; preset.Enabled = device.SelectedIndex == 0;
            ShowField(quality, mode.SelectedIndex == 0); ShowField(bitrate, mode.SelectedIndex == 1); ShowField(target, mode.SelectedIndex == 2);
            ShowField(audioRate, audio.SelectedIndex == 1); ShowField(preset, device.SelectedIndex == 0);
            double sum = 0;
            foreach (ListViewItem row in files.Items) {
                var m = (Media)row.Tag;
                double e = Engine.Estimate(m, o); if (e > 0 && !double.IsInfinity(e)) sum += e;
                row.SubItems[5].Text = o.Mode == "quality" ? "需试压估算" : (m.Duration > 0 && Engine.VideoRate(m, o) >= 100000 ? "≈ " + Engine.Size(e) : "目标过小");
            }
            summary.Text = media.Count == 0 ? "可拖入视频或文件夹；双击列表项可播放。" : media.Count + " 个视频  ·  " + Engine.Size(media.Sum(m => (double)m.Size)) + "  ·  " + Engine.Time(media.Sum(m => m.Duration)) + (o.Mode != "quality" ? "  ·  预计合计 ≈ " + Engine.Size(sum) : "");
            var selected = Selected();
            estimate.Text = selected == null ? "选择一个文件，查看压缩预估。\r\nMB / GB 使用十进制单位。" : selected.Hdr ? "此文件为 HDR / Dolby Vision，本版将跳过。" :
                "当前文件：" + Engine.Size(selected.Size) + " · " + selected.AudioCount + " 音轨 / " + selected.SubtitleCount + " 字幕\r\n" +
                (o.Mode == "quality" ? "大小由画面复杂度决定，请先试压。" : "预计 ≈ " + Engine.Size(Engine.Estimate(selected, o)) + "；不保证精确命中。\r\n未知音轨码率按 192 kbps/轨估算。") +
                (selected.TenBit ? "\r\n10-bit 源：AV1 / HEVC 保留 10-bit。" : "");
        }
        void ShowField(Control control, bool visible) { control.Visible = visible; fieldLabels[control].Visible = visible; }

        async Task CheckTools()
        {
            if (busy || importing || checking) return;
            checking = true; encoders.Clear(); SetEnabled(); environment.Text = "正在检测 FFmpeg、ffprobe 和 NVIDIA 编码…";
            try {
                var o = GetOptions();
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token)) {
                    timeout.CancelAfter(TimeSpan.FromSeconds(40));
                    var r = await Engine.Run(o.Ffmpeg, new [] { "-hide_banner", "-encoders" }, timeout.Token);
                    if (r.Code != 0) throw new Exception(r.Error);
                    var p = await Engine.Run(o.Ffprobe, new [] { "-version" }, timeout.Token);
                    if (p.Code != 0) throw new Exception("ffprobe 不可用。");
                    foreach (string name in new [] { "libsvtav1", "libx265", "libx264" }) if (r.Output.Contains(" " + name + " ")) encoders.Add(name);
                    foreach (string name in new [] { "av1_nvenc", "hevc_nvenc", "h264_nvenc" }) {
                        if (!r.Output.Contains(" " + name + " ")) continue;
                        var test = await Engine.Run(o.Ffmpeg, new [] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=black:s=1280x720:r=30", "-frames:v", "3", "-c:v", name, "-f", "null", "-" }, timeout.Token);
                        if (test.Code == 0) encoders.Add(name); else Log(name + " 检测失败：" + test.Error);
                    }
                }
                environment.Text = encoders.Contains("av1_nvenc") ? "FFmpeg 就绪  ·  NVIDIA AV1 可用" : "FFmpeg 就绪  ·  请选可用编码器（查看日志）";
                Log("可用编码器：" + string.Join(", ", encoders)); SaveSettings();
            } catch (Exception ex) { environment.Text = "检测失败，请检查 FFmpeg 路径"; Log(ex.Message); if (!IsDisposed) MessageBox.Show(this, "无法完成检测。请确认 ffmpeg.exe 与 ffprobe.exe 可用。\r\n\r\n" + ex.Message, "环境检测"); }
            finally { checking = false; if (!IsDisposed) SetEnabled(); }
        }

        async Task Import(IEnumerable<string> paths)
        {
            if (busy || importing || checking) return;
            importing = true; SetEnabled();
            try {
                string[] inputPaths = paths.ToArray(); bool recurse = recursive.Checked;
                var candidates = await Task.Run(delegate {
                    var all = new List<string>(); var extensions = new HashSet<string>(new [] { ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".ts", ".m2ts", ".webm", ".m4v", ".flv", ".mpg", ".mpeg" }, StringComparer.OrdinalIgnoreCase);
                    foreach (string path in inputPaths) {
                        if (Directory.Exists(path)) all.AddRange(Directory.EnumerateFiles(path, "*", recurse ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).Where(f => extensions.Contains(Path.GetExtension(f))));
                        else if (File.Exists(path)) all.Add(path);
                    }
                    return all.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase).ToArray();
                });
                var o = GetOptions(); int count = 0, failed = 0;
                foreach (string path in candidates) {
                    if (lifetime.IsCancellationRequested) break;
                    if (media.Any(m => string.Equals(m.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
                    current.Text = "读取视频信息 " + (++count) + " / " + candidates.Length + " · " + Path.GetFileName(path);
                    try {
                        var m = await Engine.Probe(o.Ffprobe, path, lifetime.Token); if (IsDisposed) return;
                        media.Add(m); AddRow(m);
                        if (string.IsNullOrWhiteSpace(output.Text)) output.Text = Path.Combine(Path.GetDirectoryName(path), "压缩输出");
                    } catch (Exception ex) { failed++; Log("读取失败 " + path + "\r\n" + ex.Message); }
                }
                if (!IsDisposed) { current.Text = "已添加 " + (count - failed) + " 个视频" + (failed > 0 ? "；" + failed + " 个读取失败，请查看日志" : " · 原文件始终保留"); RefreshEstimates(); }
            } catch (Exception ex) { if (!IsDisposed) MessageBox.Show(this, ex.Message, "添加文件失败"); }
            finally { importing = false; if (!IsDisposed) { SetEnabled(); SaveSettings(); } }
        }
        void AddRow(Media m)
        {
            var row = new ListViewItem(new [] { Path.GetFileName(m.Path), Engine.Size(m.Size), Engine.Time(m.Duration), m.Width + "×" + m.Height + " / " + m.Codec + (m.Hdr ? " HDR" : ""), m.Modified.ToString("yyyy-MM-dd HH:mm"), "", m.Status });
            row.Tag = m; row.ToolTipText = m.Path; files.Items.Add(row);
        }
        void Status(Media m, string text)
        {
            m.Status = text;
            var row = files.Items.Cast<ListViewItem>().FirstOrDefault(r => r.Tag == m);
            if (row != null) { row.SubItems[6].Text = text; row.ToolTipText = m.Path + "\r\n" + text; row.ForeColor = text.StartsWith("失败") ? Color.Firebrick : text.StartsWith("完成") ? Color.FromArgb(25, 128, 91) : ink; }
        }
        string OutputFolder(Media m) { return sameFolder.Checked ? Path.GetDirectoryName(m.Path) : Path.GetFullPath(output.Text.Trim()); }

        async Task RunQueue(bool sample)
        {
            if (busy || checking || importing) return;
            var selection = Selected();
            var queue = sample ? (selection == null ? new List<Media>() : new List<Media> { selection }) : media.Where(m => m.Output == null).ToList();
            if (queue.Count == 0) { MessageBox.Show(this, sample ? "请先选中一个视频。" : "请添加视频。已完成项目不会重复压缩；需要重做时，请移除后重新添加。", "准备压缩"); return; }
            var o = GetOptions();
            if (!encoders.Contains(o.Encoder)) { MessageBox.Show(this, "当前编码器不可用：" + o.Encoder + "。请选择其他编码 / 设备，或重新检测。", "编码器不可用"); return; }
            if (!sameFolder.Checked && string.IsNullOrWhiteSpace(output.Text)) { MessageBox.Show(this, "请选择保存位置。", "保存位置"); return; }
            if (o.Container == "mp4" && o.Audio == "copy") { MessageBox.Show(this, "MP4 模式请将音频切换为「全部转 AAC」。若要原样保留所有音轨，建议使用 MKV。", "音频兼容性"); return; }
            if (o.Container == "mp4" && o.Subtitles && queue.Any(m => m.SubtitleCodecs.Contains("ass") || m.SubtitleCodecs.Contains("ssa")))
                if (MessageBox.Show(this, "MP4 会将文字字幕转为普通文字，ASS / SSA 的字体、位置及特效会丢失。长期保存推荐 MKV。\r\n\r\n仍使用 MP4？", "字幕样式", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            if (sample) { o.SampleStart = Math.Min((double)sampleStart.Value, Math.Max(0, selection.Duration - 20)); o.SampleSeconds = Math.Min(20, selection.Duration - o.SampleStart); }
            busy = true; stopAll = false; SetEnabled(); SaveSettings();
            int completed = 0, failed = 0, skipped = 0; double processed = 0;
            double total = sample ? o.SampleSeconds : queue.Sum(m => m.Duration);
            var watch = Stopwatch.StartNew(); fileProgress.Value = overallProgress.Value = 0;
            try {
                foreach (var m in queue) {
                    if (stopAll) break;
                    double duration = sample ? o.SampleSeconds : m.Duration, before = processed;
                    string prior = m.Status; job = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    try {
                        Engine.Validate(m, o);
                        string folder = OutputFolder(m);
                        if (sample) folder = Path.Combine(folder, "试压片段");
                        Directory.CreateDirectory(folder);
                        string probeFile = Path.Combine(folder, ".dramapress-write-" + Guid.NewGuid().ToString("N"));
                        using (File.Create(probeFile)) { } File.Delete(probeFile);
                        var drive = new DriveInfo(Path.GetPathRoot(folder));
                        double predicted = sample ? 100000000 : Engine.Estimate(m, o);
                        if (drive.IsReady && drive.AvailableFreeSpace < Math.Max(50000000, predicted * 1.1)) throw new Exception("目标磁盘空间不足。");
                        Status(m, sample ? "试压中…" : "压缩中…");
                        Log((sample ? "开始试压：" : "开始压缩：") + m.Path);
                        var progress = new Progress<EncodeProgress>(p => {
                            double fraction = Math.Min(0.999, p.Seconds / duration);
                            fileProgress.Value = Math.Max(0, Math.Min(1000, (int)(fraction * 1000)));
                            double done = Math.Min(total, before + Math.Min(duration, p.Seconds));
                            overallProgress.Value = Math.Max(0, Math.Min(1000, (int)(done / total * 1000)));
                            double rate; string speed = p.Speed.TrimEnd('x');
                            string eta = double.TryParse(speed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out rate) && rate > 0 ? Engine.Time(Math.Max(0, duration - p.Seconds) / rate) : "计算中";
                            current.Text = Path.GetFileName(m.Path) + " · " + (fraction * 100).ToString("0.0") + "% · " + p.Speed + " · 本集剩余 ≈ " + eta;
                            overallText.Text = "队列 " + (completed + failed + skipped + 1) + " / " + queue.Count + " · " + (done / total * 100).ToString("0") + "%";
                        });
                        var result = await Engine.Encode(m, o, folder, job.Token, p => ((IProgress<EncodeProgress>)progress).Report(p), Log);
                        lastOutput = folder;
                        if (sample) {
                            lastSample = result.Path; Status(m, prior);
                            double extrapolated = result.Bytes / o.SampleSeconds * m.Duration;
                            sampleResult.Text = "试压（不含字幕）" + Engine.Time(o.SampleStart) + " 起：" + Engine.Size(result.Bytes) + "，用时 " + result.Seconds.ToString("0.0") + " 秒。\r\n整集推算 ≈ " + Engine.Size(extrapolated) + "（原片 " + Engine.Size(m.Size) + "）；仅供参考。";
                        } else {
                            m.Output = result.Path;
                            double saving = (1 - result.Bytes / (double)m.Size) * 100;
                            Status(m, "完成 · " + Engine.Size(result.Bytes) + (saving >= 0 ? " · 节省 " + saving.ToString("0.0") + "%" : " · 增大 " + (-saving).ToString("0.0") + "%"));
                        }
                        completed++; fileProgress.Value = 1000; Log("输出：" + result.Path + "（" + Engine.Size(result.Bytes) + "）");
                    } catch (OperationCanceledException) { skipped++; Status(m, sample ? prior : stopAll ? "已停止 · 可重新开始" : "已跳过 · 可重新开始"); Log("任务取消：" + m.Path); }
                    catch (Exception ex) { failed++; Status(m, sample ? prior : "失败 · " + ex.Message.Split('\r', '\n')[0]); Log(m.Path + "\r\n" + ex.Message); if (sample) MessageBox.Show(this, ex.Message, "试压失败"); }
                    finally { job.Dispose(); job = null; }
                    processed += duration;
                    overallProgress.Value = Math.Min(1000, (int)(processed / total * 1000));
                }
            } finally {
                busy = false; SetEnabled();
                current.Text = (stopAll ? "队列已停止" : "处理结束") + " · 成功 " + completed + " / 失败 " + failed + " / 跳过 " + skipped + " · 用时 " + Engine.Time(watch.Elapsed.TotalSeconds);
                overallText.Text = "已处理 " + (completed + failed + skipped) + " / " + queue.Count + (failed > 0 ? " · 可重试失败项目" : "");
                start.Text = failed > 0 || stopAll ? "继续 / 重试未完成" : "开始批量压缩";
                if (closeAfter) Close();
            }
        }

        void Log(string message)
        {
            string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message + Environment.NewLine;
            lock (logLock) {
                sessionLog += line; if (sessionLog.Length > 200000) sessionLog = sessionLog.Substring(sessionLog.Length - 200000);
                try { Directory.CreateDirectory(Path.GetDirectoryName(logPath)); File.AppendAllText(logPath, line, System.Text.Encoding.UTF8); } catch (IOException) {} catch (UnauthorizedAccessException) {}
            }
        }
        void ShowLog()
        {
            using (var f = new Form { Text = "运行日志 · " + logPath, Size = new Size(900, 550), StartPosition = FormStartPosition.CenterParent, Font = Font }) {
                string text; lock (logLock) text = sessionLog;
                f.Controls.Add(new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill, Text = text, Font = new Font("Consolas", 10) }); f.ShowDialog(this);
            }
        }
        void OpenPath(string path) { try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception ex) { MessageBox.Show(this, ex.Message, "无法打开"); } }
        void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (busy) {
                e.Cancel = true;
                if (MessageBox.Show(this, "当前仍在压缩。停止任务并退出？原片及已完成文件都会保留。", "退出", MessageBoxButtons.YesNo) == DialogResult.Yes) { closeAfter = true; stopAll = true; if (job != null) job.Cancel(); }
                return;
            }
            if (checking || importing) { e.Cancel = true; MessageBox.Show(this, "正在检测或读取视频信息，请稍候再退出。", "请稍候"); return; }
            SaveSettings(); lifetime.Cancel();
        }
        void SaveSettings()
        {
            if (!loaded) return;
            try {
                var d = new Dictionary<string, object> { { "codec", codec.SelectedIndex }, { "device", device.SelectedIndex }, { "container", container.SelectedIndex }, { "mode", mode.SelectedIndex },
                    { "quality", quality.Value }, { "bitrate", bitrate.Value }, { "target", target.Value }, { "preset", preset.SelectedIndex }, { "resolution", resolution.SelectedIndex },
                    { "audio", audio.SelectedIndex }, { "audioRate", audioRate.Value }, { "subtitles", subtitles.Checked }, { "sameFolder", sameFolder.Checked }, { "output", output.Text }, { "ffmpeg", ffmpeg.Text }, { "recursive", recursive.Checked } };
                File.WriteAllText(settingsPath, new JavaScriptSerializer().Serialize(d), System.Text.Encoding.UTF8);
            } catch (IOException) {} catch (UnauthorizedAccessException) {}
        }
        void LoadSettings()
        {
            if (!File.Exists(settingsPath)) return;
            try {
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(settingsPath));
                Action<string, ComboBox> cb = (key, c) => { if (d.ContainsKey(key)) c.SelectedIndex = Math.Max(0, Math.Min(c.Items.Count - 1, Convert.ToInt32(d[key]))); };
                Action<string, NumericUpDown> nu = (key, c) => { if (d.ContainsKey(key)) c.Value = Math.Max(c.Minimum, Math.Min(c.Maximum, Convert.ToDecimal(d[key]))); };
                cb("codec", codec); cb("device", device); cb("container", container); cb("mode", mode); cb("preset", preset); cb("resolution", resolution); cb("audio", audio);
                nu("quality", quality); nu("bitrate", bitrate); nu("target", target); nu("audioRate", audioRate);
                if (d.ContainsKey("output")) output.Text = Convert.ToString(d["output"]); if (d.ContainsKey("ffmpeg")) ffmpeg.Text = Convert.ToString(d["ffmpeg"]);
                if (d.ContainsKey("subtitles")) subtitles.Checked = Convert.ToBoolean(d["subtitles"]); if (d.ContainsKey("sameFolder")) sameFolder.Checked = Convert.ToBoolean(d["sameFolder"]);
                if (d.ContainsKey("recursive")) recursive.Checked = Convert.ToBoolean(d["recursive"]);
            } catch (Exception ex) { Log("设置读取失败，使用默认值：" + ex.Message); }
        }
    }
}
