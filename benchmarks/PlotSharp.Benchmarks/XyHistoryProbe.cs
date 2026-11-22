using System.Diagnostics;
using PlotSharp.Core;

internal static class XyHistoryProbe
{
    private const int Width = 1920, Frames = 48;

    public static void Run(int count)
    {
        var input = new XySample[count];
        var random = new Random(724);
        double x = 0;
        for (int i = 0; i < count; i++)
        {
            if (i % 31 != 0) x += random.Next(1, 8);
            double y = i % 30011 == 0 ? double.NaN : i % 7919 == 0 ? 8 : random.NextDouble();
            input[i] = new(x, y, i % 47123 == 0);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        var source = new StaticXySource(input);
        double setup = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long sourceBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Console.WriteLine($"samples={count} setup_ms={setup:F2} source_bytes={sourceBytes}");
        var output = new List<XySample>(Width * 6);
        var reference = new List<XySample>(Width * 6);
        var scan = new XyWindow(input, 0, count);
        double span = input[^1].X;

        Measure("pan", i => new(span * i / (2 * Frames), span * (.5 + (double)i / (2 * Frames))));
        Measure("zoom", i =>
        {
            double radius = span * .5 * Math.Pow(.83, i);
            return new(span * .5 - radius, span * .5 + radius);
        });

        void Measure(string name, Func<int, AxisRange> viewport)
        {
            var times = new double[Frames];
            for (int i = 0; i < Frames; i++)
            {
                var range = viewport(i);
                source.Project(range, Width, output);
                scan.Project(range, Width, reference);
                if (!output.SequenceEqual(reference)) throw new InvalidOperationException($"Projection mismatch: {name} frame {i}");
            }
            for (int i = 0; i < Frames; i++)
            {
                var range = viewport(i);
                long mark = Stopwatch.GetTimestamp();
                source.Project(range, Width, output);
                times[i] = Stopwatch.GetElapsedTime(mark).TotalMilliseconds;
            }
            Array.Sort(times);
            Console.WriteLine($"{name} project_p50_ms={times[Frames / 2]:F3} project_p95_ms={times[(int)Math.Ceiling(Frames * .95) - 1]:F3}");
        }
    }
}
