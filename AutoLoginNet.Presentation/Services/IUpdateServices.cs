using AutoLoginNet.Updates;

namespace AutoLoginNet.Presentation.Services;

/// <summary>更新相关服务：检查、下载与通道切换。</summary>
public interface IUpdateServices
{
    IUpdateChecker UpdateChecker { get; }

    IUpdateDownloader UpdateDownloader { get; }

    void SetUpdateChannel(UpdateChannel channel);
}
