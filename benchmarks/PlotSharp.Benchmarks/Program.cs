using System.Diagnostics;
using System.Runtime.InteropServices;
using PlotSharp.Core;

// Core only: deterministic CPU/query & append probe. No renderer, frame pacing or competitor comparison.
const int channels = 4, count = 1_000_000, width = 1920, batch = 16_667, runs = 120;
var signal = new float[count];
for (int i = 0; i < count; i++) signal[i] = i % 50021 == 7 ? 1.8f : (float)Math.Sin(i / 81.0);
var buffers = Enumerable.Range(0, channels).Select(_ => new WaveformBuffer(count, 1_000_000)).ToArray();
foreach (var b in buffers) b.Append(signal);
var points = new List<TracePoint>(4 * width);
var writes = new double[runs]; var queries = new double[runs]; long totalPoints = 0;
for (int j = -30; j < runs; j++)
{
    int offset = (int)((long)(j + 30) * batch % (count - batch));
    var start = Stopwatch.GetTimestamp();
    foreach (var b in buffers) b.Append(signal.AsSpan(offset, batch));
    var middle = Stopwatch.GetTimestamp();
    int vertices = 0;
    foreach (var b in buffers) { b.Project(null, count, width, points); vertices += points.Count; }
    var end = Stopwatch.GetTimestamp();
    if (j >= 0) { writes[j] = Stopwatch.GetElapsedTime(start, middle).TotalMilliseconds;
        queries[j] = Stopwatch.GetElapsedTime(middle, end).TotalMilliseconds; totalPoints += vertices; }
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
