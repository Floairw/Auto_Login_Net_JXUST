using AutoLoginNet.Auth;
using AutoLoginNet.Configuration;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace AutoLoginNet.Tests;

/// <summary>
/// 认证响应的纯解析层：这里只验证「响应文本 → LoginStatus」的映射。
/// HTTP 请求、端点与日志脱敏属于 DrComAuthenticatorTests，两层不重复覆盖。
/// </summary>
[TestClass]
public sealed class DrComParserTests
{
    [TestMethod]
    [DataRow("dr1003({\"result\":\"1\",\"msg\":\"登录成功\"})", "JSONP 外壳 + 字符串结果码")]
    [DataRow("dr1003({\"result\":1,\"msg\":\"ok\"})", "数字结果码")]
    [DataRow("{\"result\":\"1\",\"msg\":\"ok\"}", "无 JSONP 外壳的裸 JSON")]
    public void Parse_SuccessBodies_ReturnSuccess(string body, string scenario)
    {
        LoginResult result = DrComResponseParser.Parse(body);

        Assert.AreEqual(LoginStatus.Success, result.Status, scenario);
        Assert.AreEqual(body, result.RawResponse, $"{scenario}：原始响应应完整保留");
        Assert.AreEqual("登录成功", result.Title, scenario);
    }

    [TestMethod]
    public void Parse_AlreadyOnline_IsDetectedFromMessage()
        => Assert.AreEqual(LoginStatus.AlreadyOnline, DrComResponseParser.Parse("dr1003({\"result\":\"1\",\"msg\":\"该账号已经在线\"})").Status);

    [TestMethod]
    public void Parse_InvalidCredentials_FromChineseMessage()
        => Assert.AreEqual(
            LoginStatus.InvalidCredentials,
            DrComResponseParser.Parse("dr1003({\"result\":\"0\",\"msg\":\"账号或密码错误\"})").Status);

    [TestMethod]
    public void Parse_Suspended_FromBillingMessage()
        => Assert.AreEqual(
            LoginStatus.AccountSuspended,
            DrComResponseParser.Parse("dr1003({\"result\":\"0\",\"msg\":\"账号已欠费停机\"})").Status);

    [TestMethod]
    public void Parse_ResultCodeTwo_IsInvalidCredentials()
        => Assert.AreEqual(LoginStatus.InvalidCredentials, DrComResponseParser.Parse("dr1003({\"result\":\"2\",\"msg\":\"认证被拒绝\"})").Status);

    [TestMethod]
    public void Parse_ResultCodeThree_IsSuspended()
        => Assert.AreEqual(LoginStatus.AccountSuspended, DrComResponseParser.Parse("dr1003({\"result\":\"3\",\"msg\":\"\"})").Status);

    [TestMethod]
    [DataRow("   ", "认证服务器返回了空响应", "空白正文")]
    [DataRow("not a jsonp payload", "无法解析认证服务器响应", "非 JSON 正文")]
    public void Parse_UnusableBody_IsRejectedWithReason(string body, string expectedReason, string scenario)
    {
        LoginResult result = DrComResponseParser.Parse(body);

        Assert.AreEqual(LoginStatus.Rejected, result.Status, scenario);
        Assert.AreEqual(expectedReason, result.RawMessage, $"{scenario}：应给出具体原因");
        Assert.IsFalse(result.IsSuccess, scenario);
        Assert.IsTrue(result.IsTransient, $"{scenario}：Rejected 应归为可重试");
    }

    [TestMethod]
    [DataRow("{\"result\":\"0\",\"msg\":\"账号或密码错误(连续失败 3 次)\"}", "纯 JSON：不能按首个 ( 到末个 ) 截取")]
    [DataRow("dr1003({\"result\":\"0\",\"msg\":\"账号或密码错误(连续失败 3 次)\"})", "JSONP：括号属于消息正文")]
    public void Parse_MessageContainsParentheses_StillParses(string body, string scenario)
    {
        LoginResult result = DrComResponseParser.Parse(body);

        Assert.AreEqual(LoginStatus.InvalidCredentials, result.Status, scenario);
        Assert.AreEqual("账号或密码错误(连续失败 3 次)", result.ServerMessage, $"{scenario}：消息正文不应被截断");
        Assert.AreEqual("账号或密码错误", result.Title, scenario);
    }

