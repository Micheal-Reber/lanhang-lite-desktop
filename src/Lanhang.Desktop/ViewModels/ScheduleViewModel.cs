using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lanhang.Core.Domain;
using Lanhang.Core.Models;
using Lanhang.Core.Repositories;
using Lanhang.Core.Services;

namespace Lanhang.Desktop.ViewModels;

/// <summary>
/// 课表页状态。
///
/// 边界：ViewModel 只产出「第几周 + 每天有哪些课」这种数据，
/// **不碰任何 Control**；把数据画成网格是 View 的事（见 Helpers/ScheduleGridRenderer）。
/// </summary>
public sealed partial class ScheduleViewModel : ObservableObject
{
    private readonly ScheduleRepository _repository;
    private readonly ScheduleWeek _week;
    private readonly LocalCourseStore _localCourses;
    private readonly CancellationTokenSource _pageLifetime = new();

    [ObservableProperty]
    private string weekTitle = "课表";

    [ObservableProperty]
    private string subtitle = "正在读取…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInteractive))]
    private bool isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? errorMessage;

    [ObservableProperty]
    private bool isErrorWarning;

    [ObservableProperty]
    private int week;

    public ScheduleViewModel(ScheduleRepository repository, ScheduleWeek week, LocalCourseStore localCourses)
    {
        _repository = repository;
        _week = week;
        _localCourses = localCourses;
    }

    /// <summary>网格需要重画（周次变了 / 数据换了）</summary>
    public event EventHandler? GridInvalidated;

    public ScheduleData? Data { get; private set; }

    public int StartWeek { get; private set; } = 1;

    public int EndWeek { get; private set; } = 20;

    /// <summary>7 天、每天合并后的课程块</summary>
    public IReadOnlyList<IReadOnlyList<Block>> Days { get; private set; } = EmptyDays();

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool IsInteractive => !IsBusy;

    public void CancelPendingOperations() => _pageLifetime.Cancel();

    private static IReadOnlyList<IReadOnlyList<Block>> EmptyDays() =>
        Enumerable.Range(0, 7).Select(_ => (IReadOnlyList<Block>)Array.Empty<Block>()).ToArray();

    [RelayCommand]
    private Task LoadAsync() => InitializeAsync();

    public async Task InitializeAsync()
    {
        if (IsBusy) return;
        IsBusy = true;

        // 1) 先出缓存：进页面不转圈是这个应用的基本要求
        var cached = _repository.TryLoadCached(null);
        if (cached is not null)
        {
            Apply(cached);
        }

        // 2) 再拉当前周（网络慢也不挡着缓存显示）
        try
        {
            var fresh = await _repository.FetchAsync(null, _pageLifetime.Token);
            Apply(fresh);
            ErrorMessage = null;
        }
        catch (OperationCanceledException) when (_pageLifetime.IsCancellationRequested)
        {
            // 离开页面后取消刷新，不把导航当作错误显示。
        }
        catch (Exception ex)
        {
            if (cached is null)
            {
                ShowError(ex.Message, warning: false);
            }
            else
            {
                ShowError($"刷新失败，显示的是缓存：{ex.Message}", warning: true);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Apply(ScheduleData data)
    {
        Data = data;

        if (data.WeekInfo is { } info)
        {
            StartWeek = info.StartWeekNumber;
            EndWeek = info.EndWeekNumber;

            // 显示周 = 按锚点推算的「今天的周」，不是缓存里那个当时的值
            Week = _week.Current(info.CurrentWeekNumber, StartWeek, EndWeek);
        }
        else if (Week == 0)
        {
            Week = 1;
        }

        Rebuild();
    }

    private void Rebuild()
    {
        if (Data is null) return;

        // 自建课程与学校课程同一套合并口径：先按周过滤，再交给 DayCourses 合并连堂
        var locals = _localCourses.BlocksFor(Week);

        Days = Enumerable.Range(0, 7)
            .Select(d => (IReadOnlyList<Block>)DayCourses.Of(Data, d, Week, locals))
            .ToArray();

        var total = Days.Sum(d => d.Count);
        var term = Data.TermId ?? "";
        var termText = string.IsNullOrWhiteSpace(term) ? "" : $"{term}  · ";

        WeekTitle = $"第 {Week} 周";
        Subtitle = $"{termText}本周 {total} 节课";

        GridInvalidated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>可导出的自建课程列表（新建对话框的「已添加」清单用）</summary>
    public IReadOnlyList<LocalCourse> LocalCourses => _localCourses.All();

    /// <summary>新建自建课程后立即并进当前周显示</summary>
    public void AddLocalCourse(LocalCourse course)
    {
        _localCourses.Add(course);
        Rebuild();
    }

    public void RemoveLocalCourse(string id)
    {
        _localCourses.Remove(id);
        Rebuild();
    }

    /// <summary>
    /// 构建导出上下文。返回 null = 还没有课表数据或拿不到第 1 周日期（没锚点也没缓存）。
    /// </summary>
    public ScheduleExporter.Context? BuildExportContext()
    {
        if (Data?.WeekInfo is not { } info) return null;

        // 第 1 周周一：有锚点用锚点，否则用缓存时间反推（ScheduleWeek 内部两种来源都覆盖）
        var monday = _week.DateOf(1, 0, info.CurrentWeekNumber);
        if (monday is null) return null;

        return new ScheduleExporter.Context(
            Data,
            monday.Value,
            info.StartWeekNumber,
            info.EndWeekNumber,
            _localCourses.All());
    }

    private void ShowError(string message, bool warning)
    {
        IsErrorWarning = warning;
        ErrorMessage = message;
    }

    [RelayCommand]
    private Task PreviousWeekAsync() => GoToWeekAsync(Week - 1);

    [RelayCommand]
    private Task NextWeekAsync() => GoToWeekAsync(Week + 1);

    [RelayCommand]
    private Task ThisWeekAsync()
    {
        if (Data?.WeekInfo is not { } info) return Task.CompletedTask;
        return GoToWeekAsync(_week.Current(info.CurrentWeekNumber, StartWeek, EndWeek));
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            Data = await _repository.FetchAsync(Week, _pageLifetime.Token);
            ErrorMessage = null;
            Rebuild();
        }
        catch (OperationCanceledException) when (_pageLifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ShowError(ex.Message, warning: false);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task GoToWeekAsync(int target)
    {
        if (IsBusy) return;

        var from = Math.Min(StartWeek, EndWeek);
        var to = Math.Max(StartWeek, EndWeek);
        var week = Math.Clamp(target, from, to);
        if (week == Week) return;

        IsBusy = true;
        try
        {
            // 有缓存先出（翻周不转圈），没有才请求
            var cached = _repository.TryLoadCached(week);
            Data = cached ?? await _repository.FetchAsync(week, _pageLifetime.Token);
            Week = week;
            ErrorMessage = null;
            Rebuild();
        }
        catch (OperationCanceledException) when (_pageLifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ShowError(ex.Message, warning: false);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
