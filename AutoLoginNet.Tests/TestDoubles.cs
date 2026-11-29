using AutoLoginNet.Credentials;
using AutoLoginNet.Diagnostics;

namespace AutoLoginNet.Tests;

/// <summary>测试用日志实现：把日志留在内存里便于断言。</summary>
internal sealed class RecordingLogService : ILogService
{
    private readonly List<LogEntry> _entries = new();

    public string LogFilePath => "(memory)";

    public event EventHandler<LogEntry>? EntryWritten;

    public IReadOnlyList<LogEntry> Entries => _entries;

    public void Log(LogLevel level, string message, string category = "应用")
    {
        // 刻意不做脱敏：测试替身保留原始消息，生产代码若忘记脱敏，断言才能发现。
        var entry = new LogEntry(DateTimeOffset.Now, level, category, message);
        _entries.Add(entry);
        EntryWritten?.Invoke(this, entry);
    }

    public IReadOnlyList<LogEntry> GetRecent() => _entries.ToArray();

    public IReadOnlyList<LogEntry> ReadFromDisk(int maxLines = 500) => Array.Empty<LogEntry>();

    public void Clear() => _entries.Clear();

    public bool Contains(string fragment, LogLevel? level = null)
        => _entries.Any(e =>
            (level is null || e.Level == level)
            && e.Message.Contains(fragment, StringComparison.Ordinal));
}

/// <summary>测试用密码保护器：可逆的伪加密，用于验证存储流程而不依赖 DPAPI。</summary>
internal sealed class FakeCredentialProtector : ICredentialProtector
{
    private const string Prefix = "enc:";

    public string Protect(string plainText) => Prefix + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plainText));

    public string Unprotect(string cipherText)
    {
        if (!cipherText.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw new System.Security.Cryptography.CryptographicException("格式不正确");
        }

        return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cipherText[Prefix.Length..]));
    }
}

/// <summary>可注入响应的 HttpClient 处理器：认证与注销服务测试共用。</summary>
internal sealed class StubHttpHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;

    public StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) => _handler = handler;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => _handler(request);
}

/// <summary>测试用临时目录，析构时自动清理。</summary>
internal sealed class TempDirectory : IDisposable
{
    /// <summary>
    /// 临时目录根。优先环境变量 AUTOLOGIN_TEST_TEMP，其次系统临时目录；
    /// 两者都不可写（受限终端或沙箱禁止写 %TEMP%）时回退到测试程序输出目录。
    /// </summary>
    private static readonly string RootPath = ResolveRootPath();

    public TempDirectory()
    {
        Path = System.IO.Path.Combine(RootPath, "aln_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    /// <summary>解析可写的临时目录根；环境变量可显式指定。</summary>
    private static string ResolveRootPath()
    {
        string? overridden = Environment.GetEnvironmentVariable("AUTOLOGIN_TEST_TEMP");
        if (!string.IsNullOrWhiteSpace(overridden))
        {
            string expanded = System.IO.Path.GetFullPath(overridden.Trim());
            Directory.CreateDirectory(expanded);
            return expanded;
        }

        string systemTemp = System.IO.Path.GetTempPath();
        if (CanWrite(systemTemp))
        {
            return systemTemp;
        }

        // 受限终端下 %TEMP% 不可写：退到测试程序自己的输出目录，那里一定可写。
        // 该目录位于 bin 下，已被 .gitignore 忽略。
        string fallback = System.IO.Path.Combine(AppContext.BaseDirectory, "test-temp");
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    /// <summary>尝试在目录里创建并删除一个探针目录，判断是否可写。</summary>
    private static bool CanWrite(string directory)
    {
        try
        {
            string probe = System.IO.Path.Combine(directory, "aln_probe_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(probe);
            Directory.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch
        {
            // 清理失败不影响测试结论
        }
    }
}
