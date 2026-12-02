using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using AutoLoginNet.Configuration.Yaml;
using AutoLoginNet.Network;

namespace AutoLoginNet.Diagnostics;

/// <summary>诊断包导出结果。</summary>
/// <param name="Succeeded">是否成功生成。</param>
/// <param name="FilePath">成功时为 zip 完整路径，失败时为 null。</param>
/// <param name="Message">给界面展示的说明。</param>
public sealed record DiagnosticsBundleResult(bool Succeeded, string? FilePath, string Message)
{
    /// <summary>成功结果。</summary>
    public static DiagnosticsBundleResult Success(string filePath)
        => new(true, filePath, $"诊断包已导出：{filePath}");

    /// <summary>失败结果。</summary>
    public static DiagnosticsBundleResult Failure(string message) => new(false, null, message);
}

/// <summary>
/// 一键诊断包导出：把环境信息、日志尾部、配置原文（已脱敏）、网络快照与配置体检汇总
/// 打包成一个 zip，便于用户回传排查问题。
/// 所有依赖（日志、配置、探测、网卡、版本、目录）都由构造函数注入，
/// 不直接读静态的 AppPaths，便于在测试中构造可控场景。
/// 除调用方取消外，任何异常都转换为失败的返回值，不向调用方抛出。
/// </summary>
public sealed class DiagnosticsBundleService
{
    /// <summary>日志文件最多导出的条数。</summary>
    private const int MaxLogEntries = 2000;

    /// <summary>不带 BOM 的 UTF-8：zip 内文本统一无 BOM，避免部分编辑器把 BOM 显示成乱码。</summary>
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly ILogService _log;
    private readonly ISettingsService _settings;
    private readonly INetworkDetector _networkDetector;
    private readonly INetworkAdapterResolver _adapterResolver;
    private readonly string _version;
    private readonly string _dataDirectory;
    private readonly string? _logDirectory;

