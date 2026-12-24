using System.Collections.Generic;
using System;
using System.Threading.Tasks;
using Lanhang.Core.Services;

namespace Lanhang.Desktop.Services;

/// <summary>
/// 办事大厅打开前的网关预检（对照 Android 端 WorkRepository 的实测结论）：
/// 1. 现取 ldapToken —— 缓存的那个约 2 小时过期，过期后网关回「客户端身份鉴权失败」；
/// 2. 带伪装头跟随 go.nchu.edu.cn 的 302，沿途 Cookie 落进 CookieJar；
/// 3. 返回落地地址交给 WebView。
/// </summary>
public sealed class WorkbenchPreflight
{
    /// <summary>配置接口不可达时的兜底（与线上下发的地址一致）</summary>
    private const string FallbackUrl = "https://nginx-1.app.nchu.edu.cn/workbench/application.html";

    private readonly RceApi _rce;
    private readonly LanhangHttp _http;
    private readonly Session _session;

    public WorkbenchPreflight(RceApi rce, LanhangHttp http, Session session)
    {
        _rce = rce;
        _http = http;
        _session = session;
    }

    public async Task<WorkbenchLaunch> PrepareAsync()
    {
        string url;
        try
        {
            var config = await _rce.ConfigurationAllAsync();
            url = config?.Features?.Work?.Url ?? "";
        }
        catch
        {
            url = "";
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            url = FallbackUrl;
        }

        if (!TryParseAllowedUri(url, out var startUri))
        {
            throw new ApiException(-1, "办事大厅配置地址不是 HTTPS 学校域名，已阻止发送登录信息");
        }
        url = startUri.ToString();

        string? token = null;
        try
        {
            token = await _rce.GetLdapTokenAsync();
        }
        catch
        {
            // 拿不到令牌也继续：WebView 里至少能看到页面自己的登录引导
        }

        var headers = new Dictionary<string, string>
        {
            ["User-Agent"] = LanhangHttp.UserAgent,
            ["Version"] = Session.AppVersion,
            ["DeviceID"] = _session.DeviceId,
        };
        if (!string.IsNullOrEmpty(token))
        {
            headers["Token"] = token;
        }

        try
        {
            var result = await _http.GetAsync(url, withCookie: true, headers,
                canFollowRedirect: IsAllowedSchoolUri);
            return new WorkbenchLaunch(result.FinalUri.ToString(), token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return new WorkbenchLaunch(url, token);
        }
    }

    public static bool IsAllowedSchoolUri(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && IsAllowedSchoolUri(uri);

    public static bool IsAllowedSchoolUri(Uri uri) =>
        uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && (uri.Host.Equals("nchu.edu.cn", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".nchu.edu.cn", StringComparison.OrdinalIgnoreCase));

    private static bool TryParseAllowedUri(string value, out Uri uri)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out uri!) && IsAllowedSchoolUri(uri);
    }
}

/// <summary>交给 WebView 的两件套：落地地址 + 现取的令牌</summary>
public sealed record WorkbenchLaunch(string Url, string? Token);
