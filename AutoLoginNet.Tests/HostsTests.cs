using AutoLoginNet.Configuration;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Hosts;
using AutoLoginNet.Windows;
using System.Text;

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
        Assert.IsTrue(entry.IsValidIp);

        var ipv4 = new HostsEntry("219.229.232.50", "jxust.edu.cn");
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

    /// <summary>原文末尾没有换行时，写入不能凭空补一个；删除后必须逐字节回到原文。</summary>
    [TestMethod]
    public void ApplyAndRemoveManagedBlock_PreserveFileWithoutTrailingNewline()
    {
        const string original = "127.0.0.1 localhost";
        string newline = HostsFile.DetectNewline(original);

        string applied = HostsFile.ApplyBlock(original, HostsBlocks.Campus, Defaults());

        Assert.IsTrue(
            applied.StartsWith(original + newline, StringComparison.Ordinal),
            "块必须另起一行，不能粘在最后一行后面");
        Assert.IsFalse(applied.EndsWith(newline, StringComparison.Ordinal), "原文没有结尾换行，写入后也不应有");
        Assert.AreEqual(original, HostsFile.RemoveBlock(applied, HostsBlocks.Campus), "删除后应逐字节回到原文");
    }

    /// <summary>块之外的空白与空行必须原样保留，不能被重排或裁掉。</summary>
    [TestMethod]
    public void ApplyAndRemoveManagedBlock_KeepSurroundingWhitespaceExactly()
    {
        const string original = "127.0.0.1 localhost\r\n\r\n192.168.1.10 nas.local\r\n\r\n\r\n";

        string applied = HostsFile.ApplyBlock(original, HostsBlocks.Campus, Defaults());

        Assert.IsTrue(applied.StartsWith(original, StringComparison.Ordinal), "块应追加在原文之后，原文不能被裁剪或重排");
        Assert.AreEqual(original, HostsFile.RemoveBlock(applied, HostsBlocks.Campus), "删除托管块后必须与原内容逐字节一致");
    }

    /// <summary>LF 风格的 hosts 不能被整份改写成 CRLF：块内用文件自身换行，块外一个字节都不动。</summary>
    [TestMethod]
    public void ApplyManagedBlock_LfFileKeepsLfNewlines()
    {
        const string original = "127.0.0.1 localhost\n\n192.168.1.10 nas.local\n";

        string applied = HostsFile.ApplyBlock(original, HostsBlocks.Campus, Defaults());

        Assert.IsFalse(applied.Contains("\r\n", StringComparison.Ordinal), "LF 文件里不应出现 CRLF");
        Assert.IsTrue(applied.StartsWith(original, StringComparison.Ordinal));
        Assert.AreEqual(original, HostsFile.RemoveBlock(applied, HostsBlocks.Campus));
    }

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

    [TestMethod]
    public void ManagedBlockMarkers_AreAsciiOnly()
    {
        // 非 ASCII 标记在 Latin1 回退写回时会被 best-fit 成别的 ASCII 字符，程序会认不出自己写的块
        void AssertAscii(string marker)
            => Assert.IsTrue(marker.All(c => c < 128), $"托管块标记必须全 ASCII：{marker}");

        AssertAscii(HostsBlocks.CampusBeginMarker);
        AssertAscii(HostsBlocks.CampusEndMarker);
        AssertAscii(HostsBlocks.SniFixBeginMarker);
        AssertAscii(HostsBlocks.SniFixEndMarker);
    }

    [TestMethod]
    public void LegacyMarkers_AreRecognizedAsManagedBlockSentinels()
    {
        Assert.IsTrue(HostsBlocks.IsBeginMarker(HostsBlocks.LegacyCampusBeginMarker));
        Assert.IsTrue(HostsBlocks.IsBeginMarker(HostsBlocks.LegacySniFixBeginMarker));
        Assert.IsTrue(HostsBlocks.IsEndMarker(HostsBlocks.LegacyCampusEndMarker));
        Assert.IsTrue(HostsBlocks.IsEndMarker(HostsBlocks.LegacySniFixEndMarker));
        Assert.IsFalse(HostsBlocks.IsBeginMarker(HostsBlocks.CampusEndMarker), "结束标记不能被当成起始标记");
        Assert.IsFalse(HostsBlocks.IsEndMarker("127.0.0.1 localhost"));
    }

    [TestMethod]
    public void ParseUserEntries_SkipsLegacyChineseBlock()
    {
        string content = "127.0.0.1 localhost\r\n"
            + HostsBlocks.LegacyCampusBeginMarker + "\r\n"
            + "10.16.17.37 jw.jxust.edu.cn\r\n"
            + HostsBlocks.LegacyCampusEndMarker + "\r\n"
            + "192.168.1.10 nas.local\r\n";

        List<HostsEntry> user = HostsFile.ParseUserEntries(content);

        Assert.AreEqual(2, user.Count, "旧版中文标记块内的条目不应算作用户条目");
        Assert.IsTrue(user.Any(e => e.HostName == "nas.local"));
    }

    [TestMethod]
    public void TryApplyBlock_MigratesLegacyChineseMarkers()
    {
        string legacy = "127.0.0.1 localhost\r\n"
            + HostsBlocks.LegacyCampusBeginMarker + "\r\n"
            + "1.2.3.4 stale.jxust.edu.cn\r\n"
            + HostsBlocks.LegacyCampusEndMarker + "\r\n";

        bool applied = HostsFile.TryApplyBlock(legacy, HostsBlocks.Campus, Defaults(), out string updated);

        Assert.IsTrue(applied);
        Assert.IsFalse(updated.Contains(HostsBlocks.LegacyCampusBeginMarker, StringComparison.Ordinal), "旧版起始标记应被迁移掉");
        Assert.IsFalse(updated.Contains(HostsBlocks.LegacyCampusEndMarker, StringComparison.Ordinal), "旧版结束标记应被迁移掉");
        Assert.IsTrue(updated.Contains(HostsBlocks.CampusBeginMarker, StringComparison.Ordinal), "应写入新的 ASCII 起始标记");
        Assert.IsTrue(updated.Contains(HostsBlocks.CampusEndMarker, StringComparison.Ordinal), "应写入新的 ASCII 结束标记");
        Assert.IsFalse(updated.Contains("stale.jxust.edu.cn", StringComparison.Ordinal), "旧块内的规则应被整体替换");
        Assert.IsTrue(updated.Contains("127.0.0.1 localhost", StringComparison.Ordinal), "用户条目必须保留");
    }

    /// <summary>旧版块前没有分隔行：删除时不能吃掉用户最后一行的行尾换行。</summary>
    [TestMethod]
    public void RemoveManagedBlock_LegacyBlockKeepsUserTrailingNewline()
    {
        string legacy = "127.0.0.1 localhost\r\n"
            + HostsBlocks.LegacyCampusBeginMarker + "\r\n"
            + "10.16.17.37 jw.jxust.edu.cn\r\n"
            + HostsBlocks.LegacyCampusEndMarker + "\r\n";

        string restored = HostsFile.RemoveBlock(legacy, HostsBlocks.Campus);

        Assert.AreEqual("127.0.0.1 localhost\r\n", restored, "旧版块前没有分隔行，回退换行会吃掉用户最后一行的行尾");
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
        await File.WriteAllTextAsync(hostsPath, "# user comment\r\n127.0.0.1 localhost\r\n");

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

        byte[] appliedBytes = await File.ReadAllBytesAsync(hostsPath);
        Assert.IsTrue(appliedBytes.All(b => b < 0x80), "托管块条目只写 ASCII 的 IP 与域名，不得引入中文注释或 BOM");
        string content = Encoding.ASCII.GetString(appliedBytes);
        Assert.IsTrue(content.Contains("127.0.0.1 localhost", StringComparison.Ordinal), "用户条目必须保留");
        Assert.IsTrue(content.Contains("jw.jxust.edu.cn", StringComparison.Ordinal));
        Assert.IsTrue(content.Contains("2001:250:6c0b:6010::10:50", StringComparison.Ordinal), "IPv6 规则也要写入");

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
    public async Task Apply_LegacyChineseManagedBlock_RewritesAsciiAndDropsBom()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        var options = new AppOptions();
        options.Normalize();
        var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath, dir.Path);

        // 复现旧版故障状态：带 BOM 的 ASCII 原文 + 行尾含中文注释的托管块，系统解析器忽略该块。
        string legacy = "# user comment\r\n127.0.0.1 localhost\r\n\r\n"
            + HostsBlocks.CampusBeginMarker + "\r\n"
            + "10.16.17.37 jw.jxust.edu.cn # 教务系统\r\n"
            + HostsBlocks.CampusEndMarker + "\r\n";
        byte[] bom = { 0xEF, 0xBB, 0xBF };
        await File.WriteAllBytesAsync(hostsPath, [.. bom, .. Encoding.UTF8.GetBytes(legacy)]);

        HostsApplyResult applied = await service.ApplyAsync();

        Assert.IsTrue(applied.Success, applied.Message);
        byte[] after = await File.ReadAllBytesAsync(hostsPath);
        Assert.IsTrue(after.All(b => b < 0x80), "重写后的托管块不得残留中文注释或 BOM");
        string content = Encoding.ASCII.GetString(after);
        Assert.IsTrue(content.Contains("127.0.0.1 localhost\r\n", StringComparison.Ordinal), "用户原有条目必须保留");
        Assert.IsTrue(content.Contains("jw.jxust.edu.cn\r\n", StringComparison.Ordinal), "托管项应改为无注释的纯 ASCII 行");
        Assert.IsFalse(content.Contains("教务系统", StringComparison.Ordinal));
        Assert.IsFalse(string.IsNullOrEmpty(applied.BackupPath), "重写前必须留下备份");

        HostsApplyResult second = await service.ApplyAsync();
        Assert.AreEqual(string.Empty, second.BackupPath, "重写后重复应用不应再重写");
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
    public async Task Apply_WhenBackupCannotBeCreated_LeavesHostsUntouched()
    {
        // 原地截断写入没有备份就等于不可回滚，因此备份失败必须中止本次写入
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        const string original = "# 用户条目\r\n127.0.0.1 localhost\r\n";
        await File.WriteAllTextAsync(hostsPath, original);

        // 用普通文件占住备份目录的位置，使备份目录无法创建
        string blocker = dir.File("blocked");
        await File.WriteAllTextAsync(blocker, "占位");
        string unwritableBackupDirectory = Path.Combine(blocker, "Backup");

        var service = new WindowsHostsFileService(
            new AppOptions(),
            new RecordingLogService(),
            hostsPath,
            unwritableBackupDirectory);

        HostsApplyResult result = await service.ApplyAsync();

        Assert.IsFalse(result.Success, "备份失败时必须放弃写入");
        Assert.AreEqual(original, await File.ReadAllTextAsync(hostsPath), "备份失败时不得改动 hosts");
    }

    [TestMethod]
    public async Task Apply_WhenHostsIsReadOnly_ReportsFailureWithoutCorruptingFile()
    {
        // 写入失败（含回滚也失败）时，至少不能把文件留成半截
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        const string original = "# 用户条目\r\n127.0.0.1 localhost\r\n";
        await File.WriteAllTextAsync(hostsPath, original);

        var service = new WindowsHostsFileService(new AppOptions(), new RecordingLogService(), hostsPath, dir.Path);

        FileAttributes attributes = File.GetAttributes(hostsPath);
        File.SetAttributes(hostsPath, attributes | FileAttributes.ReadOnly);
        try
        {
            HostsApplyResult result = await service.ApplyAsync();

            Assert.IsFalse(result.Success, "只读 hosts 的写入必须失败");
            Assert.AreEqual(original, await File.ReadAllTextAsync(hostsPath), "失败时不得留下半截内容");
        }
        finally
        {
            File.SetAttributes(hostsPath, attributes);
        }
    }

    [TestMethod]
    public async Task Restore_OnLfHosts_KeepsLfLineEndings()
    {
        // 删除托管块不能重排全文：否则 LF 风格的 hosts 会被整份改写成 CRLF
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        await File.WriteAllTextAsync(hostsPath, "# 用户条目\n127.0.0.1 localhost\n");

        var service = new WindowsHostsFileService(new AppOptions(), new RecordingLogService(), hostsPath, dir.Path);
        HostsApplyResult applied = await service.ApplyAsync();
        Assert.IsTrue(applied.Success, applied.Message);

        HostsApplyResult restored = await service.RestoreAsync();
        Assert.IsTrue(restored.Success, restored.Message);

        string content = await File.ReadAllTextAsync(hostsPath);
        Assert.IsFalse(content.Contains("\r\n", StringComparison.Ordinal), "LF 风格的 hosts 不应被改写成 CRLF");
        Assert.IsTrue(content.Contains("127.0.0.1 localhost", StringComparison.Ordinal), "用户条目必须保留");
    }

    /// <summary>
    /// 托管块缺少结束标记且存在备份时只记 Warning：自动恢复会改写用户文件，风险高于收益。
    /// </summary>
    [TestMethod]
    public async Task GetStatusInfo_TruncatedHostsWithBackup_LogsWarningWithoutRewriting()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        string truncated = HostsBlocks.CampusBeginMarker + "\r\n10.16.17.37 jw.jxust.edu.cn\r\n";
        await File.WriteAllTextAsync(hostsPath, truncated);
        await File.WriteAllTextAsync(dir.File("hosts.backup.20260101-000000.txt"), "127.0.0.1 localhost\r\n");

        var log = new RecordingLogService();
        var service = new WindowsHostsFileService(new AppOptions(), log, hostsPath, dir.Path);

        await service.GetStatusInfoAsync();

        Assert.IsTrue(log.Contains("疑似被外部截断", LogLevel.Warning), "半截 hosts 且存在备份时必须记 Warning 供诊断");
        Assert.AreEqual(truncated, await File.ReadAllTextAsync(hostsPath), "只记日志，不得自动改写用户文件");
    }


    [TestMethod]
    public async Task Apply_ReplacesAtomically_WithoutTempFileNextToHosts()
    {
        // 回归两条约束：
        // 1) 同目录改名会被安全软件 HIPS 驱动拦成 Access denied（火绒实测），所以宿主目录里
        //    不允许出现任何临时文件——临时文件必须落在备份目录。
        // 2) 写入必须走「先写临时文件再改名覆盖」：原地截断写入在进程被杀或掉电时
        //    会把系统 hosts 留成 0 字节，而程序刻意不做自动恢复。
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        string backupDir = Path.Combine(dir.Path, "backup");
        Directory.CreateDirectory(backupDir);
        await File.WriteAllTextAsync(hostsPath, "# 用户条目\r\n127.0.0.1 localhost\r\n");

        var options = new AppOptions();
        options.Normalize();
        var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath, backupDir);

        HostsApplyResult applied = await service.ApplyAsync();
        Assert.IsTrue(applied.Success, applied.Message);

        Assert.IsFalse(File.Exists(hostsPath + ".aln.tmp"), "不应再产生同目录临时文件");
        Assert.IsFalse(
            Directory.EnumerateFiles(Path.GetDirectoryName(hostsPath)!, "*.tmp").Any(),
            "宿主目录里不允许留下任何临时文件");
        Assert.IsFalse(
            Directory.EnumerateFiles(backupDir, "*.tmp").Any(),
            "替换成功后临时文件应已被改名为目标，不应残留");
        Assert.IsTrue((await File.ReadAllTextAsync(hostsPath)).Contains("jw.jxust.edu.cn", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Apply_PreservesHostsFileAttributes()
    {
        // ReplaceFile 会沿用被替换 hosts 的属性；若退回备份目录临时文件的改名覆盖，Hidden 等属性会丢失。
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        string backupDir = Path.Combine(dir.Path, "backup");
        Directory.CreateDirectory(backupDir);
        await File.WriteAllTextAsync(hostsPath, "# 用户条目\r\n127.0.0.1 localhost\r\n");

        FileAttributes originalAttributes = File.GetAttributes(hostsPath);
        File.SetAttributes(hostsPath, originalAttributes | FileAttributes.Hidden);
        try
        {
            var options = new AppOptions();
            options.Normalize();
            var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath, backupDir);

            HostsApplyResult applied = await service.ApplyAsync();

            Assert.IsTrue(applied.Success, applied.Message);
            Assert.IsTrue(
                File.GetAttributes(hostsPath).HasFlag(FileAttributes.Hidden),
                "替换 hosts 后应保留目标原有属性，不能继承备份目录临时文件的属性");
        }
        finally
        {
            if (File.Exists(hostsPath))
            {
                File.SetAttributes(hostsPath, originalAttributes);
            }
        }
    }

    [TestMethod]
    public async Task Apply_WhenReplaceFails_LeavesOriginalHostsIntact()
    {
        // 原子替换的核心保证：替换动作失败时 hosts 必须保持完整的原内容。
        // 旧的原地截断实现在这一步之前就已经把文件清空了，失败后只剩 0 字节。
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        string backupDir = Path.Combine(dir.Path, "backup");
        Directory.CreateDirectory(backupDir);

        const string original = "# 用户条目\r\n127.0.0.1 localhost\r\n";
        await File.WriteAllTextAsync(hostsPath, original);

        var options = new AppOptions();
        options.Normalize();
        var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath, backupDir);

        // 独占锁住目标文件：改名覆盖会失败，但写入前的临时文件已经完整落盘
        using (new FileStream(hostsPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            HostsApplyResult result = await service.ApplyAsync();

            Assert.IsFalse(result.Success, "目标被独占锁定时替换必须失败");
        }

        Assert.AreEqual(
            original,
            await File.ReadAllTextAsync(hostsPath),
            "替换失败后 hosts 必须仍是完整的原内容，不能被截断");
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

    /// <summary>写闸等待期间取消必须走 Failure 结果，不能让 OperationCanceledException 穿透。</summary>
    [TestMethod]
    public async Task WriteOperations_PreCanceledToken_ReturnFailureInsteadOfThrowing()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        await File.WriteAllTextAsync(hostsPath, "127.0.0.1 localhost\r\n");

        var service = new WindowsHostsFileService(new AppOptions(), new RecordingLogService(), hostsPath, dir.Path);

        HostsApplyResult applied = await service.ApplyAsync(new CancellationToken(canceled: true));
        HostsApplyResult restored = await service.RestoreFromBackupAsync(
            "hosts.backup.20260101-000000.txt",
            new CancellationToken(canceled: true));

        Assert.IsFalse(applied.Success, "写入等待写锁时取消必须返回 Failure");
        Assert.IsFalse(restored.Success, "还原等待写锁时取消必须返回 Failure");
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
    public async Task ListBackups_ReturnsNewestFirst()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        await File.WriteAllTextAsync(hostsPath, "# 用户条目\r\n127.0.0.1 localhost\r\n");

        string backupDir = Path.Combine(dir.Path, "Backup");
        Directory.CreateDirectory(backupDir);
        await File.WriteAllBytesAsync(Path.Combine(backupDir, "hosts.backup.20260101-120000.txt"), Encoding.ASCII.GetBytes("old"));
        await File.WriteAllBytesAsync(Path.Combine(backupDir, "hosts.backup.20260102-120000.txt"), Encoding.ASCII.GetBytes("new"));

        var options = new AppOptions();
        options.Normalize();
        var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath, backupDir);

        IReadOnlyList<HostsBackupInfo> backups = service.ListBackups();

        Assert.AreEqual(2, backups.Count);
        Assert.IsTrue(
            backups[0].FilePath.EndsWith("hosts.backup.20260102-120000.txt", StringComparison.Ordinal),
            "最新备份应排在最前");
        Assert.AreEqual(new DateTime(2026, 1, 2, 12, 0, 0), backups[0].CreatedAt.DateTime, "备份时间应取自文件名");
    }

    [TestMethod]
    public async Task RestoreFromBackup_ReplacesHostsWithBackupBytes()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        string backupDir = Path.Combine(dir.Path, "Backup");
        Directory.CreateDirectory(backupDir);
        await File.WriteAllTextAsync(hostsPath, "# 用户条目\r\n127.0.0.1 localhost\r\n");

        var options = new AppOptions();
        options.Normalize();
        var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath, backupDir);

        // 先注入一次，产生备份（备份内容 = 注入前的用户原文）
        HostsApplyResult applied = await service.ApplyAsync();
        Assert.IsTrue(applied.Success, applied.Message);
        IReadOnlyList<HostsBackupInfo> backups = service.ListBackups();
        Assert.AreEqual(1, backups.Count, "首次注入应产生一份备份");
        byte[] originalBytes = await File.ReadAllBytesAsync(backups[0].FilePath);

        // 再移除托管块，使 hosts 与备份内容不同
        HostsApplyResult removed = await service.RestoreAsync();
        Assert.IsTrue(removed.Success, removed.Message);

        // 从备份还原
        HostsApplyResult restored = await service.RestoreFromBackupAsync(backups[0].FilePath);

        Assert.IsTrue(restored.Success, restored.Message);
        CollectionAssert.AreEqual(
            originalBytes,
            await File.ReadAllBytesAsync(hostsPath),
            "hosts 应恢复为备份的原始字节");
        Assert.IsFalse(string.IsNullOrEmpty(restored.BackupPath), "还原前应自动备份当前内容");
        Assert.IsTrue(
            Directory.GetFiles(backupDir, "hosts.backup.*.txt").Length >= 2,
            "应新增一份还原前备份");
    }

    [TestMethod]
    public async Task RestoreFromBackup_RejectsPathOutsideBackupDirectory()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        await File.WriteAllTextAsync(hostsPath, "127.0.0.1 localhost\r\n");

        var options = new AppOptions();
        options.Normalize();
        var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath, Path.Combine(dir.Path, "Backup"));

        HostsApplyResult result = await service.RestoreFromBackupAsync(hostsPath);

        Assert.IsFalse(result.Success, "备份目录外的路径必须被拒绝");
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
        await File.WriteAllTextAsync(hostsPath, "# user comment\r\n127.0.0.1 localhost\r\n");

        var service = new WindowsHostsFileService(new AppOptions(), new RecordingLogService(), hostsPath, dir.Path);

        HostsApplyResult firstApply = await service.ApplyAsync();
        Assert.IsTrue(firstApply.Success, firstApply.Message);
        await service.RestoreAsync();
        HostsApplyResult secondApply = await service.ApplyAsync();

        Assert.IsTrue(secondApply.Success, secondApply.Message);
        Assert.AreEqual(firstApply.BackupPath, secondApply.BackupPath, "内容相同的备份应复用，而不是再写一份");
        Assert.AreEqual(2, Directory.GetFiles(dir.Path, "hosts.backup.*.txt").Length, "只有原文与注入后内容两份备份");
    }

    [TestMethod]
    public async Task Apply_NonUtf8Hosts_PreservesUserCommentBytes()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");

        // 模拟记事本按 ANSI/GBK 保存的 hosts：中文注释是 GBK 字节，不是合法 UTF-8。
        // 直接写字节数组，不依赖 CodePages 编码提供程序（net10 默认不再内置）。
        byte[] gbkComment =
        [
            0x23, 0x20,                                     // "# "
            0xD3, 0xC3, 0xBB, 0xA7, 0xD7, 0xA2, 0xCA, 0xCD, // 用户注释
            0xA3, 0xBA,                                     // 全角冒号
            0xBD, 0xCC, 0xCE, 0xF1, 0xCF, 0xB5, 0xCD, 0xB3, // 教务系统
            0x0D, 0x0A,
        ];
        byte[] original = [.. gbkComment, .. Encoding.ASCII.GetBytes("127.0.0.1 localhost\r\n")];
        await File.WriteAllBytesAsync(hostsPath, original);

        var options = new AppOptions();
        options.Normalize();
        var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath, dir.Path);

        HostsApplyResult applied = await service.ApplyAsync();

        Assert.IsTrue(applied.Success, applied.Message);

        byte[] after = await File.ReadAllBytesAsync(hostsPath);

        // 旧实现用 UTF-8 + 替换回退读取，非 UTF-8 字节会变成 U+FFFD（EF BF BD）再写回，原字节永久丢失
        Assert.IsTrue(
            ContainsBytes(after, gbkComment),
            "非 UTF-8 的用户注释字节必须原样保留，不能被改写成替换字符");
        Assert.IsFalse(
            ContainsBytes(after, new byte[] { 0xEF, 0xBF, 0xBD }),
            "hosts 中不应出现 UTF-8 替换字符");
        Assert.IsTrue(
            ContainsBytes(after, Encoding.ASCII.GetBytes(HostsBlocks.CampusBeginMarker)),
            "托管块应正常写入");

        // 备份保存原始字节，才能做到字节级回滚
        Assert.IsFalse(string.IsNullOrEmpty(applied.BackupPath), "写入前必须留下备份");
        CollectionAssert.AreEqual(
            original,
            await File.ReadAllBytesAsync(applied.BackupPath),
            "备份必须与写入前的原始字节完全一致");

        // 重复应用应判定为「内容没有变化」：Latin1 回退时托管块注释会被归一化成 '?'，
        // 不能让每次点击都重写整个文件。
        HostsApplyResult second = await service.ApplyAsync();
        Assert.IsTrue(second.Success, second.Message);
        Assert.AreEqual(HostsState.Applied, second.State);
        Assert.AreEqual(string.Empty, second.BackupPath, "内容未变化时不应重写或新增备份");
        CollectionAssert.AreEqual(after, await File.ReadAllBytesAsync(hostsPath), "重复应用不应改变文件字节");
    }

    [TestMethod]
    public async Task Apply_Utf8BomHosts_KeepsSingleBom()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        byte[] bom = { 0xEF, 0xBB, 0xBF };
        await File.WriteAllBytesAsync(
            hostsPath,
            [.. bom, .. Encoding.UTF8.GetBytes("# 用户条目\r\n127.0.0.1 localhost\r\n")]);

        var service = new WindowsHostsFileService(new AppOptions(), new RecordingLogService(), hostsPath, dir.Path);
        HostsApplyResult applied = await service.ApplyAsync();

        Assert.IsTrue(applied.Success, applied.Message);

        byte[] after = await File.ReadAllBytesAsync(hostsPath);
        bool hasBom = after.Length >= 3 && after[0] == 0xEF && after[1] == 0xBB && after[2] == 0xBF;
        bool hasDoubleBom = after.Length >= 6 && after[3] == 0xEF && after[4] == 0xBB && after[5] == 0xBF;
        Assert.IsTrue(hasBom, "原文件带 UTF-8 BOM 时写回应保留 BOM");
        Assert.IsFalse(hasDoubleBom, "BOM 只能有一个，不能重复写入");
        Assert.IsTrue(
            Encoding.UTF8.GetString(after).Contains(HostsBlocks.CampusBeginMarker, StringComparison.Ordinal),
            "托管块应正常写入");
    }

    [TestMethod]
    public async Task Apply_WithLegacyChineseMarkers_MigratesToAsciiMarkers()
    {
        using var dir = new TempDirectory();
        string hostsPath = dir.File("hosts");
        string legacy = "# 用户条目\r\n127.0.0.1 localhost\r\n"
            + HostsBlocks.LegacyCampusBeginMarker + "\r\n"
            + "1.2.3.4 stale.jxust.edu.cn # 旧规则\r\n"
            + HostsBlocks.LegacyCampusEndMarker + "\r\n";
        await File.WriteAllTextAsync(hostsPath, legacy);

        var options = new AppOptions();
        options.Normalize();
        var service = new WindowsHostsFileService(options, new RecordingLogService(), hostsPath, dir.Path);

        // 旧版中文标记块必须被当成托管块识别，不能当成用户内容（否则会重复追加新块）
        (HostsState before, _) = await service.GetBlockStateAsync(HostsBlocks.Campus, service.DefaultEntries);
        Assert.AreEqual(HostsState.Outdated, before, "旧版中文标记块应被识别为托管块，内容与当前配置不一致");

        HostsApplyResult applied = await service.ApplyAsync();
        Assert.IsTrue(applied.Success, applied.Message);

        string after = await File.ReadAllTextAsync(hostsPath);
        Assert.IsFalse(after.Contains(HostsBlocks.LegacyCampusBeginMarker, StringComparison.Ordinal), "旧版起始标记应被迁移掉");
        Assert.IsFalse(after.Contains(HostsBlocks.LegacyCampusEndMarker, StringComparison.Ordinal), "旧版结束标记应被迁移掉");
        Assert.IsTrue(after.Contains(HostsBlocks.CampusBeginMarker, StringComparison.Ordinal), "应写入新的 ASCII 起始标记");
        Assert.IsTrue(after.Contains(HostsBlocks.CampusEndMarker, StringComparison.Ordinal), "应写入新的 ASCII 结束标记");
        Assert.AreEqual(1, after.Split(HostsBlocks.CampusBeginMarker).Length - 1, "迁移后托管块只能有一个");
        Assert.IsFalse(after.Contains("stale.jxust.edu.cn", StringComparison.Ordinal), "旧块内的规则应被整体替换");
        Assert.IsTrue(after.Contains("jw.jxust.edu.cn", StringComparison.Ordinal), "应写入当前配置的规则");
        Assert.IsTrue(after.Contains("127.0.0.1 localhost", StringComparison.Ordinal), "用户条目必须保留");
    }

    /// <summary>在字节序列里查找另一段字节序列（测试用，避免依赖 Span 扩展方法）。</summary>
    private static bool ContainsBytes(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0)
        {
            return true;
        }

        for (int i = 0; i + needle.Length <= haystack.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return true;
            }
        }

        return false;
    }
}

[TestClass]
public sealed class DefaultHostsEntriesTests
{
    [TestMethod]
    public void Defaults_ContainRequestedJxustMappings()
    {
        List<HostsEntry> entries = HostsOptions.CreateDefaultEntries();

        // 用户提供的 17 条规则（jxust.edu.cn 同时有 IPv4 与 IPv6 两条）
        Assert.AreEqual(17, entries.Count);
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
        AssertMapping("10.16.11.11", "drcom.jxust.edu.cn");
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
        Assert.AreEqual(
            HostsOptions.CreateDefaultEntries().Count - 2,
            persisted.Count,
            "前置条件：持久化配置里没有那两条测速规则");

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
