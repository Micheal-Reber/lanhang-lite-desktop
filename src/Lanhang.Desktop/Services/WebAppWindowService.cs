using System;
using System.Threading.Tasks;
using Lanhang.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;

namespace Lanhang.Desktop.Services;

/// <summary>
/// 独立网页窗口的复用管理：办事大厅与赣青二课各一个窗口实例，关掉后再点入口重新创建。
///
/// 必须监听 Closed 清引用 —— WinUI 的 Window 一旦关闭就不可再 Activate，
/// 不清掉的话下次点入口会去激活一个已销毁的窗口。
/// </summary>
public sealed class WebAppWindowService
{
    private readonly IServiceProvider _services;
    private WebAppWindow? _workbench;
    private WebAppWindow? _gqhw;

    public WebAppWindowService(IServiceProvider services) => _services = services;

    public Task ShowWorkbenchAsync()
    {
        if (_workbench is null)
        {
            _workbench = _services.GetRequiredService<WebAppWindow>();
            _workbench.Closed += (_, _) => _workbench = null;
        }

        return _workbench.OpenWorkbenchAsync();
    }

    public Task ShowGqhwAsync()
    {
        if (_gqhw is null)
        {
            _gqhw = _services.GetRequiredService<WebAppWindow>();
            _gqhw.Closed += (_, _) => _gqhw = null;
        }

        return _gqhw.OpenGqhwAsync();
    }
}
