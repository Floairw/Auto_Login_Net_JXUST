using AutoLoginNet.Configuration;
using AutoLoginNet.Hosts;
using AutoLoginNet.Tests.Infrastructure;
using AutoLoginNet.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AutoLoginNet.Tests;

[TestClass]
public sealed class HostsEntryTests
{
    [TestMethod]
    public void Parse_ReadsIpHostAndComment()
    {
        HostsEntry? entry = HostsEntry.Parse("10.16.17.37 jw.jxust.edu.cn #教务系统");

        Assert.IsNotNull(entry);
        Assert.AreEqual("10.16.17.37", entry!.IpAddress);
        Assert.AreEqual("jw.jxust.edu.cn", entry.HostName);
        Assert.AreEqual("教务系统", entry.Comment);
    }

    [TestMethod]
    public void Parse_HandlesLineWithoutComment()
    {
        HostsEntry? entry = HostsEntry.Parse("10.16.10.70 proxy.jxust.edu.cn");

        Assert.IsNotNull(entry);
        Assert.AreEqual(string.Empty, entry!.Comment);
    }

    [TestMethod]
    public void Parse_RecognizesIpv4AndIpv6()
    {
        HostsEntry? entry = HostsEntry.Parse("2001:250:6c0b:6010::10:50 jxust.edu.cn");

        Assert.IsNotNull(entry);
        // Assert.IsTrue(entry!.IsIPv6, "IPv6 地址必须被识别，不能因为含冒号而误判"); // HostsEntry.IsIPv6 已注释（仅测试引用）
        Assert.IsTrue(entry.IsValidIp);

        var ipv4 = new HostsEntry("219.229.232.50", "jxust.edu.cn");
        // Assert.IsFalse(ipv4.IsIPv6); // HostsEntry.IsIPv6 已注释（仅测试引用）
        Assert.IsTrue(ipv4.IsValidIp);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("# 只是注释")]
    [DataRow("只有一段内容")]
    public void Parse_ReturnsNullForNonMappingLines(string line)
        => Assert.IsNull(HostsEntry.Parse(line));

