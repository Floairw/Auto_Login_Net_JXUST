# Auto_Login_Net_JXUST

江西理工大学（JXUST）校园网 **Dr.COM ePortal** 认证客户端。基于 **WinUI 3（Windows App SDK）** 的桌面应用：一键认证、开机自动登录、DNS 优选、上网网卡与系统首选网卡切换、校内域名解析、游戏平台 SNI 修复。

> **第三方非官方软件**：与学校及学校网络中心、信息中心无隶属或授权关系。完整条款见仓库根目录 [免责声明.txt](免责声明.txt)（安装向导的许可协议页即此全文）。

> **下载、安装、构建与部署**见 [部署与构建文档](docs/DEPLOYMENT.md)；版本变更见 [CHANGELOG.md](CHANGELOG.md)。

---

## 功能

| 模块 | 说明 |
| --- | --- |
| **一键登录** | 自动探测网络环境 → 提交认证 → 分类反馈结果（成功 / 已在线 / 密码错误 / 欠费停机 / 网络异常） |
| **自动登录** | 「启动时自动登录」打开后，启动程序即用已保存凭据登录；瞬时失败按配置自动重试 |
| **注销断网** | 主动断开校园网认证会话（等价于门户上的「注销」）；仅在外网可达时可用，带二次确认 |
| **网络状态** | 首页与侧栏共享同一份探测结果，并行探测认证服务器与外网连通性，明确告知「需要认证 / 无需认证 / 网络未知」 |
| **开机自启** | 首页开关即可启用，以「登录时 + 最高权限」计划任务静默认证；可勾选「开机自启时最小化到系统托盘」，开机后只在托盘完成登录、不弹窗口 |
| **凭据安全** | Windows DPAPI（当前用户 + 附加熵）加密；文件复制到其他机器或用户账户下均无法解密 |
| **DNS 优选** | 用**真实 DNS 查询**测量各公共 DNS 的解析延迟（而非 ICMP Ping），逐项显示首选/备选延迟并给出推荐组合；探测包**绑定「上网网卡」选中的那张卡的 IP 发出**，DNS 也只写这张卡——测的和改的都是同一张指定网卡 |
| **上网网卡选择** | 默认「自动选择（按默认路由）」，也可在网络工具页或托盘右键菜单里手动指定（按网卡名持久化）。指定后**只认这张卡**：它不存在或未连接时直接提示不可用，不会偷偷改用路由表选出的另一张 |
| **系统首选网卡** | 把选中的上网网卡真正改成系统首选：同时调 **IPv4 接口跃点**（首选 10、其余 9000）和 **IPv4 默认路由跃点**（首选 0、其余 9000）——只改接口跃点不够，默认路由自带跃点时 Windows 仍按路由选路；改前把原值存成快照，随时可「恢复系统自动跃点」；默认路由改动只到下次重启；改完自动清系统目标缓存 |
| **校内域名解析** | 「网络工具 → 修改 hosts 文件」把 JXUST 校内站点映射写入 hosts（内置 16 条），解决「改用公共 DNS 后教务、办事大厅、校园卡等访问不了」；只维护带标记的区块，不动手写条目，写入前自动备份 |
| **游戏平台 SNI 修复** | 针对校园网对 UU 远程 / UU 加速器 / 腾讯 HTTPDNS 的封锁：hosts 接管 + 本机 TLS 分片代理解决 SNI 阻断，WinDivert 协议伪装解决 UU 私有协议与 UDP 节点探测；界面上的「UU」开关合并控制 UU 两组，腾讯 HTTPDNS 独立开关 |
| **连通性诊断** | Ping 失败自动回退 TCP 443，避免对端丢弃 ICMP 时误判为断网 |
| **运行日志** | 实时查看、按级别/关键字过滤；密码等敏感字段写入前已脱敏；增量渲染，长日志不卡顿；可在设置页开启「开发者日志」记录详细诊断信息 |
| **最小化到托盘** | 点「最小化」时窗口收进系统托盘而不是任务栏；可在设置里让「关闭主窗口」也收进托盘；左键/双击图标还原，右键菜单提供「显示主窗口」/「上网网卡」（选中网卡会真正改系统跃点，直接生效）/「退出程序」 |
| **主题** | 跟随系统 / 浅色 / 深色，全部使用系统 Fluent 主题资源 |

