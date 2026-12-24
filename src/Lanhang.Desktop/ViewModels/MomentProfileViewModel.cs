using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lanhang.Core.Models;
using Lanhang.Core.Services;

namespace Lanhang.Desktop.ViewModels;

/// <summary>资料卡里的一行：标签 + 值。</summary>
public sealed class ProfileInfoRow
{
    public string Label { get; init; } = "";
    public string Value { get; init; } = "";
}

/// <summary>工作圈个人资料与屏蔽状态；个人动态由独立页面加载。</summary>
public sealed partial class MomentProfileViewModel : ObservableObject
{
    private readonly RceApi _rce;
    private readonly Session _session;
    private readonly MomentFilterService _filter;
    private string _userId = "";
    private CancellationTokenSource? _loadCts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(ShowPrivacyHint))]
    private string? errorMessage;

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private string displayName = "同学";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvatar))]
    [NotifyPropertyChangedFor(nameof(HasNoAvatar))]
    private string avatarUrl = "";

    [ObservableProperty]
    private string initial = "?";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSubtitle))]
    private string subtitle = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BlockLabel))]
    private bool isBlocked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanBlock))]
    [NotifyPropertyChangedFor(nameof(CanShowPosts))]
    private bool isSelf;

    [ObservableProperty]
    private bool showPrivacyHint;

    public MomentProfileViewModel(RceApi rce, Session session, MomentFilterService filter)
    {
        _rce = rce;
        _session = session;
        _filter = filter;
    }

    public ObservableCollection<ProfileInfoRow> InfoRows { get; } = new();

    public string UserId => _userId;
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool HasAvatar => !string.IsNullOrEmpty(AvatarUrl);
    public bool HasNoAvatar => !HasAvatar;
    public bool HasSubtitle => !string.IsNullOrWhiteSpace(Subtitle);
    public bool CanBlock => !IsSelf;
    public bool CanShowPosts => !IsSelf && !string.IsNullOrWhiteSpace(_userId);
    public string BlockLabel => IsBlocked ? "解除屏蔽" : "不看 TA 的动态";

    /// <summary>关闭资料页时取消尚未完成的资料请求。</summary>
    public void CancelPendingOperations() => _loadCts?.Cancel();

    public async Task LoadAsync(string userId)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        _userId = userId;
        OnPropertyChanged(nameof(UserId));
        OnPropertyChanged(nameof(CanShowPosts));
        IsSelf = userId == _session.UserId;
        IsBlocked = _filter.IsBlocked(userId);
        IsBusy = true;
        ErrorMessage = null;
        ShowPrivacyHint = false;
        InfoRows.Clear();
        DisplayName = IsSelf && !string.IsNullOrWhiteSpace(_session.Name) ? _session.Name : "同学";
        AvatarUrl = IsSelf ? _session.AvatarUrl : "";
        Initial = DisplayName.Length > 0 ? DisplayName[..1] : "?";
        Subtitle = IsSelf ? "我的资料" : "";

        try
        {
            await LoadProfileAsync(userId, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = $"加载个人资料失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadProfileAsync(string userId, CancellationToken ct)
    {
        StaffDetail? detail = null;
        Exception? detailError = null;
        try
        {
            detail = await _rce.StaffDetailAsync(userId, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            detailError = ex;
        }

        StaffInfo? brief = null;
        try
        {
            brief = (await _rce.StaffsBatchAsync([userId], ct)).FirstOrDefault();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch when (detail is not null)
        {
            // 完整资料接口成功时，批量接口只是头像 / 姓名的兜底。
        }
        catch
        {
            throw detailError ?? new InvalidOperationException("没有取到人员资料");
        }

        UserStatus? status = null;
        var viewerIsStaff = false;
        if (!IsSelf)
        {
            try
            {
                status = await _rce.UserStatusAsync(userId, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // 失败时按最严格的隐私策略处理：手机号和邮箱都打码。
            }

            try
            {
                var viewerWork = await _rce.UserWorkAsync(ct);
                viewerIsStaff = !string.IsNullOrWhiteSpace(viewerWork)
                                && !viewerWork.Trim().Equals("0", StringComparison.Ordinal);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // 不确定查看者身份时按学生处理，电话与邮箱不泄露。
            }
        }

        var userWorkFlag = status?.UserWorkFlag ?? 0;
        DisplayName = FirstText(detail?.Name, brief?.Name, IsSelf ? _session.Name : null) ?? "同学";
        AvatarUrl = FirstText(detail?.Portrait, brief?.BestPortrait, IsSelf ? _session.AvatarUrl : null) ?? "";
        Initial = DisplayName.Length > 0 ? DisplayName[..1] : "?";

        var staffNo = FirstText(detail?.PureStaffNo, brief?.StudentNo, IsSelf ? _session.Username : null);
        var phone = FirstText(detail?.Mobile, detail?.Tel, brief?.Mobile);
        var email = FirstText(detail?.Email, brief?.Email);
        var phoneMasked = !IsSelf && !viewerIsStaff && (status?.TelFlag ?? 1) != 0;
        var emailMasked = !IsSelf && !viewerIsStaff && (status?.MailFlag ?? 1) != 0;
        ShowPrivacyHint = phoneMasked || emailMasked;

        if (phoneMasked || !string.IsNullOrWhiteSpace(phone))
        {
            AddInfo("手机号", phoneMasked ? "********" : phone!);
        }

        var showStaffNo = IsSelf || viewerIsStaff || userWorkFlag == 0;
        if (showStaffNo && !string.IsNullOrWhiteSpace(staffNo))
        {
            AddInfo(userWorkFlag == 1 ? "工号" : "学号", staffNo);
        }

        if (emailMasked || !string.IsNullOrWhiteSpace(email))
        {
            AddInfo("邮箱", emailMasked ? "********" : email!);
        }

        var companyId = FirstText(detail?.CompanyId, brief?.CompanyId, IsSelf ? _session.CompanyId : null);
        if (!string.IsNullOrWhiteSpace(companyId))
        {
            try
            {
                var company = await _rce.CompanyAsync(companyId, ct);
                var school = FirstText(company?.Name, company?.FullName);
                if (!string.IsNullOrWhiteSpace(school)) AddInfo("学校", school);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // 学校名接口失败时不显示原始 company_id。
            }
        }

        var department = ResolveDepartment(detail);
        var className = ResolveClass(detail);
        var major = detail?.UserOrgencode?.Trim();
        var duty = detail?.DutyName?.Trim();
        if (!string.IsNullOrWhiteSpace(department)) AddInfo("院系/部门", department);
        if (!string.IsNullOrWhiteSpace(major) && !IsNumeric(major)) AddInfo("专业", major);
        if (!string.IsNullOrWhiteSpace(className)) AddInfo("班级", className);
        if (!string.IsNullOrWhiteSpace(duty) && !IsNumeric(duty) && duty != staffNo) AddInfo("职务", duty);

        Subtitle = string.Join(" · ", new[] { department, className }.Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private void AddInfo(string label, string value) => InfoRows.Add(new ProfileInfoRow
    {
        Label = label,
        Value = value,
    });

    private static string? FirstText(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();

    private static string? ResolveDepartment(StaffDetail? detail)
    {
        var org = detail?.Org?.Trim();
        if (!string.IsNullOrWhiteSpace(org))
        {
            var first = org.Split('-', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(first) && !IsNumeric(first)) return first;
        }

        var path = detail?.Organizations?.FirstOrDefault()?.Path;
        var fromPath = path?.AsEnumerable().Reverse()
            .Select(node => node.Name?.Trim())
            .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name) && !IsNumeric(name));
        if (!string.IsNullOrWhiteSpace(fromPath)) return fromPath;

        var department = detail?.DepartName?.Trim();
        return !string.IsNullOrWhiteSpace(department) && !IsNumeric(department) ? department : null;
    }

    private static string? ResolveClass(StaffDetail? detail)
    {
        var department = detail?.DepartName?.Trim();
        if (!string.IsNullOrWhiteSpace(department) && IsNumeric(department)) return department;

        var orgParts = detail?.Org?.Split('-', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return orgParts?.LastOrDefault() is { } last && IsNumeric(last) ? last : null;
    }

    private static bool IsNumeric(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.All(char.IsDigit);

    [RelayCommand]
    private void ToggleBlock()
    {
        if (IsSelf || string.IsNullOrEmpty(_userId)) return;

        if (IsBlocked)
        {
            _filter.Unblock(_userId);
        }
        else
        {
            _filter.Block(new BlockedPerson
            {
                UserId = _userId,
                Name = DisplayName,
                AvatarUrl = AvatarUrl,
            });
        }

        IsBlocked = _filter.IsBlocked(_userId);
        FilterChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>屏蔽状态变了（时间线需要重算）。</summary>
    public event EventHandler? FilterChanged;
}