    [TestMethod]
    public void ToLine_PadsHostNameToRequestedWidth()
    {
        HostsEntry entry = new("10.16.10.70", "proxy.jxust.edu.cn", "代理");
        const int width = 30;
        string line = entry.ToLine(width);

        // 注释的起始列应与指定宽度一致，保证多行注释对齐
        int hashIndex = line.IndexOf('#');
        Assert.AreEqual("10.16.10.70 ".Length + width + 1, hashIndex, "注释应对齐到固定列");
        Assert.IsTrue(line.StartsWith("10.16.10.70 proxy.jxust.edu.cn", StringComparison.Ordinal));
        Assert.IsTrue(line.EndsWith("# 代理", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ToLine_DoesNotTruncateLongHostName()
    {
        HostsEntry entry = new("10.0.0.1", "a-very-long-host-name.example.edu.cn");

        // 域名比指定宽度更长时不能被截断
        Assert.AreEqual("10.0.0.1 a-very-long-host-name.example.edu.cn", entry.ToLine(hostNameColumnWidth: 10));
    }

    [TestMethod]
    public void ToLine_OmitsTrailingWhitespaceWhenNoComment()
    {
        HostsEntry entry = new("10.16.10.70", "proxy.jxust.edu.cn");
        Assert.AreEqual("10.16.10.70 proxy.jxust.edu.cn", entry.ToLine(hostNameColumnWidth: 30));
    }
}

[TestClass]
public sealed class HostsFileManagedBlockTests
{
    private const string UserContent = """
        # 用户自己写的条目
        127.0.0.1 localhost
        192.168.1.10 nas.local # 群晖
        """;

    [TestMethod]
    public void ApplyManagedBlock_AppendsBlockAndKeepsUserContent()
    {
        string result = HostsFile.ApplyBlock(UserContent, HostsBlocks.Campus, Defaults());

        Assert.IsTrue(result.Contains("127.0.0.1 localhost", StringComparison.Ordinal), "用户原有条目必须保留");
        Assert.IsTrue(result.Contains("nas.local", StringComparison.Ordinal));
        Assert.IsTrue(result.Contains(HostsBlocks.CampusBeginMarker, StringComparison.Ordinal));
        Assert.IsTrue(result.Contains(HostsBlocks.CampusEndMarker, StringComparison.Ordinal));
        Assert.IsTrue(result.Contains("jw.jxust.edu.cn", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ApplyManagedBlock_IsIdempotent()
    {
        string once = HostsFile.ApplyBlock(UserContent, HostsBlocks.Campus, Defaults());
        string twice = HostsFile.ApplyBlock(once, HostsBlocks.Campus, Defaults());

        Assert.AreEqual(once, twice, "重复应用不得累积重复的托管块");
        Assert.AreEqual(1, CountOccurrences(twice, HostsBlocks.CampusBeginMarker));
    }

    [TestMethod]
    public void RemoveManagedBlock_RestoresUserContentExactly()
    {
        string applied = HostsFile.ApplyBlock(UserContent, HostsBlocks.Campus, Defaults());
        string restored = HostsFile.RemoveBlock(applied, HostsBlocks.Campus);

        // 恢复后不应残留任何托管规则或标记
        Assert.IsFalse(restored.Contains(HostsBlocks.CampusBeginMarker, StringComparison.Ordinal));
        Assert.IsFalse(restored.Contains("jw.jxust.edu.cn", StringComparison.Ordinal));
        Assert.IsTrue(restored.Contains("nas.local", StringComparison.Ordinal));
        Assert.AreEqual(
            HostsFile.ParseEntries(UserContent).Count,
            HostsFile.ParseEntries(restored).Count,
            "用户原有映射条数应保持一致");
    }

    [TestMethod]
    public void RemoveManagedBlock_OnFileWithoutBlock_IsNoOp()
    {
        string restored = HostsFile.RemoveBlock(UserContent, HostsBlocks.Campus);

        CollectionAssert.AreEqual(
            HostsFile.ParseEntries(UserContent).Select(e => (e.IpAddress, e.HostName)).ToList(),
            HostsFile.ParseEntries(restored).Select(e => (e.IpAddress, e.HostName)).ToList());
    }

    [TestMethod]
    public void TryApplyBlock_UnclosedBlock_RefusesAndKeepsContent()
    {
        // 起始标记在、结束标记缺失：块边界不可信，不能猜，原样返回
        string unclosed = $"""
        # 用户条目
        127.0.0.1 localhost
        {HostsBlocks.CampusBeginMarker}
        10.16.17.37 jw.jxust.edu.cn # 教务系统
        """;

        bool applied = HostsFile.TryApplyBlock(unclosed, HostsBlocks.Campus, Defaults(), out string updated);

        Assert.IsFalse(applied, "托管块未闭合时必须拒绝写入，而不是猜边界");
        Assert.AreEqual(unclosed, updated, "未闭合时不得改动内容");
        Assert.AreEqual(
            unclosed,
            HostsFile.ApplyBlock(unclosed, HostsBlocks.Campus, Defaults()),
            "ApplyBlock 是 TryApplyBlock 的兼容入口，行为必须一致");
    }

    [TestMethod]
    public void TryApplyBlock_ClosedBlock_ReplacesInPlace()
    {
        string original = $"""
        # 用户条目
        127.0.0.1 localhost
        {HostsBlocks.CampusBeginMarker}
        10.16.17.37 jw.jxust.edu.cn # 旧规则
        {HostsBlocks.CampusEndMarker}
        192.168.1.10 nas.local
        """;

        bool applied = HostsFile.TryApplyBlock(original, HostsBlocks.Campus, Defaults(), out string updated);

        Assert.IsTrue(applied);
        Assert.IsTrue(updated.Contains("219.229.232.50", StringComparison.Ordinal), "新规则应写入");
        Assert.IsTrue(updated.Contains("nas.local", StringComparison.Ordinal), "块后的用户条目必须保留");
        Assert.AreEqual(1, HostsFile.ParseEntries(updated).Count(e => e.HostName == "localhost"), "用户条目不得重复");
    }

    [TestMethod]
    public void ApplyManagedBlock_RoundTripsThroughParse()
    {
        string applied = HostsFile.ApplyBlock(string.Empty, HostsBlocks.Campus, Defaults());

        List<HostsEntry> parsed = HostsFile.ParseEntries(applied);
        List<HostsEntry> expected = Defaults();

        Assert.AreEqual(expected.Count, parsed.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.AreEqual(expected[i].IpAddress, parsed[i].IpAddress, $"第 {i + 1} 条 IP");
            Assert.AreEqual(expected[i].HostName, parsed[i].HostName, $"第 {i + 1} 条域名");
        }
    }

    [TestMethod]
    public void DetectNewline_PrefersCrlfOnWindowsFiles()
        => Assert.AreEqual("\r\n", HostsFile.DetectNewline("a\r\nb"));

    [TestMethod]
    public void ParseUserEntries_SkipsManagedBlock()
    {
        string content = $"""
        # 用户条目
        127.0.0.1 localhost
        {HostsBlocks.CampusBeginMarker}
        10.16.17.37 jw.jxust.edu.cn # 教务系统
        {HostsBlocks.CampusEndMarker}
        192.168.1.10 nas.local
        """;

        List<HostsEntry> user = HostsFile.ParseUserEntries(content);

        Assert.AreEqual(2, user.Count, "托管块内的条目不应算作用户条目");
        Assert.IsTrue(user.Any(e => e.HostName == "localhost"));
        Assert.IsTrue(user.Any(e => e.HostName == "nas.local"));
    }

    [TestMethod]
    public void CountExistingMappings_DetectsUserMaintainedEntries()
    {
        // 模拟「用户自己已经手工写好这些规则」的情形：这些条目在托管块之外
        string content = """
        # Copyright (c) 1993-2009 Microsoft Corp.
        219.229.232.50 jxust.edu.cn #官网
        10.16.10.70 proxy.jxust.edu.cn
        10.16.17.37 jw.jxust.edu.cn #教务系统
        """;

        List<HostsEntry> expected = new()
        {
            new HostsEntry("219.229.232.50", "jxust.edu.cn", "官网"),
            new HostsEntry("10.16.10.70", "proxy.jxust.edu.cn"),
            new HostsEntry("10.16.17.37", "jw.jxust.edu.cn", "教务系统"),
            new HostsEntry("10.16.10.4", "info.jxust.edu.cn", "资源列表"),
        };

        int mapped = HostsFile.CountExistingMappings(content, expected);

        Assert.AreEqual(3, mapped, "只有前三条已存在；info.jxust.edu.cn 未覆盖");
    }

    [TestMethod]
    public void CountExistingMappings_IgnoresManagedBlockItself()
    {
        // 已注入的情况下不应把托管块自己算作「用户手工覆盖」
        string applied = HostsFile.ApplyBlock("# 空文件", HostsBlocks.Campus, Defaults());

        int mapped = HostsFile.CountExistingMappings(applied, Defaults());

        Assert.AreEqual(0, mapped);
    }

    [TestMethod]
    public void CountExistingMappings_IsCaseInsensitiveOnHostName()
    {
        string content = "10.0.0.1 JW.JXUST.EDU.CN";
        int mapped = HostsFile.CountExistingMappings(content, new List<HostsEntry>
        {
            new("10.16.17.37", "jw.jxust.edu.cn"),
        });

        Assert.AreEqual(1, mapped);
    }

    private static List<HostsEntry> Defaults() => new()
    {
        new HostsEntry("219.229.232.50", "jxust.edu.cn", "官网"),
        new HostsEntry("2001:250:6c0b:6010::10:50", "jxust.edu.cn"),
        new HostsEntry("10.16.17.37", "jw.jxust.edu.cn", "教务系统"),
    };

    private static int CountOccurrences(string text, string token)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += token.Length;
        }

        return count;
    }
}

[TestClass]
public sealed class WindowsHostsFileServiceTests
{
    [TestMethod]
    public async Task ApplyThenRestore_EndToEndOnRealFile()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        await File.WriteAllTextAsync(hostsPath, "# 用户条目\r\n127.0.0.1 localhost\r\n");

        var options = new AppOptions();
        options.Normalize();
        var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath, dir.Path);

        // 初始：未注入
        (HostsState initial, _) = await service.GetBlockStateAsync(HostsBlocks.Campus, service.DefaultEntries);
        Assert.AreEqual(HostsState.NotApplied, initial);

        // 注入
        HostsApplyResult applied = await service.ApplyAsync();
        Assert.IsTrue(applied.Success, applied.Message);
        Assert.AreEqual(HostsState.Applied, applied.State);

        string content = await File.ReadAllTextAsync(hostsPath);
        Assert.IsTrue(content.Contains("127.0.0.1 localhost", StringComparison.Ordinal), "用户条目必须保留");
        Assert.IsTrue(content.Contains("jw.jxust.edu.cn", StringComparison.Ordinal));
        Assert.IsTrue(content.Contains("2001:250:6c0b:6010::10:50", StringComparison.Ordinal), "IPv6 规则也要写入");
        Assert.IsFalse(content.StartsWith('\uFEFF'), "hosts 文件不应带 BOM");

        // 重复注入保持幂等
        await service.ApplyAsync();
        string twice = await File.ReadAllTextAsync(hostsPath);
        int markerCount = twice.Split(HostsBlocks.CampusBeginMarker).Length - 1;
        Assert.AreEqual(1, markerCount, "托管块只能存在一个");

        // 恢复
        HostsApplyResult restored = await service.RestoreAsync();
        Assert.IsTrue(restored.Success, restored.Message);

        string final = await File.ReadAllTextAsync(hostsPath);
        Assert.IsFalse(final.Contains("jw.jxust.edu.cn", StringComparison.Ordinal));
        Assert.IsTrue(final.Contains("127.0.0.1 localhost", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Apply_DefaultBackupGoesToBackupDirectory()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        await File.WriteAllTextAsync(hostsPath, "# 用户条目\r\n127.0.0.1 localhost\r\n");

        var options = new AppOptions();
        options.Normalize();
        // 不传 backupDirectory：默认落在安装目录下的 Backup（测试进程里是测试输出目录\Backup）
        var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath);

        HostsApplyResult applied = await service.ApplyAsync();

        Assert.IsTrue(applied.Success, applied.Message);
        Assert.IsFalse(string.IsNullOrWhiteSpace(applied.BackupPath), "备份路径不能为空");
        Assert.AreEqual(AppPaths.BackupDirectory, Path.GetDirectoryName(applied.BackupPath), "hosts 备份必须落在 Backup 目录");
        try { File.Delete(applied.BackupPath); } catch { }
    }

    [TestMethod]
    public async Task GetState_WithDriftedBlock_ReportsOutdated()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");

        // 手写一个内容与当前配置不符的托管块
        await File.WriteAllTextAsync(hostsPath, $"""
        {HostsBlocks.CampusBeginMarker}
        1.2.3.4 stale.jxust.edu.cn
        {HostsBlocks.CampusEndMarker}
        """);

        var options = new AppOptions();
        options.Normalize();
        var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath, dir.Path);

        (HostsState state, _) = await service.GetBlockStateAsync(HostsBlocks.Campus, service.DefaultEntries);

        Assert.AreEqual(HostsState.Outdated, state, "被改动过的托管块应提示需要重新注入");
    }

    [TestMethod]
    public async Task GetState_MissingFile_ReportsUnknown()
    {
        using var dir = new TempDirectory();
        var service = new WindowsHostsFileService(new AppOptions(), new RecordingLogService(), dir.File("nope"), dir.Path);

        (HostsState state, _) = await service.GetBlockStateAsync(HostsBlocks.Campus, service.DefaultEntries);

        Assert.AreEqual(HostsState.Unknown, state);
    }

    [TestMethod]
    public async Task Restore_UnclosedManagedBlock_RefusesAndKeepsContent()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");

        // 起始标记存在、结束标记缺失：写入被截断后的真实形态
        string original = HostsBlocks.CampusBeginMarker + "\r\n"
            + "1.2.3.4 stale.jxust.edu.cn\r\n"
            + "\r\n"
            + "127.0.0.1 localhost\r\n";
        await File.WriteAllTextAsync(hostsPath, original);

        var options = new AppOptions();
        options.Normalize();
        var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath, dir.Path);