---

## 使用说明

### 首页

登录、网络状态、开机自启与注销都在首页；勾选「启动时自动登录」后无需再手动点击。

### 网络工具

DNS 优选、上网网卡、系统首选网卡、校内域名解析、游戏平台 SNI 修复、诊断与测速都在这一页；先确认「上网网卡」再测 DNS，SNI 修复期间需保持本程序运行。

### 运行日志

按级别与关键字过滤；在设置页开启「开发者日志」后，筛「调试及以上」可查看详细诊断信息。

### 设置

- **外观**：主题（跟随系统 / 浅色 / 深色）、启动时自动检测网络环境、关闭主窗口时最小化到系统托盘、登录成功时记住账号密码。
- **认证服务器**：服务器地址、端口、登录接口路径、HTTP 超时（默认 3 秒，范围 1–120 秒）。仅在网络中心调整了服务地址时才需要修改。
- **工具**：校园内网测速页与外网测速页外链。
- **数据与关于**：版本号、配置目录、日志文件路径、开发者日志开关、「打开数据目录」「恢复默认配置」（不删除已保存凭据）。

### 托盘与退出

- 关闭主窗口是否退出由「设置 → 外观 → 关闭主窗口时最小化到系统托盘」决定：默认退出，勾选后只收进托盘，退出用托盘右键菜单。
- 托盘「上网网卡」菜单与网络工具页等价（会真正改系统跃点）；失败时窗口会从托盘还原并提示原因。
- Windows 11 默认把新托盘图标折叠进「^」，程序会尽量设为常驻显示，并在首次最小化时给出说明。

> 注：从命令行直接运行构建产物时，若 exe 所在目录被打了低完整性标签（沙箱环境），托盘图标可能不可用并退化为普通最小化（日志会记录）。

---

## 配置

业务配置位于安装目录下的 `Appdata\`，按功能拆成 6 个 YAML 文件：首次在设置页保存时生成；从旧版升级则在首次启动时自动迁移。每个文件只放一类配置，改其中一项不会牵动其余文件。

| 文件 | 用途 |
| --- | --- |
| `auth.yaml` | 认证服务器与网络探测 |
| `app.yaml` | 日志滚动与启动/重试策略 |
| `dns.yaml` | DNS 优选的提供商列表 |
| `hosts.yaml` | 校内域名解析（hosts 注入）映射 |
| `sni-fix.yaml` | 游戏平台 SNI 修复的总开关与各分组域名表 |
| `tools.yaml` | 工具页外链与诊断目标 |

缩进统一两个空格，字段名 camelCase，域名与 IP 一律写成字符串。下面各文件的示例取自内置默认值（`hosts.yaml` 为节选；`sni-fix.yaml` 的分组开关默认全部关闭，示例展示的是开启后的样子）。

### auth.yaml —— 认证服务器与网络探测

`@yaml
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
`@

### app.yaml —— 日志与启动策略

`@yaml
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
`@

### dns.yaml —— DNS 优选的提供商列表

`providers` 是 DNS 优选页参与测速与推荐的候选，可自行增删（`primary` 必填，`backup` 可留空）：

`@yaml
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
`@

### hosts.yaml —— 校内域名解析（hosts 注入）

`enabled` 控制「修改 hosts 文件」功能是否可用；`entries` 是要注入的校内映射（内置 16 条，下面节选 3 条）：

`@yaml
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
`@

### sni-fix.yaml —— 游戏平台 SNI 修复

`enabled` 是功能总开关（关闭时界面整块隐藏）；`groups` 下的键名固定为 `uu-remote` / `uu-accelerator` / `tencent-httpdns`，分组开关默认全部关闭，需要时把对应分组的 `enabled` 改为 `true`。`domains` 里 `host` 是要接管的域名，`fallbackIp` 是它的兜底地址：

`@yaml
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
`@

### tools.yaml —— 工具页外链与诊断目标

`@yaml
campusSpeedTestUrl: http://speedtest.jxust.edu.cn
internetSpeedTestUrl: http://wangsuceshi.bmcx.com
pingTargets:
  - 10.17.8.18
  - baidu.com
  - 223.5.5.5
  - www.jxust.edu.cn
