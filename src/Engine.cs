using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace DramaPress
{
    public class Media
    {
        public string Path, Codec, PixelFormat, ColorTransfer, ColorPrimaries, ColorSpace;
        public int Width, Height, VideoIndex, AudioCount, SubtitleCount;
        public double Duration, AudioBitrate, Bitrate, FrameRate;
        public long Size;
        public DateTime Modified;
        public bool Hdr, TenBit;
        public List<string> SubtitleCodecs = new List<string>();
        public string Output, Status = "待压缩";
    }

    public class Options
    {
        public string Ffmpeg = "ffmpeg.exe", Ffprobe = "ffprobe.exe";
        public string Codec = "av1", Container = "mkv", Encoder = "av1_nvenc";
        public string Mode = "quality", Preset = "p5", Resolution = "original", Audio = "copy";
        public int Quality = 32, AudioKbps = 128;
        public double Mbps = 2, TargetMB = 500;
        public bool Subtitles = true;
        public double SampleStart, SampleSeconds;
        public Options Copy() { return (Options)MemberwiseClone(); }
    }

    public class RunResult { public int Code; public string Output, Error; }
    public class EncodeProgress { public double Seconds; public string Speed; }
    public class EncodeResult { public string Path; public long Bytes; public double Seconds; }

    public static class Engine
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public static string Number(double n) { return n.ToString("0.###", Inv); }
        public static string Quote(string value)
        {
            // Windows CommandLineToArgvW escaping, including trailing backslashes.
            var b = new StringBuilder("\""); int slashes = 0;
            foreach (char c in value) {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') b.Append('\\', slashes * 2 + 1);
                else b.Append('\\', slashes);
                b.Append(c); slashes = 0;
            }
            b.Append('\\', slashes * 2); return b.Append('"').ToString();
        }

        public static async Task<RunResult> Run(string exe, IEnumerable<string> args, CancellationToken token, Action<string> onLine = null)
        {
            token.ThrowIfCancellationRequested();
            var psi = new ProcessStartInfo(exe, string.Join(" ", args.Select(Quote))) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            using (var p = new Process { StartInfo = psi }) {
                p.Start();
                using (token.Register(delegate { try { if (!p.HasExited) p.Kill(); } catch (InvalidOperationException) {} catch (System.ComponentModel.Win32Exception) {} })) {
                    var stdout = new StringBuilder(); var errors = new Queue<string>();
                    Task readOut = Task.Run(async delegate {
                        string line;
                        while ((line = await p.StandardOutput.ReadLineAsync()) != null) {
                            if (onLine != null) onLine(line); else stdout.AppendLine(line);
                        }
                    });
                    Task readErr = Task.Run(async delegate {
                        string line;
                        while ((line = await p.StandardError.ReadLineAsync()) != null) {
                            errors.Enqueue(line); if (errors.Count > 120) errors.Dequeue();
                        }
                    });
                    await Task.Run((Action)p.WaitForExit);
                    await Task.WhenAll(readOut, readErr);
                    token.ThrowIfCancellationRequested();
                    return new RunResult { Code = p.ExitCode, Output = stdout.ToString(), Error = string.Join(Environment.NewLine, errors) };
                }
            }
        }

        static Dictionary<string, object> Obj(object o) { return o as Dictionary<string, object> ?? new Dictionary<string, object>(); }
        static object Get(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v : null; }
        static string Str(Dictionary<string, object> d, string k) { return Convert.ToString(Get(d, k), Inv); }
        static double Num(Dictionary<string, object> d, string k) { double n; return double.TryParse(Str(d, k), NumberStyles.Float, Inv, out n) ? n : 0; }
        static IEnumerable<object> Items(object o) { return (o as IEnumerable ?? new object[0]).Cast<object>(); }

        public static async Task<Media> Probe(string ffprobe, string path, CancellationToken token)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token)) {
                timeout.CancelAfter(TimeSpan.FromSeconds(45));
                var r = await Run(ffprobe, new [] { "-v", "error", "-show_format", "-show_streams", "-of", "json", path }, timeout.Token);
                if (r.Code != 0) throw new Exception("无法读取视频：" + r.Error);
                var root = Obj(new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }.DeserializeObject(r.Output));
                var streams = Items(Get(root, "streams")).Select(Obj).ToList();
                var v = streams.FirstOrDefault(s => Str(s, "codec_type") == "video" && Num(Obj(Get(s, "disposition")), "attached_pic") == 0);
                if (v == null) throw new Exception("没有可压缩的视频轨道。");
                var f = Obj(Get(root, "format")); var fi = new FileInfo(path);
                var m = new Media { Path = fi.FullName, Size = fi.Length, Modified = fi.LastWriteTime,
                    Codec = Str(v, "codec_name"), PixelFormat = Str(v, "pix_fmt"), Width = (int)Num(v, "width"), Height = (int)Num(v, "height"),
                    VideoIndex = (int)Num(v, "index"), Duration = Num(f, "duration"), Bitrate = Num(f, "bit_rate"),
                    ColorTransfer = Str(v, "color_transfer"), ColorPrimaries = Str(v, "color_primaries"), ColorSpace = Str(v, "color_space") };
                double videoDuration = Num(v, "duration");
                if (videoDuration <= 0) {
                    string[] parts = Str(Obj(Get(v, "tags")), "DURATION").Split(':');
                    double hh, mm, ss;
                    if (parts.Length == 3 && double.TryParse(parts[0], NumberStyles.Float, Inv, out hh) && double.TryParse(parts[1], NumberStyles.Float, Inv, out mm) && double.TryParse(parts[2], NumberStyles.Float, Inv, out ss))
                        videoDuration = hh * 3600 + mm * 60 + ss - Num(v, "start_time");
                }
                if (videoDuration > 0) m.Duration = videoDuration;
                if (m.Duration <= 0) throw new Exception("无法确定视频时长，不支持此文件。");
                m.TenBit = m.PixelFormat.Contains("10") || m.PixelFormat.Contains("12") || Num(v, "bits_per_raw_sample") > 8;
                m.Hdr = m.ColorTransfer == "smpte2084" || m.ColorTransfer == "arib-std-b67" || Items(Get(v, "side_data_list")).Any(s => Str(Obj(s), "side_data_type").IndexOf("DOVI", StringComparison.OrdinalIgnoreCase) >= 0);
                string[] rate = Str(v, "avg_frame_rate").Split('/'); double a, b;
                if (rate.Length == 2 && double.TryParse(rate[0], NumberStyles.Float, Inv, out a) && double.TryParse(rate[1], NumberStyles.Float, Inv, out b) && b > 0) m.FrameRate = a / b;
                foreach (var s in streams) {
                    if (Str(s, "codec_type") == "audio") { m.AudioCount++; double bitrate = Num(s, "bit_rate"); m.AudioBitrate += bitrate > 0 ? bitrate : 192000; }
                    if (Str(s, "codec_type") == "subtitle") { m.SubtitleCount++; m.SubtitleCodecs.Add(Str(s, "codec_name")); }
                }
                return m;
            }
        }

        public static double AudioRate(Media m, Options o) { return o.Audio == "copy" ? m.AudioBitrate : m.AudioCount * o.AudioKbps * 1000.0; }
        public static double VideoRate(Media m, Options o)
        {
            return o.Mode == "target" ? o.TargetMB * 1000000 * 8 / m.Duration / 1.015 - AudioRate(m, o) : o.Mbps * 1000000;
        }
        public static double Estimate(Media m, Options o)
        {
            if (o.Mode == "quality") return 0;
            return (VideoRate(m, o) + AudioRate(m, o)) * m.Duration / 8 * 1.015;
        }
        public static string Size(double bytes)
        {
            if (bytes >= 1000000000) return (bytes / 1000000000).ToString("0.00", Inv) + " GB";
            return (bytes / 1000000).ToString("0.0", Inv) + " MB";
        }
        public static string Time(double seconds) { var t = TimeSpan.FromSeconds(Math.Max(0, seconds)); return seconds >= 3600 ? ((int)t.TotalHours).ToString("00") + t.ToString(@"\:mm\:ss") : t.ToString(@"mm\:ss"); }

        public static void Validate(Media m, Options o)
        {
            if (m.Hdr) throw new Exception("检测到 HDR / Dolby Vision。本版暂不处理，避免丢失动态范围或色彩信息；请保留原文件。");
            if (o.Mode != "quality" && VideoRate(m, o) < 100000) throw new Exception("目标大小过小：扣除全部音轨后视频码率不足 100 kbps。请增大目标大小或降低音频码率。");
            if (o.Container == "mp4" && o.Subtitles && m.SubtitleCodecs.Any(s => s != "subrip" && s != "ass" && s != "ssa" && s != "mov_text" && s != "webvtt" && s != "text"))
                throw new Exception("含图片字幕或不支持的字幕格式。请选择 MKV 保留字幕，或明确取消保留字幕。");
            if (o.Container == "mp4" && o.Audio == "copy") throw new Exception("MP4 模式请将音频设为 AAC，以避免原音频格式不兼容。需要原样保留请选择 MKV。");
        }

        public static List<string> Arguments(Media m, Options o, string output)
        {
            Validate(m, o);
            var a = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "warning", "-nostats", "-progress", "pipe:1", "-n" };
            double fastSeek = Math.Max(0, o.SampleStart - 5);
            if (o.SampleSeconds > 0 && fastSeek > 0) a.AddRange(new [] { "-ss", Number(fastSeek) });
            a.AddRange(new [] { "-i", m.Path });
            if (o.SampleSeconds > 0) a.AddRange(new [] { "-ss", Number(o.SampleStart - fastSeek), "-t", Number(o.SampleSeconds) });
            a.AddRange(new [] { "-map", "0:" + m.VideoIndex, "-map", "0:a?" });
            // Sampling excludes subtitles/attachments: copied subtitle events can extend beyond the sample window.
            if (o.Subtitles && o.SampleSeconds <= 0) a.AddRange(new [] { "-map", "0:s?", "-c:s", o.Container == "mkv" ? "copy" : "mov_text" });
            if (o.Container == "mkv" && o.SampleSeconds <= 0) a.AddRange(new [] { "-map", "0:t?", "-c:t", "copy" });
            a.AddRange(new [] { "-map_metadata", "0", "-map_chapters", o.SampleSeconds > 0 ? "-1" : "0", "-c:v", o.Encoder });
            bool gpu = o.Encoder.EndsWith("_nvenc");
            a.AddRange(new [] { "-preset", gpu ? o.Preset : (o.Codec == "av1" ? "6" : "medium") });
            if (o.Mode == "quality") {
                if (gpu) a.AddRange(new [] { "-rc", "vbr", "-cq", o.Quality.ToString(Inv), "-b:v", "0" });
                else a.AddRange(new [] { "-crf", o.Quality.ToString(Inv) });
            } else {
                double rate = VideoRate(m, o);
                a.AddRange(new [] { "-b:v", Math.Round(rate).ToString(Inv) });
                if (gpu) a.AddRange(new [] { "-rc", "vbr", "-maxrate", Math.Round(rate * 1.5).ToString(Inv), "-bufsize", Math.Round(rate * 3).ToString(Inv) });
            }
            if (gpu) a.AddRange(new [] { "-tune", "hq" });
            bool tenBit = m.TenBit && o.Codec != "h264";
            a.AddRange(new [] { "-pix_fmt", tenBit ? (gpu ? "p010le" : "yuv420p10le") : "yuv420p" });
            string scale = o.Resolution == "original" ? "scale=trunc(iw/2)*2:trunc(ih/2)*2" : "scale=-2:trunc(min(" + o.Resolution + "\\,ih)/2)*2";
            a.AddRange(new [] { "-vf", scale });
            foreach (var pair in new [] { new [] { "-color_primaries", m.ColorPrimaries }, new [] { "-color_trc", m.ColorTransfer }, new [] { "-colorspace", m.ColorSpace } })
                if (!string.IsNullOrEmpty(pair[1]) && pair[1] != "unknown" && pair[1] != "reserved") a.AddRange(pair);
            a.AddRange(new [] { "-c:a", o.Audio == "copy" ? "copy" : "aac" });
            if (o.Audio != "copy") a.AddRange(new [] { "-b:a", o.AudioKbps + "k" });
            if (o.Container == "mp4") a.AddRange(new [] { "-movflags", "+faststart" });
            a.AddRange(new [] { "-max_muxing_queue_size", "4096", "-f", o.Container == "mkv" ? "matroska" : "mp4", output });
            return a;
        }

        public static string UniquePath(string folder, string name, string ext)
        {
            string p = System.IO.Path.Combine(folder, name + "." + ext); int i = 2;
            while (File.Exists(p)) p = System.IO.Path.Combine(folder, name + " (" + i++ + ")." + ext);
            return p;
        }

        public static async Task<EncodeResult> Encode(Media m, Options o, string folder, CancellationToken token, Action<EncodeProgress> progress, Action<string> log)
        {
            Validate(m, o); Directory.CreateDirectory(folder);
            string suffix = o.SampleSeconds > 0 ? "_试压" : "_" + o.Codec.ToUpperInvariant();
            string name = System.IO.Path.GetFileNameWithoutExtension(m.Path) + suffix;
            string temp = System.IO.Path.Combine(folder, ".dramapress-" + Guid.NewGuid().ToString("N") + ".partial");
            var watch = Stopwatch.StartNew(); double seconds = 0; string speed = "—";
            try {
                var args = Arguments(m, o, temp);
                if (log != null) log(o.Ffmpeg + " " + string.Join(" ", args.Select(Quote)));
                var r = await Run(o.Ffmpeg, args, token, line => {
                    int index = line.IndexOf('='); if (index < 0) return;
                    string key = line.Substring(0, index), value = line.Substring(index + 1); double n;
                    if (key == "out_time_us" && double.TryParse(value, NumberStyles.Float, Inv, out n)) seconds = Math.Max(0, n / 1000000);
                    if (key == "speed") speed = value.Trim();
                    if (key == "progress" && progress != null) progress(new EncodeProgress { Seconds = seconds, Speed = speed });
                });
                if (log != null && !string.IsNullOrWhiteSpace(r.Error)) log(r.Error);
                if (r.Code != 0) throw new Exception("FFmpeg 编码失败（" + r.Code + "）：\r\n" + r.Error);
                token.ThrowIfCancellationRequested();
                if (!File.Exists(temp) || new FileInfo(temp).Length == 0) throw new Exception("没有生成有效输出。");
                // Verify the completed container before publishing it as a finished file.
                var verified = await Probe(o.Ffprobe, temp, token);
                double expected = o.SampleSeconds > 0 ? Math.Min(o.SampleSeconds, m.Duration - o.SampleStart) : m.Duration;
                if (verified.Duration < expected - Math.Max(2, expected * 0.03)) throw new Exception("输出时长异常，未保存为完成文件。");
                if (verified.AudioCount != m.AudioCount || (o.SampleSeconds <= 0 && o.Subtitles && verified.SubtitleCount != m.SubtitleCount)) throw new Exception("输出音轨或字幕轨道数量不完整。");
                string final = UniquePath(folder, name, o.Container);
                File.Move(temp, final);
                return new EncodeResult { Path = final, Bytes = new FileInfo(final).Length, Seconds = watch.Elapsed.TotalSeconds };
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public static string FindExecutable(string name)
        {
            string local = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name);
            if (File.Exists(local)) return local;
            foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')) {
                try { string path = System.IO.Path.Combine(entry.Trim().Trim('"'), name); if (File.Exists(path)) return path; } catch (ArgumentException) { }
            }
            return name;
        }
    }
}
