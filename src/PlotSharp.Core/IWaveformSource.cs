namespace PlotSharp.Core;

/// <summary>按绝对采样序号表示的半开区间 [Start, End)。例如 Start=100、Count=3 表示第 100、101、102 号样本。</summary>
public readonly record struct SampleWindow(long Start, int Count)
{
    /// <summary>保留窗口末尾的下一采样序号。</summary>
    public long End => Start + Count;
}

/// <summary>绘图用的原始采样点。StartsSegment 为 true 时从这里起笔，不连到上一个点。</summary>
public readonly record struct TracePoint(long Index, float Value, bool StartsSegment);

/// <summary>等间隔采样的数据源。NaN 和正负无穷表示已知的数据缺口，不代表信号值为零。</summary>
public interface IWaveformSource
{
    /// <summary>采样率，单位为样本/秒；与 UI 刷新率无关。</summary>
    double SampleRate { get; }
    /// <summary>当前可读取的绝对采样序号窗口。</summary>
    SampleWindow Available { get; }
    /// <summary>按绝对序号读原始值。false 表示样本不在保留范围内；读到范围内的 NaN 仍返回 true。</summary>
    bool TryRead(long index, out float value);

    /// <summary>为一帧绘图选点，清空并复用 destination。返回的窗口与输出点来自同一次读取。</summary>
    /// <param name="start">期望的起始序号。null 表示跟随最新数据；越界时窗口移回仍保留的范围。</param>
    /// <param name="count">希望看到多少个原始样本，而不是要画多少个点。</param>
    /// <param name="pixelWidth">绘图区的物理像素列数：全览时一列可能覆盖多个原始样本。</param>
    /// <param name="destination">由调用者持有的点列表；按采样时间排序，并标出断线位置。</param>
    SampleWindow Project(long? start, int count, int pixelWidth, List<TracePoint> destination);
}

/// <summary>可选的实时源通知。已有只实现 IWaveformSource 的数据源仍可由控件轮询。</summary>
public interface IWaveformUpdateSource : IWaveformSource
{
    /// <summary>非空批次提交、释放采集锁后，在写入线程同步通知。仅用来唤醒读者，不携带样本或保证通知顺序；
    /// 处理器应快速返回，不阻塞、不抛异常，不从这里直接访问 UI 控件。</summary>
    event Action? SamplesAppended;
}
