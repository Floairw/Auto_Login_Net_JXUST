using System.Text.Json;
using AutoLoginNet.Diagnostics;
using AutoLoginNet.Hosts;
using AutoLoginNet.Network;
using AutoLoginNet.SniFix;

namespace AutoLoginNet.Configuration.Yaml;

/// <summary>
/// 旧版 JSON 配置的一次性读取。只服务于「首次启动自动迁移」，
/// 读完之后旧文件会被改名为 .bak，程序不再读写这些 JSON。
/// </summary>
internal static class LegacyJsonConfigReader
{
    /// <summary>读取旧 appsettings.json；文件不存在或损坏时返回 null。</summary>
    public static AppOptions? ReadAppSettings(string path, ILogService log)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(
                File.ReadAllText(path),
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });

            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var options = new AppOptions();

            if (Find(root, "auth") is { } auth)
            {
                options.Auth.Host = GetString(auth, "host") ?? options.Auth.Host;
                options.Auth.Port = GetInt(auth, "port") ?? options.Auth.Port;
                options.Auth.LoginPath = GetString(auth, "loginPath") ?? options.Auth.LoginPath;
                options.Auth.LoginCallback = GetString(auth, "loginCallback") ?? options.Auth.LoginCallback;
                options.Auth.JsVersion = GetString(auth, "jsVersion") ?? options.Auth.JsVersion;
                options.Auth.HttpTimeoutSeconds = GetInt(auth, "httpTimeoutSeconds") ?? options.Auth.HttpTimeoutSeconds;
            }

            if (Find(root, "probes") is { } probes)
            {
                options.Probes.CampusProbeUrl = GetString(probes, "campusProbeUrl") ?? options.Probes.CampusProbeUrl;
                options.Probes.CampusProbeTimeoutMs = GetInt(probes, "campusProbeTimeoutMs") ?? options.Probes.CampusProbeTimeoutMs;
                options.Probes.ExternalProbeHost = GetString(probes, "externalProbeHost") ?? options.Probes.ExternalProbeHost;
                options.Probes.ExternalProbeTimeoutMs = GetInt(probes, "externalProbeTimeoutMs") ?? options.Probes.ExternalProbeTimeoutMs;
                options.Probes.ExternalFallbackTcpPort = GetInt(probes, "externalFallbackTcpPort") ?? options.Probes.ExternalFallbackTcpPort;
            }

            if (Find(root, "logging") is { } logging)
            {
                options.Logging.MaxFileSizeMb = GetInt(logging, "maxFileSizeMb") ?? options.Logging.MaxFileSizeMb;
                options.Logging.RetainedFileCount = GetInt(logging, "retainedFileCount") ?? options.Logging.RetainedFileCount;
                options.Logging.InMemoryCapacity = GetInt(logging, "inMemoryCapacity") ?? options.Logging.InMemoryCapacity;
            }

            if (Find(root, "startup") is { } startup)
            {
                options.Startup.NetworkReadyMaxRetries = GetInt(startup, "networkReadyMaxRetries") ?? options.Startup.NetworkReadyMaxRetries;
                options.Startup.NetworkReadyRetryDelayMs = GetInt(startup, "networkReadyRetryDelayMs") ?? options.Startup.NetworkReadyRetryDelayMs;
                options.Startup.HealthCheckIntervalMinutes = GetInt(startup, "healthCheckIntervalMinutes") ?? options.Startup.HealthCheckIntervalMinutes;
                options.Startup.LoginRetryCount = GetInt(startup, "loginRetryCount") ?? options.Startup.LoginRetryCount;
                options.Startup.LoginRetryDelaySeconds = GetInt(startup, "loginRetryDelaySeconds") ?? options.Startup.LoginRetryDelaySeconds;
            }

            if (Find(root, "tools") is { } tools)
            {
                options.Tools.CampusSpeedTestUrl = GetString(tools, "campusSpeedTestUrl") ?? options.Tools.CampusSpeedTestUrl;
                options.Tools.InternetSpeedTestUrl = GetString(tools, "internetSpeedTestUrl") ?? options.Tools.InternetSpeedTestUrl;

                List<string>? pingTargets = GetStringArray(tools, "pingTargets");
                if (pingTargets is { Count: > 0 })
                {
                    options.Tools.PingTargets = pingTargets;
                }

                // 旧版把「能否使用 hosts 注入」放在 tools.enableHostsFeature
                if (GetBool(tools, "enableHostsFeature") is { } hostsEnabled)
                {
                    options.Hosts.Enabled = hostsEnabled;
                }

                // 旧版把「能否使用 SNI 修复」放在 tools.enableSniFixFeature
                if (GetBool(tools, "enableSniFixFeature") is { } sniEnabled)
                {
                    options.SniFix.Enabled = sniEnabled;
                }

                if (Find(tools, "hostsEntries") is { ValueKind: JsonValueKind.Array } entries)
                {
                    var mapped = new List<HostsEntry>();
                    foreach (JsonElement item in entries.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }

                        string? ip = GetString(item, "ipAddress");
                        string? host = GetString(item, "hostName");
                        if (!string.IsNullOrWhiteSpace(ip) && !string.IsNullOrWhiteSpace(host))
                        {
                            mapped.Add(new HostsEntry(ip.Trim(), host.Trim(), GetString(item, "comment") ?? string.Empty));
                        }
                    }

                    if (mapped.Count > 0)
                    {
                        options.Hosts.Entries = mapped;
                    }
                }
            }

            return options;
        }
        catch (Exception ex)
        {
            log.Warn($"读取旧配置文件失败，本次未执行迁移：{ex.Message}", "配置");
            return null;
        }
    }

    /// <summary>读取旧 ui-settings.json 里的 SNI 修复分组开关；文件不存在或没有该段时返回 null。</summary>
    public static LegacySniSwitches? ReadUiSniSwitches(string path, ILogService log)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(
                File.ReadAllText(path),
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });

            if (Find(document.RootElement, "sniFix") is not { } sniFix)
            {
                return null;
            }

            bool uuRemote = GetBool(sniFix, "uuRemote") ?? false;
            bool uuAccelerator = GetBool(sniFix, "uuAccelerator") ?? false;
            bool tencentHttpDns = GetBool(sniFix, "tencentHttpDns") ?? false;

            return new LegacySniSwitches(uuRemote, uuAccelerator, tencentHttpDns);
        }
        catch (Exception ex)
        {
            log.Warn($"读取旧界面设置里的 SNI 开关失败：{ex.Message}", "配置");
            return null;
        }
    }

    private static JsonElement? Find(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (element.TryGetProperty(name, out JsonElement exact))
        {
            return exact;
        }

        // 手写 JSON 时可能大小写不一致，这里做一次忽略大小写的回退
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        return null;
    }

    private static string? GetString(JsonElement element, string name)
        => Find(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static int? GetInt(JsonElement element, string name)
        => Find(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out int parsed)
            ? parsed
            : null;

    private static bool? GetBool(JsonElement element, string name)
        => Find(element, name)?.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };

    private static List<string>? GetStringArray(JsonElement element, string name)
    {
        if (Find(element, name) is not { ValueKind: JsonValueKind.Array } array)
        {
            return null;
        }

        var result = new List<string>();
        foreach (JsonElement item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                string? text = item.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    result.Add(text.Trim());
                }
            }
        }

        return result;
    }
}

/// <summary>旧 ui-settings.json 里的 SNI 修复分组开关。</summary>
internal sealed record LegacySniSwitches(bool UuRemote, bool UuAccelerator, bool TencentHttpDns);
