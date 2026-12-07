namespace Ocdup.Launcher;

/// <summary>
/// openocd 输出的环形缓冲（最近 capacity 行）+ 差分读游标（批 D1 自 OpenOcdLauncher 拆出：
/// 进程生命周期与行缓冲职责分文件）。backend_log / 启动失败诊断 / 进度泵行源三处消费。
/// </summary>
internal sealed class OutputRingBuffer
{
    private readonly object _sync = new();
    private readonly Queue<string> _lines = new();
    private readonly int _capacity;
    /// <summary>累计抽干的行数（P1-4 进度泵的游标基准；单调递增，进程重启不归零）。</summary>
    private long _totalLines;

    public OutputRingBuffer(int capacity) => _capacity = capacity;

    /// <summary>累计抽干的行数（P1-4：进度泵启动时取一次作游标基准）。</summary>
    public long TotalLines { get { lock (_sync) { return _totalLines; } } }

    /// <summary>入队一行，超容量丢最旧（PumpAsync 抽干循环调用）。</summary>
    public void Append(string line)
    {
        lock (_sync)
        {
            _lines.Enqueue(line);
            while (_lines.Count > _capacity) _lines.Dequeue();
            _totalLines++;
        }
    }

    /// <summary>清空可见窗口（新进程启动时调用；总行数刻意不归零——游标语义见 TakeNewLines）。</summary>
    public void Clear()
    {
        lock (_sync)
        {
            _lines.Clear();
        }
    }

    /// <summary>
    /// 取自 cursor（累计行数水位）以来的新行（P1-4 进度泵用）。环形缓冲只留最近容量行：
    /// 落后超过一圈时只回可见的尾部（更早的行已被丢弃），游标推进到当前总量。
    /// </summary>
    public IReadOnlyList<string> TakeNewLines(ref long cursor)
    {
        lock (_sync)
        {
            return SliceNewLines(_lines.ToArray(), _totalLines, ref cursor);
        }
    }

    /// <summary>当前缓冲的完整快照（RecentOutput 用）。</summary>
    public List<string> Snapshot()
    {
        lock (_sync)
        {
            return _lines.ToList();
        }
    }

    /// <summary>
    /// 差分切片（纯函数，可单测）：snapshot 是环形缓冲的可见窗口，totalLines 是累计行数，
    /// cursor 是消费方已见水位。返回水位之后对应的可见尾部（落后超圈时就是整个窗口），并推进 cursor。
    /// </summary>
    public static IReadOnlyList<string> SliceNewLines(IReadOnlyList<string> snapshot, long totalLines, ref long cursor)
    {
        var take = (int)Math.Min(totalLines - cursor, snapshot.Count);
        if (take <= 0) return Array.Empty<string>();
        cursor = totalLines;
        if (take == snapshot.Count) return snapshot;
        var slice = new string[take];
        for (var i = 0; i < take; i++) slice[i] = snapshot[snapshot.Count - take + i];
        return slice;
    }

    /// <summary>取 lines 的最后 maxLines 行，"\n" 连接。纯函数，可单测（RecentOutput 用）。</summary>
    public static string TailLines(IReadOnlyList<string> lines, int maxLines)
    {
        if (maxLines < 1) maxLines = 1;
        var start = Math.Max(0, lines.Count - maxLines);
        var sb = new System.Text.StringBuilder();
        for (var i = start; i < lines.Count; i++)
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(lines[i]);
        }
        return sb.ToString();
    }
}