        HostsApplyResult result = await service.RestoreAsync();

        Assert.IsFalse(result.Success, "托管块未闭合时必须拒绝移除，而不是猜边界");
        Assert.AreEqual(original, await File.ReadAllTextAsync(hostsPath), "未闭合时不得改动 hosts 内容");
    }

    [TestMethod]
    public async Task Apply_CreatesBackupBeforeWriting()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        const string original = "# 原始内容\r\n127.0.0.1 localhost\r\n";
        await File.WriteAllTextAsync(hostsPath, original);

        var service = new WindowsHostsFileService(new AppOptions(), new RecordingLogService(), hostsPath, dir.Path);
        HostsApplyResult result = await service.ApplyAsync();

        Assert.IsTrue(result.Success);
        Assert.IsFalse(string.IsNullOrEmpty(result.BackupPath), "写入前必须留下备份");
        Assert.IsTrue(File.Exists(result.BackupPath), "备份文件应真实存在");
        Assert.AreEqual(original, await File.ReadAllTextAsync(result.BackupPath));
    }

    [TestMethod]
    public async Task Apply_WritesInPlace_WithoutReplacingTheFile()
    {
        // 根因回归：旧实现「写 hosts.aln.tmp 再同目录改名替换」会被安全软件 HIPS 驱动
        // 拦成 Access denied（火绒实测），宿主目录里改名这条路不可用。
        // 原地改写不会改变文件身份；一旦有人改回「删除+改名」替换，这个断言会失败。
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        await File.WriteAllTextAsync(hostsPath, "# 用户条目\r\n127.0.0.1 localhost\r\n");

        (ulong Volume, ulong Index)? before = FileIdentity.TryGet(hostsPath);

        var options = new AppOptions();
        options.Normalize();
        var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath, dir.Path);

        HostsApplyResult applied = await service.ApplyAsync();
        Assert.IsTrue(applied.Success, applied.Message);

        (ulong Volume, ulong Index)? after = FileIdentity.TryGet(hostsPath);
        if (before is not null && after is not null)
        {
            Assert.AreEqual(before.Value.Volume, after.Value.Volume, "文件所在卷不应改变");
            Assert.AreEqual(before.Value.Index, after.Value.Index, "hosts 必须是原地改写，不能被别的文件替换");
        }

        Assert.IsFalse(File.Exists(hostsPath + ".aln.tmp"), "不应再产生同目录临时文件");
        Assert.IsTrue((await File.ReadAllTextAsync(hostsPath)).Contains("jw.jxust.edu.cn", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Apply_CleansUpStrayTempFileLeftByOlderVersions()
    {
        // 旧版本被拦时会在 etc 目录里留下 hosts.aln.tmp，新版本写入成功后应顺手清掉
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        await File.WriteAllTextAsync(hostsPath, "127.0.0.1 localhost\r\n");
        string stray = hostsPath + ".aln.tmp";
        await File.WriteAllTextAsync(stray, "老版本遗留的半成品内容");

        var options = new AppOptions();
        options.Normalize();
        var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath, dir.Path);

        HostsApplyResult applied = await service.ApplyAsync();

        Assert.IsTrue(applied.Success, applied.Message);
        Assert.IsFalse(File.Exists(stray), "遗留临时文件应被清理");
        Assert.IsTrue((await File.ReadAllTextAsync(hostsPath)).Contains("jw.jxust.edu.cn", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ExtractManagedEntries_IgnoresUserEntries()
    {
        string content = $"""
        # 用户条目
        127.0.0.1 localhost
        {HostsBlocks.CampusBeginMarker}
        10.16.17.37 jw.jxust.edu.cn # 教务系统
        {HostsBlocks.CampusEndMarker}
        10.0.0.1 after.jxust.edu.cn
        """;

        List<HostsEntry> managed = HostsFile.ExtractBlockEntries(content, HostsBlocks.Campus);

        Assert.AreEqual(1, managed.Count);
        Assert.AreEqual("jw.jxust.edu.cn", managed[0].HostName);
    }

    [TestMethod]
    public async Task GetStatusInfo_CountsUserMaintainedMappings()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");

        // 用户已经自己维护了全部域名
        var lines = HostsOptions.CreateDefaultEntries()
            .Select(e => $"{e.IpAddress} {e.HostName}");
        await File.WriteAllLinesAsync(hostsPath, lines);

        var options = new AppOptions();
        options.Normalize();
        var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath, dir.Path);

        HostsStatusInfo info = await service.GetStatusInfoAsync();

        Assert.AreEqual(HostsState.NotApplied, info.State);
        Assert.AreEqual(
            service.DefaultEntries.Count,
            info.AlreadyMappedCount,
            "应识别出用户已手工维护了全部默认映射");
    }

    [TestMethod]
    public async Task GetStatusInfo_AfterApply_ReportsAppliedAndZeroUserMappings()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        await File.WriteAllTextAsync(hostsPath, "# 空\r\n");

        var service = new WindowsHostsFileService(new AppOptions(), new RecordingLogService(), hostsPath, dir.Path);
        await service.ApplyAsync();

        HostsStatusInfo info = await service.GetStatusInfoAsync();

        Assert.AreEqual(HostsState.Applied, info.State);
        Assert.AreEqual(0, info.AlreadyMappedCount, "已注入时不应把托管块算作用户条目");
    }

    [TestMethod]
    public async Task Apply_WhenContentAlreadyUpToDate_SkipsWriteAndBackup()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        await File.WriteAllTextAsync(hostsPath, "# 用户条目\r\n127.0.0.1 localhost\r\n");

        var service = new WindowsHostsFileService(new AppOptions(), new RecordingLogService(), hostsPath, dir.Path);

        HostsApplyResult first = await service.ApplyAsync();
        Assert.IsTrue(first.Success, first.Message);
        Assert.AreEqual(1, Directory.GetFiles(dir.Path, "hosts.backup.*.txt").Length);

        DateTime writtenAt = File.GetLastWriteTimeUtc(hostsPath);

        HostsApplyResult second = await service.ApplyAsync();

        Assert.IsTrue(second.Success, second.Message);
        Assert.AreEqual(HostsState.Applied, second.State);
        Assert.AreEqual(string.Empty, second.BackupPath, "内容没变化时不应再生成备份");
        Assert.AreEqual(1, Directory.GetFiles(dir.Path, "hosts.backup.*.txt").Length, "重复点击不应堆备份");
        Assert.AreEqual(writtenAt, File.GetLastWriteTimeUtc(hostsPath), "内容没变化时不应重写文件");
    }

    [TestMethod]
    public async Task ApplyAfterRestore_ReusesIdenticalBackup()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        await File.WriteAllTextAsync(hostsPath, "# 用户条目\r\n127.0.0.1 localhost\r\n");

        var service = new WindowsHostsFileService(new AppOptions(), new RecordingLogService(), hostsPath, dir.Path);

        HostsApplyResult firstApply = await service.ApplyAsync();
        Assert.IsTrue(firstApply.Success, firstApply.Message);
        await service.RestoreAsync();
        HostsApplyResult secondApply = await service.ApplyAsync();

        Assert.IsTrue(secondApply.Success, secondApply.Message);
        Assert.AreEqual(firstApply.BackupPath, secondApply.BackupPath, "内容相同的备份应复用，而不是再写一份");
        Assert.AreEqual(2, Directory.GetFiles(dir.Path, "hosts.backup.*.txt").Length, "只有原文与注入后内容两份备份");
    }
}

