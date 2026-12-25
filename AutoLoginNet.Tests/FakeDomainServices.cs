using AutoLoginNet.Configuration;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.Services;
using AutoLoginNet.Updates;

namespace AutoLoginNet.Tests;

/// <summary>配置读写的测试替身：保存结果可控，用于验证「保存失败后界面回退」这类分支。</summary>
internal sealed class FakeSettingsService : ISettingsService
{
    public string DirectoryPath { get; set; } = "(memory)";

    public IReadOnlyList<string> FilePaths { get; set; } = new[] { "app.yaml" };

    public bool LoadFailed { get; set; }

    public string? LoadErrorDetail { get; set; }

    public ConfigCheckReport? LastLoadReport { get; set; }

    /// <summary><see cref="Load"/> 的返回值。</summary>
    public AppOptions Options { get; set; } = new();

    /// <summary><see cref="Save"/> 的返回值；改成失败结果即可模拟磁盘写入失败。</summary>
    public SettingsSaveResult SaveResult { get; set; } = SettingsSaveResult.Success;

    /// <summary><see cref="ResetToDefaults"/> 的返回值。</summary>
    public SettingsSaveResult ResetResult { get; set; } = SettingsSaveResult.Success;

    public int SaveCount { get; private set; }

    public int ResetCount { get; private set; }

    public AppOptions? LastSavedOptions { get; private set; }

    public AppOptions? LastResetOptions { get; private set; }

    public AppOptions Load() => Options;

    public SettingsSaveResult Save(AppOptions options)
    {
        SaveCount++;
        LastSavedOptions = options;
        return SaveResult;
    }

    public SettingsSaveResult ResetToDefaults(AppOptions options)
    {
        ResetCount++;
        LastResetOptions = options;
        if (ResetResult.Succeeded)
        {
            // 写盘成功才会改到磁盘：与真实实现一样先校正再落盘，之后的 Load 读回的就是这份
            options.Normalize();
            Options = options;
        }

        return ResetResult;
    }
}

/// <summary>DNS 读写的测试替身：记录写操作次数，默认不改任何系统设置。</summary>
internal sealed class FakeDnsService : IDnsService
{
    /// <summary>两个候选，够视图模型枚举出首选与备选。</summary>
    public IReadOnlyList<DnsProvider> Providers { get; set; } = new[]
    {
        new DnsProvider("测试首选", "1.1.1.1", "1.0.0.1"),
        new DnsProvider("测试备选", "8.8.8.8", "8.8.4.4"),
    };

    /// <summary>当前生效的 DNS；为 null 表示读不到。</summary>
    public DnsPair? Current { get; set; }

    public bool ApplySucceeds { get; set; } = true;

    public int ApplyCount { get; private set; }

    public int ResetCount { get; private set; }

    public DnsPair? Applied { get; private set; }

    public Task<DnsPair?> GetCurrentDnsAsync(AdapterInfo adapter, CancellationToken cancellationToken = default)
        => Task.FromResult(Current);

    public Task<bool> ApplyAsync(AdapterInfo adapter, DnsPair dns, CancellationToken cancellationToken = default)
    {
        ApplyCount++;
        Applied = dns;
        return Task.FromResult(ApplySucceeds);
    }

    public Task<bool> ResetToAutomaticAsync(AdapterInfo adapter, CancellationToken cancellationToken = default)
    {
        ResetCount++;
        return Task.FromResult(ApplySucceeds);
    }
}

/// <summary>hosts 读写的测试替身：只记录调用次数，绝不碰真实的 hosts 文件。</summary>
internal sealed class FakeHostsFileService : IHostsFileService
{
    public string FilePath { get; set; } = "(memory)\\hosts";

    /// <summary>内置映射规则：默认没有，需要时由测试补齐。</summary>
    public IReadOnlyList<HostsEntry> DefaultEntries { get; set; } = Array.Empty<HostsEntry>();

    /// <summary>GetStatusInfoAsync 返回的状态。</summary>
    public HostsState State { get; set; } = HostsState.NotApplied;

    public int AlreadyMappedCount { get; set; }

    public int ApplyCount { get; private set; }

    public int RestoreCount { get; private set; }

    public int ApplyBlockCount { get; private set; }

    public int RemoveBlockCount { get; private set; }

    public Task<HostsStatusInfo> GetStatusInfoAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(new HostsStatusInfo(State, AlreadyMappedCount));

    public Task<HostsApplyResult> ApplyAsync(CancellationToken cancellationToken = default)
    {
        ApplyCount++;
        State = HostsState.Applied;
        return Task.FromResult(new HostsApplyResult(true, HostsState.Applied, "（测试）已写入托管块"));
    }

    public Task<HostsApplyResult> RestoreAsync(CancellationToken cancellationToken = default)
    {
        RestoreCount++;
        State = HostsState.NotApplied;
        return Task.FromResult(new HostsApplyResult(true, HostsState.NotApplied, "（测试）已移除托管块"));
    }

    /// <summary>默认没有备份，需要时由测试补齐。</summary>
    public IReadOnlyList<HostsBackupInfo> ListBackups() => Array.Empty<HostsBackupInfo>();

    public Task<HostsApplyResult> RestoreFromBackupAsync(
        string backupPath,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new HostsApplyResult(true, HostsState.NotApplied, "（测试）已从备份还原"));

    public Task<(HostsState State, IReadOnlyList<HostsEntry> Entries)> GetBlockStateAsync(
        HostsBlock block,
        IReadOnlyList<HostsEntry> expectedEntries,
        CancellationToken cancellationToken = default)
        => Task.FromResult((State, expectedEntries));

