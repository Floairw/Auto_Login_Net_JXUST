# UU 加速器 / UU 远程 在校园网下的阻断分析与绕过方案

本文记录 2026-11 在江西理工大学校园网环境下，排查「UU 加速器无法登录 / 云联机功能受限」的全过程、实测证据与可行方案。

结论先行：**该网络对 UU 存在三层独立封锁，分别需要三种不同的绕过手段**，其中后两层必须借助内核级流量拦截（WinDivert）才能实现。

---

## 1. 三层封锁

### 1.1 第一层：TLS SNI 精确重置

校园网网关对 TLS ClientHello 里的 SNI 做精确匹配，命中的连接在约 50ms 内被注入 RST。

实测（同一目标 IP、同一端口，只有 SNI 不同）：

| 连接方式 | 结果 |
| --- | --- |
| 连 `106.225.239.30:443`，不带 SNI | 403（握手正常，服务器有响应） |
| 连同一 IP，SNI 填 `foo.example.com` | 403（通过） |
| 连同一 IP，SNI 填 `win.uu.163.com` | `Connection was reset` |
| 连同一 IP，SNI 填 `log.uu.163.com` | `Connection was reset` |

被封锁的域名（逐个 curl 实测）：

```
win.uu.163.com          log.uu.163.com          login.uu.163.com
service.uu.163.com      pay.uu.163.com          archive.uu.163.com
tglg.uu.163.com         sdk.uu.163.com          uu.163.com
dl.uu.163.com           update.uu.163.com       uu.res.netease.com
uu.fp.ps.netease.com    uum.fp.ps.netease.com   uu.gdl.netease.com
api.nrd.nie.163.com     api-ipv4.nrd.nie.163.com
api-dcdn.nrd.nie.163.com  api-event.nrd.nie.163.com
relay-mg-3303-d.nrd.nie.163.com
```

未被封锁、**不能接管**的域名（接管反而会让它们握手失败）：

```
uuyc.163.com              uuyc.webapp.163.com
nrd-ugc.fp.ps.netease.com
```

`sdkgate.pushv3.netease.com:25003`（推送网关）实测未被封锁：重放 UU 真实 ClientHello 可正常拿到 ServerHello。

### 1.2 第二层：私有协议按内容重置

UU 除 HTTPS 外还有若干私有通道，走 TCP 直连 IP（无 SNI），报文形如 `0000006a 0801...`：

| 目标 | 正常网络 | 校园网 |
| --- | --- | --- |
| `42.186.118.60:8764` | 正常传输 | TCP 可连，首包发出即被 RST |
| `59.111.44.23:8080` | 正常传输 | 同上 |
| `42.186.111.140:443` | 正常传输 | 同上（注意：是 443 端口上的私有协议，不是 TLS） |

### 1.3 第三层：UDP 节点探测按内容丢弃

UU 用 UDP 9999 探测加速节点（一次下发 300+ 个 IP），校园网对探测包**静默丢弃**（无 RST、无 ICMP）。

同一目标、同一端口、同一秒的对照实验：

| 发送内容 | 结果 |
| --- | --- |
| UU 原始 8 字节 `98 17 69 84 06 00 00 00` | 超时 |
| 随机 8 字节 | 收到 echo |
| UU 改首字节 `99 17 69 84 ...` | 超时 |
| **UU + 1 字节前缀** | **收到 echo（9 字节）** |
| **UU 翻转末字节** | **收到 echo（8 字节）** |
| 任意 4 字节 | 收到 echo |

节点是 echo 服务。进一步逐字节翻转定位出 DPI 的匹配边界：

| 修改位置 | 结果 |
| --- | --- |
| byte[0] ~ byte[5] 任一 | 仍被拦截 |
| byte[6] 或 byte[7] | 绕过 |
| 原样 | 被拦截 |

即 DPI 要求**前 6 字节完整匹配**。

---

## 2. 三层绕过方案

### 2.1 TLS SNI：TLS record 分片