[TestClass]
public sealed class DefaultHostsEntriesTests
{
    [TestMethod]
    public void Defaults_ContainRequestedJxustMappings()
    {
        List<HostsEntry> entries = HostsOptions.CreateDefaultEntries();

        // 用户提供的 16 条规则（jxust.edu.cn 同时有 IPv4 与 IPv6 两条）
        Assert.AreEqual(16, entries.Count);
        Assert.IsTrue(entries.All(e => e.IsValidIp), "所有规则都必须是合法 IP");
        Assert.IsTrue(entries.All(e => e.HostName.EndsWith("jxust.edu.cn", StringComparison.OrdinalIgnoreCase)));

        void AssertMapping(string ip, string host)
            => Assert.IsTrue(
                entries.Any(e => e.IpAddress == ip && e.HostName == host),
                $"缺少映射：{ip} {host}");

        AssertMapping("219.229.232.50", "jxust.edu.cn");
        AssertMapping("2001:250:6c0b:6010::10:50", "jxust.edu.cn");
        AssertMapping("10.16.10.70", "proxy.jxust.edu.cn");
        AssertMapping("10.16.10.4", "info.jxust.edu.cn");
        AssertMapping("10.16.10.70", "ehall.jxust.edu.cn");
        AssertMapping("10.16.10.70", "authserver.jxust.edu.cn");
        AssertMapping("10.16.17.37", "jw.jxust.edu.cn");
        AssertMapping("172.20.2.59", "ecard.jxust.edu.cn");
        AssertMapping("10.16.30.100", "uam.jxust.edu.cn");
        AssertMapping("10.16.30.100", "dcs.jxust.edu.cn");
        AssertMapping("10.16.30.100", "tsa.jxust.edu.cn");
        AssertMapping("10.16.30.100", "dfm.jxust.edu.cn");
        AssertMapping("10.16.16.171", "yjsgl.jxust.edu.cn");
        AssertMapping("10.16.16.130", "dxyqyy.jxust.edu.cn");
        AssertMapping("10.16.2.100", "speedtest.jxust.edu.cn");
        AssertMapping("10.16.2.101", "speedtest-sj.jxust.edu.cn");
    }

