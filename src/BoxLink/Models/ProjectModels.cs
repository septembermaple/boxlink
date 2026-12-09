namespace BoxLink.Models;

/// <summary>
/// 从企业 Gitee 维护资料文档解析出的项目信息（对应 gitee-info.json 的 infos 项）。
/// Address 列即"设备名称搜索关键字"。
/// </summary>
public class ProjectDocInfo
{
    public string Name { get; set; } = "";
    public bool Local { get; set; }
    public string Address { get; set; } = "";
    public string Jetlinks { get; set; } = "";
    public string LocalVersion { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
}

/// <summary>单条端口映射（SSH 隧道内的本地端口 → 设备侧 远程主机:端口）。</summary>
public class ForwardRule
{
    public string Name { get; set; } = "";

    /// <summary>设备侧服务协议：http / https（"无痕打开"按此生成地址）。</summary>
    public string Protocol { get; set; } = "http";

    public int LocalPort { get; set; }
    public string RemoteHost { get; set; } = "127.0.0.1";
    public int RemotePort { get; set; }
    public bool Enabled { get; set; } = true;
}

/// <summary>项目连接配置（%APPDATA%\BoxLink\profiles.json），密码 DPAPI 加密存储。</summary>
public class ProjectProfile
{
    public string ProjectName { get; set; } = "";

    /// <summary>设备名称搜索关键字（文档"地址"列）。</summary>
    public string Address { get; set; } = "";

    public string Jetlinks { get; set; } = "";
    public string LocalVersion { get; set; } = "";
    public string UpdatedAt { get; set; } = "";

    /// <summary>已解析到的设备名（可手动修改）。</summary>
    public string DeviceName { get; set; } = "";
    public string ProductKey { get; set; } = "";

    public string SshUser { get; set; } = "";

    /// <summary>SSH 转发目标 IP（设备侧视角）。默认 127.0.0.1=设备本机 sshd；
    /// 可填网关同网段其他内网设备 IP（如 192.168.1.138），SSH 透传到该设备。</summary>
    public string SshHost { get; set; } = "127.0.0.1";

    /// <summary>设备侧 SSH 服务端口（默认 22，可按项目改）。</summary>
    public int SshPort { get; set; } = 22;

    /// <summary>DPAPI 加密后的 SSH 密码（Base64）。空表示未保存。</summary>
    public string SshPasswordProtected { get; set; } = "";

    public List<ForwardRule> Forwards { get; set; } = new();
}

/// <summary>profiles.json 根对象。</summary>
public class ProjectProfileStore
{
    public int SchemaVersion { get; set; } = 1;
    public List<ProjectProfile> Profiles { get; set; } = new();
}