把 ClientHello 从 SNI 域名的正中间切成两条 TLS record 转发。网关不会重组 TLS record，因此匹配不到完整 SNI。

**关键实测**：在 **TCP 层**切分（字节不变、只改分段）**无效**——DPI 会重组 TCP 段：

| 发送方式 | 结果 |
| --- | --- |
| ClientHello 整块发 | RST |
| TCP 层切两段（5/10/30ms 间隔） | 全部 RST |
| 切成两条 TLS record | 服务器正常响应 |

因此只能按 **TLS record** 边界切，不能按 TCP 段切。

实现见 `AutoLoginNet.Core/SniFix/`（`TlsRecordFragmenter` / `SniFragmentProxy`），通过 hosts 把域名指向 `127.0.0.2:443` 实现接管。

### 2.2 TCP 私有协议：首包拆小段

把私有协议连接的**第一个数据包**拆成 10 字节一段、间隔 15ms 依次发出。

实测（重放 UU 真实 110 字节首包到 `42.186.118.60:8764`）：

| 发送方式 | 结果 |
| --- | --- |
| 整块 110 字节 | RST（约 1.5ms） |
| 切 100 字节 | RST |
| **切 10 字节** | **服务器正常返回 74 字节** |

与 TLS 不同，私有协议这边 DPI **不重组 TCP 段**，所以 TCP 分段有效。

只需处理每个连接的首包，后续数据可原样转发。

### 2.3 UDP 节点探测：长度不变的末字节翻转

**关键坑**：最初方案是「前面插入 1 字节前缀」，服务端 echo 正常，但**回包到不了应用层**。

根因：**出站包一旦改变长度，系统的 UDP 连接跟踪就失效**，回包被上游防火墙驱动（本机为火绒 `hrfwdrv.sys`）当作「无主回包」丢弃。抓包能看到回包到达网卡，但 WinDivert 的入站层收不到——因为它在防火墙之后。

**可行方案**：出站只翻转 payload **最后一个字节**（长度不变），入站再翻回来。

- 长度不变 → 连接跟踪有效 → 回包正常上送
- 内容最终完全一致 → 客户端无感
- 默认只处理 payload ≥ 8 字节的包（UU 探测包固定 8 字节）

验证结果：`1.71.89.27` 连续探测均收到回包，**内容与原始报文逐字节一致**。

---

## 3. WinDivert 部署注意事项

三层里后两层需要 `WinDivert`（2.2.2，官方最新版，驱动签名有效）。部署时会遇到：

### 3.1 安全软件拦截驱动加载

驱动加载失败时报 `ERROR_NO_SYSTEM_RESOURCES (1450)`，极易误判为资源不足。实测本机火绒（`HipsDaemon` + `hrfwdrv.sys`）会拦截，需用户手动放行：

```
C:\Windows\System32\drivers\WinDivert64.sys
<程序目录>\WinDivert64.sys
<程序目录>\WinDivert.dll
<程序目录>\<程序>.exe
```

火绒路径：菜单 → 信任区 → 添加文件；另需查看「安全日志」里驱动加载的拦截记录并允许。

**这一点无法自动化**，正式版必须在首次启用时给出明确指引。

### 3.2 同名僵尸服务导致加载失败

若系统里已存在名为 `WinDivert` 服务且其 `BINARY_PATH_NAME` 指向不存在的文件（本机由 CMCCAcc 中国移动加速器残留），`WinDivertOpen` 会返回 `ERROR_FILE_NOT_FOUND (2)`。

处理：`sc query WinDivert` 查看 `BINARY_PATH_NAME`，确认文件不存在后 `sc delete WinDivert` 再重试。

### 3.3 驱动文件清单

- `WinDivert.dll` ≈ 47 KB
- `WinDivert64.sys` ≈ 94 KB
- 协议：BSD（可随商业软件分发，需在关于页声明）

---

## 4. POC 源码

完整可运行的最小实现当时放在仓库的 `tools/wd-poc`，后随仓库精简移除；其验证方法与本文件记录一致，三个能力：