`@

### 旧版配置的自动迁移

- 旧版数据目录 `%AppData%\AutologinForDrcom` 下的文件会先整体复制到安装目录的三个子目录（配置类进 `Appdata`、`autologin.log*` 进 `Log`、`hosts.backup.*.txt` / `adapter-priority.json` / `*.bak` 进 `Backup`；目标已存在则跳过；复制成功后删除旧文件，旧目录清空后自动删除）。
- 已经运行过「数据已放到安装目录、但备份类文件仍在 Appdata」版本的用户：首次启动时会把 `Appdata` 里这些备份文件自动搬到 `Backup`（搬移后 `Appdata` 中的副本删除），无需手工处理。
- 首次启动时数据目录里没有任何 YAML、且存在旧 `appsettings.json`：读取旧 JSON 拆成 6 个 YAML，6 个文件都写成功后把旧文件改名为 `appsettings.json.bak`（保留可回滚，程序不再读取）。写入失败则不改名，避免旧配置被藏起来。
- 旧 `appsettings.json` 里的 `tools.enableHostsFeature`、`tools.enableSniFixFeature`、`tools.hostsEntries` 分别落到 `hosts.yaml` 的 `enabled` / `entries` 与 `sni-fix.yaml` 的 `enabled`；旧 `ui-settings.json` 的 `sniFix` 分组开关在 `sni-fix.yaml` 不存在时迁入该文件。
- 六个 YAML 全部生成后才把旧 JSON 改名为 `.bak`；若上次迁移只写出了一部分文件（旧 JSON 还在、又没有 `.bak`），下次启动会重新迁移，避免旧配置被静默忽略。
- 已经有完整 YAML 时不再读取旧 JSON。全新安装（既没有旧配置也没有旧界面设置）不生成文件，等用户在设置页保存时再落盘。

**容错**：单个 YAML 缺失或格式错误时，只有该文件对应的配置项回退内置默认值，其余文件照常读取，并写一条「配置」分类的警告日志；数值越界会被收敛到安全范围；六个文件整体读取异常时才回退全默认配置。配置损坏不会导致程序无法启动。

---

## 数据与安全

数据、日志、备份都在**安装目录**（与程序 exe 同目录）下，分三个子目录：

| 路径 | 内容 |
| --- | --- |
| `{安装目录}\Appdata\{auth,app,dns,hosts,sni-fix,tools}.yaml` | 业务配置：6 个 YAML 文件按功能拆分（旧版数据首次启动自动迁入） |
| `{安装目录}\Appdata\ui-settings.json` | 界面偏好（JSON：主题、上网网卡、托盘与登录偏好等） |
| `{安装目录}\Appdata\credentials.json` | 凭据（密码为 DPAPI 密文，含 SchemaVersion 校验） |
| `{安装目录}\Appdata\adapter-priority-result-*.json` 等 | 旧版本提权子命令的结果文件残留（本版本已移除子命令；启动清理仍会回收超过 1 天的历史文件） |
| `{安装目录}\Log\autologin.log` | 日志（按大小滚动，自动脱敏） |
| `{安装目录}\Backup\hosts.backup.yyyyMMdd-HHmmss.txt` | 写入 hosts 前的原文备份（内容没变化不备份、相同内容复用；保留最近 10 份） |
| `{安装目录}\Backup\appsettings.json.bak` | 旧版单一 JSON 配置迁移成 YAML 后的备份（可回滚，程序不再读取） |
| `{安装目录}\Backup\adapter-priority.json` | 系统首选网卡的恢复记录（修改系统跃点前的备份，恢复成功后删除） |

**从旧版升级**：首次启动时若发现旧数据目录 `%AppData%\AutologinForDrcom`（程序自动识别），会按类别把文件复制到安装目录的 `Appdata` / `Log` / `Backup`（目标已存在则跳过）；**复制成功后删除旧文件，旧目录清空后自动删除**（处理失败的文件保留在旧目录，下次启动重试）。之后只读写安装目录。**卸载程序会删除这三个目录及其全部内容**（升级安装不删，否则会丢配置与日志）。打包验证脚本通过环境变量 `AUTOLOGIN_DATA_DIR` 把数据根目录指向临时目录，不影响真实数据。

**数据与备份目录会自己清理**：程序启动时清一次，之后每 24 小时一次。策略保守、只动下面两类文件（hosts 备份在 `Backup` 目录、结果文件在 `Appdata` 目录）：

- `hosts.backup.*.txt`：按备份时间保留最近 10 份，更早的删除（只有内容变化时才生成备份，内容相同会复用旧文件）；
- 旧版本提权子命令的结果文件（`adapter-priority-result-*.json` / `dns-result-*.json` / `hosts-result-*.json`）：本版本已删除这些子命令，清理只用于回收历史残留，只删超过 1 天的。

配置、凭据、日志、恢复记录等文件一概不碰；单个文件删不掉（被占用/只读）只记日志、不中断其余清理。每次清理的数量写进日志（分类「维护」），删除 0 个时只记 Debug。

安全设计要点：

- **日志双重脱敏**：写入前用正则把 `password` / `token` / `secret` 等字段值替换为 `@***`@，且账号只保留前 2 位与末 1 位。
- **凭据格式带版本号**：遇到不受支持的凭据格式会明确提示重新登录，而不是静默降级使用。
- **管理员权限**：应用清单声明 `requireAdministrator`，程序始终以管理员身份运行——计划任务、DNS、hosts、网卡跃点都直接生效，不再反复弹 UAC。
- **hosts 写入可靠**：原地写入而非「临时文件改名替换」（部分安全软件的 HIPS 会拦截对 hosts 的改名覆盖），写完立即回读比对，不一致就用写入前的内容回滚。
- **开发者日志默认关闭**：Debug 级详细诊断信息只有在用户显式开启后才写入，且同样经过脱敏。

> **关于密码传输**：认证服务器 `/eportal/portal/login` **只从 URL 查询串读取账号与密码**，完全不解析 POST body（实测：凭据放在 body 中会返回「无法获取用户认证账号！」）。因此密码必须出现在 URL 中——这是服务器端的既有约定，客户端没有替代方案。风险由两点收敛：请求只发往校园网内网的明文 HTTP 门户（`http://10.17.8.18:801`），且日志在写入前会把 `user_password` 脱敏。

