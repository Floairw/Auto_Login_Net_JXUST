# YAML 配置文件编写指南

本指南面向**直接编辑配置文件**的用户，讲清怎么改、哪些写法有效、写错会怎样。
每个配置项的字段含义、默认值与完整示例见 [配置说明](CONFIGURATION.md)；本指南不重复罗列字段，只聚焦编写方法与避坑。

---

## 1. 先知道这些（改配置的正确姿势）

| 事项 | 说明 |
| --- | --- |
| 文件位置 | 安装目录下的 `Appdata\`（与 `AutoLoginNet.exe` 同目录），例如 `D:\Apps\AutoLoginNet\Appdata\` |
| 何时生成 | 首次在设置页点「保存」时生成；从旧版升级则在首次启动时自动迁移 |
| 生效时机 | 程序**启动时**读取一次，运行中不会重读 → 改完必须重启程序 |
| 修改流程 | 退出程序 → 编辑 YAML → 启动程序 |
| 运行中修改的后果 | 不生效；此时若在设置页点「保存」，程序会用内存里的旧配置**覆盖**你刚改的文件 |
| 设置页保存会重写全部 6 个文件 | 程序按配置模型重新序列化写回：手写的**注释、空行、字段顺序会丢失**，未知字段会被丢弃。改前建议复制一份备份 |
| 文件编码 | UTF-8（带不带 BOM 都可以）。不要保存成 ANSI/GBK，否则中文会乱码 |
| 缩进 | 2 个空格；**禁止使用 Tab** |

> 经验：先备份 `Appdata` 整个目录，再动手改。出问题把备份目录复制回去即可恢复。

---

## 2. YAML 最小语法速查（针对本项目）

以下只覆盖本项目六个文件实际用到的语法，不追求 YAML 完整规范。

### 2.1 键值、缩进与注释

```yaml
# 井号开头的一行是注释
enabled: true            # 行尾也可以写注释
port: 801
host: "10.17.8.18"
```

- 冒号后面**必须有一个空格**：`port: 801` 正确，`port:801` 错误。
- 子级比父级多缩进 2 个空格：

```yaml
logging:
  maxFileSizeMb: 5
  retainedFileCount: 5
```

- 同一层级的所有键必须左对齐；缩进多了少了都会解析失败。

### 2.2 字符串与引号

含以下字符的值**必须加引号**，否则会被 YAML 当成语法：

- `#`（后面的内容会被当注释截掉）
- `:` 后跟空格
- 以 `{` `[` `&` `*` `?` `|` `>` `-` `@` 开头
- 值结尾或开头有空格

常见规则：

| 值类型 | 建议写法 | 说明 |
| --- | --- | --- |
| IPv4 | `"10.16.17.37"` | 不加引号通常也能读，但建议加 |
| IPv6 | `"2001:250:6c0b:6010::10:50"` | **必须加引号**（含冒号） |
| 域名 | `jw.jxust.edu.cn` | 可不加；含特殊字符时加 |
| URL | `"http://speedtest.jxust.edu.cn"` | 建议加 |
| 中文说明 | `comment: "教务系统"` | 建议加；含 `#` 时必须加 |

引号用双引号或单引号；值本身含双引号时用单引号包住。

### 2.3 布尔与数字

- 布尔只能写 `true` 或 `false`（小写）。不要写 `是/否`、`Yes/No`、`1/0`。
- 数字直接写，不要加引号：`port: 801`。写成 `port: "801"` 可能导致该文件读取失败、整组配置回退默认值。

### 2.4 列表

```yaml
pingTargets:
  - 10.17.8.18
  - baidu.com
  - 223.5.5.5
```

- 每个 `- ` 独占一行，`-` 与值之间一个空格。
- 列表项的缩进必须一致；`-` 通常比父键多缩进 2 个空格。
- 行内写法 `[10.17.8.18, baidu.com]` 也能读，但设置页保存后会改回缩进写法。
- **列表为空不会生效**：程序会保留内置默认项，无法靠清空列表删掉全部默认项。

### 2.5 映射（对象）

```yaml
groups:
  uu-remote:
    enabled: true
    domains:
      - host: api.nrd.nie.163.com
        fallbackIp: "112.13.123.98"
```

多级对象靠缩进表示层级，本项目只有 `auth`、`probes`、`logging`、`startup`、`groups` 等少数几处用两级以上。

---

## 3. 六个文件怎么写

