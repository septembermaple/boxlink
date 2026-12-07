using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using BoxLink.Models;

namespace BoxLink.Services;

/// <summary>配置服务：JSON 读写 + DPAPI 加密 Secret + 原子写。</summary>
public class ConfigService
{
    private static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BoxLink");
    private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");

    public AppSettings Settings { get; private set; } = new();

    public void Load()
    {
        try
        {
            if (!File.Exists(ConfigPath)) { Settings = new AppSettings(); return; }
            var json = File.ReadAllText(ConfigPath);
            Settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            // 密文损坏（跨机器漫游等场景）：清空字段等待用户重输，不崩溃
            if (!string.IsNullOrEmpty(Settings.AccessKeySecretProtected))
            {
                try { _ = GetSecret(); }
                catch (CryptographicException)
                {
                    Settings.AccessKeySecretProtected = "";
                }
            }
        }
        catch (Exception)
        {
            Settings = new AppSettings();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(ConfigDir);
        var tmp = ConfigPath + ".tmp";
        var json = JsonSerializer.Serialize(Settings, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(tmp, json);
        try
        {
            if (File.Exists(ConfigPath)) File.Replace(tmp, ConfigPath, null);
            else File.Move(tmp, ConfigPath);
        }
        catch
        {
            File.Move(tmp, ConfigPath, overwrite: true);
        }
    }

    public void SetSecret(string plain)
    {
        if (string.IsNullOrEmpty(plain))
        {
            Settings.AccessKeySecretProtected = "";
            return;
        }
        var bytes = ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
        Settings.AccessKeySecretProtected = Convert.ToBase64String(bytes);
    }

    public string GetSecret()
    {
        if (string.IsNullOrEmpty(Settings.AccessKeySecretProtected)) return "";
        var bytes = ProtectedData.Unprotect(Convert.FromBase64String(Settings.AccessKeySecretProtected), null, DataProtectionScope.CurrentUser);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    public void SetGiteePassword(string plain)
    {
        if (string.IsNullOrEmpty(plain))
        {
            Settings.GiteePasswordProtected = "";
            return;
        }
        var bytes = ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
        Settings.GiteePasswordProtected = Convert.ToBase64String(bytes);
    }

    public string GetGiteePassword()
    {
        if (string.IsNullOrEmpty(Settings.GiteePasswordProtected)) return "";
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(Settings.GiteePasswordProtected), null, DataProtectionScope.CurrentUser);
            return System.Text.Encoding.UTF8.GetString(bytes);
        }
        catch (CryptographicException)
        {
            Settings.GiteePasswordProtected = "";
            return "";
        }
    }
}