    [TestMethod]
    public void Parse_NumericReturnCodeTwo_IsAlreadyOnline()
    {
        // 部分门户把 ret_code 写成数字，只认字符串会漏掉「IP 已在线」
        Assert.AreEqual(
            LoginStatus.AlreadyOnline,
            DrComResponseParser.Parse("{\"result\":\"0\",\"ret_code\":2,\"msg\":\"\"}").Status);
    }

    [TestMethod]
    public void Parse_AuthFailedWithReturnCodeTwo_IsNotAlreadyOnline()
    {
        // result=2 是认证失败；即使响应同时带 ret_code=2，也不能按「已在线」放过
        Assert.AreEqual(
            LoginStatus.InvalidCredentials,
            DrComResponseParser.Parse("{\"result\":\"2\",\"ret_code\":\"2\",\"msg\":\"认证被拒绝\"}").Status);
    }

    [TestMethod]
    public void Parse_HttpError_IsNotTreatedAsSuccess()
    {
        // 网关错误页里可能恰好带 result=1，HTTP 错误必须压过业务码
        LoginResult result = DrComResponseParser.Parse("{\"result\":\"1\",\"msg\":\"ok\"}", httpStatusCode: 500);

        Assert.AreEqual(LoginStatus.Rejected, result.Status);
        Assert.IsTrue(result.RawMessage.Contains("HTTP 500", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Parse_KeepsRawResponseForDiagnostics()
    {
        const string body = "dr1003({\"result\":\"0\",\"msg\":\"密码错误\"})";
        Assert.AreEqual(body, DrComResponseParser.Parse(body).RawResponse);
    }

    [TestMethod]
    [DataRow(LoginStatus.NetworkError, true)]
    [DataRow(LoginStatus.Rejected, true)]
    [DataRow(LoginStatus.Success, false)]
    [DataRow(LoginStatus.AlreadyOnline, false)]
    [DataRow(LoginStatus.InvalidCredentials, false)]
    [DataRow(LoginStatus.AccountSuspended, false)]
    public void IsTransient_CoversOnlyRetryableFailures(LoginStatus status, bool expected)
    {
        var result = new LoginResult { Status = status };

        Assert.AreEqual(expected, result.IsTransient, $"{status} 的可重试判定");
    }
}

[TestClass]
public sealed class OperatorsTests
{
    [TestMethod]
    public void ApplySuffix_AppendsOperatorSuffix()
    {
        Assert.AreEqual("2024001@telecom", OperatorKind.Telecom.ApplySuffix("2024001"));
        Assert.AreEqual("2024001@cmcc", OperatorKind.Mobile.ApplySuffix("2024001"));
        Assert.AreEqual("2024001@unicom", OperatorKind.Unicom.ApplySuffix("2024001"));
        Assert.AreEqual("2024001", OperatorKind.Campus.ApplySuffix("2024001"));
    }

    [TestMethod]
    public void ApplySuffix_DoesNotDoubleAppend()
        => Assert.AreEqual("2024001@telecom", OperatorKind.Telecom.ApplySuffix("2024001@telecom"));

    [TestMethod]
    public void ApplySuffix_TrimsWhitespace()
        => Assert.AreEqual("2024001@cmcc", OperatorKind.Mobile.ApplySuffix("  2024001  "));

    [TestMethod]
    [DataRow(OperatorKind.Campus, "校园网")]
    [DataRow(OperatorKind.Telecom, "中国电信")]
    [DataRow(OperatorKind.Mobile, "中国移动")]
    [DataRow(OperatorKind.Unicom, "中国联通")]
    public void ToDisplayName_ReturnsConcreteChineseName(OperatorKind kind, string expected)
        => Assert.AreEqual(expected, kind.ToDisplayName());

    [TestMethod]
    public void All_ContainsEveryOperatorInDisplayOrder()
        => CollectionAssert.AreEqual(
            new[] { OperatorKind.Campus, OperatorKind.Telecom, OperatorKind.Mobile, OperatorKind.Unicom },
            Operators.All.ToArray(),
            "界面展示顺序应与运营商枚举顺序一致");
}

/// <summary>
/// 认证响应读取的健壮性测试：超大响应必须截断，异常的 charset 不能影响解析。
/// </summary>
[TestClass]
public sealed class DrComResponseBodyTests
{
    private const string SuccessBody = "dr1003({\"result\":\"1\",\"msg\":\"登录成功\"})";

    [TestMethod]
    public async Task ReadResponseBody_Utf8Charset_IsParsedNormally()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(SuccessBody, Encoding.UTF8),
        };

        (string body, bool truncated) = await ResponseBodyReader.ReadAsync(response, CancellationToken.None);

        Assert.IsFalse(truncated);
        Assert.AreEqual(SuccessBody, body);
        Assert.AreEqual(LoginStatus.Success, DrComResponseParser.Parse(body).Status, "charset=utf-8 响应应正常解析");
    }

    [TestMethod]
    public async Task ReadResponseBody_OversizedBody_IsTruncatedToMaxBytes()
    {
        string oversized = new string('x', 200 * 1024);
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(oversized, Encoding.UTF8),
        };

        (string body, bool truncated) = await ResponseBodyReader.ReadAsync(response, CancellationToken.None);

        Assert.IsTrue(truncated, "超过上限的响应必须标记为已截断");
        Assert.AreEqual(ResponseBodyReader.MaxBytes, body.Length, "正文长度应被限制在 64 KB");

        // 截断后的内容无法解析，但解析器必须给出 Rejected 而不是抛异常
        Assert.AreEqual(LoginStatus.Rejected, DrComResponseParser.Parse(body).Status);
    }

