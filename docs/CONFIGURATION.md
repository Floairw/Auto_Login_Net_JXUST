# 配置说明

本文件详细说明 Auto_Login_Net_JXUST 的六个 YAML 配置文件。**只想学怎么改文件（语法、规则、避坑）请先看 [YAML 编写指南](YAML-GUIDE.md)。**程序功能、数据目录布局与安全设计见 [README](../README.md)；安装、构建与部署见 [DEPLOYMENT.md](DEPLOYMENT.md)。

---

## 配置文件位置

业务配置位于安装目录下的 `Appdata\`，按功能拆成 6 个 YAML 文件：首次在设置页保存时生成；从旧版升级则在首次启动时自动迁移。每个文件只放一类配置，改其中一项不会牵动其余文件。

| 文件 | 用途 |
| --- | --- |
| `auth.yaml` | 认证服务器与网络探测 |
| `app.yaml` | 日志滚动与启动/重试策略 |
| `dns.yaml` | DNS 优选的提供商列表 |
| `hosts.yaml` | 校内域名解析（hosts 注入）映射 |
| `sni-fix.yaml` | SNI 修复的总开关、分组域名表、固定入口与协议伪装参数 |
| `tools.yaml` | 工具页外链与诊断目标 |

缩进统一两个空格，字段名 camelCase，域名与 IP 一律写成字符串。下面各文件的示例取自内置默认值（`hosts.yaml` 为节选；`sni-fix.yaml` 的分组开关默认全部关闭，示例展示的是开启后的样子）。

---

## auth.yaml —— 认证服务器与网络探测

```yaml
auth:
  host: 10.17.8.18
  port: 801
  loginPath: /eportal/portal/login
  loginCallback: dr1003
  jsVersion: 4.1.3
  httpTimeoutSeconds: 3

probes:
  campusProbeUrl: http://10.17.8.18/
  campusProbeTimeoutMs: 3000
  externalProbeHost: baidu.com
  externalProbeTimeoutMs: 1500
  externalFallbackTcpPort: 443
```

---

## app.yaml —— 日志、启动与更新策略

```yaml
logging:
  maxFileSizeMb: 5
  retainedFileCount: 5
  inMemoryCapacity: 1000
  developerLog: false

startup:
  networkReadyMaxRetries: 12
  networkReadyRetryDelayMs: 1000
  healthCheckIntervalMinutes: 5
  loginRetryCount: 2
  loginRetryDelaySeconds: 3

# 更新通道：stable 只检查正式版，beta 包含预发布；缺省或非法值按 stable 处理
update:
  channel: stable
```

---

## dns.yaml —— DNS 优选的提供商列表

`providers` 是 DNS 优选页参与测速与推荐的候选，可自行增删（`primary` 必填，`backup` 可留空）：

```yaml
providers:
  - name: 114 DNS
    primary: "114.114.114.114"
    backup: "114.114.115.115"
  - name: 阿里 DNS
    primary: "223.5.5.5"
    backup: "223.6.6.6"
  - name: 腾讯 DNSPod
    primary: "119.29.29.29"
    backup: "119.28.28.28"
  - name: Google DNS
    primary: "8.8.8.8"
    backup: "8.8.4.4"
  - name: Cloudflare
    primary: "1.1.1.1"
    backup: "1.0.0.1"
```

---

## hosts.yaml —— 校内域名解析（hosts 注入）

`enabled` 控制「修改 hosts 文件」功能是否可用；`entries` 是要注入的校内映射（内置 17 条，下面节选 3 条）：

```yaml
enabled: true
entries:
  - ipAddress: "219.229.232.50"
    hostName: jxust.edu.cn
    comment: 官网
  - ipAddress: "2001:250:6c0b:6010::10:50"
    hostName: jxust.edu.cn
    comment: ""
  - ipAddress: "10.16.17.37"
    hostName: jw.jxust.edu.cn
    comment: 教务系统
```

---

## sni-fix.yaml —— SNI 修复

`enabled` 是功能总开关（关闭时界面整块隐藏）；`groups` 下的键名固定为 `uu-remote` / `uu-accelerator` / `tencent-httpdns` / `qoder-cn`，分组开关默认全部关闭，需要时把对应分组的 `enabled` 改为 `true`。`domains` 里 `host` 是要接管的域名，`fallbackIp` 是它的兜底地址；`preferFallbackIp: true` 表示固定使用该地址、不查 DNS（Qoder CN 用它绕过默认 GA 入口不可达，默认指向 `120.24.46.217`；入口变化时直接改这里）：

```yaml
enabled: true
groups:
  uu-remote:
    enabled: true
    domains:
      - host: api.nrd.nie.163.com
        fallbackIp: "112.13.123.98"
      - host: uu.163.com
        fallbackIp: "117.40.89.82"
  uu-accelerator:
    enabled: false
    domains:
      - host: win.uu.163.com
        fallbackIp: "106.225.239.30"
  tencent-httpdns:
    enabled: false
    domains:
      - host: dns.qq.com
        fallbackIp: "119.29.29.229"
  qoder-cn:
    enabled: false
    domains:
      - host: gateway.qoder.com.cn
        fallbackIp: "120.24.46.217"
        preferFallbackIp: true
