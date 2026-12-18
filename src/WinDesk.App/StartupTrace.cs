using System.Diagnostics;
using System.IO;
using System.Text;

namespace WinDesk.App;

/// <summary>
/// 启动计时探针：只在环境变量 WINDESK_TRACE 指向文件路径时生效，平时零开销。
/// 每行：name \t qpc \t msSinceTypeInit \t utc
/// </summary>
internal static class StartupTrace
{
    private static readonly string? FilePath = Environment.GetEnvironmentVariable("WINDESK_TRACE");
    private static readonly bool Enabled = !string.IsNullOrEmpty(FilePath);
    private static readonly Stopwatch Since = Stopwatch.StartNew();
    private static readonly List<string> Lines = [];
    private static readonly object Gate = new();

    public static bool On => Enabled;

    public static void Mark(string name)
    {
        if (!Enabled) return;
        var line = $"{name}\t{Stopwatch.GetTimestamp()}\t{Since.Elapsed.TotalMilliseconds:F2}\t{DateTime.UtcNow:O}";
        lock (Gate)
        {
            Lines.Add(line);
            // 只在关键节点落盘：渲染前后各一次，避免每条 mark 都做 I/O 影响计时
            if (name is "app.afterBase" or "mw.loaded.end" or "first.frame" or "contentRendered"
                or "apply.synced" or "rows.frame" or "flush")
                FlushLocked();
        }
    }

    public static void Flush()
    {
        if (!Enabled) return;
        lock (Gate) FlushLocked();
    }

    private static void FlushLocked()
    {
        try
        {
            if (FilePath is not null)
                File.AppendAllText(FilePath, string.Join('\n', Lines) + '\n', Encoding.UTF8);
            Lines.Clear();
        }
        catch { /* 探针自己不能影响启动 */ }
    }
}
