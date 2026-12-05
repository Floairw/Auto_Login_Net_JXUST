using AutoLoginNet.Network;
using AutoLoginNet.Presentation.ViewModels;

namespace AutoLoginNet.Tests;

/// <summary>
/// 连接状态视图模型的可测性验证：它现在位于不依赖 WinUI 的 Presentation 工程，
/// 测试可以直接实例化它，只注入一个假的网络探测。
/// </summary>
[TestClass]
public sealed class ConnectivityViewModelTests
{
    [TestMethod]
    public async Task RefreshAsync_UpdatesSnapshotAndDerivedText()
    {
        var detector = new StubDetector(required: true, online: false);
        var viewModel = new ConnectivityViewModel(detector);

        var statuses = new List<string>();
        viewModel.StatusChanged += (_, status) => statuses.Add(status);

        NetworkSnapshot snapshot = await viewModel.RefreshAsync();

        Assert.IsTrue(viewModel.HasResult);
        Assert.IsFalse(viewModel.IsOnline);
        Assert.AreEqual("需要认证", viewModel.RequirementText);
        Assert.AreEqual("待认证", viewModel.ShortStatus);
        Assert.AreSame(snapshot, viewModel.Snapshot);
        Assert.AreEqual(1, detector.CallCount);
        Assert.AreEqual("待认证", statuses[^1], "快照变化后应广播侧栏用的简短状态");
    }

    [TestMethod]
    public void MarkOnline_WithoutSnapshot_SynthesizesOnlineState()
    {
        // 开机自启的静默登录发生在首次检测之前：没有快照时也要能标记在线，
        // 否则「注销」按钮会一直不可用
        var viewModel = new ConnectivityViewModel(new StubDetector(required: true, online: false));

        viewModel.MarkOnline();

        Assert.IsTrue(viewModel.HasResult);
        Assert.IsTrue(viewModel.IsOnline);
        Assert.AreEqual("无需认证", viewModel.RequirementText);
        Assert.AreEqual("已联网", viewModel.ShortStatus);
    }

    [TestMethod]
    public async Task MarkOnline_WithSnapshot_FlipsRequirement()
    {
        var viewModel = new ConnectivityViewModel(new StubDetector(required: true, online: false));
        await viewModel.RefreshAsync();
        NetworkSnapshot before = viewModel.Snapshot!;

        viewModel.MarkOnline();

        Assert.IsTrue(viewModel.IsOnline, "登录成功后外网应被视为可达，否则注销按钮不可用");
        Assert.AreEqual(AuthRequirement.NotRequired, viewModel.Snapshot!.Requirement);
        Assert.AreEqual("已联网", viewModel.ShortStatus);
        Assert.AreNotSame(before, viewModel.Snapshot);
    }

    [TestMethod]
    public async Task MarkOnline_WhenCampusProbeTimedOut_MarksCampusReachable()
    {
        // 校园探针超时会被判定为不在校园网；登录成功说明认证服务器实际可达
        var viewModel = new ConnectivityViewModel(new StubDetector(required: false, online: true));
        await viewModel.RefreshAsync();
        Assert.IsTrue(viewModel.Snapshot!.IsOutsideCampus);

        viewModel.MarkOnline();

        Assert.IsTrue(viewModel.Snapshot!.Campus.Reachable);
        Assert.AreEqual("登录成功", viewModel.Snapshot.Campus.Detail);
        Assert.IsFalse(viewModel.Snapshot.IsOutsideCampus, "否则环境守卫会继续暂停 hosts 与 SNI 修复");
    }

    [TestMethod]
    public async Task RefreshAsync_WhenDetectorThrows_ClearsBusyFlag()
    {
        var detector = new StubDetector(required: true, online: false) { Throw = true };
        var viewModel = new ConnectivityViewModel(detector);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => viewModel.RefreshAsync());

        Assert.IsFalse(viewModel.IsBusy, "探测失败后忙碌状态必须复位，否则界面会一直转圈");
    }

    [TestMethod]
    public async Task RefreshAsync_ConcurrentCalls_ShareOneDetection()
    {
        // 两次探测交错会把较早的结果写到较新的状态上：并发调用必须复用同一次探测
        var detector = new BlockingDetector();
        var viewModel = new ConnectivityViewModel(detector);

        Task<NetworkSnapshot> first = viewModel.RefreshAsync();
        Task<NetworkSnapshot> second = viewModel.RefreshAsync();

        Assert.AreEqual(1, detector.CallCount, "第二次调用不应再发起探测");
        Assert.AreSame(first, second);

        detector.Complete();

        NetworkSnapshot[] snapshots = await Task.WhenAll(first, second);
        Assert.AreSame(snapshots[0], snapshots[1], "两个调用应拿到同一份快照");
        Assert.IsFalse(viewModel.IsBusy);
    }

    /// <summary>探测挂起直到测试放行：用于复现并发调用。</summary>
    private sealed class BlockingDetector : INetworkDetector
    {
        private readonly TaskCompletionSource<bool> _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int CallCount { get; private set; }

        public Task<bool> WaitForReadyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public async Task<NetworkSnapshot> DetectAsync(CancellationToken cancellationToken = default)
        {
            CallCount++;
            await _gate.Task;

            var probe = new ProbeResult("campus", true, TimeSpan.Zero, string.Empty, "HTTP");
            return new NetworkSnapshot(probe, probe, AuthRequirement.Required, DateTimeOffset.Now);
        }

        public void Complete() => _gate.TrySetResult(true);
    }

    private sealed class StubDetector : INetworkDetector
    {
        private readonly bool _required;
        private readonly bool _online;

        public StubDetector(bool required, bool online)
        {
            _required = required;
            _online = online;
        }

        public bool Throw { get; set; }

        public int CallCount { get; private set; }

        public Task<bool> WaitForReadyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<NetworkSnapshot> DetectAsync(CancellationToken cancellationToken = default)
        {
            CallCount++;

            if (Throw)
            {
                throw new InvalidOperationException("探测失败（测试构造）");
            }

            var campus = new ProbeResult("campus", _required, TimeSpan.Zero, string.Empty, "HTTP");
            var external = new ProbeResult("external", _online, TimeSpan.Zero, string.Empty, "ICMP");

            return Task.FromResult(new NetworkSnapshot(
                campus,
                external,
                _required ? AuthRequirement.Required : AuthRequirement.NotRequired,
                DateTimeOffset.Now));
        }
    }
}
