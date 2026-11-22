using Avalonia;
using Avalonia.Media;
using PlotSharp.Core;

namespace PlotSharp.Avalonia;

/// <summary>每张图独立配置系列外观。多个系列可共享同一份只读数据源。</summary>
public sealed class LineSeries : AvaloniaObject
{
    /// <summary><see cref="Source"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<XySource?> SourceProperty = AvaloniaProperty.Register<LineSeries, XySource?>(nameof(Source));
    /// <summary><see cref="Name"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<string> NameProperty = AvaloniaProperty.Register<LineSeries, string>(nameof(Name), "");
    /// <summary><see cref="Stroke"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<LineSeries, IBrush?>(nameof(Stroke));
    /// <summary><see cref="StrokeThickness"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<double> StrokeThicknessProperty = AvaloniaProperty.Register<LineSeries, double>(nameof(StrokeThickness), 1.5,
        validate: width => double.IsFinite(width) && width > 0);
    /// <summary><see cref="UsePeakEnvelope"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<bool> UsePeakEnvelopeProperty = AvaloniaProperty.Register<LineSeries, bool>(nameof(UsePeakEnvelope));
    /// <summary><see cref="IsVisible"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<bool> IsVisibleProperty = AvaloniaProperty.Register<LineSeries, bool>(nameof(IsVisible), true);

    /// <summary>创建一条可独立设置外观的曲线。</summary>
    public LineSeries() { }
    /// <summary>创建一条可独立设置外观的曲线。</summary>
    public LineSeries(XySource source) => Source = source;
    /// <summary>此系列显示的原始数据源，设为空可清除曲线。</summary>
    public XySource? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    /// <summary>供宿主通道列表和读数使用的系列名称。</summary>
    public string Name { get => GetValue(NameProperty); set => SetValue(NameProperty, value); }
    /// <summary>曲线画刷；默认从当前主题的调色板选择。</summary>
    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    /// <summary>线宽，单位为 DIP，须有限且大于零。</summary>
    public double StrokeThickness { get => GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    /// <summary>高密度全览时对不透明纯色曲线按物理像素列绘制峰值范围；稀疏视口仍显示折线。默认关闭。</summary>
    public bool UsePeakEnvelope { get => GetValue(UsePeakEnvelopeProperty); set => SetValue(UsePeakEnvelopeProperty, value); }
    /// <summary>控制显示，同时影响适配范围和跟随源的选择。</summary>
    public bool IsVisible { get => GetValue(IsVisibleProperty); set => SetValue(IsVisibleProperty, value); }
}

/// <summary>通用曲线视图的线性坐标轴。</summary>
public sealed class PlotAxis : AvaloniaObject
{
    /// <summary><see cref="Title"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<string> TitleProperty = AvaloniaProperty.Register<PlotAxis, string>(nameof(Title), "");
    /// <summary>坐标轴标题，可包含宿主使用的工程单位。</summary>
    public string Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
}

/// <summary>导致视口变化的操作。</summary>
public enum ViewRangeChangeReason
{
    /// <summary>宿主设置视口。</summary>
    Programmatic,
    /// <summary>按可见数据范围适配。</summary>
    Fit,
    /// <summary>用户拖动或缩放。</summary>
    Interaction,
    /// <summary>跟随最新坐标。</summary>
    Follow,
}

/// <summary>一次完整视口变更的前后范围及来源。</summary>
public sealed class ViewRangeChangedEventArgs(PlotViewport previous, PlotViewport current, ViewRangeChangeReason reason) : EventArgs
{
    /// <summary>变更前的视口。</summary>
    public PlotViewport Previous { get; } = previous;
    /// <summary>变更后的视口。</summary>
    public PlotViewport Current { get; } = current;
    /// <summary>本次变更的来源。</summary>
    public ViewRangeChangeReason Reason { get; } = reason;
}
