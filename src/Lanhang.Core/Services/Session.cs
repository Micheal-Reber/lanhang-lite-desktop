namespace Lanhang.Core.Services;

/// <summary>
/// 登录态与本地偏好。对应 engine 的 session/Session.kt。
///
/// 桌面端没有「安装期不变」的 ANDROID_ID 可用：设备号只用于登录请求里的
/// agent.device_id / imei 字段（服务端不校验），所以取「一次生成、落盘复用」的随机串，
/// 既稳定又不会泄露真实硬件信息。
/// </summary>
public sealed class Session
{
    private readonly AppStore _store;

    public Session(AppStore store)
    {
        _store = store;
        DeviceId = store.GetString(Keys.DeviceId) is { Length: > 0 } saved
            ? saved
            : CreateAndSaveDeviceId(store);
    }

    /// <summary>与官方 App 版本号保持一致（UA 指纹、握手 Version 头都用它）</summary>
    public const string AppVersion = "1.0.14";

    private static string CreateAndSaveDeviceId(AppStore store)
    {
        var id = Guid.NewGuid().ToString("N")[..16];
        store.Set(Keys.DeviceId, id);
        return id;
    }

    private static class Keys
    {
        public const string DeviceId = "deviceId";
        public const string Username = "username";
        public const string Name = "name";
        public const string UserId = "userId";
        public const string Token = "token";
        public const string LdapToken = "ldapToken";
        public const string AvatarUrl = "avatarUrl";
        public const string AvatarFetchedAt = "avatarFetchedAt";
        public const string ScheduleUrl = "scheduleUrl";
        public const string GradesUrl = "gradesUrl";
        public const string GradesTerm = "gradesTerm";
        public const string ThemeMode = "themeMode";
        public const string Language = "language";
        public const string AnchorAt = "scheduleWeekAnchorAt";
        public const string AnchorWeek = "scheduleWeekAnchorWeek";
        public const string StartupEnabled = "startupEnabled";
        public const string CloseToTray = "closeToTray";
    }

    public string DeviceId { get; }

    public string Username
    {
        get => _store.GetString(Keys.Username);
        set => _store.Set(Keys.Username, value);
    }

    public string Name
    {
        get => _store.GetString(Keys.Name);
        set => _store.Set(Keys.Name, value);
    }

    public string UserId
    {
        get => _store.GetString(Keys.UserId);
        set => _store.Set(Keys.UserId, value);
    }

    public string AvatarUrl
    {
        get => _store.GetString(Keys.AvatarUrl);
        set => _store.Set(Keys.AvatarUrl, value);
    }

    public long AvatarFetchedAt
    {
        get => _store.GetLong(Keys.AvatarFetchedAt);
        set => _store.Set(Keys.AvatarFetchedAt, value);
    }

    public string Token
    {
        get => _store.GetString(Keys.Token);
        set => _store.Set(Keys.Token, value);
    }

    /// <summary>课表网关用的 LDAP 令牌（JWT，约 2 小时过期）</summary>
    public string LdapToken
    {
        get => _store.GetString(Keys.LdapToken);
        set => _store.Set(Keys.LdapToken, value);
    }

    public string ScheduleUrl
    {
        get => _store.GetString(Keys.ScheduleUrl);
        set => _store.Set(Keys.ScheduleUrl, value);
    }

    public string GradesUrl
    {
        get => _store.GetString(Keys.GradesUrl);
        set => _store.Set(Keys.GradesUrl, value);
    }

    public string GradesTerm
    {
        get => _store.GetString(Keys.GradesTerm);
        set => _store.Set(Keys.GradesTerm, value);
    }

    /// <summary>light | dark | system</summary>
    public string ThemeMode
    {
        get => _store.GetString(Keys.ThemeMode, "system");
        set => _store.Set(Keys.ThemeMode, value);
    }

    /// <summary>system | zh | en</summary>
    public string Language
    {
        get => _store.GetString(Keys.Language, "system");
        set => _store.Set(Keys.Language, value);
    }

    /// <summary>周次锚点：每次不带周次拉课表成功时写入（见 ScheduleWeek）</summary>
    public long ScheduleWeekAnchorAt
    {
        get => _store.GetLong(Keys.AnchorAt);
        set => _store.Set(Keys.AnchorAt, value);
    }

    public int ScheduleWeekAnchorWeek
    {
        get => _store.GetInt(Keys.AnchorWeek);
        set => _store.Set(Keys.AnchorWeek, value);
    }

    /// <summary>所属公司 ID：发布工作圈动态时要作为 org_ids 传</summary>
    public string CompanyId
    {
        get => _store.GetString("companyId") ?? "";
        set => _store.Set("companyId", value);
    }

    public bool StartupEnabled
    {
        get => _store.GetBool(Keys.StartupEnabled, false);
        set => _store.Set(Keys.StartupEnabled, value);
    }

    /// <summary>点关闭按钮时收进托盘而不是退出</summary>
    public bool CloseToTray
    {
        get => _store.GetBool(Keys.CloseToTray, true);
        set => _store.Set(Keys.CloseToTray, value);
    }

    /// <summary>
    /// 「已收进托盘」的提示是否已经弹过。
    /// 只提示一次：每次关窗都弹会把提示本身变成噪音。
    /// </summary>
    public bool TrayHintShown
    {
        get => _store.GetBool("trayHintShown");
        set => _store.Set("trayHintShown", value);
    }

    public bool IsLoggedIn => !string.IsNullOrEmpty(Token);

    /// <summary>登录成功后一次写入完整会话快照，避免多次同步重写 store.json。</summary>
    public void SetLoginState(string token, string userId, string name, string username,
        string avatarUrl, string companyId, long avatarFetchedAt)
    {
        _store.SetMany(new Dictionary<string, string>
        {
            [Keys.Token] = token,
            [Keys.UserId] = userId,
            [Keys.Name] = name,
            [Keys.Username] = username,
            [Keys.AvatarUrl] = avatarUrl,
            ["companyId"] = companyId,
            [Keys.AvatarFetchedAt] = avatarFetchedAt.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
    }

    public void Clear()
    {
        // 设备号、主题、语言不清：它们不属于「会话」
        _store.RemoveMany(new[]
        {
            Keys.Username,
            Keys.Name,
            Keys.UserId,
            Keys.Token,
            Keys.LdapToken,
            Keys.AvatarUrl,
            Keys.AvatarFetchedAt,
            Keys.ScheduleUrl,
            Keys.GradesUrl,
            Keys.GradesTerm,
            Keys.AnchorAt,
            Keys.AnchorWeek,
            "companyId",
        });
    }
}