1. TCP 首包拆 10 字节（按端口 + UU 服务器 IP 过滤）
2. UDP 出站末字节翻转 / 入站还原
3. 基于 `WinDivert` 的 NETWORK 层过滤

用法：

```
wd_poc.exe <tcpChunk> <tcpDelayMs> <udpPort> <tcpPorts>
wd_poc.exe 10 15 9999 8764,8080
```

需管理员运行（加载驱动）。

---

## 5. 实测有效范围

按上述三层方案组合后实测：

- **UU 登录**：正常（窗口从 `UUAuth` 变为 `UU加速器`）
- **云联机**：正常（用户确认）
- TLS 分片代理：193 次连接分片，仅 1 次失败
- UDP 探测：出包 1500+，入包数量恢复到可用水平

部分 UDP 节点即使绕过 DPI 也不回包（测试的 6 个节点里只有 `1.71.89.27` 稳定响应），属于节点侧或校园网到这些 IP 的 UDP 路由问题，不影响整体可用性。

---

## 6. 工程化实现（2.1.2.0 起）

三层能力已整合进客户端，实现位置：

| 文件 | 职责 |
| --- | --- |
| `AutoLoginNet.Core/SniFix/WinDivertNative.cs` | WinDivert 的 P/Invoke 声明与报文地址结构 |
| `AutoLoginNet.Core/SniFix/WinDivertDriverLoader.cs` | 驱动加载失败的诊断文案与残留服务自愈 |
| `AutoLoginNet.Core/SniFix/UuProtocolDisguiser.cs` | 协议伪装本体（TCP 首包拆分 + UDP 末字节翻转） |
| `AutoLoginNet.App/Infrastructure/SniFixService.cs` | 生命周期编排：与 TLS 分片代理同启同停 |
| `AutoLoginNet.App/ViewModels/NetworkToolsViewModel.SniFix.cs` | 两层分别报数的状态文本 |

关键设计：

- **驱动随程序目录部署**：`WinDivert.dll` 与 `WinDivert64.sys` 通过 csproj 的 `Link` 落到输出根目录（P/Invoke 按程序目录解析，dll 按同目录找 sys），并随 MSI 打包。
- **失败降级**：协议伪装启动失败只记日志、不抛出，TLS 分片继续工作。驱动被安全软件拦截时，界面会显示具体原因和放行指引，而不是让整个功能不可用。
- **残留服务自愈**：加载失败且错误码为 2 时，检查同名服务的驱动文件是否真的不存在，确认后才 `sc delete` 并重试一次——不会误伤正常安装的 WinDivert。
- **退出即卸载**：所有句柄关闭后驱动服务自动停止，不留后台驱动。
- **只在需要时启用**：仅当启用 UU 分组时才启动协议伪装（腾讯 HTTPDNS 分组只需 TLS 分片）。
- **参数可配置**：TCP 分段大小/间隔、UU 节点端口、私有协议服务器 IP、UDP 解析服务器与超时都在 `sni-fix.yaml` 的 `uu` / `udpDns` 节点里，默认值即本文实测值（见 [配置说明](CONFIGURATION.md)）。

### 部署限制（必须告知用户）

内核驱动需要安全软件放行，**这一步无法自动完成**。安装后首次启用 UU 开关时，若驱动被拦截，界面会提示把以下文件加入信任区：

```
<安装目录>\WinDivert64.sys
<安装目录>\WinDivert.dll
<安装目录>\AutoLoginNet.exe
C:\Windows\System32\drivers\WinDivert64.sys
```

不同安全软件策略不同（火绒/360/腾讯管家/卡巴），文案只能给出通用指引，无法保证一次成功。

---

## 7. 未决问题

- UDP 节点探测的回包率仍偏低（部分节点不响应），未确认是节点限流还是校园网到特定 IP 的 UDP 路由问题。
- 三层方案是**针对该校园网当前策略**的实测结果，网络策略若调整需重新验证。
- 尚未验证 UU 远程（GameViewer）在完整三层方案下的表现。