    [TestMethod]
    public async Task ReadResponseBody_GbkCharset_DecodesGbkBody()
    {
        // gbk 依赖 CodePages 提供程序：读取器负责注册，中文响应按 GBK 正确解码
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding gbk = Encoding.GetEncoding(936);
        var content = new ByteArrayContent(gbk.GetBytes(SuccessBody));
        content.Headers.ContentType = new MediaTypeHeaderValue("text/html") { CharSet = "gbk" };

        using var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };

        (string body, bool truncated) = await ResponseBodyReader.ReadAsync(response, CancellationToken.None);

        Assert.IsFalse(truncated);
        Assert.AreEqual(SuccessBody, body);
        Assert.AreEqual(LoginStatus.Success, DrComResponseParser.Parse(body).Status);
    }

    [TestMethod]
    public async Task ReadResponseBody_UnknownCharset_FallsBackToUtf8()
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(SuccessBody));
        content.Headers.ContentType = new MediaTypeHeaderValue("text/html") { CharSet = "x-unknown-charset" };

        using var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };

        (string body, bool truncated) = await ResponseBodyReader.ReadAsync(response, CancellationToken.None);

        Assert.IsFalse(truncated);
        Assert.AreEqual(SuccessBody, body);
        Assert.AreEqual(LoginStatus.Success, DrComResponseParser.Parse(body).Status);
    }

    [TestMethod]
    public async Task LoginAsync_OversizedResponse_IsTruncatedWithoutThrowing()
    {
        var log = new RecordingLogService();
        string oversized = new string('x', 200 * 1024);
        var handler = new StubHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(oversized, Encoding.UTF8),
        }));

        using var http = new HttpClient(handler);
        var options = new AppOptions();
        options.Normalize();

        LoginResult result = await new DrComAuthenticator(options, http, log)
            .LoginAsync("2024001", "pw", CancellationToken.None);

        // 截断后解析失败是预期行为，关键是不能抛异常，并且日志要留下截断线索
        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual(LoginStatus.Rejected, result.Status, "截断后的正文无法解析，应归为 Rejected");
        Assert.IsTrue(
            log.Entries.Any(e => e.Message.Contains("认证响应超过 64 KB，已截断", StringComparison.Ordinal)),
            "超长响应应记录截断告警");
    }
}
