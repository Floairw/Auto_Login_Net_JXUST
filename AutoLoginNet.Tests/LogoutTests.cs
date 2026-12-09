using AutoLoginNet.Auth;
using AutoLoginNet.Configuration;
using System.Net;
using System.Text;

namespace AutoLoginNet.Tests;

[TestClass]
public sealed class DrComLogoutResponseParserTests
{
    /// <summary>门户注销成功的真实响应（实测：在线状态下注销）。</summary>
    private const string SuccessHtml =
        "<html><head> <script language=\"javascript\"><!--Dr.COMWebLoginID_2.htm--> </script></head> <body> Logout succeed. </body> </html>";

    /// <summary>门户注销失败的真实响应（实测：本就不在线时注销）。</summary>
    private const string FailureHtml =
        "<html><head> <script language=\"javascript\"><!--Dr.COMWebLoginID_2.htm--> </script></head> <body> Logout failed. </body> </html>";

    [TestMethod]
    public void Parse_SameMarkerButFailedText_IsRejected()
    {
        // 关键回归防护（来自实测）：成功与失败的响应标记**都是 _2**，
        // 标记对注销没有区分能力。若改回以标记判定，这两条会一起判错。
        Assert.AreEqual(LogoutStatus.Success, DrComLogoutResponseParser.Parse(SuccessHtml).Status);
        Assert.AreEqual(LogoutStatus.Rejected, DrComLogoutResponseParser.Parse(FailureHtml).Status);
    }

    [TestMethod]
    public void Parse_ToleratesDrCom1PrefixVariant()
    {
        // 门户页面注释里提到过 Dr.COM → Dr.COM1.0 的改名
        LogoutResult result = DrComLogoutResponseParser.Parse(
            "<!--Dr.COM1.0WebLoginID_3.htm--> Logout succeed.");

        Assert.AreEqual(LogoutStatus.Success, result.Status);
    }

    [TestMethod]
    public void Parse_HtmlWithoutTextButWithSuccessMarker_FallsBackToMarker()
    {
        // 文案缺失时才退回标记：_3 视为成功
        LogoutResult result = DrComLogoutResponseParser.Parse("<!--Dr.COMWebLoginID_3.htm-->");

        Assert.AreEqual(LogoutStatus.Success, result.Status);
    }

    [TestMethod]
    public void Parse_NotOnlineWording_IsTreatedAsAlreadyLoggedOut()
    {
        LogoutResult result = DrComLogoutResponseParser.Parse("当前不在线");

        Assert.AreEqual(LogoutStatus.NotOnline, result.Status);
        Assert.IsTrue(result.IsSuccess, "本来就不在线不应显示为失败");
    }

    [TestMethod]
    public void Parse_JsonpLogoutResponse_IsHandled()
    {
        LogoutResult result = DrComLogoutResponseParser.Parse(
            "dr1003({\"result\":\"1\",\"msg\":\"注销成功\"});");

        Assert.AreEqual(LogoutStatus.Success, result.Status);
    }