以下只给最小示例与编写要点；完整字段表、默认值见 [配置说明](CONFIGURATION.md)。

### 3.1 auth.yaml —— 认证服务器与网络探测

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

| 键 | 取值范围 | 说明 |
| --- | --- | --- |
| `port` | 1–65535 | 越界自动收敛 |
| `httpTimeoutSeconds` | 1–120 | 秒 |
| `campusProbeTimeoutMs` / `externalProbeTimeoutMs` | 200–30000 | 毫秒 |
| `externalFallbackTcpPort` | 1–65535 | 外网探测失败时尝试的 TCP 端口 |

只有网络中心调整了认证服务地址时才需要改这里；其他情况保持默认。

### 3.2 app.yaml —— 日志与启动策略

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
```

| 键 | 取值范围 | 说明 |
| --- | --- | --- |
| `maxFileSizeMb` | 1–512 | 单个日志文件上限 |
| `retainedFileCount` | 1–50 | 保留的滚动日志份数 |
| `inMemoryCapacity` | 100–10000 | 内存中保留的日志条数 |
| `developerLog` | true/false | 开发者日志（详细诊断，默认关闭） |
| `networkReadyMaxRetries` | 1–300 | 开机等待网络就绪的最大次数 |
| `networkReadyRetryDelayMs` | 100–60000 | 每次重试间隔（毫秒） |
| `healthCheckIntervalMinutes` | 0–240 | 在线状态巡检间隔；0 表示不巡检 |
| `loginRetryCount` | 0–10 | 登录失败重试次数 |
| `loginRetryDelaySeconds` | 1–300 | 登录重试间隔（秒） |

### 3.3 dns.yaml —— DNS 优选提供商

```yaml
providers:
  - name: 114 DNS
    primary: "114.114.114.114"
    backup: "114.114.115.115"
  - name: 阿里 DNS
    primary: "223.5.5.5"
    backup: "223.6.6.6"
```

- 列表顺序就是界面上的测速顺序，可自行增删。
- `name` 可留空（界面显示空名字）；`primary` **必填**，为空的项会被忽略；`backup` 可留空。
- 整个列表为空或全部无效时，程序回退内置的 5 个提供商。
- 不要填非 DNS 服务器地址：测速只会显示「—」，不影响其他项。

### 3.4 hosts.yaml —— 校内域名解析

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

- `enabled: false` 关闭「校内域名解析」功能（开关不可用）。
- 每条 `ipAddress` 与 `hostName` 都必填；任一项为空会被忽略。
- IPv6 地址必须加引号；`comment` 会写进 hosts 托管块，可留空字符串。
- 列表为空时回退内置 17 条；想完全停用请改 `enabled`。
- 程序只维护 hosts 里带标记的托管块，不会动你自己手写的条目。

### 3.5 sni-fix.yaml —— SNI 修复

```yaml
enabled: true
groups:
  uu-remote:
    enabled: true
    domains:
      - host: api.nrd.nie.163.com
        fallbackIp: "112.13.123.98"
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

uu:
  tcpChunkSize: 10
  tcpChunkDelayMs: 15
  tcpPorts: [8764, 8080]
  hostIps:
    - 42.186.111.140
    - 59.111.44.23
  udpProbePort: 9999

udpDns:
  servers: ["223.5.5.5", "114.114.114.114"]
  timeoutMs: 2000
  cacheSeconds: 300
```

- `groups` 下的键名**固定**为 `uu-remote` / `uu-accelerator` / `tencent-httpdns` / `qoder-cn`，写错名字该分组不生效（会被忽略）。
- 分组开关默认全部关闭；界面上「UU」开关同时控制 UU 两个分组。
- `preferFallbackIp: true` 让该域名固定走 `fallbackIp` 而不查 DNS；Qoder CN 默认用可达 GA 入口 `120.24.46.217`。开启该标记必须同时填写合法 `fallbackIp`，否则配置体检报错。
- `uu` 与 `udpDns` 是协议伪装与 UDP 解析参数，**一般不需要改**：默认值即实测有效值。
- 改这两个节点后需重启程序（参数在服务重建时读取）；`hostIps` 目前不校验 IP 格式，填错会导致协议伪装启动失败并降级为仅 TLS 分片（日志会记录）。

| 键 | 取值范围 |
| --- | --- |
| `uu.tcpChunkSize` | 1–1460 |
| `uu.tcpChunkDelayMs` | 0–1000 |
| `uu.udpProbePort` | 1–65535 |
| `uu.tcpPorts` | 最多 32 个端口 |
| `uu.hostIps` | 最多 64 个 IP |
| `udpDns.timeoutMs` | 100–10000 |
| `udpDns.cacheSeconds` | 0–3600 |

### 3.6 tools.yaml —— 工具页外链与诊断目标

```yaml
campusSpeedTestUrl: http://speedtest.jxust.edu.cn
internetSpeedTestUrl: http://wangsuceshi.bmcx.com
pingTargets:
  - 10.17.8.18
  - baidu.com
  - 223.5.5.5
  - www.jxust.edu.cn
