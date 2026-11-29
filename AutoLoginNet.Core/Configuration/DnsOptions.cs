using AutoLoginNet.Network;

namespace AutoLoginNet.Configuration;

/// <summary>DNS 优选提供商列表（dns.yaml）。</summary>
public sealed class DnsOptions
{
    /// <summary>参与延迟测量与推荐的公共 DNS 提供商。</summary>
    public List<DnsProvider> Providers { get; set; } = CreateDefaultProviders();

    /// <summary>内置的公共 DNS 提供商列表。</summary>
    public static List<DnsProvider> CreateDefaultProviders() => new()
    {
        new DnsProvider("114 DNS", "114.114.114.114", "114.114.115.115"),
        new DnsProvider("阿里 DNS", "223.5.5.5", "223.6.6.6"),
        new DnsProvider("腾讯 DNSPod", "119.29.29.29", "119.28.28.28"),
        new DnsProvider("Google DNS", "8.8.8.8", "8.8.4.4"),
        new DnsProvider("Cloudflare", "1.1.1.1", "1.0.0.1"),
    };
}
