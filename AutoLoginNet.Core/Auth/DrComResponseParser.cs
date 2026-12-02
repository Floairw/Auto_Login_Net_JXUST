using System.Text.Json;

namespace AutoLoginNet.Auth;

/// <summary>
/// 解析 Dr.COM ePortal 登录接口返回的 JSONP 响应（形如 <c>dr1003({...})</c>），
/// 并映射为结构化结果。纯静态实现，便于单元测试。
/// </summary>
public static class DrComResponseParser
{
    // 已知的业务返回码
    private const string CodeSuccess = "1";
    private const string CodeAuthFailed = "2";
    private const string CodeBillingBlocked = "3";
    private const string CodeAlreadyOnline = "9";

    /// <summary>ret_code=2：该 IP 已在线上。</summary>
    private const string AlreadyOnlineReturnCode = "2";

    /// <summary>解析完整响应体。</summary>
    public static LoginResult Parse(string? body, int httpStatusCode = 200)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return new LoginResult
            {
                Status = LoginStatus.Rejected,
                RawMessage = "认证服务器返回了空响应",
                HttpStatusCode = httpStatusCode,
            };
        }

        if (!TryParseJsonp(body, out string? code, out string message, out string returnCode))
        {
            return new LoginResult
            {
                Status = LoginStatus.Rejected,
                RawMessage = "无法解析认证服务器响应",
                RawResponse = body,
                HttpStatusCode = httpStatusCode,
            };
        }

        LoginStatus status = MapStatus(code, message, returnCode);

        // 业务码再怎么像成功，HTTP 错误的响应都不算登录成功：
        // 网关/代理返回的 5xx 页面里可能恰好带着 {"result":"1"} 之类的片段。
        string rawMessage = string.Empty;
        if (httpStatusCode >= 400 && status is LoginStatus.Success or LoginStatus.AlreadyOnline)
        {
            status = LoginStatus.Rejected;
            rawMessage = $"认证服务器返回 HTTP {httpStatusCode}，响应内容不作为登录成功处理";
        }

        return new LoginResult
        {
            Status = status,
            ServerMessage = message,
            RawMessage = rawMessage,
            RawResponse = body,
            HttpStatusCode = httpStatusCode,
        };
    }

    /// <summary>
    /// 由返回码与消息文本判定结果分类（纯函数，便于测试）。
    /// <para>
    /// 本校园网的 ePortal 会把「IP 已在线」表达为 <c>result=0</c> + <c>ret_code=2</c>，
    /// 因此不能只看 result：必须结合 ret_code 与消息文本判断。
    /// </para>
    /// </summary>
    public static LoginStatus MapStatus(string? code, string? message, string? returnCode = null)
    {
        string normalizedCode = code?.Trim() ?? string.Empty;
        string text = message ?? string.Empty;
        string retCode = returnCode?.Trim() ?? string.Empty;

        // 文本判定优先于返回码：部分门户在成功时也会附带异常文案
        if (ContainsAny(text, "已经在线", "已在线", "已经登录", "已登录", "重复登录"))
        {
            return LoginStatus.AlreadyOnline;
        }

        if (normalizedCode == CodeSuccess)
        {
            return LoginStatus.Success;
        }

        // ret_code=2 表示该 IP 已在线上（无需重复认证）。
        // 但认证失败码 2 / 计费阻断码 3 的响应也可能带 ret_code，此时不能按「已在线」放过。
        if (retCode == AlreadyOnlineReturnCode
            && normalizedCode != CodeAuthFailed
            && normalizedCode != CodeBillingBlocked)
        {
            return LoginStatus.AlreadyOnline;
        }

        // 只认明确的欠费/停机文案：裸「余额」会命中「当前余额 … 元」这类正常响应
        if (ContainsAny(text, "欠费", "停机", "余额不足", "禁用", "停用", "销户", "封停", "未开通"))
        {
            return LoginStatus.AccountSuspended;
        }

        if (normalizedCode == CodeBillingBlocked)
        {
            return LoginStatus.AccountSuspended;
        }

        // 只认明确的凭据错误组合：裸「账号」会命中门户缺参数时的
        // 「无法获取用户认证账号！」，把服务器自身的问题误导成用户改密码
        if (ContainsAny(
                text,
                "密码错误", "密码不正确", "密码有误", "密码无效",
                "账号或密码", "账户或密码", "用户名或密码", "账号密码",
                "账号不存在", "账户不存在", "用户名不存在", "用户不存在"))
        {
            return LoginStatus.InvalidCredentials;
        }

        if (normalizedCode == CodeAuthFailed)
        {
            return LoginStatus.InvalidCredentials;
        }

        if (normalizedCode == CodeAlreadyOnline)
        {
            return LoginStatus.AlreadyOnline;
        }

        return LoginStatus.Rejected;
    }

    private static bool ContainsAny(string text, params string[] keywords)
    {
        if (text.Length == 0)
        {
            return false;
        }

        foreach (string keyword in keywords)
        {
            if (text.Contains(keyword, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>剥离 JSONP 外壳并取出 result / msg / ret_code 字段。</summary>
    private static bool TryParseJsonp(string body, out string? code, out string message, out string returnCode)
    {
        code = null;
        message = string.Empty;
        returnCode = string.Empty;

        string json = body.Trim();

        // 只有形如 dr1003({...}) 的 JSONP 才剥外壳：JSON 正文本身可能含括号（例如 msg 里写「(密码错误)」），
        // 无条件按首尾括号截取会把合法 JSON 切碎，导致本可识别的失败原因退化成「无法解析」。
        if (json.Length > 0 && json[0] != '{')
        {
            int open = json.IndexOf('(');
            int close = json.LastIndexOf(')');
            if (open >= 0 && close > open)
            {
                json = json[(open + 1)..close].Trim();
            }
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var root = document.RootElement;

            if (root.TryGetProperty("result", out var resultElement))
            {
                code = resultElement.ValueKind == JsonValueKind.String
                    ? resultElement.GetString()
                    : resultElement.ToString();
            }

            if (root.TryGetProperty("msg", out var messageElement)
                && messageElement.ValueKind == JsonValueKind.String)
            {
                message = messageElement.GetString() ?? string.Empty;
            }

            if (root.TryGetProperty("ret_code", out var returnCodeElement))
            {
                // 部分门户把 ret_code 写成数字，只认字符串会漏掉「IP 已在线」
                returnCode = returnCodeElement.ValueKind switch
                {
                    JsonValueKind.String => returnCodeElement.GetString() ?? string.Empty,
                    JsonValueKind.Number => returnCodeElement.GetRawText(),
                    _ => string.Empty,
                };
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
