using System.Collections.ObjectModel;
using System.IO;

namespace BoxLink.Services;

/// <summary>日志服务：环形缓冲 + %APPDATA% 滚动文件，UI 通过 LineAdded 事件订阅。</summary>
public class LogService
{
    private readonly object _lock = new();
    private const int Capacity = 5000;
    private readonly Queue<string> _ring = new(Capacity);

    /// <summary>新日志行事件（已在后台线程触发，UI 需自行调度）。</summary>
    public event Action<string>? LineAdded;

    public string LogDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BoxLink", "logs");

    public LogService()
    {
        try { Directory.CreateDirectory(LogDir); } catch { /* 日志目录创建失败不阻断启动 */ }
    }

    public void Info(string msg) => Write("I", msg);
    public void Warn(string msg) => Write("W", msg);
    public void Error(string msg) => Write("E", msg);

    /// <summary>
    /// 项目连接日志：写入文件供排查，但不进入透传页 UI 日志流（两个页签日志互不影响；
    /// 项目日志在"项目连接"页每行"日志"窗口实时查看）。
    /// </summary>
    public void InfoProject(string msg)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] [I] {msg}";
        try
        {
            File.AppendAllText(Path.Combine(LogDir, $"app-{DateTime.Now:yyyyMMdd}.log"), line + Environment.NewLine);
        }
        catch { /* 文件日志失败忽略 */ }
    }

    private void Write(string level, string msg)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {msg}";
        lock (_lock)
        {
            _ring.Enqueue(line);
            while (_ring.Count > Capacity) _ring.Dequeue();
        }
        try
        {
            File.AppendAllText(Path.Combine(LogDir, $"app-{DateTime.Now:yyyyMMdd}.log"), line + Environment.NewLine);
        }
        catch { /* 文件日志失败忽略 */ }
        LineAdded?.Invoke(line);
    }

    /// <summary>取环形缓冲快照（供 UI 初始填充）。</summary>
    public string[] Snapshot()
    {
        lock (_lock) { return _ring.ToArray(); }
    }

    /// <summary>供 UI 绑定的最近日志（只读包装，定时同步由 VM 处理）。</summary>
    public ObservableCollection<string> SnapshotCollection()
    {
        var col = new ObservableCollection<string>();
        foreach (var l in Snapshot()) col.Add(l);
        return col;
    }
}
