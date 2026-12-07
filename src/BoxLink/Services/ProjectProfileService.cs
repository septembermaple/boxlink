using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using BoxLink.Models;

namespace BoxLink.Services;

/// <summary>项目连接配置存储（%APPDATA%\BoxLink\profiles.json），SSH 密码 DPAPI(CurrentUser) 加密 + 原子写。</summary>
public class ProjectProfileService
{
    private static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BoxLink");
    private static readonly string Path_ = Path.Combine(Dir, "profiles.json");

    public ProjectProfileStore Store { get; private set; } = new();

    public void Load()
    {
        try
        {
            if (!File.Exists(Path_)) { Store = new ProjectProfileStore(); return; }
            Store = JsonSerializer.Deserialize<ProjectProfileStore>(File.ReadAllText(Path_)) ?? new ProjectProfileStore();
            // 密文损坏（跨机器漫游等）：清空等待重输
            foreach (var p in Store.Profiles)
            {
                if (!string.IsNullOrEmpty(p.SshPasswordProtected))
                {
                    try { _ = GetSshPassword(p); }
                    catch (CryptographicException) { p.SshPasswordProtected = ""; }
                }
            }
        }
        catch
        {
            Store = new ProjectProfileStore();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        var tmp = Path_ + ".tmp";
        var json = JsonSerializer.Serialize(Store, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(tmp, json);
        try
        {
            if (File.Exists(Path_)) File.Replace(tmp, Path_, null);
            else File.Move(tmp, Path_);
        }
        catch
        {
            File.Move(tmp, Path_, overwrite: true);
        }
    }

    public void SetSshPassword(ProjectProfile profile, string plain)
    {
        if (string.IsNullOrEmpty(plain))
        {
            profile.SshPasswordProtected = "";
            return;
        }
        var bytes = ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
        profile.SshPasswordProtected = Convert.ToBase64String(bytes);
    }

    public string GetSshPassword(ProjectProfile profile)
    {
        if (string.IsNullOrEmpty(profile.SshPasswordProtected)) return "";
        var bytes = ProtectedData.Unprotect(Convert.FromBase64String(profile.SshPasswordProtected), null, DataProtectionScope.CurrentUser);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    /// <summary>按项目名取 profile，不存在则创建。</summary>
    public ProjectProfile GetOrCreate(string projectName, string address = "")
    {
        var p = Store.Profiles.FirstOrDefault(x =>
            string.Equals(x.ProjectName, projectName, StringComparison.OrdinalIgnoreCase));
        if (p is null)
        {
            p = new ProjectProfile { ProjectName = projectName, Address = address };
            Store.Profiles.Add(p);
        }
        return p;
    }
}
