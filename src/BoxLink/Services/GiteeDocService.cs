using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using BoxLink.Models;

namespace BoxLink.Services;

/// <summary>需要登录 Gitee 才能抓取文档时抛出（引导用户去"全局设置-登录 Gitee"）。</summary>
public class GiteeLoginRequiredException : Exception
{
    public GiteeLoginRequiredException(string message) : base(message) { }
}

/// <summary>
/// 企业 Gitee 维护资料文档抓取与解析。
/// 快路径：HttpClient + 已保存 Cookie（%APPDATA%\BoxLink\gitee-cookies.dat，DPAPI 加密）；
/// Cookie 失效时回退到离屏 WebView2 导航（Cookie 持久化于 %LOCALAPPDATA%\BoxLink\WebView2），
/// 与参考软件"登录一次后静默抓取"的行为一致。
/// </summary>
public class GiteeDocService
{
    private static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BoxLink");
    private static readonly string CookiePath = Path.Combine(Dir, "gitee-cookies.dat");
    private static readonly string CachePath = Path.Combine(Dir, "gitee-info.json");
    private static readonly string RawPath = Path.Combine(Dir, "doc-raw.html");

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All,
    })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    private readonly LogService _log;
    private Window? _hostWindow;
    private Microsoft.Web.WebView2.Wpf.WebView2? _web;
    private bool _prefillDone;

    public GiteeDocService(LogService log) => _log = log;

    // ---------- 公共入口 ----------

    /// <summary>抓取文档并解析项目列表；失败时抛异常（含 GiteeLoginRequiredException）。</summary>
    public async Task<List<ProjectDocInfo>> FetchProjectsAsync(Action<string>? status = null)
    {
        var html = await FetchDocHtmlAsync(status);
        var infos = ParseDocHtml(html);
        if (infos.Count == 0)
            throw new Exception("文档已取得但未解析出项目表格（原始 HTML 已存 doc-raw.html 供排查）");
        SaveCache(infos);
        status?.Invoke($"解析完成：{infos.Count} 个项目");
        return infos;
    }

    /// <summary>弹出可见窗口让用户登录企业 Gitee；检测到已进入文档页即视为成功并保存 Cookie。用户关窗返回 false。</summary>
    public async Task<bool> LoginAsync(Action<string>? status = null)
    {
        _prefillDone = false;
        status?.Invoke("等待登录…");
        var web = await EnsureHostAsync();
        CenterHostWindow();
        var loginTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        System.ComponentModel.CancelEventHandler h = null!;
        _hostWindow!.Closing += h = (_, _) => loginTcs.TrySetResult();
        try
        {
            web.CoreWebView2.Navigate(AppServices.Config.Settings.DocsUrl);
            int prefillTries = 0;
            while (!loginTcs.Task.IsCompleted)
            {
                await Task.Delay(1500);
                if (web.CoreWebView2 is null) continue;
                var src = web.CoreWebView2.Source ?? "";
                var onLogin = src.Contains("login", StringComparison.OrdinalIgnoreCase);
                if (onLogin && !_prefillDone && prefillTries < 8)
                {
                    prefillTries++;
                    var user = AppServices.Config.Settings.GiteeUsername;
                    var pass = AppServices.Config.GetGiteePassword();
                    if (!string.IsNullOrEmpty(user) && !string.IsNullOrEmpty(pass))
                    {
                        var js = BuildPrefillJs(user, pass);
                        var r = await web.CoreWebView2.ExecuteScriptAsync(js);
                        if (r.Contains("\"user\":true") && r.Contains("\"pass\":true")) _prefillDone = true;
                    }
                }
                if (!onLogin && src.Contains("e.gitee.com") && src.Contains("/docs/"))
                {
                    await Task.Delay(1200); // 等 JS 渲染/跳转稳定
                    await SaveCookiesFromWebAsync(web);
                    status?.Invoke("登录成功，Cookie 已保存");
                    return true;
                }
            }
            status?.Invoke("登录已取消");
            return false;
        }
        finally
        {
            _hostWindow.Closing -= h;
            HideHostWindow();
        }
    }

    /// <summary>读取当前 WebView2 会话 Cookie 并 DPAPI 保存（供 HttpClient 快路径使用）。</summary>
    public async Task SaveCookiesFromWebAsync(Microsoft.Web.WebView2.Wpf.WebView2 web)
    {
        try
        {
            var parts = new List<string>();
            foreach (var uri in new[] { "https://e.gitee.com/", "https://gitee.com/" })
            {
                var ck = await web.CoreWebView2.CookieManager.GetCookiesAsync(uri);
                foreach (var c in ck)
                    parts.Add($"{c.Name}={c.Value}");
            }
            var cookieStr = string.Join("; ", parts.Distinct());
            Directory.CreateDirectory(Dir);
            if (cookieStr.Length == 0) File.Delete(CookiePath);
            else File.WriteAllBytes(CookiePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(cookieStr), null, DataProtectionScope.CurrentUser));
            _log.Info($"Gitee Cookie 已保存（{parts.Count} 项）");
        }
        catch (Exception ex)
        {
            _log.Warn($"Cookie 保存失败: {FirstLine(ex.Message)}");
        }
    }

    // ---------- 抓取 ----------

    public async Task<string> FetchDocHtmlAsync(Action<string>? status = null)
    {
        var url = AppServices.Config.Settings.DocsUrl;

        // 1. HttpClient 快路径（带已存 Cookie）
        var cookie = LoadCookies();
        if (!string.IsNullOrEmpty(cookie))
        {
            try
            {
                status?.Invoke("正在请求文档（Cookie 快路径）…");
                var html = await HttpGetAsync(url, cookie);
                if (LooksLikeDoc(html)) return html;
                _log.Info("Cookie 快路径未取到文档表格，回退 WebView2");
            }
            catch (Exception ex)
            {
                _log.Warn($"Cookie 快路径失败: {FirstLine(ex.Message)}");
            }
        }

        // 2. 离屏 WebView2 导航（Cookie 持久化于 WebView2 用户目录）
        // 文档为 SPA + 富文本异步渲染：导航完成后按 1.5s 轮询等待表格出现（与参考软件一致）
        status?.Invoke("正在通过内置会话请求文档…");
        var web = await EnsureHostAsync();
        ShowHostWindow();
        web.CoreWebView2.Navigate(url);
        await WaitNavigationAsync(web, TimeSpan.FromSeconds(25));
        string html2 = "";
        for (int i = 0; i < 14; i++)
        {
            await Task.Delay(1500);
            var raw = await web.CoreWebView2.ExecuteScriptAsync("document.documentElement.outerHTML");
            html2 = JsonSerializer.Deserialize<string>(raw) ?? "";
            if (LooksLikeDoc(html2)) break;
            status?.Invoke($"等待文档渲染…({(i + 1) * 1.5:F0}s)");
        }
        if (LooksLikeDoc(html2))
        {
            await SaveCookiesFromWebAsync(web);
            return html2;
        }
        TrySaveRaw(html2);
        throw new GiteeLoginRequiredException("未登录或文档不可见：请在『全局设置』中登录 Gitee 后重试");
    }

    private async Task<string> HttpGetAsync(string url, string cookie)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
        req.Headers.TryAddWithoutValidation("Cookie", cookie);
        req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");
        req.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9");
        using var resp = await Http.SendAsync(req);
        var html = await resp.Content.ReadAsStringAsync();
        if ((int)resp.StatusCode >= 400)
            throw new Exception($"HTTP {(int)resp.StatusCode}");
        return html;
    }

    private static string? LoadCookies()
    {
        try
        {
            if (!File.Exists(CookiePath)) return null;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(CookiePath), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return null;
        }
    }

    private static bool LooksLikeDoc(string html) =>
        html.Contains("<table", StringComparison.OrdinalIgnoreCase) &&
        (html.Contains("jetlinks", StringComparison.OrdinalIgnoreCase) ||
         html.Contains("本地版本") || html.Contains("地址"));

    private static void TrySaveRaw(string html)
    {
        try { Directory.CreateDirectory(Dir); File.WriteAllText(RawPath, html); } catch { }
    }

    private static void SaveCache(List<ProjectDocInfo> infos)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var obj = new
            {
                fetchedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                infos = infos.Select(i => new
                {
                    i.Name,
                    local = true,
                    i.Address,
                    i.Jetlinks,
                    i.LocalVersion,
                    i.UpdatedAt,
                }),
            };
            File.WriteAllText(CachePath,
                JsonSerializer.Serialize(obj, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    // ---------- 离屏/登录窗口宿主 ----------

    /// <summary>确保离屏 WebView2 宿主就绪。必须在 UI 线程调用；宿主窗口常驻（移到屏幕外），复用 Cookie。</summary>
    private async Task<Microsoft.Web.WebView2.Wpf.WebView2> EnsureHostAsync()
    {
        if (_web?.CoreWebView2 != null) return _web;
        var userDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BoxLink", "WebView2");
        var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder);
        _hostWindow = new Window
        {
            Title = "BoxLink Gitee 会话",
            Width = 1280,
            Height = 900,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -32000,
            Top = 0,
        };
        _web = new Microsoft.Web.WebView2.Wpf.WebView2();
        _hostWindow.Content = _web;
        _hostWindow.Show();
        await _web.EnsureCoreWebView2Async(env);
        _log.Info("Gitee WebView2 宿主就绪");
        return _web;
    }

    private void ShowHostWindow()
    {
        if (_hostWindow is null) return;
        _hostWindow.Left = -32000;
        _hostWindow.Top = 0;
        _hostWindow.WindowState = WindowState.Normal;
    }

    private void HideHostWindow()
    {
        if (_hostWindow is null) return;
        _hostWindow.Left = -32000;
        _hostWindow.Top = 0;
    }

    /// <summary>把登录窗口移到屏幕中央并激活（登录时调用）。</summary>
    private void CenterHostWindow()
    {
        if (_hostWindow is null) return;
        _hostWindow.WindowState = WindowState.Normal;
        _hostWindow.WindowStartupLocation = WindowStartupLocation.Manual;
        var screen = SystemParameters.WorkArea;
        _hostWindow.Left = Math.Max(0, (screen.Width - _hostWindow.Width) / 2);
        _hostWindow.Top = Math.Max(0, (screen.Height - _hostWindow.Height) / 2);
        _hostWindow.Activate();
        _hostWindow.Focus();
    }

    private static async Task WaitNavigationAsync(Microsoft.Web.WebView2.Wpf.WebView2 web, TimeSpan timeout)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs> h = null!;
        h = (_, _) =>
        {
            web.NavigationCompleted -= h;
            tcs.TrySetResult();
        };
        web.NavigationCompleted += h;
        var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout));
        if (done != tcs.Task) { web.NavigationCompleted -= h; }
    }

    private static string BuildPrefillJs(string user, string pass)
    {
        var u = JsonSerializer.Serialize(user);
        var p = JsonSerializer.Serialize(pass);
        // 用占位符替换而非内插，避免 JS 花括号与 C# 内插转义冲突
        return """
(function(){
  function set(el,val){ if(!el) return false; el.focus(); el.value=val;
    el.dispatchEvent(new Event('input',{bubbles:true})); el.dispatchEvent(new Event('change',{bubbles:true})); return true; }
  var uEl=document.querySelector('#user_login,input[name="user[login]"],input[name="login"],input[autocomplete="username"],input[type="text"]');
  var pEl=document.querySelector('#user_password,input[name="user[password]"],input[name="password"],input[autocomplete="current-password"],input[type="password"]');
  return JSON.stringify({user:set(uEl,__U__),pass:set(pEl,__P__)});
})();
""".Replace("__U__", u).Replace("__P__", p);
    }

    // ---------- HTML 表格解析 ----------

    /// <summary>解析文档 HTML 中的项目表格（列头按 名称/地址/jetlinks/本地版本/更新时间 语义匹配）。</summary>
    public static List<ProjectDocInfo> ParseDocHtml(string html)
    {
        var result = new List<ProjectDocInfo>();
        foreach (Match table in Regex.Matches(html, @"<table[\s\S]*?</table>", RegexOptions.IgnoreCase))
        {
            var rows = new List<List<string>>();
            foreach (Match tr in Regex.Matches(table.Value, @"<tr[\s\S]*?</tr>", RegexOptions.IgnoreCase))
            {
                var cells = new List<string>();
                foreach (Match td in Regex.Matches(tr.Value, @"<(?:td|th)[^>]*>([\s\S]*?)</(?:td|th)>", RegexOptions.IgnoreCase))
                    cells.Add(CleanCell(td.Groups[1].Value));
                if (cells.Count > 0) rows.Add(cells);
            }
            if (rows.Count < 2) continue;

            var header = rows[0].Select(Norm).ToList();
            int nameIdx = IndexOf(header, h => h.Contains("名称") || h.Contains("项目"));
            int addrIdx = IndexOf(header, h => h.Contains("地址"));
            int jetIdx = IndexOf(header, h => h.Contains("jetlinks"));
            int verIdx = IndexOf(header, h => h.Contains("版本") && !h.Contains("jetlinks"));
            int updIdx = IndexOf(header, h => h.Contains("更新") || h.Contains("时间"));
            if (nameIdx < 0 || addrIdx < 0) continue;

            foreach (var cells in rows.Skip(1))
            {
                var name = Get(cells, nameIdx).Split('\n').FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim() ?? "";
                if (string.IsNullOrEmpty(name)) continue;
                if (header.Contains(Norm(name))) continue; // 重复表头
                var info = new ProjectDocInfo
                {
                    Name = name,
                    Address = Get(cells, addrIdx).Trim(),
                    Jetlinks = Get(cells, jetIdx).Trim(),
                    LocalVersion = Get(cells, verIdx).Trim(),
                    UpdatedAt = Get(cells, updIdx).Trim(),
                    Local = true,
                };
                if (result.Any(r => string.Equals(r.Name, name, StringComparison.Ordinal))) continue;
                result.Add(info);
            }
            if (result.Count > 0) break; // 取第一个命中的表
        }
        return result;
    }

    private static string Get(List<string> cells, int idx) => idx >= 0 && idx < cells.Count ? cells[idx] : "";

    private static int IndexOf(List<string> header, Func<string, bool> pred)
    {
        for (int i = 0; i < header.Count; i++)
            if (!string.IsNullOrEmpty(header[i]) && pred(header[i])) return i;
        return -1;
    }

    private static string Norm(string s) => Regex.Replace(s ?? "", @"\s", "").ToLowerInvariant();

    private static string CleanCell(string raw)
    {
        var s = Regex.Replace(raw, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"</(p|div|li)>", "\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<[^>]+>", "");
        s = System.Net.WebUtility.HtmlDecode(s);
        s = s.Replace("\r", "");
        var lines = s.Split('\n').Select(l => l.Trim()).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
        return string.Join("\n", lines);
    }

    private static string FirstLine(string s)
    {
        var i = s.IndexOfAny(['\r', '\n']);
        var line = i < 0 ? s : s[..i];
        return line.Length > 160 ? line[..160] + "…" : line;
    }
}
