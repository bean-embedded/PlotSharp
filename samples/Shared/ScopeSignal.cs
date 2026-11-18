namespace PlotSharp.Samples;

/// <summary>确定性四路样本源：只依赖绝对帧号和采样率，回放分批方式不会改变输入。数组排列按帧交错。</summary>
internal static class ScopeSignal
{
    public const int Channels = 4, DemoRate = 20_000;

    public static void Fill(Span<float> interleaved, long firstFrame, int rate = DemoRate)
    {
        if (interleaved.Length % Channels != 0) throw new ArgumentException("Incomplete frame.");
        ArgumentOutOfRangeException.ThrowIfNegative(firstFrame);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rate);
        for (int offset = 0; offset < interleaved.Length; offset += Channels)
        {
            long phase = firstFrame++ % (2L * rate);
            double t = (double)phase / rate;
            interleaved[offset] = phase == rate ? 1.8f : (float)(0.10 + .42 * Math.Sin(t * 2 * Math.PI * 8) + .06 * Math.Sin(t * 2 * Math.PI * 75));
            interleaved[offset + 1] = (phase % rate < rate / 2) ? 1.22f : -.25f;
            interleaved[offset + 2] = (float)(.76 + .37 * Math.Sin(t * 2 * Math.PI * 2.5));
            interleaved[offset + 3] = t is >= .84 and < .88 ? float.NaN :
                t is >= .96 and < .98 ? 1.08f : (float)(-.60 + .08 * Math.Sin(t * 2 * Math.PI * 18));
        }
    }
}
