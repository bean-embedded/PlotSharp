using System.Diagnostics;
using System.Runtime.InteropServices;
using PlotSharp.Core;
using PlotSharp.Samples;

// Core only: deterministic CPU/query & append probe. No renderer, frame pacing or competitor comparison.
const int channels = 4, count = 1_000_000, width = 1920, batch = 16_667, runs = 120;
var buffer = new SynchronizedWaveformBuffer(channels, count, 1_000_000);
var initial = new float[count * channels]; ScopeSignal.Fill(initial, 0, 1_000_000); buffer.AppendInterleaved(initial);
var chunk = new float[batch * channels];
var points = Enumerable.Range(0, channels).Select(_ => new List<TracePoint>(4 * width)).ToArray();
var writes = new double[runs]; var queries = new double[runs]; long totalPoints = 0;
for (int j = -30; j < runs; j++)
{
    ScopeSignal.Fill(chunk, count + (long)(j + 30) * batch, 1_000_000);
    var start = Stopwatch.GetTimestamp();
    buffer.AppendInterleaved(chunk);
    var middle = Stopwatch.GetTimestamp();
    buffer.ProjectChannels(null, count, width, points);
    var end = Stopwatch.GetTimestamp();
    if (j >= 0) { writes[j] = Stopwatch.GetElapsedTime(start, middle).TotalMilliseconds;
        queries[j] = Stopwatch.GetElapsedTime(middle, end).TotalMilliseconds; totalPoints += points.Sum(p => p.Count); }
}
Console.WriteLine($"{RuntimeInformation.FrameworkDescription} | {RuntimeInformation.OSDescription} | {RuntimeInformation.ProcessArchitecture}");
Console.WriteLine($"Core only; {channels} x {count:N0} retained, {batch:N0} new samples/channel/iteration, {width} columns; {runs} iterations after 30 warmup");
Report("append", writes); Report("project", queries);
Console.WriteLine($"Mean emitted vertices (four channels): {(double)totalPoints / runs:F0}");
static void Report(string stage, double[] times)
{
    Array.Sort(times);
    double P(double p) => times[(int)Math.Ceiling(times.Length * p) - 1];
    Console.WriteLine($"{stage,-8} P50 {P(.50):F3} ms | P95 {P(.95):F3} ms | P99 {P(.99):F3} ms");
}
