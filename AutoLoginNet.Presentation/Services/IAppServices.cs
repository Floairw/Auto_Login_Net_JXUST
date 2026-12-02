namespace AutoLoginNet.Presentation.Services;

/// <summary>
/// 组合根对外暴露的完整服务集合。
/// <para>
/// 它只是五个小接口的聚合，本身不带成员：视图模型应当按需依赖
/// <see cref="IAuthServices"/>、<see cref="INetworkToolsServices"/>、<see cref="IUpdateServices"/>、
/// <see cref="ICoreServices"/> 或 <see cref="IUiServices"/>，而不是拿整个集合。
/// 组合根负责把同一个实例传给需要的成员。
/// </para>
/// </summary>
public interface IAppServices : ICoreServices, IAuthServices, INetworkToolsServices, IUpdateServices, IUiServices
{
}