---

## 项目结构

`@
AutoLoginNet.Core      # 领域逻辑（net10.0，无 Windows 依赖，可跨平台测试）
├─ Auth/               # Dr.COM ePortal 认证、注销与响应解析
├─ Configuration/      # 配置模型、校验与 YAML 读写
├─ Credentials/        # 凭据存储（加密算法通过接口注入）
├─ Diagnostics/        # 日志、脱敏与开发者日志过滤
├─ Hosts/              # hosts 托管块解析与生成
├─ Network/            # 网络探测、认证需求判定、DNS/跃点数据模型
├─ Services/           # 登录编排、开机自启、Ping、静默登录
└─ SniFix/             # TLS 分片代理、WinDivert 协议伪装、UDP DNS 解析

AutoLoginNet.Windows   # 平台实现（net10.0-windows）
├─ DpapiCredentialProtector      # DPAPI 加解密
├─ WindowsNetworkAdapterResolver # 按路由选择上网网卡
├─ WindowsAdapterPriorityService # netsh 读写 IPv4 接口跃点与默认路由跃点（先存快照、回读校验、失败回滚）
├─ WindowsDnsService             # netsh 读写 DNS（回读校验、失败回滚）
├─ WindowsHostsFileService       # hosts 托管块写入（原地写 + 回读校验 + 失败回滚）
├─ DnsResolverCache              # 刷新系统 DNS 解析缓存
└─ ProcessRunner                 # 外部进程执行（含编码处理）

AutoLoginNet.App       # WinUI 3 界面（net10.0-windows10.0.19041.0）
├─ Pages/              # 首页 / 网络工具 / 运行日志 / 设置
├─ ViewModels/         # MVVM 视图模型
├─ Infrastructure/     # 主题、界面设置、托盘图标、单实例守卫、Shell 辅助等
├─ Mvvm/               # 轻量 MVVM 基类（无第三方依赖）
├─ Styles/             # 全局样式与主题资源
├─ UiSupport/          # 值转换器
└─ WinDivert/          # WinDivert.dll / WinDivert64.sys（协议伪装层依赖）

AutoLoginNet.Tests     # 单元测试（MSTest 4 + Microsoft.Testing.Platform，340 个用例）

Setup/                 # 打包与安装脚本 + WiX 工程（见 docs/DEPLOYMENT.md）

docs/                  # 文档与技术记录
                       #   DEPLOYMENT.md：部署、构建、打包与安装排障
                       #   uu-blocking-analysis-report.md / uu-blocking-bypass.md：UU 阻断修复的技术记录
`@