    [TestMethod]
    public void Normalize_DropsInvalidHostsEntries()
    {
        var options = new AppOptions();
        options.Hosts.Entries = new List<HostsEntry>
        {
            new("10.16.10.70", "ehall.jxust.edu.cn"),
            new("不是IP", "broken.jxust.edu.cn"),
            new("10.16.10.4", "   "),
        };

        options.Normalize();

        // 非法 IP 与空域名被丢掉；保留下来的这条仍然在，且内置规则被补齐。
        Assert.IsTrue(options.Hosts.Entries.Any(e => e.HostName == "ehall.jxust.edu.cn"),
            "合法规则不能因为清洗而丢失");
        Assert.IsFalse(options.Hosts.Entries.Any(e => e.HostName == "broken.jxust.edu.cn"),
            "非法 IP 必须被丢弃");
        Assert.IsTrue(options.Hosts.Entries.All(e => !string.IsNullOrWhiteSpace(e.HostName)),
            "不允许留下空域名规则");
    }

    [TestMethod]
    public void Normalize_FallsBackToDefaultsWhenListEmptied()
    {
        var options = new AppOptions();
        options.Hosts.Entries = new List<HostsEntry>();

        options.Normalize();

        Assert.AreEqual(HostsOptions.CreateDefaultEntries().Count, options.Hosts.Entries.Count);
    }

