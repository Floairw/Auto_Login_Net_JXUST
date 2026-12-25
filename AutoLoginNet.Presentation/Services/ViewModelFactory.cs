using AutoLoginNet.Presentation.ViewModels;

namespace AutoLoginNet.Presentation.Services;

/// <summary>
/// <see cref="IViewModelFactory"/> 的默认实现。
/// <para>
/// 构造时按职责把组合根拆成几份视图模型真正需要的能力，页面因此不用拿整个服务集合；
/// 这里的服务全部来自组合根，本类不新建任何服务。
/// </para>
/// </summary>
public sealed class ViewModelFactory : IViewModelFactory
{
    private readonly IAuthServices _auth;
    private readonly ICoreServices _core;
    private readonly INetworkToolsServices _network;
    private readonly IUpdateServices _update;
    private readonly IUiServices _ui;

    /// <summary>全局网络连接状态：与外壳侧栏共用同一实例。</summary>
    private readonly ConnectivityViewModel _connectivity;

    /// <summary>构造视图模型工厂并保存聚合服务与全局连接状态。</summary>
    /// <param name="services">组合根暴露的聚合服务集合（只是一个门面，这里按职责拆开保存）。</param>
    /// <param name="connectivity">全局网络连接状态，必须与外壳侧栏是同一份实例。</param>
    public ViewModelFactory(IAppServices services, ConnectivityViewModel connectivity)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(connectivity);

        _auth = services;
        _core = services;
        _network = services;
        _update = services;
        _ui = services;
        _connectivity = connectivity;
    }

    /// <inheritdoc />
    public DashboardViewModel CreateDashboard()
        => new(_auth, _core, _ui, _connectivity);

    /// <inheritdoc />
    public LogsViewModel CreateLogs()
        => new(_core, _ui);

    /// <inheritdoc />
    public NetworkToolsViewModel CreateNetworkTools()
        => new(_network, _core, _ui);

    /// <inheritdoc />
    public SettingsViewModel CreateSettings()
        => new(_update, _core, _ui);
}
