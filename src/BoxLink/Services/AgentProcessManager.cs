using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using BoxLink.Models;

namespace BoxLink.Services;

/// <summary>
/// Go 隧道代理（iotx_ssh_agent）进程管理：首运行提取、API 模式调用、隧道进程派生。
/// CLI 契约见 docs/AGENT_CONTRACT.md。
/// </summary>
public class AgentProcessManager
{
    private static readonly SemaphoreSlim ApiGate = new(2, 2);   // 并发上限 2
    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(30);

    private readonly LogService _log;

    /// <summary>代理提取目录（%LOCALAPPDATA%\BoxLink\agent）。</summary>
    public string AgentDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BoxLink", "agent");

    public string AgentExePath => Path.Combine(AgentDir, "iotx_ssh_agent.exe");

    public AgentProcessManager(LogService log)
    {
        _log = log;
    }

    /// <summary>首次运行时把内嵌的代理与时区数据释放到磁盘（幂等）。</summary>
    public void EnsureAgentExtracted()
    {
        var zoneDir = Path.Combine(AgentDir, "lib", "time");
        var zonePath = Path.Combine(zoneDir, "zoneinfo.zip");
        if (File.Exists(AgentExePath) && File.Exists(zonePath)) return;

        Directory.CreateDirectory(zoneDir);
        var asm = Assembly.GetExecutingAssembly();
        WriteResource(asm, "BoxLink.agent.exe", AgentExePath);
        WriteResource(asm, "BoxLink.agent.zoneinfo.zip", zonePath);
        _log.Info($"代理内核已释放到 {AgentDir}");
    }

    private static void WriteResource(Assembly asm, string name, string targetPath)
    {
        using var src = asm.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"内嵌资源缺失: {name}");
        using var dst = File.Create(targetPath);
        src.CopyTo(dst);
    }

    /// <summary>构造代理进程启动信息（统一注入 GOROOT 时区数据）。</summary>
    public ProcessStartInfo BuildStartInfo(string args, bool redirectInput = false)
    {
        EnsureAgentExtracted();
        var psi = new ProcessStartInfo
        {
            FileName = AgentExePath,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = redirectInput,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
            WorkingDirectory = AgentDir,
        };
        // GOROOT 指向 agent 目录（内含 lib\time\zoneinfo.zip），SDK 签名需要时区数据
        psi.EnvironmentVariables["GOROOT"] = AgentDir;
        return psi;
    }

    /// <summary>API 模式调用：短命进程，stdout 最后一行 JSON 为信封。</summary>
    public async Task<ApiCallResult> RunApiAsync(string args, CancellationToken ct = default)
    {
        await ApiGate.WaitAsync(ct);
        try
        {
            var psi = BuildStartInfo(args);
            using var p = Process.Start(psi)
                ?? throw new InvalidOperationException("代理进程启动失败");

            var stdoutTask = p.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = p.StandardError.ReadToEndAsync(ct);
            var exited = await Task.Run(() => p.WaitForExit((int)ApiTimeout.TotalMilliseconds), ct);
            if (!exited)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException("代理 API 调用超时(30s)");
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            _log.Info($"agent api stdout: {Truncate(stdout, 1200)}");
            if (!string.IsNullOrWhiteSpace(stderr))
                _log.Warn($"agent api stderr: {Truncate(stderr, 800)}");

            var (doc, errorText) = ParseEnvelope(stdout);
            return new ApiCallResult
            {
                Doc = doc,
                RawOutput = stdout,
                ErrorText = errorText,
                Success = doc is not null && errorText.Length == 0,
            };
        }
        finally
        {
            ApiGate.Release();
        }
    }

    /// <summary>
    /// 三层解析：取 stdout 中最后一个可解析的 JSON 对象行作为信封；
    /// "error occured" 及 SDK.ServerError 块拼为 errorText。
    /// </summary>
    private static (JsonDocument? doc, string errorText) ParseEnvelope(string stdout)
    {
        var errors = new List<string>();
        JsonDocument? lastDoc = null;
        var jsonBuffer = new StringBuilder();

        foreach (var rawLine in stdout.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.StartsWith("error occured", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(line);
                continue;
            }
            if (line.StartsWith("{"))
            {
                jsonBuffer.Clear();
                jsonBuffer.Append(line);
                // JSON 可能被 Go 按 1 行打印（实测），逐行尝试解析
                if (TryParse(jsonBuffer.ToString(), out var doc1))
                {
                    lastDoc?.Dispose();
                    lastDoc = doc1;
                    continue;
                }
            }
            else if (jsonBuffer.Length > 0 && line.StartsWith("}", StringComparison.Ordinal))
            {
                jsonBuffer.Append(line);
                if (TryParse(jsonBuffer.ToString(), out var doc2))
                {
                    lastDoc?.Dispose();
                    lastDoc = doc2;
                }
                jsonBuffer.Clear();
            }
            else if (line.StartsWith("ErrorCode:") || line.StartsWith("Message:") || line.StartsWith("Recommend:"))
            {
                errors.Add(line);
            }
        }

        return (lastDoc, string.Join(Environment.NewLine, errors));
    }

    private static bool TryParse(string text, out JsonDocument? doc)
    {
        doc = null;
        try { doc = JsonDocument.Parse(text); return true; }
        catch { return false; }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