    [TestMethod]
    public void Normalize_MergesBuiltInEntriesMissingFromPersistedSettings()
    {
        // 复现真实场景：老用户的 appsettings.json 里是 2.0.7 之前的 14 条规则，
        // 缺少后来新增的两条校内测速规则；整组覆盖会让新增规则永远不出现。
        List<HostsEntry> persisted = HostsOptions.CreateDefaultEntries()
            .Where(e => e.HostName is not ("speedtest.jxust.edu.cn" or "speedtest-sj.jxust.edu.cn"))
            .ToList();
        Assert.AreEqual(14, persisted.Count, "前置条件：持久化配置里没有那两条测速规则");

        var options = new AppOptions();
        options.Hosts.Entries = persisted;
        options.Normalize();

        void AssertMapping(string ip, string host)
            => Assert.IsTrue(
                options.Hosts.Entries.Any(e => e.IpAddress == ip && e.HostName == host),
                $"缺少映射：{ip} {host}");

        AssertMapping("10.16.2.100", "speedtest.jxust.edu.cn");
        AssertMapping("10.16.2.101", "speedtest-sj.jxust.edu.cn");
        Assert.AreEqual(persisted.Count + 2, options.Hosts.Entries.Count, "只补缺失的，不重复添加");
    }

    [TestMethod]
    public void Normalize_KeepsUserEntriesAndTheirEditedComments()
    {
        var options = new AppOptions();
        options.Hosts.Entries = new List<HostsEntry>
        {
            new("10.16.10.70", "ehall.jxust.edu.cn", "我改过的注释"),
            new("10.16.99.99", "custom.jxust.edu.cn", "用户自己加的"),
        };

        options.Normalize();

        HostsEntry? ehall = options.Hosts.Entries
            .FirstOrDefault(e => e.HostName == "ehall.jxust.edu.cn");
        Assert.IsNotNull(ehall, "内置规则不能被删掉");
        Assert.AreEqual("我改过的注释", ehall.Comment, "用户改过的注释不能被内置值覆盖");
        Assert.AreEqual("10.16.10.70", ehall.IpAddress, "用户改过的地址不能被内置值覆盖");

        Assert.IsTrue(
            options.Hosts.Entries.Any(e => e.HostName == "custom.jxust.edu.cn"),
            "用户自己加的规则必须保留");

        // 内置规则里与用户配置重复的不能再加一遍
        Assert.AreEqual(
            1,
            options.Hosts.Entries.Count(e => e.HostName == "ehall.jxust.edu.cn"),
            "同一映射不允许出现两条");
    }
}

