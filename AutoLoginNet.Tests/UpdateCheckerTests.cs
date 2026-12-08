using System.Net;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Updates;

namespace AutoLoginNet.Tests;

[TestClass]
public sealed class UpdateCheckerTests
{
    private const string CurrentVersion = "2.2.0.4.dev";

    /// <summary>下载器只放行 GitHub 域名，用例里的合法地址统一用它。</summary>
    private const string GitHubAssetUrl = "https://github.com/Floairw/Auto_Login_Net_JXUST/releases/download/v2.2.0.5/app.msi";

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

    [TestMethod]
    public async Task CheckAsync_StableChannel_UsesLatestEndpoint()
    {
        Uri? requested = null;
        var handler = new StubHttpHandler(request =>
        {
            requested = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Json("v2.2.0.4"), System.Text.Encoding.UTF8, "application/json"),
            });
        });
        using var http = new HttpClient(handler);
        var checker = new GitHubUpdateChecker(http, new RecordingLogService(), CurrentVersion);

        await checker.CheckAsync();

        Assert.AreEqual(GitHubUpdateChecker.LatestReleaseApiUrl, requested?.ToString(), "Stable 通道应请求 releases/latest");
    }

    [TestMethod]
    public async Task CheckAsync_BetaChannel_PicksHighestReleaseIncludingPrerelease()
    {
        Uri? requested = null;
        string json =
            $"[{Json("v2.3.0.0", prerelease: true)},{Json("v2.2.9.0")},{Json("v2.4.0.0", draft: true)},{Json("v2.3.0.2", prerelease: true)}]";
        var handler = new StubHttpHandler(request =>
        {
            requested = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
            });
        });
        using var http = new HttpClient(handler);
        var checker = new GitHubUpdateChecker(http, new RecordingLogService(), CurrentVersion, UpdateChannel.Beta);

        UpdateCheckResult result = await checker.CheckAsync();

        Assert.AreEqual(GitHubUpdateChecker.ReleasesApiUrl, requested?.ToString(), "Beta 通道应请求发布列表");
        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.IsTrue(result.HasUpdate);
        Assert.AreEqual("v2.3.0.2", result.LatestVersion, "应跳过草稿并选中最高版本（允许 prerelease）");
    }

    [TestMethod]
    public async Task CheckAsync_BetaChannel_EmptyList_ReturnsFailure()
    {
        using var http = CreateHttp("[]");
        var checker = new GitHubUpdateChecker(http, new RecordingLogService(), CurrentVersion, UpdateChannel.Beta);

        UpdateCheckResult result = await checker.CheckAsync();

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.Message.Contains("未返回任何可用的发布版本", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task CheckAsync_BetaChannel_OnlyDrafts_ReturnsFailure()
    {
        using var http = CreateHttp($"[{Json("v2.3.0.0", prerelease: true, draft: true)}]");
        var checker = new GitHubUpdateChecker(http, new RecordingLogService(), CurrentVersion, UpdateChannel.Beta);

        UpdateCheckResult result = await checker.CheckAsync();

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.Message.Contains("未返回任何可用的发布版本", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task CheckAsync_ServerError_RetriesTwiceThenFails()
    {
        int calls = 0;
        var log = new RecordingLogService();
        var handler = new StubHttpHandler(_ =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        });
        using var http = new HttpClient(handler);
        var checker = new GitHubUpdateChecker(http, log, CurrentVersion);

        UpdateCheckResult result = await checker.CheckAsync();

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(3, calls, "5xx 最多重试 2 次（共 3 次请求）");
        Assert.IsTrue(log.Contains("重试", LogLevel.Warning), "重试应记录到「更新」日志");
    }

    [TestMethod]
    public async Task CheckAsync_ClientError_DoesNotRetry()
    {
        int calls = 0;
        var handler = new StubHttpHandler(_ =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        using var http = new HttpClient(handler);
        var checker = new GitHubUpdateChecker(http, new RecordingLogService(), CurrentVersion);

        UpdateCheckResult result = await checker.CheckAsync();

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(1, calls, "4xx（非 408/429）不应重试");
    }

    [TestMethod]
    public async Task CheckAsync_Cancelled_PropagatesOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        int calls = 0;
        var handler = new StubHttpHandler(_ =>
        {
            calls++;
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });
        using var http = new HttpClient(handler);
        var checker = new GitHubUpdateChecker(http, new RecordingLogService(), CurrentVersion);

        bool canceled = false;
        try
        {
            await checker.CheckAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }

        Assert.IsTrue(canceled, "取消必须向上抛出，不能被当成检查失败");
        Assert.AreEqual(1, calls, "取消后不应重试");
    }

    private static HttpClient CreateHttp(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new(new StubHttpHandler(_ => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
        })));

    private static string Json(string tag, bool prerelease = false, bool draft = false)
        => $"{{\"tag_name\":\"{tag}\",\"prerelease\":{(prerelease ? "true" : "false")},\"draft\":{(draft ? "true" : "false")}}}";
    // ---------------- 安装包资产选择与下载 ----------------

    [TestMethod]
    public async Task CheckAsync_ReleaseWithAssets_PrefersBundledInstaller()
    {
        string json = """{"tag_name":"v2.2.0.5","prerelease":false,"draft":false,"assets":[{"name":"AutoLoginNet-2.2.0.5-x64.msi","browser_download_url":"https://example.com/fd.msi","size":100},{"name":"AutoLoginNet-2.2.0.5-was-fd-x64.msi","browser_download_url":"https://example.com/bundled.msi","size":200,"digest":"sha256:abc"}]}""";
        using var http = CreateHttp(json);
        var checker = new GitHubUpdateChecker(http, new RecordingLogService(), CurrentVersion);

        UpdateCheckResult result = await checker.CheckAsync();

        Assert.IsTrue(result.HasUpdate);
        Assert.AreEqual("https://example.com/bundled.msi", result.DownloadUrl);
        Assert.AreEqual(200, result.DownloadSizeBytes);
        Assert.AreEqual("sha256:abc", result.DownloadDigest);
    }

    [TestMethod]
    public async Task CheckAsync_ReleaseWithoutMsiAsset_StillReportsUpdateWithoutDownload()
    {
        string json = """{"tag_name":"v2.2.0.5","prerelease":false,"draft":false,"assets":[{"name":"AutoLoginNet-2.2.0.5-portable.zip","browser_download_url":"https://example.com/p.zip","size":100}]}""";
        using var http = CreateHttp(json);
        var checker = new GitHubUpdateChecker(http, new RecordingLogService(), CurrentVersion);

        UpdateCheckResult result = await checker.CheckAsync();

        Assert.IsTrue(result.HasUpdate);
        Assert.IsNull(result.DownloadUrl);
    }

    [TestMethod]
    public async Task DownloadAsync_Success_WritesFileAndVerifiesDigest()
    {
        byte[] payload = System.Text.Encoding.UTF8.GetBytes("fake installer bytes");
        string digest = "sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload));
        using var dir = new TempDirectory();
        using var http = new HttpClient(new StubHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload),
        })));
        var downloader = new UpdateDownloader(http, new RecordingLogService());

        UpdateDownloadResult result = await downloader.DownloadAsync(
            GitHubAssetUrl, "app.msi", dir.Path, payload.Length, digest, null);

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.IsNotNull(result.FilePath);
        CollectionAssert.AreEqual(payload, await File.ReadAllBytesAsync(result.FilePath!));
    }

    [TestMethod]
    public async Task DownloadAsync_NonGitHubHost_FailsWithoutRequesting()
    {
        // 下载地址来自 API JSON：能伪造 JSON 的人同样能伪造摘要，来源必须限制在 GitHub 自己的域名下
        using var dir = new TempDirectory();
        int requestCount = 0;
        using var http = new HttpClient(new StubHttpHandler(_ =>
        {
            requestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent("payload"u8.ToArray()),
            });
        }));
        var downloader = new UpdateDownloader(http, new RecordingLogService());

        UpdateDownloadResult result = await downloader.DownloadAsync(
            "https://example.com/app.msi", "app.msi", dir.Path, 7, "sha256:00", null);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(0, requestCount, "来源不合法时不应发起任何请求");
    }

    [TestMethod]
    public async Task DownloadAsync_NonHttpsScheme_Fails()
    {
        using var dir = new TempDirectory();
        using var http = new HttpClient(new StubHttpHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var downloader = new UpdateDownloader(http, new RecordingLogService());

        UpdateDownloadResult result = await downloader.DownloadAsync(
            "http://github.com/app.msi", "app.msi", dir.Path, 0, "sha256:00", null);

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(File.Exists(System.IO.Path.Combine(dir.Path, "app.msi")));
    }

    [TestMethod]
    public async Task DownloadAsync_WithoutDigest_FailsWithoutRequesting()
    {
        // 摘要与大小、地址出自同一份 JSON：缺了它就没有任何完整性校验，只能拒绝
        using var dir = new TempDirectory();
        int requestCount = 0;
        using var http = new HttpClient(new StubHttpHandler(_ =>
        {
            requestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent("payload"u8.ToArray()),
            });
        }));
        var downloader = new UpdateDownloader(http, new RecordingLogService());

        UpdateDownloadResult result = await downloader.DownloadAsync(
            GitHubAssetUrl, "app.msi", dir.Path, 7, null, null);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(0, requestCount, "没有摘要时不应发起任何请求");
    }

    [TestMethod]
    public async Task DownloadAsync_SizeMismatch_Fails()
    {
        byte[] payload = System.Text.Encoding.UTF8.GetBytes("fake installer bytes");
        string digest = "sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload));
        using var dir = new TempDirectory();
        using var http = new HttpClient(new StubHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload),
        })));
        var downloader = new UpdateDownloader(http, new RecordingLogService());

        UpdateDownloadResult result = await downloader.DownloadAsync(
            GitHubAssetUrl, "app.msi", dir.Path, payload.Length + 1, digest, null);

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(File.Exists(System.IO.Path.Combine(dir.Path, "app.msi")));
    }

    [TestMethod]
    public async Task DownloadAsync_DigestMismatch_Fails()
    {
        byte[] payload = System.Text.Encoding.UTF8.GetBytes("fake installer bytes");
        using var dir = new TempDirectory();
        using var http = new HttpClient(new StubHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload),
        })));
        var downloader = new UpdateDownloader(http, new RecordingLogService());

        UpdateDownloadResult result = await downloader.DownloadAsync(
            GitHubAssetUrl, "app.msi", dir.Path, payload.Length, "sha256:deadbeef", null);

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(File.Exists(System.IO.Path.Combine(dir.Path, "app.msi")));
    }

    [TestMethod]
    public async Task DownloadAsync_HttpError_Fails()
    {
        using var dir = new TempDirectory();
        using var http = new HttpClient(new StubHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))));
        var downloader = new UpdateDownloader(http, new RecordingLogService());

        UpdateDownloadResult result = await downloader.DownloadAsync(
            GitHubAssetUrl, "app.msi", dir.Path, 0, "sha256:00", null);

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.Message.Contains("404", StringComparison.Ordinal));
    }
}