```

### 协议伪装与 UDP 解析参数（可选）

`uu` 与 `udpDns` 两节控制底层协议伪装与 UDP 域名解析，**一般不需要改**：默认值即实测有效的值，旧版配置没有这两节时按默认值运行。改完后需重启程序生效（参数在服务重建时读取）。

| 配置键 | 默认值 | 说明 |
| --- | --- | --- |
| `uu.tcpChunkSize` | 10 | TCP 首包每段字节数，1–1460；实测 10 字节可绕过内容匹配，100 字节不能 |
| `uu.tcpChunkDelayMs` | 15 | 段间等待（毫秒），0–1000；不留间隔会被系统合并成一段，失去拆分意义 |
| `uu.tcpPorts` | `[8764, 8080]` | 需要拆分的 TCP 目标端口，最多 32 条 |
| `uu.hostIps` | 内置 6 个 UU 服务器 IP | 这些 IP 的 443 端口跑私有协议而不是 TLS，同样需要拆分；最多 64 条 |
| `uu.udpProbePort` | 9999 | UU 节点探测使用的 UDP 端口，1–65535 |
| `udpDns.servers` | `["223.5.5.5", "114.114.114.114"]` | 代理解析被接管域名时使用的 DNS，最多 16 条 |
| `udpDns.timeoutMs` | 2000 | 单次 DNS 查询超时，100–10000 |
| `udpDns.cacheSeconds` | 300 | 解析结果缓存时长（秒），0–3600 |

```yaml
uu:
  tcpChunkSize: 10
  tcpChunkDelayMs: 15
  tcpPorts: [8764, 8080]
  hostIps:
    - 42.186.111.140
    - 42.186.111.111
    - 42.186.78.193
    - 42.186.225.91
    - 42.186.118.60
    - 59.111.44.23
  udpProbePort: 9999

udpDns:
  servers: ["223.5.5.5", "114.114.114.114"]
  timeoutMs: 2000
  cacheSeconds: 300
```

越界值会被收敛到上表范围；列表为空时回落默认值。

---

## tools.yaml —— 工具页外链与诊断目标

```yaml
campusSpeedTestUrl: http://speedtest.jxust.edu.cn
internetSpeedTestUrl: http://wangsuceshi.bmcx.com
pingTargets:
  - 10.17.8.18
  - baidu.com
  - 223.5.5.5
  - www.jxust.edu.cn
```

---

## 旧版配置的自动迁移

- 旧版数据目录 `%AppData%\AutologinForDrcom` 下的文件会先整体复制到安装目录的三个子目录（配置类进 `Appdata`、`autologin.log*` 进 `Log`、`hosts.backup.*.txt` / `adapter-priority.json` / `*.bak` 进 `Backup`；目标已存在则跳过；复制成功后删除旧文件，旧目录清空后自动删除）。
- 已经运行过「数据已放到安装目录、但备份类文件仍在 Appdata」版本的用户：首次启动时会把 `Appdata` 里这些备份文件自动搬到 `Backup`（搬移后 `Appdata` 中的副本删除），无需手工处理。
- 首次启动时数据目录里没有任何 YAML、且存在旧 `appsettings.json`：读取旧 JSON 补齐 6 个 YAML（只写缺失的文件，已存在的 YAML 不覆盖）；6 个文件都齐备后才把旧文件改名为 `appsettings.json.bak`（保留可回滚，程序不再读取）。写入失败则不改名，避免旧配置被藏起来。
- 旧 `appsettings.json` 里的 `tools.enableHostsFeature`、`tools.enableSniFixFeature`、`tools.hostsEntries` 分别落到 `hosts.yaml` 的 `enabled` / `entries` 与 `sni-fix.yaml` 的 `enabled`；旧 `ui-settings.json` 的 `sniFix` 分组开关在 `sni-fix.yaml` 不存在时迁入该文件。
- 上次迁移只写出一部分文件（旧 JSON 还在、又没有 `.bak`）时，下次启动会重新迁移，避免旧配置被静默忽略。
- 已经有完整 YAML 时不再读取旧 JSON。全新安装（既没有旧配置也没有旧界面设置）不生成文件，等用户在设置页保存时再落盘。

## 容错

单个 YAML 缺失或格式错误时，只有该文件对应的配置项回退内置默认值，其余文件照常读取，并写一条「配置」分类的警告日志；数值越界会被收敛到安全范围；六个文件整体读取异常时才回退全默认配置。配置损坏不会导致程序无法启动。

**读取失败后不会用默认值覆盖原文件**：只要有一次读取发生在文件损坏或被占用时，设置页的保存就会被拒绝并提示原因，磁盘上的配置文件保持原样。确认要丢弃损坏的配置时，用设置页「数据与关于 → 恢复默认配置」显式覆盖（此时会写出全部 6 个文件）。
