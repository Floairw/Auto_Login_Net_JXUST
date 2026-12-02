using AutoLoginNet.Network;

using AutoLoginNet.Services;

namespace AutoLoginNet.Presentation.Services;

/// <summary>网络工具相关服务：探测、DNS、网卡与跃点。</summary>
public interface INetworkToolsServices
{
    INetworkDetector NetworkDetector { get; }

    IPingService PingService { get; }

    IDnsLatencyProbe DnsLatencyProbe { get; }

    INetworkAdapterResolver AdapterResolver { get; }

    IDnsService DnsService { get; }

    IAdapterPriorityService AdapterPriority { get; }
}
