namespace BoxLink.Models;

/// <summary>应用配置（%APPDATA%\BoxLink\config.json），Secret 以 DPAPI(CurrentUser) 加密存储。</summary>
public class AppSettings
{
    public int SchemaVersion { get; set; } = 1;

    /// <summary>阿里云 RAM 子账号 AccessKeyID（需授予 AliyunIOTFullAccess）。</summary>
    public string AccessKeyId { get; set; } = "";

    /// <summary>DPAPI 加密后的 AccessKeySecret（Base64）。空表示未保存。</summary>
    public string AccessKeySecretProtected { get; set; } = "";

    /// <summary>阿里云 RegionId。</summary>
    public string Region { get; set; } = "cn-shanghai";

    /// <summary>设备查询页大小。</summary>
    public int PageSize { get; set; } = 20;

    /// <summary>隧道本地端口起始值（自动分配时向上探测）。</summary>
    public int LocalPortStart { get; set; } = 20000;

    /// <summary>PuTTY 路径（留空自动探测）。</summary>
    public string PuttyPath { get; set; } = "";

    /// <summary>WinSCP 路径（留空自动探测）。</summary>
    public string WinScpPath { get; set; } = "";

    /// <summary>维护资料文档地址（企业 Gitee 页面），"功能"页自动抓取解析。</summary>
    public string DocsUrl { get; set; } =
        "https://e.gitee.com/zhejiang_blandu_smart_energy/docs/1731977/file/4375099?sub_id=8363472&scope=root";

    /// <summary>Gitee 企业版登录账号（用于自动抓取文档）。</summary>
    public string GiteeUsername { get; set; } = "";

    /// <summary>DPAPI 加密后的 Gitee 密码（Base64）。空表示未保存。</summary>
    public string GiteePasswordProtected { get; set; } = "";

    /// <summary>项目连接『无痕打开』使用的浏览器 exe 完整路径。空 = 自动探测（Edge 优先）。</summary>
    public string PrivateBrowserPath { get; set; } = "";

    /// <summary>SSH 隧道本地端口起始值（每项目顺延分配：3333、3334…），0 = 自动分配随机端口。</summary>
    public int SshLocalPortStart { get; set; } = 3333;

    /// <summary>窗口位置与尺寸记忆（Left/Top 为 null 表示未记忆）。</summary>
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 1200;
    public double WindowHeight { get; set; } = 800;
    public bool WindowMaximized { get; set; }

    /// <summary>上次选中的设备名（启动后回填）。</summary>
    public string LastSelectedDevice { get; set; } = "";

    /// <summary>未干净关闭的隧道（下次启动提示批量关闭运维通道）。</summary>
    public List<string> DirtyTunnels { get; set; } = new();
}
