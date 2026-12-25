using AutoLoginNet.Auth;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Network;
using AutoLoginNet.Presentation.Cli;

namespace AutoLoginNet.Tests;

/// <summary>命令行纯逻辑：模式优先级与退出码约定。</summary>
[TestClass]
public sealed class CommandLineTests
{
    [TestMethod]
    public void Parse_RecognizesModesInPriorityOrder()
    {
        var cases = new (string[] Arguments, CommandLineMode Expected)[]
        {
            (new[] { "--diagnose", "--status", "--logout", "--login" }, CommandLineMode.Login),
            (new[] { "--diagnose", "--status", "--logout" }, CommandLineMode.Logout),
            (new[] { "--diagnose", "--status" }, CommandLineMode.Status),
            (new[] { "--diagnose" }, CommandLineMode.Diagnose),
            (new[] { "  --LOGIN  ", "--status" }, CommandLineMode.Login),
            (new[] { "--autostart", "--unknown" }, CommandLineMode.None),
        };

        foreach ((string[] arguments, CommandLineMode expected) in cases)
        {
            Assert.AreEqual(expected, CommandLineParser.Parse(arguments), string.Join(" ", arguments));
        }

        Assert.AreEqual(CommandLineMode.None, CommandLineParser.Parse(null));
    }

    [TestMethod]
    public void ForLogin_MapsResultAndMissingCredentialToExitCodes()
    {
        Assert.AreEqual(0, CommandLineExitCodes.ForLogin(new LoginResult { Status = LoginStatus.Success }));
        Assert.AreEqual(0, CommandLineExitCodes.ForLogin(new LoginResult { Status = LoginStatus.AlreadyOnline }));
        Assert.AreEqual(1, CommandLineExitCodes.ForLogin(new LoginResult { Status = LoginStatus.InvalidCredentials }));
        Assert.AreEqual(2, CommandLineExitCodes.NoSavedCredential);
    }

    [TestMethod]
    public void ForLogout_TreatsAlreadyOfflineAsSuccess()
    {
        Assert.AreEqual(0, CommandLineExitCodes.ForLogout(CreateLogout(LogoutStatus.Success)));
        Assert.AreEqual(0, CommandLineExitCodes.ForLogout(CreateLogout(LogoutStatus.NotOnline)));
        Assert.AreEqual(1, CommandLineExitCodes.ForLogout(CreateLogout(LogoutStatus.Rejected)));

        static LogoutResult CreateLogout(LogoutStatus status)
            => new(status, string.Empty, string.Empty, string.Empty, TimeSpan.Zero);
    }

    [TestMethod]
    public void ForStatus_ReturnsZeroWhenEitherProbeIsReachable()
    {
        Assert.AreEqual(0, CommandLineExitCodes.ForStatus(CreateSnapshot(campus: true, external: false)));
        Assert.AreEqual(0, CommandLineExitCodes.ForStatus(CreateSnapshot(campus: false, external: true)));
        Assert.AreEqual(1, CommandLineExitCodes.ForStatus(CreateSnapshot(campus: false, external: false)));

        static NetworkSnapshot CreateSnapshot(bool campus, bool external) => new(
            new ProbeResult("校园网", campus, TimeSpan.Zero, string.Empty, "TCP"),
            new ProbeResult("外网", external, TimeSpan.Zero, string.Empty, "TCP"),
            AuthRequirement.Unknown,
            DateTimeOffset.UnixEpoch);
    }

    [TestMethod]
    public void ForDiagnose_MapsBundleResultToExitCode()
    {
        Assert.AreEqual(0, CommandLineExitCodes.ForDiagnose(DiagnosticsBundleResult.Success("bundle.zip")));
        Assert.AreEqual(1, CommandLineExitCodes.ForDiagnose(DiagnosticsBundleResult.Failure("生成失败")));
    }
}
