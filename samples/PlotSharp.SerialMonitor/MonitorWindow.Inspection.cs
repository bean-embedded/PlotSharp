using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using PlotSharp.Avalonia;
using PlotSharp.Core;

namespace PlotSharp.SerialMonitor;

internal sealed partial class MonitorWindow
{
    private void OpenInspection(bool snapshot)
    {
        if (!snapshot && _liveDetail != null) { _liveDetail.Activate(); return; }
        var view = new PlotView();
        view.XAxis.Title = _plot.XAxis.Title;
        view.YAxis.Title = _plot.YAxis.Title;
        var range = _plot.ViewRange;
        foreach (var series in _plot.Series)
        {
            var source = (StreamingXySource)series.Source!;
            view.Series.Add(new(snapshot ? source.CaptureRange(range.X).Samples : source)
            { Name = series.Name, Stroke = series.Stroke, IsVisible = series.IsVisible });
        }
        view.SetViewRange(range);
        var window = new Window { Width = 720, Height = 360,
            Title = snapshot ? $"窗口快照 · {range.X.Min:F2} 至 {range.X.Max:F2} s" : "实时副图" };
        var panel = new DockPanel();
        window.Content = panel;
        if (!snapshot)
        {
            view.FollowLatest(2);
            var resume = new Button { Content = "恢复两秒跟随" };
            resume.Click += (_, _) => view.FollowLatest(2);
            DockPanel.SetDock(resume, Dock.Top);
            panel.Children.Add(resume);
            _liveDetail = window;
            window.Closed += (_, _) => _liveDetail = null;
        }
        else
        {
            var save = new Button { Content = "导出全部通道 CSV" };
            var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            bar.Children.Add(save);
            bar.Children.Add(status);
            DockPanel.SetDock(bar, Dock.Top);
            panel.Children.Add(bar);
            var captures = view.Series.Select(line => (StaticXySource)line.Source!).ToArray();
            save.Click += async (_, _) =>
            {
                save.IsEnabled = false;
                try
                {
                    var file = await window.StorageProvider.SaveFilePickerAsync(new()
                    {
                        Title = "导出窗口快照", SuggestedFileName = "samples.csv", DefaultExtension = "csv",
                        FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }]
                    });
                    if (file == null) return;
                    using (file)
                    await using (var stream = await file.OpenWriteAsync())
                    {
                        if (stream.CanSeek) stream.SetLength(0);
                        await using var writer = new StreamWriter(stream);
                        WriteCsv(writer, captures);
                    }
                    status.Text = "已导出";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { status.Text = $"保存失败 · {ex.Message}"; }
                finally { save.IsEnabled = true; }
            };
        }
        panel.Children.Add(view);
        window.Show(this);
    }

    internal static void WriteCsv(TextWriter writer, IReadOnlyList<StaticXySource> captures)
    {
        writer.WriteLine("channel,x,y,breakBefore");
        for (int i = 0; i < captures.Count; i++)
        for (int j = 0; j < captures[i].Count; j++)
        {
            var sample = captures[i][j];
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{i + 1},{sample.X:R},{sample.Y:R},{(sample.BreakBefore ? 1 : 0)}"));
        }
    }
}
