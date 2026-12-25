using AutoLoginNet.Configuration;
using AutoLoginNet.Presentation.Services;
using AutoLoginNet.SniFix;

namespace AutoLoginNet.Tests;

/// <summary>SNI 服务退出与启动对齐的时序：退出清理之后排队中的对齐不能再写回 hosts。</summary>
[TestClass]
public sealed class SniFixServiceTests
{
    [TestMethod]
    public async Task ReconcileHosts_AfterRemoveHostsBlock_DoesNotWriteBack()
    {
        var options = new AppOptions();
        options.Normalize();
        foreach (SniFixGroup group in SniFixTargets.AllGroups)
        {
            options.SniFix.SetGroupEnabled(group, false);
        }

        var hosts = new FakeHostsFileService();
        var service = new SniFixService(options, new RecordingLogService());
        await using (service)
        {
            await service.RemoveHostsBlockAsync(hosts);
            await service.ReconcileHostsAsync(hosts);

            Assert.AreEqual(1, hosts.RemoveBlockCount, "退出清理应移除一次托管块");
            Assert.AreEqual(0, hosts.ApplyBlockCount, "退出清理后的启动对齐不得重新写入 hosts");
        }
    }
}
