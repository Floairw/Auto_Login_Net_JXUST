# Qoder CN 阻断抓包与修复记录

> 环境：2026-12-25，Windows 11，Qoder CN 0.6.6。抓包证据：[qoder-cn-blocking.pcapng](captures/qoder-cn-blocking.pcapng)（Wireshark 4.6.9 / tshark 4.6.9；经 Wireshark 自带 etwdump extcap 的 `Microsoft-Windows-NDIS-PacketCapture` 抓取，25 帧）。

## 1. 现象与域名

- Qoder CN 客户端日志：`GET https://gateway.qoder.com.cn/... failed: UND_ERR_CONNECT_TIMEOUT`。
- 客户端资源与日志使用的接口域名：`gateway.qoder.com.cn`、`openapi.qoder.com.cn`、`api.qoder.com.cn`；另含官网 `qoder.com.cn`、`qoder.cn`、`mobile.qoder.cn`。
- 以上域名经本机 DNS 解析时 CNAME 为 `ga-bp1u8zgdumzxxsntblqsb.aliyunga0018.com`，A 记录只有 `47.116.142.188`、`8.153.206.47`。AliDNS DoH 与 DNSPod DoH 结果一致，不是 DNS 污染。
- `static.qoder.com.cn`、`download.qoder.com.cn`、`mcp.qoder.cn`、`docs.qoder.cn` 走可达 CDN，实测 HTTPS 正常，不用重定向。

## 2. Wireshark 抓包结果

| 流量 | 抓包观察 | 结论 |
| --- | --- | --- |
| `gateway.qoder.com.cn`（对照 DNS 后连接） | 帧 4/5 查询与应答正常；帧 6、1125 从 7444 向 `8.153.206.47:443` 发 SYN，帧 1114、2223 从 7445 向 `47.116.142.188:443` 发 SYN；约 1 秒后各重传一次。两个目标均无 SYN-ACK，也无 RST。 | TCP 握手阶段无应答；未进入 TLS，不存在可被 SNI 匹配的 ClientHello。 |
| `www.baidu.com`（同次抓包对照） | 帧 3377–3380：SYN → SYN-ACK → ACK → ClientHello（SNI=`www.baidu.com`）；后续 ServerHello/Certificate 完整。 | 同一网卡、同一时段出站正常，排除本机网络整体故障。 |
| `qoder.com`（同次抓包对照） | 帧 3415/3422 DNS；帧 3424–3429 完成三次握手并发送 SNI=`qoder.com` 的 ClientHello，收到 ServerHello。目标 `139.95.0.9`。 | 国际版域名可达；阻断只针对 Qoder CN 使用的入口 IP。 |
| Qoder CN 客户端日志 | 多次请求 `gateway.qoder.com.cn` 均报 `UND_ERR_CONNECT_TIMEOUT`；更早（2026-12-08）日志无超时。 | 与抓包一致，故障发生在网络出口的 TCP SYN 阶段。 |

本地未运行拦截 Qoder CN 的软件；抓包中 TCP SYN 确实已从 `10.22.187.134` 发出，但没有回包。

## 3. 修复方案

现有 SNI 分片只改写 TCP 建立后的 ClientHello，无法让被丢弃的 SYN 得到应答。用 AliDNS DoH 携带不同地域的 ECS 查询同一 GA 实例的入口，可得到其他地域的可达 GA IP：

```
120.24.46.217, 120.76.131.237, 39.96.0.227, 39.96.19.198,
8.137.191.76, 8.137.191.180, 39.98.54.41, 39.98.174.176,
47.86.184.84, 47.86.185.172
```

实测这些 IP 对 Qoder CN 域名的 TLS 证书校验均通过（`ssl_verify_result=0`），`/jarv/api/v1/endpoints/public/encoded` 返回真实网关响应 `200`（响应体 940 字节）。

Qoder CN 客户端的解析器使用 Resolved IP Agent，自行把域名固定到 `47.116.142.188`、`8.153.206.47` 后按 IP 建连，不采用 hosts 映射；本项目还实测到即使 hosts 为纯 ASCII、把探针映射放到文件第一行并刷新 DNS 缓存，当前 Windows 会话的 DNS Client 也未加载新增映射（`DnsFlushResolverCache` 返回成功但解析不变，Dnscache 服务受系统保护无法重启）。因此最终修复不依赖 hosts/DNS，改用 WinDivert 做入口重定向：

1. `QoderCnRedirector` 捕获出站到 `47.116.142.188:443`、`8.153.206.47:443` 的 TCP 报文，把目的 IP 改写为可达入口 `120.24.46.217`；按客户端源端口记录原目的 IP，对从可达入口返回的入站报文把源 IP 改回原目的 IP，并用 `WinDivertHelperCalcChecksums` 重算 IP/TCP 校验和。
2. `SniFixService` 在启用 Qoder CN 分组时随分片代理一起启动重定向器；关闭、切换分组或退出时关闭句柄。只处理这两个固定入口的 TCP 443，其它流量原样放行；TLS 的 SNI 与 Host 不改，证书仍由客户端校验，不换证书、不做中间人。
3. hosts 的 `qoder-cn` 映射与 SNI 分片代理仍保留：hosts 生效的环境走 `127.0.0.2:443` 分片代理（上游固定 `fallbackIp`），hosts 未生效时由 WinDivert 重定向层直接兜底；两条路径最终都使用已验证的可达入口。

实测结果：

- 分片代理：解析器返回被阻断的 `47.116.142.188`，固定上游为 `120.24.46.217`，返回 `HTTP/1.1 200 OK`（响应体 940 字节）。
- WinDivert 重定向：以管理员运行独立实测，系统解析仍返回公网 IP，`curl` 访问 `gateway.qoder.com.cn` 返回 `200`（remote `47.116.142.188`，TLS 0.15s），`qoder.com.cn` 返回 `200`，`openapi.qoder.com.cn` 返回 `404`；三者证书校验均通过。
- 保持重定向运行 25 秒，期间正在运行的 Qoder CN 后续日志出现 `metrics.reportEvents ... status=200`、`models ... modelCount=16`；重定向器统计改写 1445 条出站、还原 2006 条入站报文。

## 4. 使用与维护

- 在网络工具页打开「Qoder CN」开关；程序需以管理员启动并保持后台运行，WinDivert 驱动需可用（与 UU 协议伪装相同）。若 Qoder CN 客户端或 CLI 已在运行，重启或等它重试新连接即可；启用期间 `GetHostAddresses` 仍可能返回公网 IP，这是正常的：重定向在网络层完成。
- 可达入口取 `sni-fix.yaml` 的 `qoder-cn` 分组中 `gateway.qoder.com.cn` 的 `fallbackIp`（默认 `120.24.46.217`），改它即可更换 WinDivert 重定向目标；`preferFallbackIp: true` 时必须填写合法 IP，配置体检会拦截空值。
- 默认被重定向的阻断入口为 `47.116.142.188`、`8.153.206.47`（`QoderCnRedirector.DefaultBlockedAddresses`）。若 Qoder CN 换成其它入口 IP，需要更新该默认列表；不要加入 `static`/`download` 等可达 CDN。
- 若日志提示「Qoder CN 入口重定向不可用」，按 UU 协议伪装的驱动排查方式检查安全软件是否拦截 WinDivert 驱动。