/// <summary>
/// 两个托管块（校园网 / 游戏平台 SNI 修复）共存时的行为。
/// 关键点：写一个块不能碰另一个块，也不能碰用户手写条目。
/// </summary>
[TestClass]
public sealed class HostsDualBlockTests
{
    private static readonly IReadOnlyList<HostsEntry> CampusEntries = new[]
    {
        new HostsEntry("10.16.17.37", "jw.jxust.edu.cn", "教务系统"),
    };

    private static readonly IReadOnlyList<HostsEntry> SniEntries = new[]
    {
        new HostsEntry("127.0.0.2", "win.uu.163.com", "UU 加速器 SNI 修复"),
        new HostsEntry("127.0.0.2", "dns.qq.com", "腾讯 HTTPDNS SNI 修复"),
    };

    [TestMethod]
    public void ApplySniFixBlock_KeepsCampusBlockAndUserContent()
    {
        string original = "127.0.0.1 localhost\r\n10.0.0.9 user.example.com # 用户自己的条目\r\n";
        string withCampus = HostsFile.ApplyBlock(original, HostsBlocks.Campus, CampusEntries);

        string withBoth = HostsFile.ApplyBlock(withCampus, HostsBlocks.SniFix, SniEntries);

        Assert.IsTrue(HostsFile.ContainsBlock(withBoth, HostsBlocks.Campus), "校园网块不能被覆盖");
        Assert.IsTrue(HostsFile.ContainsBlock(withBoth, HostsBlocks.SniFix), "SNI 修复块应已写入");
        StringAssert.Contains(withBoth, "user.example.com", "用户手写条目不能被删除");
        Assert.AreEqual(1, HostsFile.ExtractBlockEntries(withBoth, HostsBlocks.Campus).Count);
        Assert.AreEqual(2, HostsFile.ExtractBlockEntries(withBoth, HostsBlocks.SniFix).Count);
    }