依赖方向严格单向：`App → Windows → Core`。Core 不引用任何 Windows API，因此认证解析、凭据格式、日志脱敏等关键逻辑都能在测试中直接验证。

---

## 部署与构建

安装包下载与安装、运行时要求、离线分发、构建与打包、命令行参数、升级卸载、测试验证与部署排障，见 **[docs/DEPLOYMENT.md](docs/DEPLOYMENT.md)**。

---

## 故障排查

| 现象 | 处理 |
| --- | --- |
| 程序启动即闪退、没有任何界面 | 属部署问题：缺运行时。见 [部署文档的「缺运行时会怎样」](docs/DEPLOYMENT.md#11-缺运行时会怎样) |
| 提示「网络异常 / 无法连接认证服务器」 | 确认已连接校园网；在设置页核对认证服务器地址与端口 |
| 提示「账号不可用」 | 账号欠费或停机，需前往网络中心处理 |
| 点了「注销」后上不了网 | 这是预期行为（注销会主动断开会话）。重新点「立即登录」即可恢复 |
| 注销按钮是灰的 | 只在检测到外网可达时才可注销；先点「重新检测」，或本来就没在线 |
| 开机后没有自动认证 | 在首页确认开机自启已开启（程序以管理员身份运行，会直接注册计划任务） |
| hosts 写入失败，提示被安全软件拦截 | 火绒等 HIPS 会拦截对 `drivers\etc` 目录的改名/新建；程序已改为原地写入，若仍失败请在该安全软件里放行本程序，或临时退出后重试 |
| 校内站点访问不了 | 「网络工具 → 修改 hosts 文件」写一次 hosts；只维护带标记的区块，不动手写条目 |
| 换了地方上网无法认证 | 打开首页的「跳过网络检测，直接认证」再试 |
| 「设为系统首选网卡」提示失败 | 该操作要改系统网络配置（程序以管理员身份运行，不会弹 UAC）；失败时会话日志有 netsh 的原始错误。若系统跃点被改乱，点同一页的「恢复系统自动跃点」 |
| 设了首选网卡，上网/认证还是走别的网卡 | 打开「网络工具」看状态文本是否真的成功；若成功仍走旧网卡，用 `Find-NetRoute -RemoteIPAddress 8.8.8.8` 看 InterfaceAlias。默认路由的跃点只写到下次重启，重启后系统会重建路由——重新点一次「设为系统首选网卡」即可。已建立的连接不会迁移，重启对应软件即可 |
| DNS 优选提示「指定的上网网卡「X」不存在或未连接」 | 之前选的那张网卡被拔掉、禁用或改名了（USB 共享网卡重连后常从「以太网 2」变成「以太网 3」）。在「网络工具 → 上网网卡」里重新选一张，或改回「自动选择（按默认路由）」——程序**不会**替你换一张卡继续改 DNS |
| DNS 优选测出的延迟明显不对 / 像是别的网卡的延迟 | 先确认「上网网卡」选的是哪张、状态文本里的「（经由「X」）」与之是否一致；探测包绑定这张卡的 IP 发出，拔掉/断开时会直接测不到而不是走别的卡 |
| DNS 测速中部分服务器显示「—」 | 属正常：这些 DNS 在当前网络下不提供解析服务（校园网通常只放行国内解析器，腾讯 / Google / Cloudflare 的 53 端口会被拦截）。能测出延迟的即为可用 |
| 托盘切换上网网卡没反应或提示失败 | 选中网卡会真正改系统跃点（程序以管理员身份运行，不再弹 UAC）。失败时窗口会从托盘还原并给出原因；「自动选择」在没有恢复记录时只保存偏好，不报错 |
| 数据目录里为什么只剩 10 份 hosts 备份 | 定时清理按「保留最近 10 份」回收旧备份，同时删除超过 1 天的提权结果文件残留；日志页搜「维护」可看到每次清理的数量 |
| 最小化后找不到程序、只在任务栏「^」里看到图标 | Windows 11 默认把新托盘图标折叠进「^」。程序会自动把自己的条目设为常驻显示；仍然折叠时点「^」展开图标即可，或右键把图标拖到任务栏。第一次最小化时程序会弹一次说明 |
| 日志说「托盘图标不可用，已改为普通最小化」 | 进程与资源管理器通信失败（低完整性级别、资源管理器刚重启等）。重新启动程序通常就好；从命令行运行构建产物时可先用 `icacls AutoLoginNet.exe /setintegritylevel Medium` 取消低完整性标签，或用安装包安装后运行 |
| 需要详细排查 | 「运行日志」页可实时查看并过滤，或点「打开日志目录」；必要时在设置页开启「开发者日志」获取更详细的诊断信息 |

---

## 第三方组件与参考项目

本项目使用了以下第三方项目的代码/二进制，或参考了其实现，在此声明并致谢（各项目遵循其自身仓库中的许可条款）：

| 项目 | 用途 | 链接 |
| --- | --- | --- |
| WinDivert | UU 协议伪装所依赖的内核级报文拦截库；`WinDivert.dll` / `WinDivert64.sys` 随安装包分发 | <https://github.com/basil00/WinDivert> |
| uu-remote-tls-fix-portable | TLS SNI 分片修复方案的参考实现 | <https://github.com/Earth3Dragon/uu-remote-tls-fix-portable> |

> 上述项目版权归各自作者所有；分发或再发布本项目时，请同时遵守对应项目的许可要求（详见各仓库的 LICENSE 文件）。

---

## 许可

[MIT](LICENSE.txt)

---

## 关于

纯 AI 编写，工具为 DeepSeek Harness，模型为 DeepSeek V4.1 Flash。项目最初是作者自用的 C# CLI 脚本，后重写为当前 WinUI 3 桌面应用；[CHANGELOG](CHANGELOG.md) 中包含旧版修改信息。