    public DiagnosticsBundleService(
        ILogService log,
        ISettingsService settings,
        INetworkDetector networkDetector,
        INetworkAdapterResolver adapterResolver,
        string version,
        string dataDirectory,
        string? logDirectory)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _networkDetector = networkDetector ?? throw new ArgumentNullException(nameof(networkDetector));
        _adapterResolver = adapterResolver ?? throw new ArgumentNullException(nameof(adapterResolver));
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);

        _version = string.IsNullOrWhiteSpace(version) ? "未知" : version.Trim();
        _dataDirectory = dataDirectory;
        _logDirectory = logDirectory;
    }

    /// <summary>
    /// 在 <paramref name="outputDirectory"/> 下生成诊断包，文件名精确到秒；
    /// 同名文件已存在时追加 -2、-3 后缀，绝不覆盖已有诊断包。
    /// </summary>
    public async Task<DiagnosticsBundleResult> CreateAsync(
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            return DiagnosticsBundleResult.Failure("导出目录不能为空。");
        }

        string? filePath = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 先探测网络再建文件：取消发生在探测阶段时不会留下半成品 zip
            string networkText = await BuildNetworkTextAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            DateTimeOffset generatedAt = DateTimeOffset.Now;
            Directory.CreateDirectory(outputDirectory);
            filePath = ResolveFilePath(outputDirectory, generatedAt);

            using (var stream = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                WriteEntry(archive, "environment.txt", generatedAt, BuildEnvironmentText(generatedAt));
                WriteEntry(archive, "logs.txt", generatedAt, BuildLogsText());
                WriteConfigEntries(archive, generatedAt);
                WriteEntry(archive, "network.txt", generatedAt, networkText);
                WriteEntry(archive, "summary.txt", generatedAt, BuildSummaryText());
            }

            return DiagnosticsBundleResult.Success(filePath);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryDelete(filePath);
            throw;
        }
        catch (Exception ex)
        {
            TryDelete(filePath);
            return DiagnosticsBundleResult.Failure($"生成诊断包失败：{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>环境信息：版本、系统位数、目录与时间。</summary>
    private string BuildEnvironmentText(DateTimeOffset now)
    {
        string logDirectory = string.IsNullOrWhiteSpace(_logDirectory) ? "（未配置）" : _logDirectory;
        var lines = new List<string>
        {
            $"应用版本：{_version}",
            $"操作系统：{Environment.OSVersion.VersionString}",
            $"64 位操作系统：{YesNo(Environment.Is64BitOperatingSystem)}",
            $"64 位进程：{YesNo(Environment.Is64BitProcess)}",
            $"进程架构：{RuntimeInformation.ProcessArchitecture}",
            $"数据目录：{_dataDirectory}",
            $"日志目录：{logDirectory}",
            string.Create(CultureInfo.InvariantCulture, $"当前时间：{now:yyyy-MM-dd HH:mm:ss zzz}"),
            string.Create(CultureInfo.InvariantCulture, $"时区：{TimeZoneInfo.Local.Id}（UTC{now:zzz}）"),
        };

        return string.Join("\n", lines) + "\n";
    }

    /// <summary>日志尾部：合并磁盘与内存里的最近日志，按展示文本去重后取最后 2000 条。</summary>
    private string BuildLogsText()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var merged = new List<LogEntry>();

        foreach (LogEntry entry in _log.ReadFromDisk(MaxLogEntries))
        {
            if (seen.Add(entry.ToDisplayString()))
            {
                merged.Add(entry);
            }
        }

        foreach (LogEntry entry in _log.GetRecent())
        {
            if (seen.Add(entry.ToDisplayString()))
            {
                merged.Add(entry);
            }
        }

        int start = Math.Max(0, merged.Count - MaxLogEntries);
        var builder = new StringBuilder();
        for (int i = start; i < merged.Count; i++)
        {
            builder.Append(merged[i].ToDisplayString()).Append('\n');
        }

        return builder.Length == 0 ? "（暂无日志记录）\n" : builder.ToString();
    }

    /// <summary>六个配置文件的原文，放进 config 目录（统一在 WriteEntry 里脱敏）。</summary>
    private void WriteConfigEntries(ZipArchive archive, DateTimeOffset generatedAt)
    {
        foreach (string path in _settings.FilePaths)
        {
            string? fileName = Path.GetFileName(path);
            if (string.IsNullOrEmpty(fileName))
            {
                continue;
            }

            string text;
            try
            {
                text = File.Exists(path)
                    ? NormalizeNewLines(File.ReadAllText(path))
                    : "（文件不存在）\n";
            }
            catch (Exception ex)
            {
                text = $"（读取失败：{ex.GetType().Name}: {ex.Message}）\n";
            }

            WriteEntry(archive, "config/" + fileName, generatedAt, text);
        }
    }

    /// <summary>网络快照与网卡列表；两步各自失败只写说明，不影响导出。</summary>
    private async Task<string> BuildNetworkTextAsync(CancellationToken cancellationToken)
    {
        var lines = new List<string>();

        try
        {
            NetworkSnapshot snapshot = await _networkDetector
                .DetectAsync(cancellationToken)
                .ConfigureAwait(false);

            lines.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"探测时间：{snapshot.CheckedAt:yyyy-MM-dd HH:mm:ss zzz}"));
            lines.Add($"认证需求：{DescribeRequirement(snapshot.Requirement)}");
            lines.Add($"结论：{snapshot.Conclusion}");
            lines.Add(DescribeProbe("校园网认证服务器", snapshot.Campus));
            lines.Add(DescribeProbe("外网", snapshot.External));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            lines.Add($"网络探测失败：{ex.GetType().Name}: {ex.Message}");
        }

        lines.Add(string.Empty);
        lines.Add("网卡列表：");

        try
        {
            IReadOnlyList<AdapterInfo> adapters = _adapterResolver.ListAdapters();
            if (adapters.Count == 0)
            {
                lines.Add("  （没有可用的上网网卡）");
            }
            else
            {
                foreach (AdapterInfo adapter in adapters)
                {
                    lines.Add($"  [{adapter.Index}] {adapter.Name} · {adapter.IPv4Address}");
                }
            }
        }
        catch (Exception ex)
        {
            lines.Add($"  网卡列表读取失败：{ex.GetType().Name}: {ex.Message}");
        }

        return string.Join("\n", lines) + "\n";
    }

    /// <summary>配置体检占位：只报告配置读取状态与文件是否存在。</summary>
    private string BuildSummaryText()
    {
        var lines = new List<string>
        {
            $"配置文件数量：{_settings.FilePaths.Count}",
            $"配置目录：{_settings.DirectoryPath}",
            _settings.LoadFailed ? "配置读取：失败（已回退默认值）" : "配置读取：正常",
        };

        if (_settings.LoadFailed)
        {
            lines.Add($"失败原因：{_settings.LoadErrorDetail ?? "未提供原因"}");
        }

        lines.Add(string.Empty);
        lines.Add("配置文件状态：");
        foreach (string path in _settings.FilePaths)
        {
            lines.Add($"  {Path.GetFileName(path)}：{(File.Exists(path) ? "存在" : "缺失")}");
        }

        lines.Add(string.Empty);
        lines.Add("说明：详细配置体检（端口、DNS、hosts、SNI 等）待配置校验功能实现后补充。");
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>写入一个文本条目：UTF-8 无 BOM、LF 行尾、首部带生成时间；正文统一脱敏。</summary>
    private static void WriteEntry(
        ZipArchive archive,
        string entryName,
        DateTimeOffset generatedAt,
        string content)
    {
        // 只在这里脱敏：日志、配置、网络快照、环境与汇总都走同一入口，
        // 新增条目不会因为忘了调用 Redact 而把凭据带进诊断包
        string redacted = LogRedactor.Redact(content);

        ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using Stream stream = entry.Open();
        using var writer = new StreamWriter(stream, Utf8NoBom);
        writer.Write(BuildHeader(entryName, generatedAt));
        writer.Write(redacted);

        if (!redacted.EndsWith('\n'))
        {
            writer.Write('\n');
        }
    }

    private static string BuildHeader(string entryName, DateTimeOffset generatedAt)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"# AutoLoginNet 诊断包 · {entryName}\n# 生成时间：{generatedAt:yyyy-MM-dd HH:mm:ss zzz}\n");

    /// <summary>按秒生成文件名，冲突时依次尝试 -2、-3。</summary>
    private static string ResolveFilePath(string directory, DateTimeOffset generatedAt)
    {
        string stamp = string.Create(CultureInfo.InvariantCulture, $"AutoLoginNet-diagnostics-{generatedAt:yyyyMMdd-HHmmss}");
        string candidate = Path.Combine(directory, stamp + ".zip");
        int suffix = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(directory, $"{stamp}-{suffix}.zip");
            suffix++;
        }

        return candidate;
    }

    private static string NormalizeNewLines(string text)
        => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static string DescribeRequirement(AuthRequirement requirement) => requirement switch
    {
        AuthRequirement.Required => "需要认证（校园网可达、外网不可达）",
        AuthRequirement.NotRequired => "无需认证（已在线或不在校园网）",
        _ => "无法判定（探测均失败，可能未接入网络）",
    };

    private static string DescribeProbe(string label, ProbeResult probe)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{label}：{probe.Summary}（方式：{probe.AttemptedMethod}，耗时：{probe.Elapsed.TotalMilliseconds:F0} ms）");

    private static string YesNo(bool value) => value ? "是" : "否";

    private static void TryDelete(string? path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 清理半成品失败不影响返回值
        }
    }
}
