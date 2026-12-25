# Qoder CN 阻断抓包与修复记录

> 环境：2026-12-25，Windows 11，Qoder CN 0.6.6。抓包证据：[qoder-cn-blocking.pcapng](captures/qoder-cn-blocking.pcapng)（Wireshark 4.6.9 / tshark 4.6.9；经 Wireshark 自带 etwdump extcap 的 `Microsoft-Windows-NDIS-PacketCapture` 抓取，25 帧）。

## 1. 现象与域名

- Qoder CN 客户端日志：`GET https://gateway.qoder.com.cn/... failed: UND_ERR_CONNECT_TIMEOUT`。
- 客户端资源与日志使用的接口域名：`gateway.qoder.com.cn`、`openapi.qoder.com.cn`、`api.qoder.com.cn`；另含官网 `qoder.com.cn`、`qoder.cn`、`mobile.qoder.cn`。
- 以上域名经本机 DNS 解析时 CNAME 为 `ga-bp1u8zgdumzxxsntblqsb.aliyunga0018.com`，A 记录只有 `47.116.142.188`、`8.153.206.47`。AliDNS DoH 与 DNSPod DoH 结果一致，不是 DNS 污染。
- `static.qoder.com.cn`、`download.qoder.com.cn`、`mcp.qoder.cn`、`docs.qoder.cn` 走可达 CDN，实测 HTTPS 正常，不接管。

## 2. Wireshark 抓包结果

| 流量 | 抓包观察 | 结论 |
| --- | --- | --- |
| `gateway.qoder.com.cn`（对照 DNS 后连接） | 帧 4/5 查询与应答正常；帧 6、1125 从 7444 向 `8.153.206.47:443` 发 SYN，帧 1114、2223 从 7445 向 `47.116.142.188:443` 发 SYN；约 1 秒后各重传一次。两个目标均无 SYN-ACK，也无 RST。 | TCP 握手阶段无应答；未进入 TLS，不存在可被 SNI 匹配的 ClientHello。 |
| `www.baidu.com`（同次抓包对照） | 帧 3377–3380：SYN → SYN-ACK → ACK → ClientHello（SNI=`www.baidu.com`）；后续 ServerHello/Certificate 完整。 | 同一网卡、同一时段出站正常，排除本机网络整体故障。 |
| `qoder.com`（同次抓包对照） | 帧 3415/3422 DNS；帧 3424–3429 完成三次握手并发送 SNI=`qoder.com` 的 ClientHello，收到 ServerHello。目标 `139.95.0.9`。 | 国际版域名可达；阻断只针对 Qoder CN 使用的入口 IP。 |
| Qoder CN 客户端日志 | 多次请求 `gateway.qoder.com.cn` 均报 `UND_ERR_CONNECT_TIMEOUT`；更早（2026-12-08）日志无超时。 | 与抓包一致，故障发生在网络出口的 TCP SYN 阶段。 |

本地未运行拦截 Qoder CN 的软件；抓包中 TCP SYN 确实已从 `10.22.187.134` 发出，但没有回包。

## 3. 修复思路

现有 SNI 分片只改写 TCP 建立后的 TLS ClientHello，无法让被丢弃的 SYN 得到应答。但用 AliDNS DoH 携带不同地域的 ECS 查询同一 GA 实例的入口，可得到其他地域的可达 GA IP：

```
120.24.46.217, 120.76.131.237, 39.96.0.227, 39.96.19.198,
8.137.191.76, 8.137.191.180, 39.98.54.41, 39.98.174.176,
47.86.184.84, 47.86.185.172
```

实测这些 IP 对上述 Qoder CN 域名的 TLS 证书校验均通过（`ssl_verify_result=0`），`/jarv/api/v1/endpoints/public/encoded` 返回真实网关响应 `200`（响应体 940 字节）。因此修复分两层：

1. 域名表增加 `preferFallbackIp: true`：该域名的上游直接使用 `fallbackIp`（`120.24.46.217`），不采用本机 DNS 返回的不可达入口。
2. 复用现有 `SniFragmentProxy`：hosts 接管到 `127.0.0.2:443`，代理读取 ClientHello 后分片转发到固定上游；不换证书、不做中间人。

实际分片代理验证：让解析器故意返回被阻断的 `47.116.142.188`，域名表固定上游为 `120.24.46.217`；经代理发起 `gateway.qoder.com.cn` 请求，日志显示“已分片 462 字节 → 472 字节，上游 120.24.46.217”，返回 `HTTP/1.1 200 OK`。

## 4. 使用与维护

- 在网络工具页打开「Qoder CN」开关；若 Qoder CN 客户端或 CLI 已在运行，重启它让新连接生效（该功能依赖本程序保持运行，并遵循校园网环境守卫与退出清理规则）。
- hosts 托管块只写 ASCII 的 IP 与域名，行尾不写注释。旧版写入中文注释后，Windows 解析器从非 ASCII 字节起忽略该块（补 UTF-8 BOM 也无效），表现为 Qoder CN 开关已开启、hosts 看似正确但系统仍解析到公网地址；更新后重新开关一次 SNI 修复即可重写为纯 ASCII 块。
- 默认上游写在 `sni-fix.yaml` 的 `qoder-cn` 分组：改 `fallbackIp` 即可更换可达入口；`preferFallbackIp: true` 时必须填写合法 IP，配置体检会拦截空值。
- 若某天这些 GA IP 也不可达，可用上文 ECS 方法重新获取当前地域外的入口 IP 并更新 `fallbackIp`；不要接管 `static`/`download` 等可达 CDN 域名。
