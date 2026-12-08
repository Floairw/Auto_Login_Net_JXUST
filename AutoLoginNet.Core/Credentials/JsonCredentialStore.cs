using AutoLoginNet.Auth;
using AutoLoginNet.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AutoLoginNet.Credentials;

/// <summary>
/// 基于 JSON + <see cref="ICredentialProtector"/> 的凭据存储。
/// 只支持当前格式版本；旧格式会被拒绝并提示重新登录，避免静默降级带来的安全问题。
/// </summary>
public sealed class JsonCredentialStore : ICredentialStore
{
    private readonly ICredentialProtector _protector;
    private readonly ILogService _log;

    /// <summary>保护 <see cref="_lastSaved"/>。凭据保存可能来自界面线程或自启后台线程。</summary>
    private readonly object _sync = new();

    /// <summary>
    /// 上一次写入磁盘的凭据指纹（账号、密码哈希、运营商）。
    /// <para>
    /// 只存哈希不存明文：这份缓存要活到进程退出，而进程以管理员身份运行，
    /// 崩溃转储或内存读取会把明文口令一起带走。哈希带进程级随机盐，只用于判断「内容未变」，
    /// 不承担口令校验职责。
    /// </para>
    /// </summary>
    private (string UserName, string PasswordHash, OperatorKind Operator)? _lastSaved;

    private static readonly byte[] PasswordSalt = RandomNumberGenerator.GetBytes(16);

    public JsonCredentialStore(string filePath, ICredentialProtector protector, ILogService log)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = filePath;
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    private string FilePath { get; }

    public bool Exists => File.Exists(FilePath);

    public LoginCredential? Load()
    {
        if (!File.Exists(FilePath))
        {
            return null;
        }

        CredentialRecord? record;
        try
        {
            string json = File.ReadAllText(FilePath);
            record = JsonSerializer.Deserialize(json, AppJsonContext.Default.CredentialRecord);
        }
        catch (Exception ex)
        {
            _log.Error($"读取凭据文件失败：{ex.Message}", "凭据");
            return null;
        }

        // 先判版本再判内容：旧格式文件缺少 userName 字段，先报版本问题才能给出
        // 「请重新登录以保存新格式」这个真正有用的提示
        if (record is not null && record.SchemaVersion != CredentialRecord.CurrentSchemaVersion)
        {
            _log.Warn(
                $"凭据格式版本为 {record.SchemaVersion}，当前仅支持版本 {CredentialRecord.CurrentSchemaVersion}，请重新登录以保存新格式",
                "凭据");
            return null;
        }

        if (record is null || string.IsNullOrWhiteSpace(record.UserName))
        {
            _log.Warn("凭据文件内容无效，已忽略", "凭据");
            return null;
        }

        string password;
        try
        {
            password = _protector.Unprotect(record.Password);
        }
        catch (Exception ex)
        {
            _log.Error($"凭据解密失败（可能由其他用户或机器创建）：{ex.Message}", "凭据");
            return null;
        }

        return new LoginCredential(record.UserName, password, record.Operator, record.SavedAt);
    }

    public bool Save(string userName, string password, OperatorKind @operator)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentNullException.ThrowIfNull(password);

        string trimmedUserName = userName.Trim();

        // 判重、写盘与内存记录放在同一把锁里：否则两个线程同时 Save 时会各自写同一路径，
        // 后写的覆盖先写的，_lastSaved 也可能与实际文件不一致。
        lock (_sync)
        {
            string passwordHash = HashPassword(password);

            // 内容未变时不重复写入：每次登录成功都会调用 Save，
            // 若每次都落盘会产生大量无意义的「凭据已保存」日志与磁盘写入。
            // 但缓存还要确认文件仍在：凭据文件被外部删除后必须重新落盘。
            if (_lastSaved is { } last
                && File.Exists(FilePath)
                && string.Equals(last.UserName, trimmedUserName, StringComparison.Ordinal)
                && string.Equals(last.PasswordHash, passwordHash, StringComparison.Ordinal)
                && last.Operator == @operator)
            {
                return true;
            }

            try
            {
                var record = new CredentialRecord
                {
                    SchemaVersion = CredentialRecord.CurrentSchemaVersion,
                    UserName = trimmedUserName,
                    Password = _protector.Protect(password),
                    Operator = @operator,
                    SavedAt = DateTimeOffset.Now,
                };

                string json = JsonSerializer.Serialize(record, AppJsonContext.Default.CredentialRecord);
                AtomicFile.WriteAllText(FilePath, json);
                _lastSaved = (trimmedUserName, passwordHash, @operator);

                _log.Info($"凭据已保存（账号 {LogRedactor.RedactAccount(record.UserName)}，运营商 {@operator.ToDisplayName()}）", "凭据");
                return true;
            }
            catch (Exception ex)
            {
                _log.Error($"保存凭据失败：{ex.Message}", "凭据");
                return false;
            }
        }
    }

    private static string HashPassword(string password)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(password);
        var salted = new byte[PasswordSalt.Length + bytes.Length];
        PasswordSalt.CopyTo(salted, 0);
        bytes.CopyTo(salted, PasswordSalt.Length);
        return Convert.ToHexString(SHA256.HashData(salted));
    }

    public void Clear()
    {
        try
        {
            // 删文件与清缓存必须在同一把锁里：否则并发的 Save 会先写入并记下「已保存」，
            // 随后这里把文件删掉，之后相同内容再 Save 会被判重跳过，凭据文件永久丢失。
            lock (_sync)
            {
                _lastSaved = null;

                if (File.Exists(FilePath))
                {
                    File.Delete(FilePath);
                    _log.Info("已清除保存的凭据", "凭据");
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error($"清除凭据失败：{ex.Message}", "凭据");
        }
    }
}
