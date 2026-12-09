using AutoLoginNet.Auth;
using AutoLoginNet.Network;

namespace AutoLoginNet.Tests;

/// <summary>
/// 会话状态跟踪测试：只验证纯内存模型，不涉及任何网络查询。
/// </summary>
[TestClass]
public sealed class SessionStatusTrackerTests
{
    [TestMethod]
    public void MarkLoginSucceeded_ReportsOnlineWithDuration()
    {
        var tracker = new SessionStatusTracker();

        tracker.MarkLoginSucceeded("2024001", OperatorKind.Mobile, "10.17.8.18");

        SessionSnapshot snapshot = tracker.Snapshot(DateTimeOffset.Now);
        Assert.IsTrue(snapshot.IsOnline);
        Assert.IsNotNull(snapshot.StartedAt);
        Assert.IsNotNull(snapshot.LastLoginAt);
        Assert.IsNull(snapshot.LastLogoutAt);
        Assert.AreEqual(OperatorKind.Mobile, snapshot.Operator);
        Assert.AreEqual("10.17.8.18", snapshot.ServerHost);

        DateTimeOffset tenMinutesLater = snapshot.StartedAt!.Value.AddMinutes(10);
        SessionSnapshot later = tracker.Snapshot(tenMinutesLater);

        Assert.AreEqual(TimeSpan.FromMinutes(10), later.OnlineDuration, "在线时长应为当前时间与登录时间之差");
        Assert.AreEqual(snapshot.StartedAt, later.StartedAt);
        Assert.AreEqual(snapshot.LastLoginAt, later.LastLoginAt);
    }

    [TestMethod]
    public void MarkLoggedOut_GoesOfflineAndFreezesDuration()
    {
        var tracker = new SessionStatusTracker();
        tracker.MarkLoginSucceeded("2024001", OperatorKind.Telecom, "10.17.8.18");
        DateTimeOffset startedAt = tracker.Snapshot(DateTimeOffset.Now).StartedAt!.Value;

        tracker.MarkLoggedOut();
        SessionSnapshot afterLogout = tracker.Snapshot(startedAt.AddHours(1));

        Assert.IsFalse(afterLogout.IsOnline);
        Assert.IsNotNull(afterLogout.LastLogoutAt);
        Assert.AreEqual(afterLogout.LastLogoutAt!.Value - startedAt, afterLogout.OnlineDuration);

        SessionSnapshot oneHourLater = tracker.Snapshot(startedAt.AddHours(2));
        Assert.AreEqual(
            afterLogout.OnlineDuration,
            oneHourLater.OnlineDuration,
            "注销后在线时长不应继续增长");
    }

    [TestMethod]
    public void MarkNetworkOffline_GoesOfflineWithoutLogoutTime()
    {
        var tracker = new SessionStatusTracker();
        tracker.MarkLoginSucceeded("2024001", OperatorKind.Campus, "10.17.8.18");

        tracker.MarkNetworkOffline();
        SessionSnapshot snapshot = tracker.Snapshot(DateTimeOffset.Now.AddMinutes(30));

        Assert.IsFalse(snapshot.IsOnline);
        Assert.IsNull(snapshot.LastLogoutAt, "掉线不等于主动注销");
        Assert.IsNotNull(snapshot.StartedAt, "账号与登录时间应保留，便于界面提示");
        Assert.AreEqual("20***1", snapshot.AccountDisplay);
    }

    [TestMethod]
    public void MarkLoginSucceeded_MasksAccountDisplay()
    {
        var tracker = new SessionStatusTracker();

        tracker.MarkLoginSucceeded("2024001", OperatorKind.Campus, "10.17.8.18");
        Assert.AreEqual("20***1", tracker.Snapshot(DateTimeOffset.Now).AccountDisplay);

        tracker.MarkLoginSucceeded("2024001@cmcc", OperatorKind.Mobile, "10.17.8.18");
        Assert.AreEqual("20***1@cmcc", tracker.Snapshot(DateTimeOffset.Now).AccountDisplay, "运营商后缀应保留");

        tracker.MarkLoginSucceeded("123", OperatorKind.Campus, "10.17.8.18");
        Assert.AreEqual("***", tracker.Snapshot(DateTimeOffset.Now).AccountDisplay, "过短账号整体遮挡");
    }

    [TestMethod]
    public void Reset_ClearsSessionState()
    {
        var tracker = new SessionStatusTracker();
        tracker.MarkLoginSucceeded("2024001", OperatorKind.Mobile, "10.17.8.18");

        tracker.Reset();
        SessionSnapshot snapshot = tracker.Snapshot(DateTimeOffset.Now);

        Assert.IsFalse(snapshot.IsOnline);
        Assert.AreEqual(string.Empty, snapshot.AccountDisplay);
        Assert.AreEqual(string.Empty, snapshot.ServerHost);
        Assert.IsNull(snapshot.StartedAt);
        Assert.IsNull(snapshot.LastLoginAt);
        Assert.IsNull(snapshot.LastLogoutAt);
        Assert.AreEqual(TimeSpan.Zero, snapshot.OnlineDuration);
    }

    [TestMethod]
    public void Snapshot_ConcurrentWritesAndReads_DoesNotThrow()
    {
        var tracker = new SessionStatusTracker();
        Exception? failure = null;

        Parallel.For(0, 300, i =>
        {
            try
            {
                switch (i % 3)
                {
                    case 0:
                        tracker.MarkLoginSucceeded($"2024{i:0000}", OperatorKind.Mobile, "10.17.8.18");
                        break;
                    case 1:
                        tracker.MarkLoggedOut();
                        break;
                    default:
                        tracker.MarkNetworkOffline();
                        break;
                }

                SessionSnapshot snapshot = tracker.Snapshot(DateTimeOffset.Now);
                Assert.IsNotNull(snapshot.AccountDisplay);
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref failure, ex, null);
            }
        });

        Assert.IsNull(failure, failure?.ToString());

        // 并发压测结束后状态必须仍然自洽：最后登录的账号要能被正确脱敏读出，
        // 而不是「没抛异常、时长不为负」就算通过。
        tracker.MarkLoginSucceeded("2024001", OperatorKind.Mobile, "10.17.8.18");
        SessionSnapshot final = tracker.Snapshot(DateTimeOffset.Now);

        Assert.IsTrue(final.IsOnline);
        Assert.AreEqual("20***1", final.AccountDisplay, "并发读写下账号遮挡仍必须正确");
        Assert.AreEqual("10.17.8.18", final.ServerHost);
        Assert.IsNotNull(final.StartedAt);
        Assert.IsNotNull(final.LastLoginAt);
        // 并发期间可能已经发生过注销，LastLogoutAt 会保留历史值；这里只约束登录后的在线状态
        Assert.IsTrue(final.OnlineDuration >= TimeSpan.Zero);
    }

    [TestMethod]
    public void MarkLoggedOut_Twice_DoesNotExtendFrozenDuration()
    {
        // 注销是幂等的：重复调用不能把冻结的在线时长继续往后推
        var tracker = new SessionStatusTracker();
        tracker.MarkLoginSucceeded("2024001", OperatorKind.Campus, "10.17.8.18");
        tracker.MarkLoggedOut();

        SessionSnapshot first = tracker.Snapshot(DateTimeOffset.Now);

        Thread.Sleep(20);
        tracker.MarkLoggedOut();

        SessionSnapshot second = tracker.Snapshot(DateTimeOffset.Now.AddMinutes(30));

        Assert.IsFalse(second.IsOnline);
        Assert.AreEqual(first.OnlineDuration, second.OnlineDuration, "重复注销后时长不应继续增长");
    }
}