    [TestMethod]
    public void RemoveSniFixBlock_KeepsCampusBlock()
    {
        string original = "127.0.0.1 localhost\r\n";
        string withCampus = HostsFile.ApplyBlock(original, HostsBlocks.Campus, CampusEntries);
        string withBoth = HostsFile.ApplyBlock(withCampus, HostsBlocks.SniFix, SniEntries);

        string removed = HostsFile.RemoveBlock(withBoth, HostsBlocks.SniFix);

        Assert.IsFalse(HostsFile.ContainsBlock(removed, HostsBlocks.SniFix), "SNI 修复块应已移除");
        Assert.IsTrue(HostsFile.ContainsBlock(removed, HostsBlocks.Campus), "移除 SNI 修复块不能带走校园网块");
        Assert.AreEqual(1, HostsFile.ExtractBlockEntries(removed, HostsBlocks.Campus).Count);
    }

    [TestMethod]
    public void ApplySniFixBlock_IsIdempotentAndReplacesOldEntries()
    {
        string original = "127.0.0.1 localhost\r\n";
        string first = HostsFile.ApplyBlock(original, HostsBlocks.SniFix, SniEntries);
        string second = HostsFile.ApplyBlock(first, HostsBlocks.SniFix, SniEntries);

        Assert.AreEqual(first, second, "重复写入相同规则不应改变文件内容");

        var onlyWin = new[] { new HostsEntry("127.0.0.2", "win.uu.163.com", "UU 加速器 SNI 修复") };
        string shrunk = HostsFile.ApplyBlock(second, HostsBlocks.SniFix, onlyWin);

        Assert.AreEqual(1, HostsFile.ExtractBlockEntries(shrunk, HostsBlocks.SniFix).Count, "旧规则应被整体替换而不是叠加");
        Assert.IsFalse(shrunk.Contains("dns.qq.com", StringComparison.Ordinal), "取消的分组域名必须从托管块中消失");
    }
}