    [TestMethod]
    public void Parse_JsonpRejection_IsHandled()
    {
        LogoutResult result = DrComLogoutResponseParser.Parse(
            "dr1003({\"result\":\"0\",\"msg\":\"注销操作只支持本机终端！\"});");

        Assert.AreEqual(LogoutStatus.Rejected, result.Status);
        Assert.IsTrue(result.Detail.Contains("只支持本机终端", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("   ", "认证服务器返回了空响应", "空白正文")]
    [DataRow("完全无法识别的内容", "无法识别的注销响应", "无法识别的正文")]
    public void Parse_UnusableBody_IsRejectedWithReason(string body, string expectedReason, string scenario)
    {
        LogoutResult result = DrComLogoutResponseParser.Parse(body);

        Assert.AreEqual(LogoutStatus.Rejected, result.Status, scenario);
        Assert.AreEqual(expectedReason, result.RawMessage, $"{scenario}：应给出具体原因");
        Assert.IsFalse(result.IsSuccess, scenario);
    }

    [TestMethod]
    public void Parse_KeepsRawResponseForDiagnostics()
    {
        LogoutResult result = DrComLogoutResponseParser.Parse(SuccessHtml);
        Assert.AreEqual(SuccessHtml, result.RawResponse);
    }

    [TestMethod]
    public void ExtractMessage_StripsTagsAndComments()
    {
        string message = DrComLogoutResponseParser.ExtractMessage(SuccessHtml);

        Assert.IsFalse(message.Contains('<'), $"不应残留标签：{message}");
        Assert.IsFalse(message.Contains("Dr.COMWebLoginID"), $"不应残留标记注释：{message}");
        Assert.IsTrue(message.Contains("Logout succeed", StringComparison.OrdinalIgnoreCase), message);
    }

    [TestMethod]
    [DataRow(LogoutStatus.Success, "已断开校园网认证", true)]
    [DataRow(LogoutStatus.NotOnline, "当前未处于认证在线状态", true)]
    [DataRow(LogoutStatus.NetworkError, "网络异常", false)]
    [DataRow(LogoutStatus.Rejected, "注销失败", false)]
    public void LogoutResult_TitleAndIsSuccess_MatchStatus(LogoutStatus status, string expectedTitle, bool expectedSuccess)
    {
        var result = new LogoutResult(status, "", "", "", TimeSpan.Zero);

        Assert.AreEqual(expectedTitle, result.Title);
        Assert.AreEqual(expectedSuccess, result.IsSuccess, $"{status} 的成功判定");
    }

    [TestMethod]
    public void LogoutResult_Detail_PrefersServerMessage()
    {
        var withMessage = new LogoutResult(LogoutStatus.Rejected, "注销操作只支持本机终端！", "兜底说明", "", TimeSpan.Zero);
        var withoutMessage = new LogoutResult(LogoutStatus.Rejected, "", "兜底说明", "", TimeSpan.Zero);

        Assert.AreEqual("注销操作只支持本机终端！", withMessage.Detail, "有服务器消息时应优先展示");
        Assert.AreEqual("兜底说明", withoutMessage.Detail, "没有服务器消息时退回排查说明");
    }
}

[TestClass]
public sealed class DrComLogoutServiceTests
{
    [TestMethod]
    public async Task LogoutAsync_UsesPortalDeclaredEndpoint()
    {
        Uri? seenUri = null;
        var handler = new StubHttpHandler(request =>
        {
            seenUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<!--Dr.COMWebLoginID_2.htm--> Logout succeed.", Encoding.UTF8),
            });
        });

        var options = new AppOptions();
        options.Normalize();

        using var http = new HttpClient(handler);
        var service = new DrComLogoutService(options, http, new RecordingLogService());

        LogoutResult result = await service.LogoutAsync();

        Assert.AreEqual(LogoutStatus.Success, result.Status);
        Assert.IsNotNull(seenUri);
        Assert.AreEqual("10.17.8.18", seenUri!.Host);
        Assert.AreEqual(801, seenUri.Port);

        // 端点与参数必须与门户自己声明的 authlogoutpath 一致
        Assert.AreEqual("/eportal/", seenUri.AbsolutePath);
        Assert.IsTrue(seenUri.Query.Contains("c=ACSetting", StringComparison.OrdinalIgnoreCase), seenUri.Query);
        Assert.IsTrue(seenUri.Query.Contains("a=Logout", StringComparison.OrdinalIgnoreCase), seenUri.Query);
        Assert.IsTrue(seenUri.Query.Contains("ver=1.0", StringComparison.OrdinalIgnoreCase), seenUri.Query);
    }

    [TestMethod]
    public async Task LogoutAsync_HttpFailure_ReturnsNetworkError()
    {
        var handler = new StubHttpHandler(_ => throw new HttpRequestException("目标主机不可达"));
        var options = new AppOptions();
        options.Normalize();

        using var http = new HttpClient(handler);
        var service = new DrComLogoutService(options, http, new RecordingLogService());

        LogoutResult result = await service.LogoutAsync();

        Assert.AreEqual(LogoutStatus.NetworkError, result.Status);
        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual("网络异常", result.Title);
        Assert.IsTrue(result.Detail.Contains("10.17.8.18", StringComparison.Ordinal), "错误说明应带出认证服务器地址");
        Assert.IsTrue(result.Detail.Contains("不可达", StringComparison.Ordinal));
    }

    [TestMethod]
    public void BuildLogoutUri_MatchesPortalConfiguration()
    {
        var options = new AppOptions();
        options.Normalize();
        var service = new DrComLogoutService(options, new HttpClient(), new RecordingLogService());

        Assert.AreEqual(
            "http://10.17.8.18:801/eportal/?c=ACSetting&a=Logout&ver=1.0",
            service.BuildLogoutUri().ToString());
    }
}
