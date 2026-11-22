using PlotSharp.Avalonia;

namespace PlotSharp.SerialMonitor;

internal static class SampleReadoutText
{
    internal const string Hint = "指向绘图区可读取各通道的原始时间和电压";

    internal static string Format(SampleCursorReadout? cursor) => cursor == null ? Hint :
        string.Join("     ", cursor.Readings.Select(reading =>
        {
            string value = reading.Sample is { } p
                ? $"{p.X:F6} s / {(reading.IsGap ? "缺样" : $"{p.Y:F3} V")}"
                : reading.IsGap ? "缺样" : "超出范围";
            return $"{reading.Series.Name}  {value}";
        }));
}
