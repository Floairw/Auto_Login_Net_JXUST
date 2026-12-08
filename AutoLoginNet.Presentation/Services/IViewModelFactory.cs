using AutoLoginNet.Presentation.ViewModels;

namespace AutoLoginNet.Presentation.Services;

/// <summary>
/// 视图模型工厂：页面不再自己 <c>new</c> 视图模型，也不再逐个搬运 <see cref="IAppServices"/>。
/// <para>
/// 每个视图模型需要哪些能力由工厂统一决定；跨页面共享的实例（例如
/// <see cref="ConnectivityViewModel"/>）也在这里注入同一份，避免页面各自持有副本。
/// </para>
/// </summary>
public interface IViewModelFactory
{
    DashboardViewModel CreateDashboard();

    LogsViewModel CreateLogs();

    NetworkToolsViewModel CreateNetworkTools();

    SettingsViewModel CreateSettings();
}
