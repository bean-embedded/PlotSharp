using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using PlotSharp.Samples;
using SkiaSharp;

namespace PlotSharp.Replay;

// 两个工作进程共用此文件，但各自加载原生 Skia 版本；不要把竞品依赖带入控件库。
internal sealed class ReplayCase
{
    public const int Width = 1920, Height = 1080, Window = 1_000_000, Rate = 500_000;
    private const int Steps = 24, Stride = 512;
    public const int Frames = Window + (Steps - 1) * Stride;
    public static readonly string[] Colors = ["#FFCF63", "#60DACE", "#DF95E8", "#7BA9FF"];
    public const string Background = "#10191F";
    public float[] Input { get; } = new float[Frames * ScopeSignal.Channels];
    public double[]? XValues { get; }
    public ReplayCase(bool xy = false)
    {
        ScopeSignal.Fill(Input, 0, Rate);
        if (xy)
        {
            XValues = new double[Frames];
            // 每四点有一次重复 X，同时引入长、短采样间隔；保留原样本的先后顺序。
            for (int i = 0; i < Frames; i++)
                XValues[i] = i / 4 * 4 + ((i % 4) switch { 0 or 1 => 0.0, 2 => 0.5, _ => 3.0 });
        }
    }
    public float At(int channel, int frame) => Input[frame * ScopeSignal.Channels + channel];

    public void Run(string name, string directory, long setupStart, Action<int> draw, Action<string> savePng)
    {
        double setupMs = Stopwatch.GetElapsedTime(setupStart).TotalMilliseconds;
        Directory.CreateDirectory(directory);
        for (int j = 0; j < 5; j++) draw(j * Stride);
        double[] times = new double[Steps];
        for (int j = 0; j < Steps; j++)
        {
            var tick = Stopwatch.GetTimestamp(); draw(j * Stride);
            times[j] = Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
        }
        // 验真独立于计时，在同一首帧检查截图，而不是只检查输入数据里是否有尖峰和缺口。
        draw(0); string png = Path.Combine(directory, name + ".png"); savePng(png);
        using var bitmap = SKBitmap.Decode(png);
        if (bitmap.Width != Width || bitmap.Height != Height) throw new InvalidDataException("Unexpected render size");
        bool xy = XValues != null;
        int left = xy ? 68 : 0, top = xy ? 26 : 0;
        int areaWidth = xy ? Width - 90 : Width, areaHeight = xy ? Height - 78 : Height;
        bool Amber(SKColor p) => p.Red > 70 && p.Red > p.Blue + 38 && p.Green > p.Blue + 20;
        bool Blue(SKColor p) => p.Blue > 70 && p.Blue > p.Red + 27 && p.Blue > p.Green + 12;
        bool Has(int x0, int x1, double yMin, double yMax, Func<SKColor,bool> match)
        {
            int y0 = top + (int)((2 - yMax) / 3 * areaHeight), y1 = top + (int)((2 - yMin) / 3 * areaHeight);
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) if (match(bitmap.GetPixel(x,y))) return true;
            return false;
        }
        int X(double seconds) => left + (int)(seconds * Rate / (Window - 1) * areaWidth);
        bool spike = Has(X(1)-3, X(1)+3, 1.72, 1.80, Amber);
        bool gap = Has(X(.832), X(.839), -.70, -.50, Blue) && !Has(X(.845), X(.875), -.70, -.50, Blue)
            && Has(X(.882), X(.888), -.70, -.50, Blue);
        var sorted = times.Order().ToArray();
        double P(double p) => Math.Round(sorted[(int)Math.Ceiling(Steps * p)-1], 3);
        // 固定 RGBA8888 再取摘要，否则 BGRA 和 RGBA 内存布局不同也会导致假差异。只比同库的两条路径。
        using var rgba = bitmap.Copy(SKColorType.Rgba8888);
        var firstFrameRgbaSha256 = Convert.ToHexString(SHA256.HashData(rgba.Bytes));
        var result = new { name, xSha256 = XValues == null ? null : Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(XValues.AsSpan()))), firstFrameRgbaSha256, framework = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
            width = Width, height = Height, setupMs, channels = ScopeSignal.Channels, frames = Frames, samplesPerViewport = Window,
            inputSha256 = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(Input.AsSpan()))),
            warmup = 5, framesMeasured = Steps, p50Ms = P(.5), p95Ms = P(.95), spikeVisible = spike, gapPreserved = gap, frameMs = times };
        File.WriteAllText(Path.Combine(directory, name + ".json"), JsonSerializer.Serialize(result,new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"{name}: offscreen P50={P(.5)} ms, P95={P(.95)} ms; spike={spike}, gap={gap}");
        if (!spike || !gap) throw new InvalidDataException("Screenshot failed fidelity check; timings are not comparable.");
    }
}