```

- 两个 URL 会原样显示在工具页；`pingTargets` 是网络诊断页预置的探测目标（IP 或域名均可）。
- 空项会被忽略；列表为空时回退内置 4 项。

---

## 4. 程序如何对待写错的配置（容错行为）

| 情况 | 程序行为 |
| --- | --- |
| 单个文件缺失 / 为空 / 语法错误 | 只有该文件对应的配置回退内置默认值，其余文件照常读取；日志记一条「配置」分类的警告 |
| 写了未知的键 | 读取时**忽略**，不报错；设置页保存后这些键会消失（被丢弃） |
| 数值超出范围 | 自动收敛到边界值（如 `port: 99999` 变成 65535），不报错 |
| 布尔 / 数字类型写错 | 该文件可能整体解析失败 → 该组配置回退默认值 |
| 列表为空 | 保留内置默认列表（清空不生效） |
| 六个文件全部读取失败 | 全部回退默认配置，程序仍可启动 |
| 上次读取失败后又在设置页保存 | **拒绝写入**，原文件保持不变并提示原因；确认丢弃损坏的配置后用「恢复默认配置」覆盖 |

配置相关日志统一带「配置」分类，位置：安装目录下 `Log\autologin.log`。也可以在设置页「数据与关于」里直接打开数据目录。

---

## 5. 常见错误对照

| 错误写法 | 现象 | 正确写法 |
| --- | --- | --- |
| 用 Tab 缩进 | 整个文件解析失败，回退默认 | 改用 2 个空格 |
| `port:801` | 键值解析错误 | `port: 801` |
| 列表项缩进不一致 | 解析失败 | 所有 `- ` 缩进一致 |
| IPv6 不加引号 | 被解析成映射或报错 | `"2001:250:..."` |
| 中文注释含 `#` 未加引号 | `#` 之后的内容被当注释截掉 | 整段加引号 |
| `enabled: 是` | 类型错误，回退默认 | `enabled: true` |
| 键名写成 `Enabled` | 不匹配被忽略，用默认值 | 照抄示例的 camelCase 写法 |
| `port: "801"` | 类型转换失败，可能回退默认 | `port: 801`（不加引号） |
| 用记事本保存成 ANSI | 中文乱码、解析失败 | 另存为 UTF-8 |
| 程序运行中修改文件 | 不生效，且可能被设置页保存覆盖 | 先退出程序再改 |

---

## 6. 改完自查清单

- [ ] 程序已经退出（任务管理器里没有 `AutoLoginNet.exe`）
- [ ] 缩进全部是 2 个空格，没有 Tab
- [ ] 冒号后面都有空格
- [ ] IPv6、含 `#` / `:` / 特殊符号的值都加了引号
- [ ] 布尔只有 `true` / `false`
- [ ] 数字没有加引号
- [ ] 列表项缩进一致、每项以 `- ` 开头
- [ ] 键名与示例一致（camelCase）
- [ ] 文件保存为 UTF-8
- [ ] 重启程序后功能符合预期；异常时搜索日志里的「配置」分类

---

## 附：与「设置页」的关系

- 设置页里能调的项目（认证服务器、日志上限、主题、托盘等）改完点「保存」即可，程序会写回对应 YAML，**不需要手改文件**。
- 手改 YAML 适合设置页没有暴露的项（例如 DNS 提供商列表顺序、hosts 条目、SNI 分组域名表、uu/udpDns 参数）。
- 手改与设置页保存不要混着来：程序运行期间以内存中的配置为准，设置页保存会覆盖手改内容。正确顺序是「退出 → 手改 → 启动 → 只用界面」或「退出 → 手改 → 启动 → 需要时再保存（保存后以界面为准）」。
