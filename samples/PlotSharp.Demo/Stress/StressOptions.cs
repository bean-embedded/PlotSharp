namespace PlotSharp.Demo.Stress;

internal sealed record StressOptions(int Seconds = 60, bool AutoExit = false, string? Output = null, bool LowLatency = false)
{
    internal static StressOptions Parse(string[] args)
    {
        var options = new StressOptions();
        for (int i = 1; i < args.Length; i++)
        {
            options = args[i] switch
            {
                "--seconds" when i + 1 < args.Length && int.TryParse(args[++i], out int n) && n is >= 1 and <= 120 => options with { Seconds = n },
                "--low-latency" => options with { LowLatency = true },
                "--auto-exit" => options with { AutoExit = true },
                "--output" when i + 1 < args.Length => options with { Output = Path.GetFullPath(args[++i]) },
                _ => throw new ArgumentException("Usage: --stress [--seconds 1..120] [--auto-exit] [--low-latency] [--output NEW_FILE.json]")
            };
        }
        return options;
    }
}
