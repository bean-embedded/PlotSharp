using System.Diagnostics;
using PlotSharp.Core;

namespace PlotSharp.Demo.Stress;

internal readonly record struct RecordedFrame(SampleWindow Window, long Recorded, double RecordMs, int PixelWidth, int PixelHeight,
    double? LockedProjectionMs = null, double? GeometryRecordMs = null, long? Requested = null, long? RenderBegin = null);
internal sealed record Distribution(int Count, double P50, double P95, double Max)
{
    internal static Distribution? Of(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0) return null; // 没观测到不能记成「0 ms」。
        double At(double p) => sorted[(int)Math.Ceiling(p * sorted.Length) - 1];
        return new(sorted.Length, At(.5), At(.95), sorted[^1]);
    }
}

internal sealed record StressResult(double SamplesPerSecondPerChannel, int CoveredBatches, int OverwrittenBeforeRecord,
    int UnobservedAtEnd, int CoalescedBatches, Distribution? ReadyToRecordMs, Distribution? UiRecordMs,
    Distribution? UpdateIntervalMs, double LongestWithoutUpdateMs, Distribution? WriteMs, Distribution? DueToReadyMs,
    Distribution? LockedProjectionMs, Distribution? GeometryRecordMs, Distribution? WrittenToRequestMs, Distribution? RequestToRenderMs,
    int CoveredAfterRequest, int CoveredWithoutRequest)
{
    internal static StressResult Measure(Feed feed, IReadOnlyList<RecordedFrame> frames)
    {
        var latency = new List<double>(); var interval = new List<double>(); var cost = new List<double>();
        var projection = new List<double>(); var geometry = new List<double>();
        var writtenToRequest = new List<double>(); var requestToRender = new List<double>();
        int afterRequest = 0, noRequest = 0;
        int next = 0, usedFrames = 0, overwritten = 0;
        long? previous = null; long lastBoundary = feed.Begin; double longest = 0;
        static double Ms(long first, long last) => Stopwatch.GetElapsedTime(first, last).TotalMilliseconds;
        foreach (var f in frames)
        {
            if (f.Recorded < feed.Begin || f.Window.End <= feed.Batches[0].Start) continue;
            if (f.Recorded <= feed.Finish)
            {
                cost.Add(f.RecordMs);
                if (f.Requested is long req && f.RenderBegin is long begin) requestToRender.Add(Ms(req, begin));
                if (f.LockedProjectionMs is double p) projection.Add(p);
                if (f.GeometryRecordMs is double g) geometry.Add(g);
                if (previous is long t) interval.Add(Ms(t, f.Recorded));
                longest = Math.Max(longest, Ms(lastBoundary, f.Recorded));
                previous = lastBoundary = f.Recorded;
            }
            // 一个视口可能一次覆盖多个新批次。每批分别从自己的就绪时刻算起，不能只记最新批而漏掉慢的那批。
            // 窗口单调滚动；若左端已越过批首，即使右端够新，也不能算这批曾完整进入过窗口。
            int coveredBefore = latency.Count;
            while (next < feed.Batches.Count && feed.Batches[next].End <= f.Window.End)
            {
                var batch = feed.Batches[next++];
                if (batch.Start < f.Window.Start) overwritten++;
                else
                {
                    latency.Add(Ms(batch.Ready, f.Recorded));
                    // 后来的批次也可能搭上已请求的帧；不能把负等待截成零来拉低 P95。
                    if (f.Requested is not long request) noRequest++;
                    else if (batch.Written > request) afterRequest++;
                    else writtenToRequest.Add(Ms(batch.Written, request));
                }
            }
            if (latency.Count != coveredBefore) usedFrames++;
        }
        longest = Math.Max(longest, Ms(lastBoundary, feed.Finish));
        return new((feed.Batches[^1].End - feed.Batches[0].Start) / Stopwatch.GetElapsedTime(feed.Begin, feed.Finish).TotalSeconds,
            latency.Count, overwritten, feed.Batches.Count - next, latency.Count - usedFrames,
            Distribution.Of(latency), Distribution.Of(cost), Distribution.Of(interval), longest,
            Distribution.Of(feed.Batches.Select(b => Ms(b.Ready, b.Written))), Distribution.Of(feed.Batches.Select(b => Ms(b.Due, b.Ready))),
            Distribution.Of(projection), Distribution.Of(geometry), Distribution.Of(writtenToRequest),
            Distribution.Of(requestToRender), afterRequest, noRequest);
    }
}
