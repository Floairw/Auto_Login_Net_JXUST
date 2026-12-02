using AutoLoginNet.Auth;
using AutoLoginNet.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace AutoLoginNet.Tests;

[TestClass]
public sealed class DrComParserTests
{
    [TestMethod]
    public void Parse_Success_ReturnsSuccess()
        => Assert.AreEqual(LoginStatus.Success, DrComResponseParser.Parse("dr1003({\"result\":\"1\",\"msg\":\"登录成功\"})").Status);

    [TestMethod]
    public void Parse_AlreadyOnline_IsDetectedFromMessage()
        => Assert.AreEqual(LoginStatus.AlreadyOnline, DrComResponseParser.Parse("dr1003({\"result\":\"1\",\"msg\":\"该账号已经在线\"})").Status);

    [TestMethod]
    public void Parse_NumericResultOne_IsSuccess()
        => Assert.AreEqual(LoginStatus.Success, DrComResponseParser.Parse("dr1003({\"result\":1,\"msg\":\"ok\"})").Status);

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
    public void Parse_EmptyBody_IsRejected()
        => Assert.AreEqual(LoginStatus.Rejected, DrComResponseParser.Parse("   ").Status);

    [TestMethod]
    public void Parse_MalformedBody_IsRejected()
        => Assert.AreEqual(LoginStatus.Rejected, DrComResponseParser.Parse("not a jsonp payload").Status);

    [TestMethod]
    public void Parse_BareJsonWithoutJsonpWrapper_StillWorks()
        => Assert.AreEqual(LoginStatus.Success, DrComResponseParser.Parse("{\"result\":\"1\",\"msg\":\"ok\"}").Status);

    [TestMethod]
    public void Parse_BareJsonWithParenthesesInMessage_IsNotTruncated()
    {
        // 纯 JSON 里出现括号时不能按「首个 ( 到末个 )」截取，否则合法响应会被切碎、原因丢失
        const string body = "{\"result\":\"0\",\"msg\":\"账号或密码错误(连续失败 3 次)\"}";

        Assert.AreEqual(LoginStatus.InvalidCredentials, DrComResponseParser.Parse(body).Status);
    }

    [TestMethod]
    public void Parse_JsonpWithParenthesesInMessage_StillParses()
    {
        const string body = "dr1003({\"result\":\"0\",\"msg\":\"账号或密码错误(连续失败 3 次)\"})";

        Assert.AreEqual(LoginStatus.InvalidCredentials, DrComResponseParser.Parse(body).Status);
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
    public void IsTransient_OnlyForNetworkErrors()
    {
        Assert.IsTrue(new LoginResult { Status = LoginStatus.NetworkError }.IsTransient);
        Assert.IsFalse(new LoginResult { Status = LoginStatus.InvalidCredentials }.IsTransient);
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
    public void AllOperators_HaveDisplayNames()
        => Assert.IsTrue(Operators.All.All(kind => !string.IsNullOrWhiteSpace(kind.ToDisplayName())));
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

        (string body, bool truncated) = await DrComAuthenticator.ReadResponseBodyAsync(response, CancellationToken.None);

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

        (string body, bool truncated) = await DrComAuthenticator.ReadResponseBodyAsync(response, CancellationToken.None);

        Assert.IsTrue(truncated, "超过上限的响应必须标记为已截断");
        Assert.AreEqual(DrComAuthenticator.MaxResponseBytes, body.Length, "正文长度应被限制在 64 KB");

        // 截断后的内容无法解析，但解析器必须给出 Rejected 而不是抛异常
        Assert.AreEqual(LoginStatus.Rejected, DrComResponseParser.Parse(body).Status);
    }

    [TestMethod]
    public async Task ReadResponseBody_UnsupportedCharset_FallsBackToUtf8()
    {
        // gbk 需要 CodePages 提供程序，本进程未注册：必须回退 UTF-8 而不是抛异常
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(SuccessBody));
        content.Headers.ContentType = new MediaTypeHeaderValue("text/html") { CharSet = "gbk" };

        using var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };

        (string body, bool truncated) = await DrComAuthenticator.ReadResponseBodyAsync(response, CancellationToken.None);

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
        Assert.IsTrue(
            log.Entries.Any(e => e.Message.Contains("认证响应超过 64 KB，已截断", StringComparison.Ordinal)),
            "超长响应应记录截断告警");
    }
}
