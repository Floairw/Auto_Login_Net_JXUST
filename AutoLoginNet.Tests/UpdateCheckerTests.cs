using System.Net;
using AutoLoginNet.Updates;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AutoLoginNet.Tests;

[TestClass]
public sealed class UpdateCheckerTests
{
    private const string CurrentVersion = "2.2.0.4.dev";

    // ---------------- 版本比较 ----------------

    [TestMethod]
    public void Compare_LatestNewer_ReturnsPositive()
    {
        Assert.IsTrue(VersionComparer.Compare("2.2.0.4", "v2.2.0.5") > 0);
        Assert.IsTrue(VersionComparer.Compare(CurrentVersion, "2.2.1.0") > 0);
    }

    [TestMethod]
    public void Compare_SameVersionWithDevTag_ReturnsZero()
        => Assert.AreEqual(0, VersionComparer.Compare(CurrentVersion, "v2.2.0.4"));

    [TestMethod]
    public void Compare_LatestOlder_ReturnsNegative()
        => Assert.IsTrue(VersionComparer.Compare("2.2.0.4", "2.2.0.3") < 0);

    [TestMethod]
    public void Compare_MissingSegments_TreatedAsZero()
    {
        Assert.IsTrue(VersionComparer.Compare("2.2.0", "2.2.0.1") > 0);
        Assert.AreEqual(0, VersionComparer.Compare("2.2.0", "2.2.0.0"));
    }

    [TestMethod]
    public void Compare_InvalidVersion_ReturnsNull()
    {
        Assert.IsNull(VersionComparer.Compare("未知", "2.2.0.5"));
        Assert.IsNull(VersionComparer.Compare("2.2.0.4", "latest"));
        Assert.IsNull(VersionComparer.Compare(string.Empty, "2.2.0.5"));
    }

    // ---------------- 检查服务 ----------------

    [TestMethod]
    public async Task CheckAsync_NewRelease_ReportsUpdate()
    {
        using var http = CreateHttp(Json("v2.2.0.5"));
        var checker = new GitHubUpdateChecker(http, new RecordingLogService(), CurrentVersion);

        UpdateCheckResult result = await checker.CheckAsync();

        Assert.IsTrue(result.Succeeded);
        Assert.IsTrue(result.HasUpdate);
        Assert.AreEqual("v2.2.0.5", result.LatestVersion);
        Assert.IsTrue(result.Message.Contains("发现新版本", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task CheckAsync_SameVersion_ReportsUpToDate()
    {
        using var http = CreateHttp(Json("v2.2.0.4"));
        var checker = new GitHubUpdateChecker(http, new RecordingLogService(), CurrentVersion);

        UpdateCheckResult result = await checker.CheckAsync();

        Assert.IsTrue(result.Succeeded);
        Assert.IsFalse(result.HasUpdate);
        Assert.IsTrue(result.Message.Contains("已是最新版本", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task CheckAsync_HttpError_ReturnsFailure()
    {
        using var http = CreateHttp("{}", HttpStatusCode.Forbidden);
        var checker = new GitHubUpdateChecker(http, new RecordingLogService(), CurrentVersion);

        UpdateCheckResult result = await checker.CheckAsync();

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(result.HasUpdate);
        Assert.IsTrue(result.Message.Contains("403", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task CheckAsync_MissingTag_ReturnsFailure()
    {
        using var http = CreateHttp("{\"prerelease\":false}");
        var checker = new GitHubUpdateChecker(http, new RecordingLogService(), CurrentVersion);

        UpdateCheckResult result = await checker.CheckAsync();

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.Message.Contains("不完整", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task CheckAsync_NetworkError_ReturnsFailure()
    {
        var handler = new StubHttpHandler(_ => throw new HttpRequestException("目标主机不可达"));
        using var http = new HttpClient(handler);
        var checker = new GitHubUpdateChecker(http, new RecordingLogService(), CurrentVersion);

        UpdateCheckResult result = await checker.CheckAsync();

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.Message.Contains("目标主机不可达", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task CheckAsync_SendsUserAgent()
    {
        string? userAgent = null;
        var handler = new StubHttpHandler(request =>
        {
            userAgent = request.Headers.UserAgent.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Json("v2.2.0.5"), System.Text.Encoding.UTF8, "application/json"),
            });
        });
        using var http = new HttpClient(handler);
        var checker = new GitHubUpdateChecker(http, new RecordingLogService(), CurrentVersion);

        await checker.CheckAsync();

        Assert.IsNotNull(userAgent);
        Assert.IsTrue(userAgent.Contains("AutoLoginNet", StringComparison.Ordinal));
    }

    private static HttpClient CreateHttp(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new(new StubHttpHandler(_ => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
        })));

    private static string Json(string tag)
        => $"{{\"tag_name\":\"{tag}\",\"prerelease\":false,\"draft\":false}}";
}
