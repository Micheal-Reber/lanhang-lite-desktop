using System;
using Lanhang.Core.Models;
using Lanhang.Core.Services;
using Lanhang.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;

namespace Lanhang.Desktop.Services;

/// <summary>
/// 桌面悬浮课表的生命周期管理：按「设置开关 + 登录态」显示 / 隐藏，课表数据变化时转发。
///
/// 窗口惰性创建（第一次要显示时才建）：大多数用户不开悬浮窗，
/// 没必要每次启动都建一个隐藏的顶层窗口。
/// </summary>
public sealed class FloatingScheduleService
{
    private readonly Session _session;
    private readonly IServiceProvider _services;
    private FloatingScheduleWindow? _window;

    public FloatingScheduleService(Session session, IServiceProvider services)
    {
        _session = session;
        _services = services;
    }

    public void ApplyEnabledState()
    {
        if (_session.IsLoggedIn && _session.FloatingSchedule)
        {
            Show();
        }
        else
        {
            Hide();
        }
    }

    public void Show() => EnsureWindow().ShowFloating();

    public void Hide() => _window?.HideFloating();

    public void UpdateSchedule(ScheduleData data) => _window?.UpdateSchedule(data);

    private FloatingScheduleWindow EnsureWindow()
    {
        return _window ??= _services.GetRequiredService<FloatingScheduleWindow>();
    }
}
