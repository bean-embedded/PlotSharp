using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using PlotSharp.Avalonia;
using PlotSharp.Core;

bool replay = args.FirstOrDefault() == "--replay";
int seconds = 0;
bool envelope = args.Length == 3 && args[2] == "--peak-envelope";
if ((args.Length != 2 && !envelope) || (!replay && (!int.TryParse(args[0], out seconds) || seconds is < 1 or > 86400)))
    throw new ArgumentException("Usage: <seconds 1..86400 | --replay> <new report.jsonl> [--peak-envelope]");
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
using var log = new StreamWriter(new FileStream(args[1], FileMode.CreateNew, FileAccess.Write, FileShare.Read))
    { AutoFlush = true };
const int channels = 4, rate = 1_000_000, capacity = 10 * rate, batch = 20_000;
const int hz = rate / batch;
AppBuilder.Configure<Application>().UseSkia().UseHeadless(new() { UseHeadlessDrawing = false }).SetupWithoutStarting();
Application.Current!.Styles.Add(new FluentTheme());
var group = new SynchronizedWaveformBuffer(channels, capacity, rate);
var view = new PlotView();
for (int c = 0; c < channels; c++) view.Series.Add(new(UniformChannelSource.FromChannel(group, c)) { UsePeakEnvelope = envelope });
view.SetViewRange(new(new(-10, 0), new(-2, 5)));
view.FollowLatest(10);
var window = new Window { Content = view, Width = 2010, Height = 1158 };
window.Show();
using var initial = window.CaptureRenderedFrame();
using var target = new RenderTargetBitmap(new PixelSize(2010, 1158));
var block = new float[batch * channels];
for (int i = 0; i < batch; i++)
    for (int c = 0; c < channels; c++) block[i * channels + c] = (float)(c + Math.Sin(i * (.01 + c * .002)));
for (int n = 0; n < capacity / batch; n++) group.AppendInterleaved(block);
if (replay)
{
    // 每个视口都在同一批原始点提交后立即测量。两个显示模式分别启动进程，排除采集线程调度差异。
    try
    {
        view.PauseFollowing();
        var samples = new List<double>(24);
        for (int frame = 1; frame <= 32; frame++)
        {
            AppendMarkedBatch(frame);
            double right = (group.Available.End - 1) / (double)rate;
            view.SetXRange(new(right - 10, right));
            long begin = Stopwatch.GetTimestamp();
            target.Render(view);
            double ms = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
            if (frame > 8) samples.Add(ms);
        }
        var p95 = samples.Order().ElementAt((int)Math.Ceiling(.95 * samples.Count) - 1);
        log.WriteLine(JsonSerializer.Serialize(new { envelope, channels, rate, capacity, batch, columns = 1920, renderP95Ms = p95, frameMs = samples }));
        Console.WriteLine($"replay P95 = {p95:F2} ms");
    }
    finally { window.Close(); }
    return;
}
var watch = Stopwatch.StartNew();
var writer = Task.Run(WriteBatches);
var frames = new List<double>(4096); // 每分钟清空，统计空间与总运行时长无关。
long totalFrames = 0, checks = 0;
int nextReport = 60;
using var process = Process.GetCurrentProcess();
Report("begin");
try
{
    do
    {
        Dispatcher.UIThread.RunJobs();
        long begin = Stopwatch.GetTimestamp();
        target.Render(view);
        frames.Add(Stopwatch.GetElapsedTime(begin).TotalMilliseconds);
        totalFrames++;
        VerifyTail();
        if (watch.Elapsed.TotalSeconds >= nextReport)
        {
            Report("minute");
            nextReport += 60;
        }
        Thread.Sleep(10);
    } while (!writer.IsCompleted);
    writer.GetAwaiter().GetResult();
    long expected = capacity + (long)seconds * rate;
    if (group.Available != new SampleWindow(expected - capacity, capacity))
        throw new InvalidDataException("Final retention or accepted count mismatch.");
    VerifyTail();
    Report("complete");
}
finally { window.Close(); }

async Task WriteBatches()
{
    for (int n = 1; n <= seconds * hz; n++)
    {
        TimeSpan wait = TimeSpan.FromSeconds((double)n / hz) - watch.Elapsed;
        if (wait.TotalMilliseconds >= 1) await Task.Delay(wait).ConfigureAwait(false);
        // 各批末帧写入可由绝对序号反推的标记。四路同时校验，能发现跳批或读到半帧。
        AppendMarkedBatch(n);
    }
}

void AppendMarkedBatch(int n)
{
    for (int c = 0; c < channels; c++) block[block.Length - channels + c] = c + (n % 127) / 128f;
    group.AppendInterleaved(block);
}

void VerifyTail()
{
    var w = group.Available;
    if (w.Count != capacity || (w.End - capacity) % batch != 0) throw new InvalidDataException("Incomplete batch.");
    long n = (w.End - capacity) / batch;
    if (n == 0) return;
    Span<float> sample = stackalloc float[channels];
    if (!group.TryReadFrame(w.End - 1, sample)) throw new InvalidDataException("Tail overwritten during inspection.");
    for (int c = 0; c < channels; c++)
        if (sample[c] != c + (n % 127) / 128f) throw new InvalidDataException("Channel marker mismatch.");
    checks++;
}

void Report(string phase)
{
    process.Refresh();
    frames.Sort();
    var w = group.Available;
    var report = new { phase, envelope, utc = DateTimeOffset.UtcNow, elapsedSeconds = watch.Elapsed.TotalSeconds,
        requestedSeconds = seconds, channels, rate, batch, capacity, acceptedPerChannel = w.End,
        retainedPerChannel = w.Count, evictedPerChannel = w.Start, totalFrames, rawChecks = checks,
        intervalFrames = frames.Count, renderP95Ms = frames.Count == 0 ? (double?)null : frames[(int)Math.Ceiling(.95 * frames.Count) - 1],
        workingSetBytes = process.WorkingSet64, privateBytes = process.PrivateMemorySize64, peakWorkingSetBytes = process.PeakWorkingSet64,
        managedBytes = GC.GetTotalMemory(false), gcCollections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) } };
    log.WriteLine(JsonSerializer.Serialize(report));
    frames.Clear();
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{phase} {watch.Elapsed.TotalSeconds:F1}s; channel samples={w.End}; frames={totalFrames}"));
}
