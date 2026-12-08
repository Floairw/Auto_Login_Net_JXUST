using AutoLoginNet.Configuration;
using AutoLoginNet.Diagnostics;
using System.Diagnostics;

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

        Uri endpoint;
        Uri uri;
        try
        {
            endpoint = _options.BuildLoginUri();
            string query = _options.BuildLoginQuery(account, password);

            // 直接拼接而不是用 UriBuilder.Query：后者会对已编码内容再次转义，
            // 把 %20 变成裸空格，从而破坏参数值（曾被单测抓出）。
            uri = new Uri($"{endpoint.GetLeftPart(UriPartial.Path)}?{query}");
        }
        catch (UriFormatException ex)
        {
            // 服务器地址来自可编辑的 YAML：畸形地址不能让异常逃出本方法，
            // 否则调用方拿到的是崩溃而不是一条能显示给用户的结论。
            _log.Error($"认证服务器地址无效：{ex.Message}", "登录");
            return LoginResult.NetworkFailure(
                $"认证服务器地址无效，请在「设置」里检查服务器地址与登录路径：{ex.Message}",
                TimeSpan.Zero);
        }

        var stopwatch = Stopwatch.StartNew();

        try
        {
            // 只记录脱敏后的账号，绝不记录完整 URL（其中含密码）
            _log.Debug(
                $"认证请求：端点 {endpoint.GetLeftPart(UriPartial.Path)}，HTTP 超时 {_options.Auth.HttpTimeoutSeconds} 秒，账号 {LogRedactor.RedactAccount(account)}",
                "登录");
            _log.Info($"向 {endpoint.Host}:{endpoint.Port} 提交认证请求（账号 {LogRedactor.RedactAccount(account)}）", "登录");

            // 用 POST + 空 body：凭据全部在查询串中，这是门户唯一读取的位置；
            // content 由 request 持有，随 request 一起释放
            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = new FormUrlEncodedContent(Array.Empty<KeyValuePair<string, string>>()),
            };

            // ResponseHeadersRead：正文交给 ResponseBodyReader 按 64 KB 上限读取，
            // 默认的 ResponseContentRead 会先整段缓冲，截断保护形同虚设
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            (string body, bool truncated) = await ResponseBodyReader.ReadAsync(response, cancellationToken).ConfigureAwait(false);
            if (truncated)
            {
                // 被劫持或异常的门户可能返回超大响应，截断后仍需留下明确线索
                _log.Warn($"认证响应超过 {ResponseBodyReader.MaxBytes / 1024} KB，已截断", "登录");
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
            _log.Info("认证请求已取消", "登录");
            throw;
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


}
