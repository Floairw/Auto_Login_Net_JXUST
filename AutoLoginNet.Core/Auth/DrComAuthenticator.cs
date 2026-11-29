using AutoLoginNet.Configuration;
using AutoLoginNet.Diagnostics;
using System.Diagnostics;
using System.Text;

namespace AutoLoginNet.Auth;

/// <summary>
/// Dr.COM ePortal 认证实现。
/// <para>
/// <b>实测得出的调用约定</b>：本校园网门户的 <c>/eportal/portal/login</c> 只从
/// <b>查询串</b>读取账号与密码，完全不解析 POST body。曾经把凭据放进 POST body，
/// 服务器会直接返回 <c>{"result":0,"msg":"无法获取用户认证账号！"}</c>——这正是之前
/// 登录失败的原因。因此现在账号与密码都编码进查询串（见
/// <see cref="Configuration.AppOptions.BuildLoginQuery"/>），密码的泄漏面由日志脱敏收敛。
/// </para>
/// </summary>
public sealed class DrComAuthenticator : IAuthenticator
{
    private readonly AppOptions _options;
    private readonly HttpClient _http;
    private readonly ILogService _log;

    public DrComAuthenticator(AppOptions options, HttpClient http, ILogService log)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<LoginResult> LoginAsync(
        string account,
        string password,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(account) || string.IsNullOrEmpty(password))
        {
            return new LoginResult
            {
                Status = LoginStatus.InvalidCredentials,
                RawMessage = "账号或密码为空",
            };
        }

        Uri endpoint = _options.BuildLoginUri();
        string query = _options.BuildLoginQuery(account, password);

        // 直接拼接而不是用 UriBuilder.Query：后者会对已编码内容再次转义，
        // 把 %20 变成裸空格，从而破坏参数值（曾被单测抓出）。
        var uri = new Uri($"{endpoint.GetLeftPart(UriPartial.Path)}?{query}");

        var stopwatch = Stopwatch.StartNew();

        try
        {
            // 只记录脱敏后的账号，绝不记录完整 URL（其中含密码）
            _log.Debug(
                $"认证请求：端点 {endpoint.GetLeftPart(UriPartial.Path)}，HTTP 超时 {_options.Auth.HttpTimeoutSeconds} 秒，账号 {LogRedactor.RedactAccount(account)}",
                "登录");
            _log.Info($"向 {endpoint.Host}:{endpoint.Port} 提交认证请求（账号 {LogRedactor.RedactAccount(account)}）", "登录");

            // 用 POST + 空 body：凭据全部在查询串中，这是门户唯一读取的位置
            using var content = new FormUrlEncodedContent(Array.Empty<KeyValuePair<string, string>>());
            using var response = await _http.PostAsync(uri, content, cancellationToken).ConfigureAwait(false);
            (string body, bool truncated) = await ReadResponseBodyAsync(response, cancellationToken).ConfigureAwait(false);
            if (truncated)
            {
                // 被劫持或异常的门户可能返回超大响应，截断后仍需留下明确线索
                _log.Warn($"认证响应超过 {MaxResponseBytes / 1024} KB，已截断", "登录");
            }

            stopwatch.Stop();

            var result = DrComResponseParser.Parse(body, (int)response.StatusCode) with
            {
                Elapsed = stopwatch.Elapsed,
            };

            _log.Debug($"认证响应：HTTP {(int)response.StatusCode}，响应 {body.Length} 字符，耗时 {stopwatch.ElapsedMilliseconds} ms", "登录");

            _log.Log(
                result.IsSuccess ? LogLevel.Info : LogLevel.Warning,
                $"认证结果：{result.Status}（HTTP {(int)response.StatusCode}，耗时 {stopwatch.ElapsedMilliseconds} ms）",
                "登录");

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            return LoginResult.NetworkFailure("操作已取消", stopwatch.Elapsed);
        }
        catch (TaskCanceledException)
        {
            stopwatch.Stop();
            _log.Warn($"认证请求超时（{_options.Auth.HttpTimeoutSeconds} 秒）", "登录");
            return LoginResult.NetworkFailure(
                $"请求超时：认证服务器 {endpoint.Host}:{endpoint.Port} 在 {_options.Auth.HttpTimeoutSeconds} 秒内未响应，请确认已连接校园网。",
                stopwatch.Elapsed);
        }
        catch (HttpRequestException ex)
        {
            stopwatch.Stop();
            _log.Error($"认证请求失败：{ex.Message}", "登录");
            return LoginResult.NetworkFailure(
                $"无法连接认证服务器 {endpoint.Host}:{endpoint.Port}：{ex.Message}",
                stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _log.Error($"认证过程出现未预期异常：{ex.GetType().Name}: {ex.Message}", "登录");
            return LoginResult.NetworkFailure($"{ex.GetType().Name}: {ex.Message}", stopwatch.Elapsed);
        }
    }

    /// <summary>认证响应读取上限（64 KB）：异常或被劫持的门户可能返回超大响应，必须截断以保护内存。</summary>
    internal const int MaxResponseBytes = 64 * 1024;

    /// <summary>
    /// 读取认证响应正文。
    /// <para>
    /// 编码优先取响应头 <c>Content-Type</c> 的 charset；charset 缺失、未知或本进程不支持时回退 UTF-8，
    /// 不能因为响应头异常让登录流程失败。最多读取 <see cref="MaxResponseBytes"/> 字节。
    /// </para>
    /// </summary>
    /// <param name="response">HTTP 响应。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>正文内容，以及是否因超过上限被截断。</returns>
    internal static async Task<(string Body, bool Truncated)> ReadResponseBodyAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        HttpContent? httpContent = response.Content;
        if (httpContent is null)
        {
            return (string.Empty, false);
        }

        Encoding encoding = ResolveEncoding(httpContent.Headers.ContentType?.CharSet);

        // 多读 1 字节只为判断是否超限，无需把剩余响应全部读入内存
        byte[] buffer = new byte[MaxResponseBytes + 1];
        int total = 0;

        using Stream stream = await httpContent.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        bool truncated = total > MaxResponseBytes;
        int length = truncated ? MaxResponseBytes : total;
        return (encoding.GetString(buffer, 0, length), truncated);
    }

    /// <summary>
    /// 解析响应 charset。未知或本进程未注册的编码（如未安装 CodePages 提供程序时的 gbk）回退 UTF-8，
    /// 避免异常响应头把登录流程带崩。
    /// </summary>
    private static Encoding ResolveEncoding(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
        {
            return Encoding.UTF8;
        }

        try
        {
            return Encoding.GetEncoding(charset.Trim());
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }
}
