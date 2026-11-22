using Avalonia;
using Avalonia.Media;
using PlotSharp.Core;

namespace PlotSharp.Avalonia;

/// <summary>每张图独立配置系列外观。多个系列可共享同一份只读数据源。</summary>
public sealed class LineSeries : AvaloniaObject
{
    public static readonly StyledProperty<XySource?> SourceProperty = AvaloniaProperty.Register<LineSeries, XySource?>(nameof(Source));
    public static readonly StyledProperty<string> NameProperty = AvaloniaProperty.Register<LineSeries, string>(nameof(Name), "");
    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<LineSeries, IBrush?>(nameof(Stroke));
    public static readonly StyledProperty<double> StrokeThicknessProperty = AvaloniaProperty.Register<LineSeries, double>(nameof(StrokeThickness), 1.5,
        validate: width => double.IsFinite(width) && width > 0);
    public static readonly StyledProperty<bool> IsVisibleProperty = AvaloniaProperty.Register<LineSeries, bool>(nameof(IsVisible), true);

    public LineSeries() { }
    public LineSeries(XySource source) => Source = source;
    public XySource? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public string Name { get => GetValue(NameProperty); set => SetValue(NameProperty, value); }
    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public double StrokeThickness { get => GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public bool IsVisible { get => GetValue(IsVisibleProperty); set => SetValue(IsVisibleProperty, value); }
}

public sealed class PlotAxis : AvaloniaObject
{
    public static readonly StyledProperty<string> TitleProperty = AvaloniaProperty.Register<PlotAxis, string>(nameof(Title), "");
    public string Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
}

public enum ViewRangeChangeReason { Programmatic, Fit, Interaction, Follow }

public sealed class ViewRangeChangedEventArgs(PlotViewport previous, PlotViewport current, ViewRangeChangeReason reason) : EventArgs
{
    public PlotViewport Previous { get; } = previous;
    public PlotViewport Current { get; } = current;
    public ViewRangeChangeReason Reason { get; } = reason;
}
