using AutoLoginNet.Auth;
using AutoLoginNet.Diagnostics;

namespace AutoLoginNet.Network;

/// <summary>会话状态快照。全部为值类型或不可变字符串，可安全跨线程传递。</summary>
/// <param name="IsOnline">当前是否处于在线认证会话。</param>
/// <param name="AccountDisplay">脱敏后的账号（前 2 位 + *** + 末 1 位）。</param>
/// <param name="Operator">运营商。</param>
/// <param name="ServerHost">认证服务器主机。</param>
/// <param name="StartedAt">本次会话的登录时间；从未登录过为 null。</param>
/// <param name="OnlineDuration">在线时长；离线后冻结在掉线或注销时刻。</param>
/// <param name="LastLoginAt">最近一次登录成功的时间。</param>
/// <param name="LastLogoutAt">最近一次注销的时间；网络掉线不算注销。</param>
public sealed record SessionSnapshot(
    bool IsOnline,
    string AccountDisplay,
    OperatorKind Operator,
    string ServerHost,
    DateTimeOffset? StartedAt,
    TimeSpan OnlineDuration,
    DateTimeOffset? LastLoginAt,
    DateTimeOffset? LastLogoutAt);

/// <summary>
/// 最近一次登录会话的本地状态：账号（脱敏存储）、运营商、认证服务器、在线状态与时长。
/// 纯内存实现，登录在后台线程写入、界面线程读取，所有读写都在同一把锁内完成。
/// 这里只反映本机客户端的登录动作，不查询 ePortal 服务端的在线会话。
/// </summary>
public sealed class SessionStatusTracker
{
    private readonly object _sync = new();

    private string _accountDisplay = string.Empty;
    private OperatorKind _operator = OperatorKind.Campus;
    private string _serverHost = string.Empty;
    private bool _online;
    private DateTimeOffset? _startedAt;
    private DateTimeOffset? _endedAt;
    private DateTimeOffset? _lastLoginAt;
    private DateTimeOffset? _lastLogoutAt;

    /// <summary>记录一次登录成功：账号只保留脱敏后的展示形式，不保存明文。</summary>
    public void MarkLoginSucceeded(string account, OperatorKind @operator, string serverHost)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        lock (_sync)
        {
            _accountDisplay = LogRedactor.RedactAccount(account);
            _operator = @operator;
            _serverHost = serverHost?.Trim() ?? string.Empty;
            _online = true;
            _startedAt = now;
            _endedAt = null;
            _lastLoginAt = now;
        }
    }

    /// <summary>记录一次主动注销：会话结束、记录注销时间，在线时长冻结在注销时刻。</summary>
    public void MarkLoggedOut()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        lock (_sync)
        {
            // 重复注销不能把冻结的时长继续往后推：只有在线时才结算结束时间
            if (!_online)
            {
                return;
            }

            _endedAt = _startedAt is null ? null : now;
            _online = false;
            _lastLogoutAt = now;
        }
    }

    /// <summary>网络不可达：会话状态转为离线，但不算注销，因此不更新注销时间。</summary>
    public void MarkNetworkOffline()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        lock (_sync)
        {
            if (_online)
            {
                _endedAt = now;
                _online = false;
            }
        }
    }

    /// <summary>按传入时间计算当前状态；时长不会为负数。</summary>
    /// <param name="now">计算在线时长的基准时间。</param>
    public SessionSnapshot Snapshot(DateTimeOffset now)
    {
        lock (_sync)
        {
            TimeSpan duration = TimeSpan.Zero;
            if (_startedAt is { } started)
            {
                duration = _online ? now - started : (_endedAt ?? started) - started;
                if (duration < TimeSpan.Zero)
                {
                    duration = TimeSpan.Zero;
                }
            }

            return new SessionSnapshot(
                _online,
                _accountDisplay,
                _operator,
                _serverHost,
                _startedAt,
                duration,
                _lastLoginAt,
                _lastLogoutAt);
        }
    }

    /// <summary>清空全部状态，供测试与切换账号时复用。</summary>
    public void Reset()
    {
        lock (_sync)
        {
            _accountDisplay = string.Empty;
            _operator = OperatorKind.Campus;
            _serverHost = string.Empty;
            _online = false;
            _startedAt = null;
            _endedAt = null;
            _lastLoginAt = null;
            _lastLogoutAt = null;
        }
    }
}