    public Task<HostsStatusInfo> GetBlockStatusInfoAsync(
        HostsBlock block,
        IReadOnlyList<HostsEntry> expectedEntries,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new HostsStatusInfo(State, AlreadyMappedCount));

    public Task<HostsApplyResult> ApplyBlockAsync(
        HostsBlock block,
        IReadOnlyList<HostsEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ApplyBlockCount++;
        State = HostsState.Applied;
        return Task.FromResult(new HostsApplyResult(true, HostsState.Applied, "（测试）已写入托管块"));
    }

    public Task<HostsApplyResult> RemoveBlockAsync(
        HostsBlock block,
        CancellationToken cancellationToken = default)
    {
        RemoveBlockCount++;
        State = HostsState.NotApplied;
        return Task.FromResult(new HostsApplyResult(true, HostsState.NotApplied, "（测试）已移除托管块"));
    }
}

/// <summary>系统首选网卡（跃点）的测试替身：记录写操作次数，默认没有可恢复快照。</summary>
internal sealed class FakeAdapterPriorityService : IAdapterPriorityService
{
    /// <summary>磁盘上是否有跃点快照；默认没有。</summary>
    public bool HasSnapshot { get; set; }

    public bool Succeeds { get; set; } = true;

    public int ApplyCount { get; private set; }

    public int RestoreCount { get; private set; }

    /// <summary>被要求设为系统首选的网卡名。</summary>
    public string? AppliedAdapterName { get; private set; }

    public Task<IReadOnlyList<AdapterMetricState>> ReadStateAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AdapterMetricState>>(Array.Empty<AdapterMetricState>());

    public Task<AdapterPriorityOutcome> ApplyPreferredAsync(
        string preferredName,
        CancellationToken cancellationToken = default)
    {
        ApplyCount++;
        AppliedAdapterName = preferredName;
        return Task.FromResult(Succeeds
            ? AdapterPriorityOutcome.Done($"（测试）已把「{preferredName}」设为系统首选")
            : AdapterPriorityOutcome.Failure("（测试）设置失败"));
    }

    public Task<AdapterPriorityOutcome> RestoreAsync(CancellationToken cancellationToken = default)
    {
        RestoreCount++;
        return Task.FromResult(Succeeds
            ? AdapterPriorityOutcome.Done("（测试）已恢复原跃点")
            : AdapterPriorityOutcome.Failure("（测试）恢复失败"));
    }
}

/// <summary>网卡解析的测试替身：可选网卡列表默认为空，表示本机没有可用网卡。</summary>
internal sealed class FakeNetworkAdapterResolver : INetworkAdapterResolver
{
    /// <summary>可选网卡（已连接且有 IPv4）；默认为空。</summary>
    public IReadOnlyList<AdapterInfo> Adapters { get; set; } = Array.Empty<AdapterInfo>();

    /// <summary>按路由表解析出的网卡；默认解析不到。</summary>
    public AdapterInfo? Resolved { get; set; }

    public int ResolveCount { get; private set; }

    public Task<AdapterInfo?> ResolveAsync(string? target = null, CancellationToken cancellationToken = default)
    {
        ResolveCount++;
        return Task.FromResult(Resolved);
    }

    public IReadOnlyList<AdapterInfo> ListAdapters() => Adapters;
}

/// <summary>Ping 服务的测试替身。</summary>
internal sealed class FakePingService : IPingService
{
    /// <summary>返回给界面的探测结果；默认可达。</summary>
    public ProbeResult Result { get; set; } = new("baidu.com", true, TimeSpan.FromMilliseconds(12), string.Empty, "ICMP");

    public Task<ProbeResult> PingAsync(string host, int timeoutMs = 2000, CancellationToken cancellationToken = default)
        => Task.FromResult(Result);
}

/// <summary>DNS 延迟探测的测试替身：不发任何 UDP 包。</summary>
internal sealed class FakeDnsLatencyProbe : IDnsLatencyProbe
{
    /// <summary>返回给界面的探测结果；默认可达。</summary>
    public ProbeResult Result { get; set; } = new("1.1.1.1", true, TimeSpan.FromMilliseconds(8), string.Empty, "UDP");

    public int MeasureCount { get; private set; }

    public Task<ProbeResult> MeasureAsync(
        string serverAddress,
        int timeoutMs = 2000,
        string? sourceAddress = null,
        CancellationToken cancellationToken = default)
    {
        MeasureCount++;
        return Task.FromResult(Result);
    }
}

/// <summary>更新检查的测试替身：默认「已是最新」，不访问网络。</summary>
internal sealed class FakeUpdateChecker : IUpdateChecker
{
    public UpdateCheckResult Result { get; set; } = UpdateCheckResult.UpToDate("2.3.0", "2.3.0");

    /// <summary>设置后检查会等待该任务完成，供测试模拟在飞请求。</summary>
    public TaskCompletionSource<UpdateCheckResult>? Pending { get; set; }

    public int CallCount { get; private set; }

    public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        CallCount++;
        return Pending?.Task ?? Task.FromResult(Result);
    }
}

/// <summary>安装包下载的测试替身：不写文件，直接返回失败结果。</summary>
internal sealed class FakeUpdateDownloader : IUpdateDownloader
{
    public UpdateDownloadResult Result { get; set; } = new(false, null, "（测试）不执行真实下载");

    public Task<UpdateDownloadResult> DownloadAsync(
        string url,
        string fileName,
        string targetDirectory,
        long expectedSizeBytes,
        string? sha256Digest,
        IProgress<double>? progress,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Result);
}
