using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using DramaPress;

class TestRunner
{
    static string root, ffmpeg, ffprobe;
    static int passed;
    static void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); passed++; }
    [STAThread]
    static int Main(string[] args)
    {
        try {
            root = Path.GetFullPath(args[0]); Directory.CreateDirectory(root);
            ffmpeg = Engine.FindExecutable("ffmpeg.exe"); ffprobe = Engine.FindExecutable("ffprobe.exe");
            if (args.Length < 2 || args[1] != "--ui-only") Test().GetAwaiter().GetResult();
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            Capture();
            Console.WriteLine("TOTAL PASS: " + passed); return 0;
        } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    static async Task Run(params string[] args)
    {
        var result = await Engine.Run(ffmpeg, args, CancellationToken.None);
        if (result.Code != 0) throw new Exception(result.Error);
    }
    static Options Opt() { return new Options { Ffmpeg = ffmpeg, Ffprobe = ffprobe }; }
    static async Task ExpectFailure(Func<Task> action, string name)
    {
        try { await action(); } catch (Exception) { Check(true, name); return; }
        Check(false, name);
    }
    static async Task Test()
    {
        Check(Engine.Quote("a b\\") == "\"a b\\\\\"", "Windows trailing slash quoting");
        string srt = Path.Combine(root, "字幕.srt");
        File.WriteAllText(srt, "1\r\n00:00:00,000 --> 00:00:03,000\r\n中文字幕测试 / Episode one\r\n\r\n2\r\n00:00:03,100 --> 00:00:05,800\r\n第二行字幕\r\n", System.Text.Encoding.UTF8);
        string source = Path.Combine(root, "剧集 测试 & (第一集).mkv");
        await Run("-y", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=24:duration=6", "-f", "lavfi", "-i", "sine=frequency=440:duration=6", "-f", "lavfi", "-i", "sine=frequency=880:duration=6", "-i", srt, "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:s", "-c:v", "libx264", "-crf", "18", "-c:a", "aac", "-c:s", "srt", "-metadata:s:a:0", "language=chi", "-metadata:s:a:1", "language=eng", source);
        var originalBytes = File.ReadAllBytes(source);
        var m = await Engine.Probe(ffprobe, source, CancellationToken.None);
        Check(m.AudioCount == 2 && m.SubtitleCount == 1 && m.Width == 640 && m.Duration >= 6, "Probe Unicode file, two audio tracks and subtitles");
        double progress = 0;
        var result = await Engine.Encode(m, Opt(), root, CancellationToken.None, p => progress = Math.Max(progress, p.Seconds), null);
        var encoded = await Engine.Probe(ffprobe, result.Path, CancellationToken.None);
        Check(encoded.Codec == "av1" && encoded.AudioCount == 2 && encoded.SubtitleCount == 1, "Real NVIDIA AV1 encode preserves tracks");
        Check(progress > 0, "Machine-readable progress");
        Check(originalBytes.SequenceEqual(File.ReadAllBytes(source)), "Source remains byte-for-byte unchanged");
        var again = await Engine.Encode(m, Opt(), root, CancellationToken.None, null, null);
        Check(again.Path != result.Path && File.Exists(result.Path) && File.Exists(again.Path), "Duplicate output never overwrites");
        foreach (string codec in new [] { "hevc", "h264" }) {
            var o = Opt(); o.Codec = codec; o.Encoder = codec + "_nvenc";
            var r = await Engine.Encode(m, o, root, CancellationToken.None, null, null);
            Check((await Engine.Probe(ffprobe, r.Path, CancellationToken.None)).Codec == codec, "Real NVIDIA " + codec + " encode");
        }
        var sample = Opt(); sample.SampleStart = 2; sample.SampleSeconds = 2;
        var sr = await Engine.Encode(m, sample, root, CancellationToken.None, null, null);
        var sm = await Engine.Probe(ffprobe, sr.Path, CancellationToken.None);
        Check(sm.Duration > 1.5 && sm.Duration < 3.0, "Sample seeks and limits duration");
        var bitrate = Opt(); bitrate.Mode = "bitrate"; bitrate.Mbps = 0.5; bitrate.Resolution = "720";
        var br = await Engine.Encode(m, bitrate, root, CancellationToken.None, null, null);
        var bm = await Engine.Probe(ffprobe, br.Path, CancellationToken.None);
        Check(bm.Width == 640 && bm.Height == 360, "Resolution limit never upscales");
        Check(Engine.Estimate(m, bitrate) > 0, "Bitrate size estimate available");
        var target = Opt(); target.Mode = "target"; target.TargetMB = 2;
        var tr = await Engine.Encode(m, target, root, CancellationToken.None, null, null);
        Check(File.Exists(tr.Path) && Engine.VideoRate(m, target) > 100000, "Target-size mode actually encodes");
        var mp4 = Opt(); mp4.Container = "mp4"; mp4.Audio = "aac";
        var mr = await Engine.Encode(m, mp4, root, CancellationToken.None, null, null);
        var mm = await Engine.Probe(ffprobe, mr.Path, CancellationToken.None);
        Check(mm.SubtitleCodecs.Single() == "mov_text" && mm.AudioCount == 2, "MP4 AAC and text subtitle conversion");
        var cpu = Opt(); cpu.Encoder = "libsvtav1"; cpu.SampleSeconds = 1;
        var cr = await Engine.Encode(m, cpu, root, CancellationToken.None, null, null);
        Check((await Engine.Probe(ffprobe, cr.Path, CancellationToken.None)).Codec == "av1", "CPU AV1 fallback selectable");
        var token = new CancellationTokenSource(); bool canceled = false;
        try { await Engine.Encode(m, Opt(), root, token.Token, p => token.Cancel(), null); }
        catch (OperationCanceledException) { canceled = true; }
        Check(canceled && Directory.GetFiles(root, "*.partial").Length == 0, "Cancellation stops encoder and removes partial output");
        var bad = Opt(); bad.Encoder = "does_not_exist";
        await ExpectFailure(async () => { await Engine.Encode(m, bad, root, CancellationToken.None, null, null); }, "Encoder failure surfaced");
        Check(Directory.GetFiles(root, "*.partial").Length == 0, "Failure removes partial output");
        var tiny = Opt(); tiny.Mode = "target"; tiny.TargetMB = 0.001;
        await ExpectFailure(async () => { await Engine.Encode(m, tiny, root, CancellationToken.None, null, null); }, "Impossible target rejected");
        string ten = Path.Combine(root, "SDR10.mkv");
        await Run("-y", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24:duration=2", "-vf", "format=yuv420p10le", "-c:v", "libx265", "-preset", "ultrafast", ten);
        var tm = await Engine.Probe(ffprobe, ten, CancellationToken.None);
        var tenResult = await Engine.Encode(tm, Opt(), root, CancellationToken.None, null, null);
        Check((await Engine.Probe(ffprobe, tenResult.Path, CancellationToken.None)).TenBit, "10-bit SDR preserved in AV1");
        string hdr = Path.Combine(root, "HDR-test.mkv");
        await Run("-y", "-hide_banner", "-loglevel", "error", "-i", ten, "-vf", "setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc", "-c:v", "libx265", "-preset", "ultrafast", "-x265-params", "colorprim=9:transfer=16:colormatrix=9", hdr);
        var hm = await Engine.Probe(ffprobe, hdr, CancellationToken.None);
        Check(hm.Hdr, "HDR detected from stream metadata");
        await ExpectFailure(async () => { await Engine.Encode(hm, Opt(), root, CancellationToken.None, null, null); }, "HDR cannot be silently damaged");
        await ExpectFailure(async () => { await Engine.Probe(ffprobe, srt, CancellationToken.None); }, "Non-video input rejected");
        Console.WriteLine("AV1 sample compression: " + Engine.Size(m.Size) + " -> " + Engine.Size(result.Bytes));
    }
    static object Field(MainForm f, string name) { return typeof(MainForm).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(f); }
    static void Capture()
    {
        using (var form = new MainForm(new string[0])) {
            form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-32000, -32000); form.ShowInTaskbar = false;
            form.Show(); Application.DoEvents();
            PumpUntil(() => !(bool)Field(form, "checking"));
            Check(((HashSet<string>)Field(form, "encoders")).Contains("av1_nvenc"), "UI detects real NVIDIA AV1 encoder");
            var imported = (Task)typeof(MainForm).GetMethod("Import", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(form, new object[] { new [] { Path.Combine(root, "剧集 测试 & (第一集).mkv") } });
            PumpUntil(() => imported.IsCompleted); imported.GetAwaiter().GetResult();
            var realList = (List<Media>)Field(form, "media");
            Check(realList.Count == 1, "UI import reads metadata asynchronously");
            ((TextBox)Field(form, "output")).Text = Path.Combine(root, "ui-queue");
            var run = (Task)typeof(MainForm).GetMethod("RunQueue", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(form, new object[] { false });
            PumpUntil(() => run.IsCompleted); run.GetAwaiter().GetResult();
            Check(realList[0].Output != null && File.Exists(realList[0].Output), "UI batch queue completes and publishes output");
            Check(((Button)Field(form, "start")).Enabled && !(bool)Field(form, "busy"), "UI restores controls after queue completion");
            Check(((ProgressBar)Field(form, "overallProgress")).Value == 1000, "Queue progress reaches 100 percent");
            var extra = (Task)typeof(MainForm).GetMethod("Import", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(form, new object[] { new [] { Path.Combine(root, "HDR-test.mkv"), Path.Combine(root, "SDR10.mkv") } });
            PumpUntil(() => extra.IsCompleted); extra.GetAwaiter().GetResult();
            var batch = (Task)typeof(MainForm).GetMethod("RunQueue", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(form, new object[] { false });
            PumpUntil(() => batch.IsCompleted); batch.GetAwaiter().GetResult();
            Check(realList.Count(m => m.Output != null) == 2 && realList.Single(m => m.Hdr).Status.StartsWith("失败"), "Batch continues after HDR rejection and skips completed entries");
            ((ListView)Field(form, "files")).Items[0].Selected = true;
            var preview = (Task)typeof(MainForm).GetMethod("RunQueue", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(form, new object[] { true });
            PumpUntil(() => preview.IsCompleted); preview.GetAwaiter().GetResult();
            Check(File.Exists((string)Field(form, "lastSample")) && realList[0].Output != null, "UI sample works without altering completed queue status");
            ((ListView)Field(form, "files")).Items.Clear(); realList.Clear();
            var list = (List<Media>)Field(form, "media");
            for (int i = 1; i <= 5; i++) {
                var m = new Media { Path = Path.Combine(root, "长夜来信 S01E0" + i + ".mkv"), Size = 1250000000, Duration = 2700, Width = 1920, Height = 1080, Codec = "h264", Modified = DateTime.Now, AudioCount = 2, SubtitleCount = 2 };
                list.Add(m); typeof(MainForm).GetMethod("AddRow", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(form, new object[] { m });
            }
            typeof(MainForm).GetMethod("RefreshEstimates", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(form, null);
            ((Label)Field(form, "environment")).Text = "FFmpeg 就绪  ·  NVIDIA AV1 可用";
            // Render the application's own controls, without capturing or automating the desktop.
            var layout = form.Controls[0];
            foreach (var pair in new [] { new { Width = 1200, Height = 810, Name = "ui-default.png" }, new { Width = 1050, Height = 760, Name = "ui-small.png" } }) {
                form.ClientSize = new Size(pair.Width, pair.Height); form.PerformLayout(); Application.DoEvents();
                using (var bitmap = new Bitmap(pair.Width, pair.Height)) { layout.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size)); bitmap.Save(Path.Combine(root, pair.Name), System.Drawing.Imaging.ImageFormat.Png); }
            }
            Check(((ListView)Field(form, "files")).Items.Count == 5, "UI builds and populates file list");
            Check(((Control)Field(form, "importBar")).Parent != null, "Import toolbar attached to layout");
            Check(((ComboBox)Field(form, "codec")).SelectedIndex == 0 && ((NumericUpDown)Field(form, "quality")).Value == 32, "Television archive defaults AV1 CQ32");
            form.Close();
        }
    }
    static void PumpUntil(Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition()) { Application.DoEvents(); Thread.Sleep(10); if (watch.Elapsed.TotalSeconds > 90) throw new Exception("UI operation timed out"); }
        Application.DoEvents();
    }
}
