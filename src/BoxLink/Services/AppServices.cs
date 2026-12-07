namespace BoxLink.Services;

/// <summary>手工组合根（不引入 DI 框架）。</summary>
public static class AppServices
{
    public static LogService Log { get; } = new();
    public static ConfigService Config { get; } = new();
    public static ProjectProfileService Profiles { get; } = new();
    public static GiteeDocService Gitee { get; private set; } = null!;
    public static AgentProcessManager Agent { get; private set; } = null!;
    public static ExternalLauncher Launcher { get; private set; } = null!;

    public static void Init()
    {
        Config.Load();
        Profiles.Load();
        Gitee = new GiteeDocService(Log);
        Agent = new AgentProcessManager(Log);
        Launcher = new ExternalLauncher(
            Log,
            () => Config.Settings.PuttyPath,
            () => Config.Settings.WinScpPath,
            () => Config.Settings.PrivateBrowserPath);
        // 启动即释放代理内核（幂等，约 10MB）
        try { Agent.EnsureAgentExtracted(); }
        catch (Exception ex) { Log.Error($"代理内核释放失败: {ex.Message}"); }
    }

    /// <summary>按当前配置创建阿里云客户端（凭据每次从配置解密，保证修改后即时生效）。</summary>
    public static AliyunAgentClient CreateClient()
    {
        return new AliyunAgentClient(
            Log,
            Config.Settings.AccessKeyId,
            Config.GetSecret(),
            Config.Settings.Region);
    }

    /// <summary>按当前配置创建 RPC 客户端（NativeTunnelSession 需要）。</summary>
    public static AliyunRpcClient CreateRpc()
    {
        return new AliyunRpcClient(
            Log,
            Config.Settings.AccessKeyId,
            Config.GetSecret(),
            Config.Settings.Region);
    }
}
