namespace Lanhang.Core.Services;

/// <summary>
/// 课表/成绩所在的 miniapp 站点。对应 engine 的 net/MiniappApi.kt。
///
/// 两个坑必须保留：
/// 1. `GetSchedule` 返回的是**该周展开**的课程，不是全量课表 —— 必须按周请求、按周缓存；
/// 2. 会话失效时服务端仍返 200 但 **body 为空**，此时要「只清 miniapp 域 → 重新握手 → 重试一次」。
///    清理范围一定要限定在 miniapp：全清会把统一身份的 RCESESSIONID 一起删掉。
/// </summary>
public sealed class MiniappApi
{
    private readonly LanhangHttp _http;
    private readonly Session _session;
    private readonly RceApi _rce;
    private readonly SemaphoreSlim _handshakeLock = new(1, 1);

    public MiniappApi(LanhangHttp http, Session session, RceApi rce)
    {
        _http = http;
        _session = session;
        _rce = rce;
    }

    /// <summary>
    /// 预取 ldapToken（登录成功后立刻调用）。
    ///
    /// 主 API 的 RCESESSIONID 可能很快失效（实测登录后约 10 分钟就回 no login），
    /// 而 ldapToken 是 JWT、约 2 小时有效。登录瞬间把它拿到手，之后课表/成绩的
    /// 握手就不再依赖主 API 会话是否还活着。失败不抛：课表加载时还有一次重试机会，
    /// 错误留到那时报更准确。
    /// </summary>
    public async Task PrefetchLdapTokenAsync(CancellationToken ct = default)
    {
        if (Jwt.IsFresh(_session.LdapToken)) return;

        var refreshed = await _rce.GetLdapTokenAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(refreshed))
        {
            _session.LdapToken = refreshed;
        }
    }

    /// <summary>走 go.nchu.edu.cn 网关换 miniapp 会话</summary>
    public async Task<bool> HandshakeAsync(CancellationToken ct = default)
    {
        await _handshakeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await HandshakeCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _handshakeLock.Release();
        }
    }

    private async Task<bool> HandshakeCoreAsync(CancellationToken ct)
    {
        if (!Jwt.IsFresh(_session.LdapToken))
        {
            try
            {
                var refreshed = await _rce.GetLdapTokenAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(refreshed))
                {
                    _session.LdapToken = refreshed;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // 10108 = 主 API 会话已失效（no login）。此时不能带着空 Token 继续握手：
                // 网关会 302 到 Error/Error.aspx?code=20000，最终 200 但内容是
                // 「请使用南昌航空大学客户端」，看起来像握手成功，实际什么都没换到。
                _http.Log?.Invoke($"刷新 ldapToken 失败：{ex.Message}");
            }
        }

        var headers = new Dictionary<string, string>
        {
            ["User-Agent"] = LanhangHttp.UserAgent,
            ["Token"] = _session.LdapToken,
            ["Version"] = Session.AppVersion,
            ["DeviceID"] = _session.DeviceId,
        };

        var response = await _http
            .GetAsync(LanhangHttp.HandshakeUrl, withCookie: true, headers, ct)
            .ConfigureAwait(false);

        // 成功判据（三条缺一不可）：
        // 1. 最终 2xx —— 不能停在网关的错误跳转上；
        // 2. 最终落在 miniapp 域 —— 成功握手的 302 目标是 miniapp.app.nchu.edu.cn；
        // 3. 不是网关的「请用客户端打开」限制页 —— Token 为空/失效时
        //    go.nchu.edu.cn 会 302 到 Error/Error.aspx?code=20000，最终 200 且
        //    不含「身份鉴权失败」，只靠关键字会把这种情况误判成握手成功。
        return response.IsSuccess
               && response.FinalUri.Host.Contains("miniapp", StringComparison.OrdinalIgnoreCase)
               && !response.Body.Contains("身份鉴权失败", StringComparison.Ordinal)
               && !response.Body.Contains("请使用南昌航空大学客户端", StringComparison.Ordinal)
               && !response.Body.Contains("请在客户端中打开", StringComparison.Ordinal)
               && !response.Body.Contains("Error.aspx", StringComparison.Ordinal);
    }

    public Task<string> GetScheduleRawAsync(int? week, CancellationToken ct = default)
    {
        var url = week is null
            ? $"{LanhangHttp.MiniappBase}/api/common?method=GetSchedule"
            : $"{LanhangHttp.MiniappBase}/api/common?method=GetSchedule&week={week}";
        return FetchCommonAsync(url, $"schedule_w{week?.ToString() ?? "cur"}", ct);
    }

    public Task<string> GetXnxqListRawAsync(CancellationToken ct = default)
        => FetchCommonAsync($"{LanhangHttp.MiniappBase}/api/common?method=GetXnxqList", "xnxq_list", ct);

    public Task<string> GetStudentScoreRawAsync(string termId, CancellationToken ct = default)
        => FetchCommonAsync(
            $"{LanhangHttp.MiniappBase}/api/common?method=GetStudentScore&xnxqId={Uri.EscapeDataString(termId)}",
            $"score_{termId}", ct);

    private async Task<string> FetchCommonAsync(string url, string dumpName, CancellationToken ct)
    {
        var body = await FetchOnceAsync(url, ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(body))
        {
            _http.Log?.Invoke($"{dumpName} 返回空 body，重新握手后重试");
            await _handshakeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // 串行化清 Cookie 与握手，防止并发请求把另一个请求刚建立的会话清掉
                _http.Cookies.ClearMatching("miniapp");

                if (!await HandshakeCoreAsync(ct).ConfigureAwait(false))
                {
                    throw new ApiException(-1, "登录已过期：请在设置页退出登录后重新登录（若刚登录过，请确认校园网可达）");
                }
            }
            finally
            {
                _handshakeLock.Release();
            }

            body = await FetchOnceAsync(url, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body))
            {
                throw new ApiException(-1, "课表服务返回空数据（重试后仍为空）");
            }
        }

        return body;
    }

    private async Task<string> FetchOnceAsync(string url, CancellationToken ct)
    {
        var response = await _http.GetAsync(url, withCookie: true, new Dictionary<string, string>
        {
            ["User-Agent"] = LanhangHttp.UserAgent,
        }, ct).ConfigureAwait(false);

        if (!response.IsSuccess)
        {
            throw new ApiException(response.Status, $"课表服务返回 HTTP {response.Status}");
        }

        return response.Body;
    }
}
