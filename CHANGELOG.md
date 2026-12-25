# 更新日志

本文件记录 Auto_Login_Net_JXUST 的版本变更。
v2.0 是一次彻底重构。
每个日期一个条目，同一天的多项改动合并成该条目下的 `###` 小节。

---

## 2026-12-25

### 新增

- **Qoder CN 修复**：抓包确认默认 GA 入口在 TCP SYN 阶段无应答；新增 `qoder-cn` 分组与网络工具页开关，hosts 域名表支持 `preferFallbackIp` 固定走 `fallbackIp`（默认 `120.24.46.217`）。由于 Qoder CN 解析器绕过 hosts，且本机 DNS Client 未重新加载新增 hosts 映射，实际修复由 `QoderCnRedirector`（WinDivert）将发往 `47.116.142.188`、`8.153.206.47` 的 TCP 443 流量改写到可达入口并还原回包；随 Qoder CN 分组启停，界面状态显示重定向层。

### 修复

- **审查修复：编码与配置**：响应体经注册的 CodePages 正常解码 GBK、未知 charset 回退 UTF-8；子进程默认保持 UTF-8（Windows 11 的 netsh、sc 中文输出实测为 UTF-8），仅 schtasks 等旧工具显式按系统 ANSI 解码，避免按 GBK 误解 netsh 输出导致找不到网卡与 DNS；YAML 中 null 集合、null 元素与空字符串按空值忽略并保留默认，不再触发整份回退和保存锁死；日志滚动参数与内存容量在启动及重载后生效，自定义 DNS 提供商重载后更新并刷新网络页候选。
- **审查修复：SNI 与 Qoder CN 健壮性**：后续 TLS record 超时或断开时保留已读字节，避免分片代理丢失尾部；TLS 自检在启用 Qoder CN 时也检查 WinDivert 驱动；Qoder CN 重定向目标为空时回退默认入口，映射按本机 IP 与端口建立并随双向 FIN/RST 清理，异常退出后仍回收 CTS 与线程；退出清理与启动 hosts 对齐共用服务闸并阻止退出后的写回；校园网守卫增加 30 秒周期探测；开机自启动区分任务缺失与权限/服务错误，删除失败不再误报成功。
- **审查修复：网络写闸与更新退出**：网络写闸由忙时丢弃改为 FIFO 排队，网卡下拉、托盘切换和校园网守卫统一走共享闸；切换更新通道不再立即释放可能在用的 HttpClient，检查期间禁用通道下拉框；退出释放服务逐项容错，异常不再跳过升级安装器启动。
- **Qoder CN 仍连接超时**：hosts 的纯 ASCII 化/去 BOM 不能解决 Qoder CN 自行解析并固定公网 IP 的问题；增加不依赖 DNS/hosts 的 WinDivert 目标 IP 重定向与入站还原（显式重算校验和），保留 hosts 分片代理作为 hosts 生效环境的备用路径。
- **hosts 中文托管块不生效**：旧版在托管块行尾写中文注释，Windows hosts 解析器遇到非 ASCII 字节后不采用该块及后续映射（补 UTF-8 BOM 仍无效），表现为 SNI 修复写入成功但系统仍解析到原地址。托管块改为只写 ASCII 的 IP 与域名、不写行尾注释；UTF-8 输出按内容选 BOM（含非 ASCII 带 BOM、纯 ASCII 无 BOM），重写旧中文块时去掉残留 BOM；测试用例由 592 增至 593。
- **UU 协议伪装**：TCP 首包拆分中途异常时，只有尚未发出任何分段才补发原包；已发出分段后不再补发整包，避免上游收到重复字节。
- **配置热重载**：自写抑制窗口内按写入后的内容快照比对，不再丢弃真实外部修改；读取失败保留待处理并自动重试（连续失败日志节流）。
- **配置加载失败可见**：损坏或不可读的 YAML 以错误级问题进入体检与日志；重新加载失败时保留运行配置并提示原因，恢复默认值后重新加载失败也会提示。
- **设置保存**：改为在配置副本上应用并保存，写盘成功后才同步运行配置并按需重建 HttpClient；保存失败不再污染内存。
- **更新安装**：先完成退出清理（停止校园网守卫、移除 hosts 托管块、释放服务），再启动安装程序；启动失败用原生弹窗提示手动安装。主窗口构造或激活失败时记录日志并提示后退出。
- **hosts 写入**：替换 hosts 时优先使用 `File.Replace` 保留原 ACL 与属性，跨卷或不可用时退回改名覆盖。
- **DNS**：写入与恢复自动获取都按完整地址列表回读校验，读取失败不再当作成功；增加非中英系统 DNS 小节的结构化解析兜底。
- **工程**：命令行解析与退出码逻辑迁至 Presentation 并补单元测试；应用清单版本号与工程版本同步；CI 增加 App 与框架依赖安装包构建。
- **安装包**：直接运行 `Export-Installer.ps1` 时把 `Setup\UiWizard.wxs` 与产品定义、组件清单一并交给 WiX 编译，并移除已不再引用的 `WixToolset.UI.wixext`，修复 `WIX0094`（找不到 `WixUI:UiWizard`）。
- **升级安装**：主窗口响应 Restart Manager 的 `WM_QUERYENDSESSION` / `WM_ENDSESSION`，绕过「关闭时收进托盘」执行退出清理后结束进程，避免升级时提示「安装程序无法自动关闭所有请求的应用程序」；退出路径保证清理或释放异常时也会结束进程。

### 清理

- **死代码**：删除无生产调用的 `IShellLauncher.TryRunFile` / `TryOpenFileAsAdministrator` 及其实现与替身、`UiOperationScope.RunExclusiveAsync` 两个重载、`SniFixService.EnsureProxyAsync`、`SessionStatusTracker.MarkNetworkOffline`、`SniFixTargets.ParseGroups`、`SniCheckReport.HasErrors`、`WindowsDnsService.GetActiveAdapterAsync` 及其构造器中不再需要的网卡解析器与探测目标参数；同步清理对应测试与替身，测试用例由 600 精简为 592。

---

## 2026-12-08

### 修复

- **WinDivert 原生层**：报文地址结构按完整的 80 字节布局分配（原先只给 32 字节，且把 32 位标志位域当成 64 位字段）。WinDivert 收到的是结构体指针、没有长度参数，按它那边的 sizeof 写回就会越界写坏原生堆。
- **hosts 写入**：改为「临时文件写到备份目录 + 跨目录改名替换」，进程被杀或掉电不再把系统 hosts 留成 0 字节；替换失败时原内容保持完好，宿主目录与备份目录都不残留临时文件。
- **hosts 条目把关**：写入前逐条校验（地址须为合法 IP，域名不得含空白或注释符，注释不得含换行），不合格就整体拒绝、不做部分写入，避免配置里的换行把一行拆成多行向系统 hosts 注入任意规则。
- **外部打开**：测速链接等「打开网址」入口只放行绝对 http/https 地址，`file://`、UNC 与可执行文件路径不再以管理员权限被启动。
- **启动失败可见**：服务集合构造失败（多为配置文件损坏）时不再静默无反应，改为直接落盘 `autologin-bootstrap.log` 并弹窗提示。
- **退出顺序**：先停校园网环境守卫再清理 hosts 托管块，退出前的那几秒窗口内不会再被守卫重新写回托管块。
- **DNS 写入**：自动登录路径与界面开关改同一张网卡时互斥，写闸被占用时另一路直接返回失败，不再交错出无法复原的半改状态。
- **网卡跃点**：恢复系统自动跃点时，只有全部条目都被恢复计划覆盖后才删除恢复记录；拔掉的 USB 网卡、断开网卡的默认路由这些没覆盖到的原始值会保留，等它们重新接入后再点一次即可恢复。
- **设置页**：「重新加载配置」会回填界面字段，外部修改的 YAML 不会再被下一次保存用旧值覆盖；「恢复默认配置」成功后回读磁盘，写盘失败时界面与内存都保持原样。
- **网络工具页**：「测试全部」「设为系统首选网卡」在解析到网卡后立即可点（原先要手动切换一次网卡下拉框才生效）。
- **netsh 失败日志**：netsh 把错误写在标准输出上，原先只读标准错误导致每次失败都记成「(无输出)」，现在为空时回退到标准输出。
- **认证与注销**：服务器地址畸形（来自可编辑的 YAML）时返回失败结果，不再让异常逃出方法。

### 安全

- **更新下载**：无 SHA256 摘要或下载地址不在 GitHub 域名下时直接拒绝下载且不发起请求，重定向后的最终地址同样要过白名单（摘要、大小与地址出自同一份 API JSON，能伪造 JSON 的人同样能伪造摘要，原先摘要为空即跳过校验）。
- **更新安装包位置**：从 `%TEMP%` 改到程序数据根目录下的 `Update`——临时目录是同用户任意进程可写的地方，而本进程以管理员身份运行，校验完成到启动安装之间被换掉就是一次本地提权。
- **凭据**：内存里不再长期保留明文口令，改为带进程级随机盐的哈希用于判重（进程以管理员身份运行，崩溃转储会把明文一起带走）。
- **DNS 解析缓存**：加上条目上限——缓存键来自客户端 ClientHello 里可控的 SNI，原先随机子域就能把它无限撑大。

## 2026-12-05

### 新增

- **校园网环境守卫**：网络检测到「外网可达、认证服务器不可达」时，自动暂停「校内域名解析」与「游戏平台 SNI 修复」——移除两个 hosts 托管块并停止分片代理；回到校园网后按离开前的开关状态恢复。只改运行状态、不改配置文件；两边都不可达（断网）不触发，避免误关闭。
- 网络工具页每次进入都会重新读取 hosts 与 SNI 状态，自动暂停后开关会按真实状态回写，不再显示过期的「已开启」。

### 修复

- **UU 协议伪装**：启动瞬间被停止时，线程取 `_cts.Token` 的竞态可能触发空引用并结束进程；token 在启动时取出为局部变量。
- **SNI 修复**：代理启停与 hosts 写入收敛到同一把闸（`ApplyGroupsAsync`），界面开关与校园网守卫不再交错出「代理停了、块还在」。
- **校园网守卫**：暂停前增加 2 秒确认复检，单次探测超时不再直接关闭功能；登录成功会解除暂停。
- **校内域名解析**：新增 `CampusHostsPreferred` 偏好，校外手动关闭后回到校园网不会被强行恢复。
- **配置**：分组写盘复用 `AtomicFile` 的 fsync；回滚失败时保留唯一备份并记录路径。
- **认证**：认证与注销改为 `ResponseHeadersRead`，64KB 截断保护真正生效。
- **DNS**：清空旧列表失败时，回读校验能识别残留备选并回滚。
- **hosts**：旧版本托管块删除不再吃掉用户最后一行的换行；写闸等待被取消时返回失败结果而不是抛异常。
- **凭据**：缓存命中时校验文件仍存在，被外部删除后会重新落盘。
- **原生层**：`sc.exe` 超时后等待读流收尾；`HttpClient` 重建后旧实例延迟释放，避免在飞探测误报不可达。
- **界面**：SNI 两个开关独立抑制并排队，快速连点不再丢失第二次操作。

## 2026-12-04

### 新增

- **校内域名解析补充自助服务映射**：新增 `10.16.11.11 drcom.jxust.edu.cn`（校园网自助服务平台），内置规则 16 → 17 条；已保存的 `hosts.yaml` 在启动时由 `Normalize` 自动补齐该条。

### 行为变更

- **退出程序时撤销全部 hosts 修改**：以前只移除 SNI 修复的托管块，校内域名解析块会一直留在 hosts 里；现在正常退出（托盘「退出程序」、安装更新前退出、直接关闭窗口）会同时移除「校内域名解析」与「游戏平台 SNI 修复」两个托管块，hosts 回到程序写入前的状态。
- 代价是校内域名解析只在本次运行期间生效：正常退出后托管块被删除，下次启动需重新在「网络工具」页开启。
- 异常退出由 `ProcessExit` 兜底尝试移除两个托管块；任务管理器强行结束进程无法拦截，残留块会在下次正常退出时清理。

## 2026-12-02

### 新增功能

- **认证结果通知**：登录/注销结果用托盘气泡提示，静默自启成功也会通知；设置页可关闭。窗口收在托盘时这是唯一能看到结果的渠道。
- **会话状态面板**：首页显示本次会话的脱敏账号、运营商、认证服务器、登录时刻与在线时长（每 30 秒刷新）。只反映本机发起的登录，不查询门户服务端——本项目没有可用的在线会话查询接口。
- **一键诊断包**：设置页「导出诊断包」把环境信息、日志尾部、脱敏后的六个配置、网络快照与配置体检结论打成 zip，重名不覆盖。
- **命令行模式**：`--login` / `--logout` / `--status` / `--diagnose`。不创建窗口、不参与单实例守卫，以退出码返回结果（0 成功 / 1 失败 / 2 无法完成），控制台不可用时只写运行日志。
- **配置体检**：启动时静态校验六个 YAML（认证地址与端口、DNS 地址、hosts 域名、SNI 参数、工具 URL、日志数值），问题写入日志并在设置页展示。
- **配置热重载**：外部修改 YAML 时提示，点「重新加载配置」即时应用（认证、探测、DNS、更新通道）；SNI 代理与 hosts 需重新开关一次。
- **SNI 修复自检**：检查分组配置、代理运行状态、监听端口可达性、hosts 托管块与 WinDivert 驱动文件；单项失败不影响其余检查。
- **更新通道**：正式版 / 测试版（含预发布）可选；网络异常、超时、5xx、408/429 最多重试两次（500/1500ms），其余 4xx 不重试。
- **日志页虚拟化**：去掉外层 ScrollViewer，恢复 ListView 虚拟化，长日志滚动不再卡顿。
- **App 层可测化基础**：新增 `IAppServices` 接口，视图模型与基础设施改为依赖接口而非具体组合根；移除视图模型里的 `App.Services` 静态引用；会话计时器移到页面，视图模型不再持有 UI 计时器。
- **首页命令化**：「重新检测」「立即登录」改为命令绑定，新增执行期自锁的 `AsyncRelayCommand`。
- **独立 netsh 解析器**：接口表、路由表、DNS 输出解析集中到 `NetshOutputParser`，保留中英文样本回归。
- **PowerShell 路径参数化**：DNS 地址与路由目标不再拼进命令串，改为固定脚本 + 环境变量传参（原有的 IP/主机名校验保留为纵深）。

### 健壮性修复

本轮同时包含一批正确性修复，见下方各小节。新增功能落地后又修了这几处：

- **热重载不再误报**：程序自身保存配置后会打「自写」标记，界面不再提示「配置文件被外部修改」；同时补订阅监听器错误事件，缓冲区溢出后自动重建监听。
- **会话时长冻结**：重复调用注销不再把已冻结的在线时长继续往后推。
- **配置体检看得到写错的值**：体检改为在校正（`Normalize`）之前生成，非法 hosts 条目、越界数值才能被检出；登录路径缺前导 `/` 降为警告（运行时本就会自动补）。
- **命令行边界**：命令在后台线程执行，不阻塞 UI 同步上下文；`--status` 在认证服务器与外网都不可达时返回 1，`--logout` 的「本来就不在线」按成功返回；命令行模式不启动配置监听。
- **更新通道切换**：旧检查器持有的 HttpClient 一并释放；只有通道真正变化时才重建。
- **注销提示不再当场消失**：首页提示条改为按「是否有操作结果」保持显示，注销成功后用户能看到结论。
- **设置页缓存实例**：补上 `NavigationCacheMode`，避免每次进入设置页都新建视图模型并累积配置变更订阅。
- **日志页滚动重挂**：模板重建后重新查找内部 ScrollViewer，自动滚动不会悄悄失效。

### 架构：展示层独立工程

- 新增 `AutoLoginNet.Presentation`（net10.0，只引用 Core），承载与 WinUI 无关的展示层；测试工程直接引用它。
- 迁入：`ObservableObject`/`RelayCommand`/`AsyncRelayCommand`、界面偏好 `UiSettings`、`INotificationService`、`SniFixService`、`AdapterSwitcher`/`AdapterSwitchService`/`AdapterPriorityLauncher`、`IAppServices`、`ConnectivityViewModel`、`DashboardViewModel`、`LogsViewModel`、`SettingsViewModel`、`NetworkToolsViewModel`。
- 新增界面服务抽象：`IUiDispatcher`、`IDialogService`、`IShellLauncher`、`IThemeApplier`、`IBusyIndicator`、`ThemeMode`；WinUI 侧实现集中在 `UiServiceImplementations.cs` 与 `DispatcherQueueUiAdapter.cs`。
- 网络页与设置页的危险操作改为命令：首选网卡、恢复跃点、应用 DNS、自动获取、还原 hosts、保存、恢复默认、检查更新、下载安装。确认框、忙碌条与错误日志从 Page 移到视图模型，执行期由命令自锁 + 网络写互斥双闸保护。
- 新增 `FakeAppServices` 与 10 个视图模型测试（连接状态 4 个、首页 6 个），验证视图模型可脱离 WinUI 宿主实例化。
- 顺带修复：登录成功后 `MarkOnline` 未标记外网可达，导致已有检测快照时「注销」按钮仍不可用。

### 架构：服务接口按领域拆分（收尾）

- `IAppServices` 拆成 `ICoreServices`、`IAuthServices`、`INetworkToolsServices`、`IUpdateServices`、`IUiServices` 五个小接口；`IAppServices` 只剩聚合，不再自带成员。
- 六个视图模型全部改为按需依赖小接口，Presentation 内已无对聚合接口的引用；`AdapterSwitcher`/`AdapterPriorityLauncher`/`AdapterSwitchService` 同步收敛。
- 测试替身按接口拆分（`FakeServices` 组合五个领域替身），不再用 `null!` 掩盖未准备的依赖；未准备的成员访问时抛带成员名的异常。
- 新增 7 个视图模型用例（网络工具 4 个、设置 3 个），测试总数 511 → 518。
- 其余收尾：GUI 退出前释放后台监听与连接池；提示对话框返回是否真的显示，hosts 无备份时同时写状态文本；日志页滚动钩子在模板重建后按父链重新挂载；网络页「测试全部」改为命令。

### 架构：收尾修复

- `IBusyIndicator` 改为引用计数：嵌套调用时内层先结束不会提前关闭外层仍在进行的忙碌条；页面统一走同一接口。
- 网络页只在首次 `Loaded` 执行初始化，用户主动「刷新状态」仍走原路径。
- 「导出诊断包」「重新加载配置」「日志刷新」「日志清空」改为命令；`ExportDiagnosticsAsync` 内部兜底异常并写状态。
- `ICoreServices` 不再暴露 `ConnectivityViewModel`，核心服务接口里没有展示层具体类型。
- 新增 `scripts/smoke-test.ps1`：对 `--status` 与 `--diagnose` 做命令行冒烟（退出码与诊断包产物），`--login/--logout` 列为人工验证。

### hosts 写入

- **失败路径保证可回滚**：原地截断写在异常或取消时用写入前的内容复原；备份失败改为中止写入（没有备份就不做不可回滚的修改）；从备份还原后校验失败也回滚到还原前的内容。
- **换行风格保真**：移除托管块沿用文件自身的换行符，LF 风格的 hosts 不再被整份改写成 CRLF。

### 认证与静默登录

- **响应解析**：JSONP 只在正文不是 JSON 时剥外壳（`msg` 里带括号的合法响应不再被切碎）；`ret_code` 兼容数字形式；认证失败码与「已在线」重叠时按失败处理；HTTP 4xx/5xx 不再判为登录成功。
- **超时重试**：HttpClient 超时抛的 `TaskCanceledException` 视为可重试的瞬时故障，开机自启不再一次超时就放弃。
- **凭据保护**：已在线且磁盘已有同账号同运营商凭据时不覆盖密码（已在线不校验密码，输错密码不再改坏可用凭据）。

### 配置与凭据

- 六个配置文件读写加锁，`Load` 不再可能读到只写了一半的内容。
- 读取失败后拒绝用默认值覆盖用户文件，只允许「恢复默认配置」显式覆盖；行为说明见配置文档的「容错」一节。开发者日志与 SNI 修复开关的保存失败会直接提示，不再显示成已生效。
- 补齐内置 hosts 规则时改为复制后整体替换，不再原地修改被后台枚举的共享集合。
- 清除凭据的删除动作纳入锁定范围，避免并发保存后凭据被删且不再重写。

### DNS 与网卡

- **命令注入面**：DNS 地址必须是 IP 字面量、路由解析目标限定为 IP 或合法主机名——两者都会进入 PowerShell 命令串，来源是可手工编辑的配置文件。
- **半完成状态**：读不到写入前的 DNS 配置时拒绝写入（清空旧静态配置不可逆）；写入过程被取消时也恢复原配置；写入前没有配置则恢复为自动获取。
- 网卡跃点写入串行化：托盘菜单与网络工具页不再可能交错写同一套系统跃点与快照。

### SNI 修复与 WinDivert

- 后续 TLS record 的读取同样限时：客户端发半个包头停住不再永久占用连接槽位。
- 未命中 SNI 域名表的连接原样透传，不再无谓改写。
- WinDivert 收发失败记录累计次数与 Win32 错误码；拦截循环意外退出时复位运行状态并关闭句柄，界面不再显示「运行中」而实际已停。
- 关闭 WinDivert 句柄改为原子交换，避免循环线程与 `StopAsync` 重复关闭同一句柄。

### 退出与诊断

- 下载安装更新改为走显式退出路径：开启「关闭主窗口时最小化到托盘」时不再只收进托盘，避免安装向导升级时撞文件占用。
- 补挂后台线程与未观察任务的异常钩子，进程消失前至少留下日志。
- 日志时间戳固定用不变文化格式化，与读取端的固定格式解析对齐。
- 外部进程超时终止后等待输出读取任务收尾，不留未观察的任务异常。

### 代码质量修复（第二轮）

- **改 HTTP 超时后网络检测永久失败**：重建 `HttpClient` 时只换了探测器里的实例，`Connectivity`/`Diagnostics` 仍持有已释放的旧对象；改为原地替换探测器的 `HttpClient`，不重建 `NetworkDetector`。
- **登录按钮可用性不刷新**：账号/密码变化只通知了 `CanLogin` 属性，没触发 `LoginCommand.RaiseCanExecuteChanged()`；现在输入即刷新命令可用性，首次运行也能直接点登录。
- **认证请求的代理与重定向**：认证/探测 `HttpClient` 关闭系统代理与自动重定向，避免带密码的查询串被代理或 302 转发。
- **UU 协议伪装阻塞出站循环**：可分段首包上限降到 256B，并限制单个首包的分段总延迟不超过 400ms；超限时原样转发，优先保证不丢转发。
- **取消语义**：认证/注销取消时抛 `OperationCanceledException` 而不是伪装成网络错误；开机静默登录不再把「取消」当瞬时故障重试。
- **开机重试覆盖不可解析响应**：网关返回 HTML 拦截页/空响应时 `Rejected` 也计为可重试，避免开机一次放弃。
- **凭据保存失败不再静默**：`ICredentialStore.Save` 返回 `bool`，写盘失败写 Error；`LoginCredential.ToString()` 对密码打码；「不记住密码」不再先落盘再删。
- **认证结果分类收窄**：「无法获取用户认证账号」不再被判成密码错误；裸「余额」不再判成欠费。
- **配置组写入**：六个 YAML 先暂存并读回校验，再逐个替换；替换失败回滚已替换文件，避免混合代际。
- **配置热重载串行化**：读取慢于去抖间隔时不再并发重入，同一批变化只触发一次事件。
- **日志脱敏**：修复 JSON 值被吃掉右引号的问题（输出仍是合法 JSON），补充 `upass`；诊断包对日志、配置、环境与网络文本统一脱敏。
- **原生层**：`sc.exe` 改为并行读取 stdout/stderr 并带超时终止；UDP 分片报文原样转发；DNS 回滚恢复完整地址列表；hosts 托管块只替换标记区间，保持原换行与文件尾状态，半截文件只告警不自动改。
- **UI 线程与生命周期**：合并两把 ContentDialog 闸；`Connectivity` 检测单飞；Ping 增加忙碌态；托盘常驻轮询 10 分钟后降为 30 分钟；启动 hosts 对齐与开关共用一把闸；自启登录改为 `async`，不再在 UI 线程同步等待。
- **工程化**：新增 `.editorconfig` 与 `Directory.Build.props`，统一行尾/缩进/大括号风格；`dotnet format` 清理未使用 using 与空白；删除无用的 `newline` 参数和重复的响应读取实现。
- 数据目录继续跟随安装目录（多 Windows 账户共用一份数据），这是既定设计，本轮不改。

测试用例由 391 增至 537（本轮补充：命令可用性、检测单飞、Ping 互斥、配置回滚与热重载重入、脱敏 JSON、DNS 三地址回滚、hosts 无尾换行往返、UDP 分片判定等）。

## 2026-11-30

### 新增功能

- **检查更新**：设置页「数据与关于」新增「检查更新」按钮，从 GitHub Releases 获取最新正式版并与当前版本比较（忽略 `v` 前缀与 `.dev` 标签，只比较前四段数字）；发现新版本时显示最新版本号，并提供两个操作：「下载安装」从 GitHub 下载发布附带的 MSI（优先全内置版，其次框架依赖版），校验字节数与 SHA256 后启动安装向导，安装前本程序正常退出；「打开下载页」在浏览器打开发布页。只检查、不自动下载；检查请求超时 10 秒、下载超时 10 分钟，失败时在状态行给出原因并记日志（分类「更新」）。新增 `AutoLoginNet.Core/Updates/`（版本比较、GitHub 响应模型、检查服务、安装包下载器），单元测试覆盖版本比较、HTTP/网络/数据异常与安装包下载校验。
- **YAML 配置编写指南**：新增 `docs/YAML-GUIDE.md`（语法速查、六个文件编写要点、程序容错行为、常见错误对照、自查清单）；README 文档列表与配置说明补充链接。

### 修复

- 网络工具页 DNS 优选列表：首选/备选标记原来固定显示在行尾独立列，无法对应具体地址；改为紧跟对应地址右侧。

测试用例由 374 增至 391。

## 2026-11-29

**安装程序在「目标文件夹」页新增「创建桌面快捷方式」勾选框：默认勾选，可取消。**

### 安装向导

- 向导流程保持「欢迎 → 许可 → 目标文件夹 → 就绪 → 进度 → 完成」，不引入安装类型或功能选择页。
- 目标文件夹页底部新增「创建桌面快捷方式」勾选框（默认勾选）；取消勾选则不创建桌面快捷方式，开始菜单快捷方式仍始终创建。
- 安装向导改用 `Setup/UiWizard.wxs` 里的自定义对话框集：WiX 5 不允许修改或替换内置对话框，而需求是在目标文件夹页加勾选框，因此把旧版对话框集复制出来维护。
- 桌面快捷方式与开始菜单一样按用户安装项维护（HKCU KeyPath），卸载时一并删除；升级安装行为不变。

### 数据与日志目录

- 数据、日志、备份从 `%AppData%\AutologinForDrcom` 改到与安装位置一致的目录下：`Appdata`（配置、凭据、界面偏好、快照等）、`Log`（日志与滚动文件）、`Backup`（hosts 备份与旧配置备份）。
- 首次启动时把旧版 `%AppData%\AutologinForDrcom` 下的文件按类别自动复制到对应子目录，**复制成功后删除旧文件、旧目录清空后自动删除**（处理失败的文件保留，下次启动重试）；旧 `appsettings.json` 迁移出的 `.bak` 也放进 `Backup`。
- 设置页「打开数据目录」改为打开安装目录（三个子目录可见）；日志页「打开日志目录」直接打开 `Log`。
- 程序本身以管理员运行，写安装目录不受影响；打包验证脚本仍用 `AUTOLOGIN_DATA_DIR` 隔离数据根目录。
- 系统首选网卡的恢复记录 `adapter-priority.json` 属于「修改系统跃点前的备份」，从 `Appdata` 移到 `Backup`，恢复功能从同一位置读写；旧数据迁移时该文件与 `*.bak` 也归入 `Backup`。
- 卸载程序会删除 `Appdata` / `Log` / `Backup` 及其全部内容；升级安装卸载旧版时跳过删除，避免升级丢配置与日志。
- 升级兼容：上一版把 hosts 备份、跃点快照、旧配置 `.bak` 平铺在 `Appdata`，首次启动时自动搬到 `Backup`（目标已存在则跳过）。

### 游戏平台 SNI 修复

- 接管 `baike.uu.163.com`（UU 百科，CNAME 到 `stars.uu.163.com`）：该域名在校园网下与其它 UU 域名一样按 TLS SNI 精确重置——直连带 SNI 一律 `Connection was reset`，同一 IP 去掉 SNI 或换成无关 SNI 都能正常握手（返回 404），说明封锁只看 SNI。
- 归入 `uu-accelerator` 分组（界面上的「UU」合并开关同时控制 UU 远程与 UU 加速器两组，操作方式不变），兜底地址取解析结果 `59.111.45.66`。老版本升级后由 `SniFixOptions.Normalize()` 自动补进已有 `sni-fix.yaml`，无需手动改配置。

### HTTP 超时

- HTTP 默认超时从 12 秒改为 3 秒：认证服务器在校园网内网、正常响应在毫秒级，缩短超时后网络异常时能更快给出失败反馈；仍可在设置页「HTTP 超时」调整（1–120 秒）。

### 开发者日志

- 新增「开发者日志」开关（`app.yaml` 的 `logging.developerLog`，默认关闭）：入口在设置页「数据与关于」卡片，切换后立即生效，无需重启或点保存。
- 关闭时 Debug 级别日志被日志服务直接丢弃（不写文件、不进内存缓冲）；开启后额外记录以下详细诊断信息：
  - 网络探测：ICMP / TCP / HTTP 的目标、结果、耗时与回退原因；
  - 认证与注销：请求端点、HTTP 状态码、响应长度与耗时（账号脱敏、URL 不落盘）；
  - 网卡解析：`Find-NetRoute` 原始输出；跃点设置计划规模；
  - DNS：目标网卡、写入前后的 DNS 配置；
  - hosts：写入前后的字符数、规则条数与备份路径；
  - SNI 修复：每条被接管连接的 SNI、上游地址与分片字节数；
  - 配置：各 YAML 文件读取结果与字符数。

### 安装程序

- 修复「更改目标文件夹」页点「确定」必定弹「安装目录必须位于本地硬盘驱动器上」：自定义安装向导复刻 WiX 的浏览对话框时去掉了 WixUI 扩展的路径校验动作，却保留了依赖其结果的提示条件，`WIXUI_INSTALLDIR_VALID` 始终为空。现由原生自定义动作 `ValidateInstallPath` 补回等价校验（非 UNC、路径字符合法、驱动器为本地固定盘），结果写回该属性后按原逻辑决定是否提示；默认目录安装与直接编辑路径点「下一步」不受影响。

### 稳定性修复

- **hosts 托管块未闭合时拒绝写入**：`HostsFile.ApplyBlock` 原先调用 `RemoveBlock` 并丢弃其返回值，遇到「起始标记在、结束标记缺失」的 hosts（外部截断或断电半写）会照常追加新块，形成两个起始标记、一个结束标记，后续移除会连带丢掉结束标记之后的用户手写条目。现新增 `TryApplyBlock` 返回成败，`ApplyBlock` 保持原签名并转发；`WindowsHostsFileService` 在写入前统一校验，未闭合时拒绝并提示手动检查（与移除路径同一原则）。
- **SNI 分片代理首包超时**：首条 TLS record 的读取原先没有超时，任意本机进程连上 `127.0.0.2:443` 后不发数据即可永久占用一个连接槽位，256 个槽占满后所有接管域名的连接被拒绝且不会自愈。现首条 record 加 5 秒等待上限（`FirstRecordWait`，测试可传更短值），超时返回新增的 `ClientHelloReadStatus.Timeout` 并断开连接，代理侧记录失败原因。
- **WinDivert 过滤器限定 IPv4**：出入站 filter 原先只写 `tcp` / `udp`，而 WinDivert 的 `udp` 谓词同时匹配 IPv4 与 IPv6；报文改写完全按 IPv4 头偏移计算，IPv6 包被截进来会被写坏。现 filter 统一加 `ip` 前置条件，并在收发循环里按版本号二次兜底（非 IPv4 原样放行）。
- **配置保存失败不再静默**：`ISettingsService.Save` 由 `void` 改为返回 `SettingsSaveResult`（失败文件名 + 错误信息），六个 YAML 逐个写入、单文件失败不中断其余文件；设置页保存失败时按错误样式提示，不再一律显示「设置已保存」。
- **旧 JSON 迁移只补缺失文件**：迁移重试原先整份 `Save(overwrite: true)`，会把旧 `appsettings.json` 的值写回已存在的 YAML、覆盖用户修改。现只写缺失文件，已有 YAML 一律不覆盖；六个文件齐备后才把旧 JSON 改名 `.bak`，未齐则保留供下次重试。

测试用例由 357 增至 364，新增 hosts 未闭合写入、TLS 首包超时、WinDivert 过滤器、配置保存失败与「迁移不覆盖已有 YAML」的回归断言。

### 死代码清理

删除生产代码零调用、无等价用途的残留代码（含上一轮先注释保留、确认无影响后彻底删除的部分）：

- **提权子命令兼容层**：删除 `App/ElevatedCommands.cs`（5 个子命令 `--register-autostart` / `--apply-dns` / `--hosts` / `--sni-fix-hosts` / `--adapter-priority`）、`App.xaml.cs` 的入口分发与 `StartupRouter.ReadOptionValue`。应用清单为 `requireAdministrator` 后界面直接调用服务，这些子命令已无调用方，仓库内脚本也零引用。
- **结果文件协议**：删除 `DnsOperationResult` / `HostsOperationResult` / `AdapterPriorityOperationResult` 三个类型及 `AppJsonContext` 中对应的源生成注册；它们只服务上述子进程回传结果，随子命令一起移除。`DataDirectoryCleaner` 对历史结果文件的清理分支保留，用于回收旧版本残留。
- **未接线的视图模型命令**：删除 14 个从未被 XAML 绑定或 code-behind 调用的 `ICommand` 属性（首页 5 个、日志页 3 个、网络工具页 4 个、设置页 2 个）及对应 `RaiseCanExecuteChanged` 调用，以及只服务异步命令的 `AsyncRelayCommand` 类；`RelayCommand` 保留（设置页「打开数据目录」在用）。
- **测试专用 API**：删除 `Operators.FromAccount`、`NetworkSnapshot.NeedsAuthentication`、`AdapterInfo.NetshSelector`、`HostsEntry.IsIPv6`、`HostsFile.BeginMarker` / `EndMarker`、`ApplyManagedBlock` / `RemoveManagedBlock`、`TlsRecordFragmenter.TryFragment(record)`、`AdapterPrioritySnapshotStore.CreateDefault` / `FilePath`、`AppPaths.LegacySettingsFile`、`ILogService.IsVerboseEnabled`（含实现）、`IHostsFileService.CampusBlock` / `GetStateAsync`（含实现）、`WindowsHostsFileService.ExtractManagedEntries`、`WindowsDnsService.ParseStaticallyConfiguredDns`，以及只验证它们的测试用例。
- **零引用成员**：删除 `HostsStatusInfo.EntryCount`、`ICredentialStore.FilePath`（实现类中降为 private）。

用例数由 364 调整为 340（先注释保留、后随死代码清理一并移除的用例；文档同步移除命令行参数表中已删除的内部子命令）。测试中能改用等价生产 API 的断言保留（`ApplyManagedBlock` → `ApplyBlock(.., HostsBlocks.Campus, ..)`、`BeginMarker` → `HostsBlocks.CampusBeginMarker`、`GetStateAsync` → `GetBlockStateAsync`、`ExtractManagedEntries` → `ExtractBlockEntries`）。

### 健壮性修复

- **hosts 文件编码保真**：读取顺序改为「UTF-8 BOM → 严格 UTF-8 → Latin1 字节回退」，写回沿用判定编码，备份保存原始字节、写后按字节校验与回滚。GBK/ANSI 编码 hosts 中的中文注释不再被 U+FFFD 永久覆盖。托管块标记同时改为纯 ASCII（旧中文标记仍可识别，下一次应用时自动迁移）——非 UTF-8 文件按 Latin1 写回时，非 ASCII 标记会被 best-fit 成别的字符，导致程序认不出自己写的块。
- **DNS 残留备选清理**：设置新 DNS 前先以 `source=dhcp` 清空旧静态列表；回读校验同时比对 IsStatic、首选与备选，旧备选残留或备选写入失败会判定失败并恢复原配置。
- **日志脱敏补全**：值匹配不再把 `;` 当边界（`user_password=abc;def` 整体遮罩）；新增 `LogRedactor.RedactAccount`，凭据存储与认证日志统一按「前 2 位 + *** + 末 1 位」输出账号。
- **认证响应限长与编码回退**：最多读取 64 KB（超出截断并记 Warn），按 `Content-Type` 的 charset 解码、未知 charset 回退 UTF-8，避免异常响应撑爆内存或中文乱码。
- **登录状态机复位**：`LoginAsync` 增加 try/finally，未预期异常时把 Detecting/Authenticating 复位为 Idle，避免按钮永久禁用只能重启。
- **退出清理超时**：退出前移除 hosts 托管块最多等 5 秒，超时跳过清理直接退出，避免 hosts 被占用或安全软件锁定时程序关不掉。
- **async void 兜底**：日志页「清空」、设置页「保存 / 恢复默认」补 try/catch 并记日志，不再依赖被调方法内部吞异常。
- **日志集合并发**：`LogsViewModel` 对共享日志列表的读取统一持锁取快照，避免与后台追加并发时计数错乱。

测试用例由 340 增至 361（新增 hosts 编码保真与旧标记迁移、DNS 备选清理、脱敏与响应读取等回归用例）。

### 新增功能

- **hosts 一键还原**：网络工具页的 hosts 卡片新增「从最近备份还原」按钮——确认后把 hosts 恢复为最近一次写入前的备份（备份只在写入托管块且内容发生变化时生成），还原前会先把当前 hosts 另存为备份，操作可撤销。`IHostsFileService` 新增 `ListBackups()` / `RestoreFromBackupAsync()`，只接受备份目录内、以备份前缀开头的文件，避免被传入任意路径覆盖 hosts。
- **SNI 修复参数配置化**：`sni-fix.yaml` 新增 `uu:`（tcpChunkSize / tcpChunkDelayMs / tcpPorts / hostIps / udpProbePort）与 `udpDns:`（servers / timeoutMs / cacheSeconds）两节，协议伪装与 UDP 域名解析不再硬编码；默认值与改前一致，旧配置无需修改，越界值会收敛到安全范围。字段与默认值见 [配置说明](docs/CONFIGURATION.md)。
- **上网网卡切换合并为单一服务**：新增 `AdapterSwitchService`，托盘右键「上网网卡」与网络工具页共用同一套切换逻辑（保存偏好 + 同步系统跃点 + 统一成败文案），消除两处分叉。行为变化：网络工具页选「自动选择」现在会恢复跃点快照、选具体网卡会应用系统首选跃点，与托盘一致。
- **失败提示可操作化**：首页登录结果、网络页 DNS / hosts / SNI 状态、设置页保存状态的状态条新增「打开日志目录」动作，用户不必再自行查找日志位置。
- **配置文档拆分**：README 中的 YAML 配置章节移入独立的 [docs/CONFIGURATION.md](docs/CONFIGURATION.md)（字段说明、完整示例、默认值、容错与旧版迁移），README 保留摘要与链接。

测试用例由 361 增至 374。

### 行为变更

- **「已在线」时也保存登录凭据**：原来只有服务器明确返回认证成功才写凭据，`AlreadyOnline`（服务器按当前 IP 已在线推断、并未校验密码）不保存，导致已在线场景下勾选「记住密码」后重启仍读不到凭据、自启登录失效。现在 `AlreadyOnline` 也会保存，界面同时提示「密码未经服务器校验」；若这组密码已失效，下次真实认证会明确失败并提示重新输入。

## 2026-11-24

**业务配置从单一 `appsettings.json` 改为六个 YAML 文件按功能拆分：DNS 提供商与 SNI 修复域名表不再硬编码在代码里，旧 JSON 在首次启动时自动迁移并改名为 `.bak`。**

### 配置改为 YAML 并按功能拆分

`%AppData%\AutologinForDrcom\` 下的业务配置由一份 `appsettings.json` 拆成六个 YAML 文件，每个文件只放一类配置，改一项不会牵动其余文件：

- `auth.yaml`：认证服务器（`auth`）与网络探测（`probes`）；
- `app.yaml`：日志滚动（`logging`）与启动/重试策略（`startup`）；
- `dns.yaml`：DNS 优选的提供商列表（`providers`）；
- `hosts.yaml`：校内域名解析（`enabled` + `entries`）；
- `sni-fix.yaml`：游戏平台 SNI 修复的总开关与分组域名表（`enabled` + `groups`）；
- `tools.yaml`：工具页外链与诊断目标（`campusSpeedTestUrl` / `internetSpeedTestUrl` / `pingTargets`）。

新增 `AutoLoginNet.Core/Configuration/Yaml/`：`YamlSettingsService`（实现 `ISettingsService`）、`YamlModels`、`YamlSerializerFactory`、`LegacyJsonConfigReader`；序列化约定 camelCase、序列缩进、读时忽略未知字段（便于后续版本增删配置项），引入 `YamlDotNet` 16.3.0。`AppOptions` 聚合 Auth / Probes / Logging / Startup / Tools / Dns / Hosts / SniFix 八组配置，`Normalize()` 统一收敛越界值。

### DNS 与 SNI 修复改为配置驱动

- **DNS 优选**：`WindowsDnsService` 不再内置提供商列表，构造时可注入 `dns.yaml` 的 `providers`；未注入时用内置的 5 个（114 DNS、阿里 DNS、腾讯 DNSPod、Google DNS、Cloudflare）。测速与推荐都按配置列表走。
- **SNI 修复**：分组开关与各分组要接管的域名表（含兜底 IP）从 `SniFixTargets` 的硬编码表移到 `sni-fix.yaml`，`SniFixService` 与 `SniFixTargets.BuildHostsEntries` 读配置。版本升级后新增的内置域名会自动补进已有配置，用户改过的条目按域名判重保留。
- `ui-settings.json` 不再保存 `sniFix` 段，只留主题、上网网卡、托盘与登录偏好等界面偏好。

### 旧 JSON 的自动迁移

- 首次启动时若数据目录里没有任何 YAML、且存在旧 `appsettings.json`：读取旧 JSON 拆成六个 YAML；六个文件都写成功后把旧文件改名为 `appsettings.json.bak`（保留可回滚，程序不再读取）。写失败则不改名，避免旧配置被藏起来。
- 旧 `appsettings.json` 的 `tools.enableHostsFeature`、`tools.enableSniFixFeature`、`tools.hostsEntries` 分别落到 `hosts.yaml` 的 `enabled` / `entries` 与 `sni-fix.yaml` 的 `enabled`；旧 `ui-settings.json` 的 `sniFix` 分组开关在 `sni-fix.yaml` 不存在时迁入。
- 六个 YAML 全部写成功后才改名；若上次迁移只写出了一部分（旧 JSON 还在、又没有 `.bak`），下次启动会重新迁移，避免旧配置被静默忽略。
- 旧 JSON 解析失败时本次不迁移并记 Warn；全新安装不生成文件，等用户在设置页保存时再落盘（与旧版一致）。

### 兼容与回退

- 单个 YAML 缺失或格式错误时只回退该文件对应的默认值，其余文件照常读取（日志「读取配置文件失败（xxx.yaml），该项使用默认值」）；六个文件整体读取异常时回退全默认配置，应用始终能启动。
- 凭据 `credentials.json`、跃点快照 `adapter-priority.json`、日志 `autologin.log`、hosts 备份等文件的格式与路径均未变。
- 打包侧无需改动：安装包由发布目录自动收集文件清单（`Build-Installer.ps1` 生成 `Install.wxs`），`YamlDotNet.dll` 与其余依赖一样自动进包。

## 2026-11-10

**UU 加速器的私有协议与 UDP 节点探测被校园网封锁：用 WinDivert 在协议层做伪装，登录与云联机恢复正常。**

### 背景：TLS 分片够不着的两层封锁

前几轮已经把 TLS SNI 阻断解决（hosts + 127.0.0.2 分片代理），UU 能走到登录接口但始终登录失败，
云联机也一直显示「功能受限」。抓包与重放实验确认还有两层独立封锁：

- **私有协议按内容重置**：UU 的 8764/8080 端口以及部分服务器 IP 的 443 端口上跑的是自研二进制协议，
  首包一发出就被注入 RST（约 1.5ms）。把同一个首包拆成 10 字节一段发送，服务器就能正常响应；
  拆成 100 字节仍被重置。与 TLS 不同，这里的分段不会被 DPI 重组。
- **UDP 节点探测按内容丢弃**：UU 用 UDP 9999 探测三百多个加速节点，校园网对探测包静默丢弃
  （无 RST、无 ICMP）。同一个包的对照实验：原样发回不了，随机 8 字节能收到 echo，翻转末字节也能收到。

### WinDivert 协议伪装层

新增 `AutoLoginNet.Core/SniFix/` 下三个文件：

- `WinDivertNative`：内核网络层的 P/Invoke 声明与报文地址结构。
- `WinDivertDriverLoader`：加载失败时的诊断与残留服务自愈。
- `UuProtocolDisguiser`：协议伪装本体。

**TCP 首包拆分**：拦截命中端口的每个连接的第一个数据包，按 10 字节一段、间隔 15ms 重排序号后依次发出，
后续数据原样转发。只处理首包，不影响吞吐。

**UDP 末字节翻转（长度不变）**：这一点是整轮排查最关键的教训——最初用「前面插 1 字节前缀」的方案，
服务端 echo 正常、抓包能看到回包，但应用层始终收不到。根因是**出站包改变长度后，系统的 UDP 连接跟踪失效**，
回包被上游防火墙驱动当作无主包丢弃。改成「长度不变、只翻末字节」后连接状态保持完整，入站再翻回来，
客户端完全无感。逐字节实验定位出 DPI 只匹配报文前 6 字节，翻转第 7、8 字节即可绕过。

### 生命周期与降级

`SniFixService` 统一管理两层：启用 UU 分组时先起 TLS 分片代理、再起协议伪装；关闭时一并停止，
所有句柄关闭后驱动服务自动卸载，不留后台驱动。

**协议伪装启动失败只降级、不抛出**：驱动被安全软件拦截时 TLS 分片继续工作，界面显示具体原因与放行指引。
加载失败且错误码为 2 时，先确认同名服务的驱动文件确实不存在，才 `sc delete` 并重试一次，不会误伤正常安装。

### 客户端更新下载域名

UU 的更新包走 `uu.gdl.netease.com`，实测同样按 SNI 重置（直连 RST；同 IP 换无关 SNI 或去掉 SNI 都能拿到 403），
不接管会让更新检查与下载失败。已加入 UU 加速器分组，并确认该 CDN（openresty）接受分片后的 ClientHello：
经代理访问返回真实响应头（`Server: openresty`、`x-cache-ip`），不是重置。

### 界面与部署

网络工具页的状态文本改为两层分别报数（TLS：接受/分片/失败；协议伪装：TCP 拆分/UDP 探测/UDP 回包），
能直接看出卡在哪一层。驱动不可用时显示失败原因而不是静默降级。

`WinDivert.dll`（47 KB）与 `WinDivert64.sys`（94 KB）随 MSI 打包，落在安装目录根部。**驱动需要安全软件放行，
这一步只能由用户手动完成**——实测火绒会拦截，且返回的错误码是 `1450 (ERROR_NO_SYSTEM_RESOURCES)`，
极易误判成资源不足。放行文件清单与排查记录见 `docs/uu-blocking-bypass.md`。

### 测试

新增 `UuDisguiseTests`（6 个用例）：选项默认值与实测有效值一致、出站 filter 覆盖端口与服务器 IP、
无服务器 IP 时不生成非法条件、错误码文案可指导操作、未启动时计数器为零。
同时把 `BuildHostsEntries_AllGroups` 里硬编码的域名条数改为与域名表动态比对，避免以后改表就失败。
相关用例 66 个全部通过。
## 2026-11-03

**hosts 备份去重：内容没变化不再重写文件、也不再备份；与已有备份内容相同时复用旧文件。**

### hosts 备份不再重复

- **现象与根因**：数据目录里连续出现内容相同的 `hosts.backup.*.txt`。
  `WindowsHostsFileService` 每次 `ApplyAsync` / `RestoreAsync` 都无条件「备份原文 + 重写整份文件」，
  即使算出来的内容与原文件完全一致也不跳过；而且文件名只精确到秒，同一秒内的两次操作会撞名互相覆盖。
- **内容没变化就什么都不做**：`WriteAsync` 在生成新内容后先与原文逐字符比较，相同则记一条
  「内容没有变化，跳过写入与备份」日志并直接返回成功——不备份、不写文件、不改文件时间戳。
- **备份去重**：新增 `FindIdenticalBackup`，新建备份前在最近 50 份 `hosts.backup.*.txt` 里
  先比长度再读全文，找到完全相同的就复用旧路径（日志「hosts 内容与已有备份一致，复用旧备份」）。
- **同秒撞名加后缀**：备份名仍是 `hosts.backup.yyyyMMdd-HHmmss.txt`，若已存在则依次尝试
  `-2`、`-3`；`DataDirectoryCleaner.BackupTime` 解析时只取前 15 位时间戳，同秒的几份仍按
  写入时间排序，`hosts.backup.probe.txt` 这类不符合约定的名字仍视为最旧。
- **测试隔离**：`WindowsHostsFileService` 增加可选 `backupDirectory` 参数，`AutoLoginNet.Tests/HostsTests.cs`
  的 8 处构造全部传临时目录，测试不再往真实 `%AppData%` 写备份；新增「重复 Apply 不写不备份」
  「Apply→Restore→Apply 复用同一份备份」两个用例，清理器新增同秒后缀解析用例。全量 277 通过。

## 2026-10-18

**本日六件事：让「上网网卡」真正决定系统选路（连默认路由跃点一起改，并修好中文系统的解析）、
DNS 优选只测只改指定网卡、Windows 11 下把托盘图标放到任务栏上、托盘切换网卡与网络工具页一样提权生效、
数据目录定时清理、安装包只出 MSI 并把版本升到 2.0.9.5.dev。**

### 安装包只出 MSI：去掉便携 ZIP，框架依赖版不再带 -fd 后缀

- **不再产便携版**：`Setup\Build-Installer.ps1` 删掉 `New-PortableZip` 函数、两处调用、产物汇总里的
  「免安装包」行与 `$zipPath`/`$archLabel` 变量；`Setup\Export-Installer.ps1` 删掉 `$zipPath`、
  桌面复制循环里对 ZIP 的处理与说明文字。**dist 里从此只有 MSI**——便携包与 MSI 同源，
  维护两份产物没带来价值，而且它不写注册表、容易和安装版共用同一份 `%AppData%` 数据目录。
  仓库里没有覆盖打包逻辑的单元测试（测试只覆盖应用/服务代码），相关改动只在脚本与文档里。
- **框架依赖包去掉 `-fd` 后缀**（用户要求）：产物名从 `AutoLoginNet-<版本>-fd-x64.msi` 改为
  `AutoLoginNet-<版本>-x64.msi`，全内置仍是 `…-was-fd-x64.msi`，两版仍能同时躺在 dist 里互不覆盖。
  `Setup\Build-Installer.ps1` 与 `Setup\Export-Installer.ps1` 的 `$flavorSuffix` 改为
  「框架依赖 = 空串、全内置 = -was-fd」，`Setup\AutoLoginNet.Setup.wixproj` 注释、
  `Setup\Verify-ElevatedUpgrade.ps1` 的恢复提示与 README 全部同步。
- **版本升到 2.0.9.5.dev**（`AutoLoginNet.App\AutoLoginNet.App.csproj`）：`Version` / `AssemblyVersion` /
  `FileVersion` 为 `2.0.9.5`，`InformationalVersion` 为 `2.0.9.5.dev`；MSI 的 `ProductVersion` 是纯数字
  `2.0.9.5`，ARP 里显示的也是它。
- **重新打包**：`dotnet build Setup\AutoLoginNet.Setup.wixproj -c Release` 出全内置，
  再加 `-p:SetupFlavor=FrameworkDependent` 出框架依赖；两份 MSI 都通过安装包中文化断言。

### 系统首选网卡：连默认路由跃点一起改

- **真机根因**：只改接口跃点不够。接口跃点已改（以太网 2 = 10、WLAN = 9000），但
  `Get-NetRoute -DestinationPrefix 0.0.0.0/0` 显示 WLAN 的默认路由跃点仍是 0、以太网 2 仍是 25，
  `Find-NetRoute -RemoteIPAddress 8.8.8.8` 与认证服务器地址都返回 **InterfaceAlias WLAN**。
  Windows 选默认路由比的是「路由自身跃点 + 接口跃点」，这两条是带显式跃点的 Manual 路由，
  接口跃点 10/9000 抵消不了 0 vs 25 的差距。
- **新增默认路由跃点调整**（`AutoLoginNet.Core\Network\AdapterPriority.cs` 新增
  `AdapterRouteState` / `AdapterRouteChange` / `AdapterRoutePlan`、
  `AdapterPriorityPlanner.CreateRouteApplyPlan`）：首选网卡的 `0.0.0.0/0` 路由跃点设 0，
  其余网卡设 9000；首选网卡没有默认路由时明确报错「没有默认路由（没有可用网关）」。
  **断开网卡的默认路由一律不写**：断开接口上执行 `set route` 不可靠、报错会导致整单回滚，
  而它不写也不会抢路（选路比「路由跃点 + 接口跃点」，断开网卡 0+25=25 仍大于首选 0+10=10）。
  命令用 `netsh interface ipv4 set route 0.0.0.0/0 <接口名> <下一跳网关> metric=<n> store=active`，
  **store=active** 让路由改动只到下次重启（重启后 DHCP 重建，不留持久化垃圾），接口跃点仍持久化。
- **快照与恢复同时覆盖路由**（`AdapterPrioritySnapshot` 新增可空 `Routes`，旧快照文件仍可读）：
  恢复时按「网卡名 + 下一跳」匹配写回原跃点，网关都变了的旧路由不硬写；
  新增 `AdapterPriorityPlanner.CreateSnapshot` 合并旧快照——重复点「设为系统首选网卡」不会把中间值
  当成原值（真机已踩到），系统里消失的网卡/路由从新快照丢弃，新出现的按当前值记录。
- **失败回滚**先回滚默认路由、再回滚接口跃点（都倒序、用 `CancellationToken.None`），
  回滚完整才删快照；回读校验覆盖两张表。
- 界面文案（`AutoLoginNet.App\Pages\NetworkPage.xaml`、`NetworkToolsViewModel.cs`）改成
  「同时改两处 IPv4 跃点」，并说明默认路由的改动只保留到下次重启。
- 验证：计划器新增 13 个路由/快照用例（含「重复 apply 保留最早原值」），服务层假 netsh 内存表覆盖
  成功、失败回滚、恢复、旧快照、首选无路由等场景；真机 `Find-NetRoute` 的 InterfaceAlias 从 WLAN 翻到以太网 2。

### 修复：中文系统上「读取不到系统默认路由」

- **现象**：上面这个功能一上真机就失败——点「设为系统首选网卡」报「读取不到系统默认路由，无法设置系统首选网卡」，
  日志「没有从 netsh 输出里解析到 IPv4 默认路由（0.0.0.0/0）」。根因不是权限。
- **根因**：`netsh interface ipv4 show route` 的前两列（Publish / Type）是**本地化文本**，
  中文系统输出是 `否 手动 0 0.0.0.0/0 4 10.22.128.1`，而解析器的正则写死了
  `(?:No|Yes|Age)\s+\w+`，于是**一行都匹配不上**；接口表是「数字开头」的硬约束所以没受影响，
  只有路由表全空，apply 在动系统之前就失败（系统没被改坏）。
- **修复**（`AutoLoginNet.Windows\WindowsAdapterPriorityService.cs` 的 `ParseRouteTable`）：
  不再依赖 Publish/Type 的取值，改成「按空白切词 → 定位前缀列 `0.0.0.0/0`」，
  前缀前一个词是 Met、后两个词是 Idx 与网关，列语义与语言无关；网关是 On-link / 在链路上的行仍然跳过。
- 测试：新增「中文系统真实输出」与「默认路由网关是 On-link」两个解析用例；假 netsh 的路由表渲染也改成
  **中文表头 + 否/手动**，让所有 apply/restore 用例都在中文输出下跑一遍；
  真机只读探针解析出 3 条默认路由，与 `Get-NetRoute` 完全一致。

### 跃点改完立刻生效：清空系统目标缓存

- **现象**（用户问「如何让跃点数的修改对现有软件生效？」）：跃点已改对、
  `Find-NetRoute` 已返回新网卡，但 `Test-NetConnection 1.1.1.1 -Port 443` 的 SourceAddress 仍是 WLAN；
  `netsh interface ipv4 show destinationcache` 里 WLAN 接口下 8.8.8.8 / 1.1.1.1 的下一跳
  还是 WLAN 网关——**旧下一跳被目标缓存钉住了**。
- **结论**：跃点改动对**新建连接**立即生效，已建立的连接不会迁移；目标缓存不清也会随条目过期恢复。
- **修复**：`WindowsAdapterPriorityService` 在 apply/restore **成功后**调用 `TryFlushDestinationCacheAsync`
  （`netsh interface ipv4 delete destinationcache`），点完按钮新连接立刻按新跃点选路；
  这一步是「尽力而为」，失败只记 Warning「清空系统目标缓存失败（不影响跃点设置）」。
- 测试：新增 3 个用例（apply 后清缓存、restore 后清缓存、清缓存失败仍算成功），假 netsh 增加
  `DestinationCacheFails` 开关；界面说明补一句「新建的连接立即按新跃点选路，已建立的连接需重启对应软件」。

### DNS 优选只测、只改「上网网卡」里选的卡

- **根因 1（改错卡）**：`AdapterSwitcher.ResolveAsync` 在指定网卡（如已被拔掉的「以太网 2」）找不到时，
  回退成「按认证服务器路由解析」，界面显示的网卡和随后写入的 DNS 都换成另一张卡；
  提权子进程 `ElevatedCommands.ResolveAdapterAsync` 同样按名找不到就换路由解析，两处都只记一行日志。
- **根因 2（测错卡）**：`UdpDnsLatencyProbe` 的 `UdpClient` 不绑定本地地址，探测包按系统路由表出网。
- **修复（Core）**：`IDnsLatencyProbe.MeasureAsync` 增加 `sourceAddress` 参数，
  用 `new UdpClient(new IPEndPoint(local, 0))` / `new TcpClient(new IPEndPoint(local, 0))` 绑定后发查询
  （TCP 53 回退同样绑定）；地址缺失/非法、地址不在本机都返回明确说明，绝不静默落到默认路由。
- **修复（App）**：`AdapterSwitcher.ResolveAsync` 指定网卡找不到就返回 `null`
  （Warning「已跳过（不会改用其他网卡）」），只有「自动选择」才按路由解析；
  `NetworkToolsViewModel` 增加 `EnsureAdapterAsync`，测试/应用前确认目标卡还在，
  不可用就只提示「指定的上网网卡「X」不存在或未连接…」并中止；`MeasureSlotAsync` 把网卡 IPv4 地址
  作为源地址传入探测，状态文本带「（经由「X」）」「正在从「X」（IP）测试…」；
  `ElevatedCommands` 找不到时写失败结果「指定的上网网卡「X」不存在或未连接，DNS 未修改（不会改用其他网卡）」。
- **顺手修掉两个界面问题**：「改为自动获取」原来绑 `CanApply`（要等测试出推荐才可用），改为独立的
  `CanResetDns`；`MeasureCommand` 的可执行条件原来写反，改为 `_adapter.HasValue && !IsMeasuring`。
- 测试：新增 3 个源地址用例（非法地址、地址不在本机必须失败而不是回退、回环源地址可正常发起探测）；
  全量 **277/277** 通过。README 功能表与故障排查同步。

### 托盘图标默认显示在任务栏

- **现象与根因**（用户反馈「主界面存在时，最小化托盘也要存在」）：程序一直在创建托盘图标
  （`Shell_NotifyIconW`，最小化/关闭都正常藏进托盘），但 **Windows 11 默认把新出现的托盘图标
  折叠进任务栏的「^」溢出面板**，用户最小化后就以为程序消失了。本机
  `HKCU\Control Panel\NotifyIconSettings` 下 128 条图标设置里只有 8 条 `IsPromoted=1`，
  本程序所有路径的条目都没有这个值。
- **修复 1（尽可能常驻）**：新增 `AutoLoginNet.App\Infrastructure\TrayIconPromotion.cs`，
  读 `HKCU\Control Panel\NotifyIconSettings\<id>`，按 `ExecutablePath` 匹配本进程，
  `IsPromoted` 缺失时写 1（值为 0 表示用户自己关掉过，尊重不改），随后 `TrayIcon` 用
  `NIM_DELETE` + `NIM_ADD` 重新添加图标，资源管理器重读设置后图标立刻出现在「^」左边。
  条目 id 无法自己推导（同一路径可有多条不同 id，FNV/SHA1/SHA256/MD5 全试过都对不上），
  只能等系统懒创建，所以 `MainWindow` 用 `DispatcherQueueTimer` 轮询重试
  （前 10 分钟每 15 秒、之后每 5 分钟，确认 Promoted / Hidden 后停止）。
  实测 `bin\x64\Debug` 那份 exe 启动 7 秒后注册表条目变成 `IsPromoted=1`，图标出现在任务栏常驻区。
- **修复 2（看不到时的提示）**：每次运行第一次最小化、且图标还没确认常驻时，先弹一次说明框
  （标题「已最小化到系统托盘」，告诉用户点「^」或去「设置 → 个性化 → 任务栏 → 其他系统托盘图标」里打开），
  点「确定」后再收进托盘。没用托盘气泡：Win11 对未打包应用实测 `Shell_NotifyIcon(NIF_INFO)`
  返回成功却**不显示任何东西**；而窗口藏起来后又弹不出自己的对话框，所以只能先提示再藏。
- **诊断日志**：托盘图标添加失败不再静默——最小化会记「托盘图标不可用，已改为普通最小化
  （进程可能处于低完整性级别，或资源管理器还未就绪）」，成功收进托盘记「已最小化到系统托盘」。
  实测本机 `bin\Debug` 产物目录继承了 Low Mandatory Level，exe 是低完整性进程，
  `Shell_NotifyIcon` 直接失败——这类情况现在一眼能在日志里看到。
- 文档：README「托盘图标与退出」补 Windows 11 折叠原理、条目懒创建与轮询、首次最小化提示；
  故障排查新增两行（只在「^」里看到图标 / 日志说托盘图标不可用）。

### 托盘切换上网网卡：与网络工具页走同一条提权链路

- **问题**（用户反馈「最小化托盘右键选择上网网卡应该提权，功能和网络工具箱里改变上网网卡功能一致」）：
  托盘菜单的 `OnTrayAdapterSelected` 只调用 `AdapterSwitcher.Select(name)`，即把网卡名写进
  `ui-settings.json`、记一条「上网网卡改为「X」」日志——**完全不动系统**。真正改跃点的只有网络工具页的
  「设为系统首选网卡」按钮。于是同样叫「切换上网网卡」，界面点完系统选路会变，托盘点完不变。
- **修复：抽一个共用入口**。新增 `AutoLoginNet.App\Infrastructure\AdapterPriorityLauncher.cs`：
  `ApplyAsync(adapterName, adapterDisplay)` / `RestoreAsync()` 返回统一的 `AdapterPriorityRunResult(Success, Message)`；
  进程已提权时直接调 `IAdapterPriorityService`，否则 `ShellHelper.RunElevated` 起自己的
  `--adapter-priority apply|restore --adapter-name <网卡名>` 子命令，等结果文件（45 秒上限）再读回，
  日志分类「网络」。`NetworkToolsViewModel` 改为调用它，删掉重复的 `RunElevatedAdapterPriorityAsync`、
  两个 `BuildAdapterPriorityText` 与 `LogAdapterPriority`（同一套文案与日志从此只有一份）。
- **托盘行为**（`MainWindow.OnTrayAdapterSelected` 改 `async`）：先 `AdapterSwitcher.Select(name)` 保存偏好，
  再对具体网卡调 `ApplyAsync`；「自动选择」等价于「恢复系统自动跃点」——有恢复记录就 `RestoreAsync`，
  没有就只保存偏好。菜单是用户主动点的，**UAC 弹窗本身就是确认步骤**，不再额外弹确认框；
  用 `Interlocked` 防连点叠出多个 UAC。失败/取消时窗口若正藏在托盘里，先 `ShowFromTray()` 再弹提示
  （藏着的窗口弹不出自己的对话框），成功只写日志、由托盘菜单的勾选状态体现。
- **刻意不做**：不给托盘单独加「恢复系统自动跃点」菜单项——「自动选择」已经承担这个语义，
  多一个入口反而让用户分不清「只是偏好」还是「改了系统」。也不在托盘切换时改「上网网卡」偏好之外的东西。
- **验证**：`dotnet build AutoLoginNet.App`（输出到临时 OutputPath 避开运行中进程的锁）0 警告 0 错误；
  全量测试 288/288（launcher 本身是提权壳，逻辑由服务层与计划器用例覆盖）。

### 数据目录定时清理：hosts 备份与提权结果文件不再越积越多

- **问题**（用户反馈「数据文件要定时清理，现在存在的问题是存在多份备份文件」）：实测
  `%AppData%\AutologinForDrcom` 下有 22 个 `adapter-priority-result-<32hex>.json`、3 个
  `dns-result-<32hex>.json`、约 110 个 `hosts.backup.yyyyMMdd-HHmmss.txt`（10 月 11 日–29 日，最大 7 KB）。
  前者是「取消 UAC / 等待超时」后没人读的结果文件，后者每次写 hosts 都生成一份（无论内容是否变化），
  谁都不会回收。
- **清理策略**（`AutoLoginNet.Core\DataDirectoryCleaner.cs`，新增 `DataCleanupOptions` / `DataCleanupReport`）：
  hosts 备份按文件名时间戳排序，**保留最近 10 份**，更早的删除；提权结果文件（`adapter-priority-result-*` /
  `dns-result-*` / `hosts-result-*`）只删 **超过 1 天**的——正常流程主进程读完即删，留在盘上的都是残留，
  留一天是为了不误删正在进行的提权刚写出的结果。配置、凭据、日志、恢复记录一概不碰；
  单个文件删不掉（占用/只读）只记 Warn 并计数，继续清理其余文件；文件名解析不出时间戳的（如历史的
  `hosts.backup.probe.txt`）排在最旧。每次清理写一条日志（分类「维护」），无文件可删时只记 Debug。
- **调度**（`AutoLoginNet.App\Infrastructure\DataCleanupScheduler.cs`）：`Task.Run` 后台循环，
  启动先清一次、之后每 24 小时一次；任何异常只记日志，不影响启动与登录。`App.xaml.cs` 在**正常启动**与
  **自启常驻**两条路径都调用 `StartDataCleanup()`。
- **测试**：新增 `AutoLoginNet.Tests\DataDirectoryCleanerTests.cs` 11 个用例（只保留最新 10 份、未超限不删、
  无法解析的文件名按最旧处理、删除三类过期结果文件、保留 1 天内的结果文件、注入时钟、无关文件不动、
  目录不存在返回空结果、只读文件计失败但不抛、删除后写 Info 日志、`KeepHostsBackups=0` 全删），
  全量测试 288/288 通过。
- **文档**：README「数据与安全」纠正了 hosts 备份的真实位置（在数据目录，不是 `System32\drivers\etc\hosts.bak.*`），
  补恢复记录与结果文件两行、清理策略说明；故障排查新增两行（托盘切换失败、为什么只剩 10 份备份）；
  命令行参数表补 `--adapter-priority`。

## 2026-10-17

**本日四件事：托盘常驻（最小化收托盘、自启不再闪退、关闭行为可选）、上网网卡可手动指定并能真的改系统跃点、
版本号拆成「数字 + 标签」、修复自启后注销按钮点不动。**

### 托盘：最小化收进系统托盘

- **新增 `AutoLoginNet.App\Infrastructure\TrayIcon.cs`（P/Invoke 自研，不引入 WinForms / 第三方托盘库）**：
  自建隐藏的顶层原生窗口接收回调消息（`WM_TRAYICON = WM_APP + 1`），用 `Shell_NotifyIconW` 增删改图标；
  左键单击/双击 → 显示主窗口，右键 → `TrackPopupMenuEx` 弹「显示主窗口」/「退出程序」
  （选单前 `SetForegroundWindow`、选单后补一条 `WM_NULL`，否则菜单会卡住不消失）；
  图标从 exe 内嵌的 `Assets\app.ico` 取（`ExtractIconExW`），失败才回退系统默认图标。
  不用 WinForms 的 `NotifyIcon` 是因为它会把整个 WinForms 拖进交付包，其消息泵也容易与 XAML 冲突。
- **`MainWindow.xaml.cs`**：`SetWindowSubclass` 拦截 `WM_SYSCOMMAND`/`SC_MINIMIZE`
  （覆盖标题栏按钮、Alt+Space 菜单、Win+↓），改为 `AppWindow.Hide()`——不用 `WindowState.Minimized`，
  那样会留在任务栏；子类化没生效时由 `AppWindow.Changed` 感知最小化后兜底隐藏。
  **托盘图标没加成功时自动退回普通最小化**，避免「窗口藏起来又点不回来」。
- 已知环境限制：exe 被打上低完整性标签（某些沙箱目录会继承 Low IL）时进程无法与资源管理器通信，
  `Shell_NotifyIconW` 返回失败，此时退化为普通最小化。

### 自启常驻、关闭行为可选、上网网卡可指定、注销修复

- **开机自启/最小化设置重做**：删掉语义别扭的 `UiSettings.MinimizeAfterLogin`（它管的是「登录成功」而不是
  「开机自启」），换成两项更明确的设置：`UiSettings.StartMinimizedToTray`（首页「开机自启」卡片）与
  `UiSettings.CloseToTray`（设置页「外观」卡片）。
- **`--autostart` 从「静默登录后退出」改为「静默登录后常驻」**：`App.RunAutoStartWithInterface` 登录完
  不再 `Environment.Exit`，而是按设置用 `new MainWindow(enableTray: true, startHidden)` 常驻，
  托盘入口始终可用（能注销、能切网卡，不必重启程序）；
  `AppServices.StartupLoginSucceeded` + `DashboardViewModel.ApplyStartupLoginOutcome` 把自启结果回填成
  「已自动登录」，`TryClaimStartupAutoLogin()` 拦掉界面上的第二次登录。
- **关闭主窗口行为可选**（`UiSettings.CloseToTray`，默认 false）：`AppWindow.Closing` 里
  `args.Cancel = true` 后走 `HideToTray()`；`ExitFromTray` 先置 `_exiting` 避免被自己拦住；
  托盘没加成功时照常退出。
- **上网网卡手动指定**：`INetworkAdapterResolver` 增加同步的 `ListAdapters()`（只枚举内存数据，与路由表无关），
  `WindowsNetworkAdapterResolver` 抽出 `Describe(NetworkInterface)` 复用给 `ResolveByGateway`；
  新增 `AutoLoginNet.App\Infrastructure\AdapterSwitcher.cs` 统一「列网卡 / 存偏好 / 按名解析」。
  `UiSettings.NetworkAdapterName` 存**网卡名**而不是索引（索引会随插拔/重启变化）。
  界面：网络工具页 DNS 卡新增「上网网卡」下拉框，托盘右键菜单新增「上网网卡 ▸」子菜单
  （`MF_POPUP` + `CheckMenuRadioItem` 单选，第一项「自动选择」）；`--apply-dns` 支持 `--adapter-name`。
- **修复「自启登录后打开界面无法注销」**：`ConnectivityViewModel.MarkOnline()` 原先在没有快照时直接 return
  （自启静默登录不经过界面检测，快照一直是 null），`IsOnline` 恒为 false、注销按钮始终禁用。
  现在无快照时合成一份在线快照；`DashboardViewModel.CanLogout` 放宽为
  `!IsBusy && (IsOnline || !HasResult)`——状态未知也允许尝试，服务器对未在线会话只返回 NotOnline。
- 验证：App / Tests 编译 0 警告 0 错误；MSTest 200/200 通过；实机验证自启隐藏进托盘、托盘左键/双击还原、
  `WM_CLOSE` 收进托盘、托盘菜单「上网网卡 ▸」、网卡下拉列出「以太网 / WLAN / vEthernet」并把
  `networkAdapterName` 落盘、仪表盘显示「已自动登录」且注销按钮可用。

### 版本号改为 2.0.9.1.dev

- **版本号拆成「数字 + 标签」**（`AutoLoginNet.App\\AutoLoginNet.App.csproj`）：`Version` /
  `AssemblyVersion` / `FileVersion` 统一为 `2.0.9.1`，另设 `InformationalVersion` 为 `2.0.9.1.dev`，
  并关掉 `IncludeSourceRevisionInInformationalVersion`。两条硬约束逼出这个拆法：Windows Installer 的
  `ProductVersion` 只接受 1~4 段纯数字，.NET 的 `Version` 也不接受「4 段 + 文本标签」。
- **新增 `AutoLoginNet.App\\Infrastructure\\AppVersion.cs`**：从 `AssemblyInformationalVersionAttribute`
  读完整标签（缺失时回退三段版本、再兜底「未知」），启动日志与设置页都用它：界面显示
  `2.0.9.1.dev`，安装包登记版本仍是 `2.0.9.1`。
- **打包脚本新增 `-VersionLabel`**（`Setup\\Export-Installer.ps1`、`Setup\\Build-Installer.ps1`）：
  不传时从 csproj 解析并校验「版本必须是 1~4 段数字、标签必须以版本开头」，不合规直接抛中文错误；
  MSI/ZIP 文件名、裁剪报告头、publish 的 `-p:InformationalVersion` 用完整标签，MSI 里的
  `{{VERSION}}` 继续用纯数字版本。
- **修复框架依赖包的一个启动崩溃**：`Setup\\PublishPruneRules.ps1` 原先把
  `Microsoft.Windows.AppLifecycle.Projection.dll` 当「没人引用」删掉，而单实例守卫
  `AppInstance.FindOrRegisterForKey` 需要它；框架依赖包删掉后启动即 `0xC000027B`
  （combase 报 0x80070002 找不到文件），全内置包因为投影由包内 `.winmd` 提供而幸免。已移入 `$MustKeep`。
- **验证脚本改为隔离数据目录**：`Setup\\Verify-PrunedPublish.ps1` 通过新增的 `AUTOLOGIN_DATA_DIR`
  环境变量（见 `AutoLoginNet.Core\\AppPaths.cs`）把应用指向临时目录，并塞一份 24 条、多分类的种子日志；
  既验证「日志页真的从磁盘读文件」，也不再污染真实 `%AppData%`（顺带绕开一个陷阱：真实日志上千条时，
  日志页元素数量会让 UIA 的一次 `FindAll` 超时，验证假失败）。
- 验证：两形态各出一条命令跑通「发布 → 裁剪 → 实机验证 → MSI/ZIP」——全内置（发布 498 文件 / 159.6 MB，
  裁剪后 288 文件 / 151.6 MB，MSI 46.70 MB，ZIP 59.79 MB）、框架依赖（裁剪后 26 文件 / 34.7 MB，
  MSI 7.45 MB，ZIP 9.35 MB）；两个 MSI 的 `ProductVersion` 均为 `2.0.9.1`，文件名与 ZIP 名带
  `2.0.9.1.dev`；单元测试 200/200 通过。

### 上网网卡真正生效：改系统 IPv4 跃点

- **只改 IPv4 接口跃点**（`AutoLoginNet.Windows\\WindowsAdapterPriorityService.cs`）：首选网卡设 10，
  其余**已连接**网卡设 9000，用 `netsh interface ipv4 set interface <名称> metric=<n>` 落地。
  选择它的原因是可逆且影响面小：不禁用网卡、不动 IPv6（校园认证与 DNS 查询都走 IPv4）、不碰路由表；
  断开中的网卡一律不写，避免把「插上就用」的备用网卡锁成低优先级。
- **先存快照再动系统**（`AutoLoginNet.Core\\AdapterPrioritySnapshotStore.cs`，
  `%AppData%\\AutologinForDrcom\\adapter-priority.json`）：写不进快照就不改系统；逐条 set 之后
  **回读两张表校验**，任何一条失败或不生效就倒序回滚（`CancellationToken.None`），
  回滚完整才删快照，否则保留现场供排查。
- **回环接口强制排除**：实测本机 netsh 把 `Loopback Pseudo-Interface 1` 也标成「已连接」，
  早期实现会给它写 9000。现在按名称含 `Loopback` / `Pseudo-Interface` / 「回环」判定并跳过；
  用户直接拿回环当首选则拒绝（「是回环接口，不能作为上网网卡」）。快照仍记录全部网卡原值，但恢复时值没变就不写。
- **提权沿用「自身 exe 子命令 + 结果文件」**（`ElevatedCommands.cs` 新增
  `--adapter-priority apply|restore`、`--adapter-name`、`--adapter-priority-result`）：
  未提权时以管理员身份重启自己、把 `AdapterPriorityOperationResult` 写进
  `adapter-priority-result-<32hex>.json` 回传；已提权则直调服务。
- **界面**（`NetworkPage.xaml` 新增「系统首选网卡」卡片）：「设为系统首选网卡」「恢复系统自动跃点」
  两个按钮 + 状态文本，都会先弹确认框（讲清改跃点、改变系统选路、不禁用网卡、需要 UAC、可以恢复）；
  恢复按钮只在存在快照时可用。
- **验证**：单元测试 **243/243** 通过（新增 17 个计划器用例、24 个服务用例含 netsh 假替身、2 个回环用例）；
  真机读回 9 个接口的跃点表与 netsh 完全一致；非提权跑一次 `set` 被系统拒绝 → 服务完整回滚、不残留快照。

---

## 2026-10-15

### 交付形态收敛为两种（全内置 / 框架依赖）

**「自包含 .NET」版（31.3 MB：只带 .NET、但仍要求目标机装 Windows App Runtime 1.8）停止交付。**
它省下的 16 MB 换来的是「目标机没装 Windows App Runtime 就闪退」，而全内置版已经能一次拷到任何
Windows 10 1809+ 机器上跑；留着只在一个中间场景才用得上的包，只会让「这次该发哪个」成为每次都要解释的问题。

- `Setup\Export-Installer.ps1` / `Setup\Build-Installer.ps1`：**不加形态开关即全内置**（`-was-fd`），
  `-FrameworkDependent` 仍是 `-fd`。`-SelfContained` 开关保留，但传了直接报错——给出明确提示，
  而不是悄悄按全内置导出一个名字和内容都容易搞混的包。
- 产物命名随之固定为 `AutoLoginNet-<版本>-was-fd-x64.msi` 与 `AutoLoginNet-<版本>-fd-x64.msi`
  （及对应的 `-portable-*.zip`、`prune-report-<版本>-*.txt`）。
- `Setup\AutoLoginNet.Setup.wixproj`：`SetupFlavor` 默认值 `SelfContained` → `AllBundled`；
  `-p:SetupFlavor=SelfContained` 会把 `-SelfContained` 传给脚本，由脚本报错。
- 载荷形态自检（`Assert-PayloadFlavor`）改为两种：全内置要求 `coreclr.dll` 与 `Microsoft.ui.xaml.dll`
  都在，框架依赖要求两者都不在。
- README 的下载表、体积表与打包示例同步收敛为两行。

---

## 2026-10-13

> 相比 2.0.7 的变化：**同一版本提供三种载荷**（全内置 46.7 MB / 自包含 31.3 MB / 框架依赖 7.4 MB）、
> **安装向导与许可协议中文化**（协议正文换成新的第三方免责声明，含 MIT 开源条款）、
> 界面问题修复与一键导出脚本。
> 升级安装沿用 2.0.7 的做法：自动卸旧版并装回旧版所在目录。

### v2.0.8 — 三种交付形态、安装向导中文化、界面修复与一键导出

#### 安装包：三种交付形态（全内置 / 自包含 / 框架依赖）

> 注：下表是 v2.0.8 发布时的形态。其中「自包含 .NET」一行已于 2026-10-15 停止交付（见文件开头条目），
> 现在只出「全内置」与「框架依赖」两种。

打包脚本支持三种载荷，文件名用 `-was-fd` / `-fd` 后缀区分，可同时躺在 `dist\` 里，
共用同一 `UpgradeCode`（属同一产品的三种分发方式，不能同时安装）：

| 形态 | 发布目录 | 裁剪后 | MSI | ZIP | 目标机需预装 |
| --- | --- | --- | --- | --- | --- |
| **全内置（`-was-fd`）** | 159.6 MB / 498 个文件 | 151.5 MB / 287 个文件 | **46.7 MB** | **59.8 MB** | 无 |
| 自包含 .NET（默认） | 102.5 MB / 229 个文件 | 99.6 MB / 203 个文件 | **31.3 MB** | **39.5 MB** | Windows App Runtime 1.8 |
| 框架依赖（`-fd`） | 36.8 MB / 51 个文件 | 34.6 MB / 25 个文件 | **7.4 MB** | **9.3 MB** | 上面的 + .NET 10 运行时 |

- **`Setup\Export-Installer.ps1` / `Build-Installer.ps1` 新增 `-WindowsAppSDKSelfContained`**：
  把 Windows App Runtime 的原生层（`Microsoft.ui.xaml.dll` 14.4 MB 等，约 52 MB）也打进包，
  目标机零运行时依赖。
- **关键陷阱**：`-p:WindowsAppSDKSelfContained=true` **必须与 `--self-contained true` 同时传**。
  只传前者时，命令行/`csproj` 里的 `<SelfContained>false</SelfContained>` 会让它退化成
  「有 Windows App Runtime、没有 .NET」的中间形态（发布目录 93.88 MB），装到干净机器上照样闪退。
- 全内置版实测零依赖：复制到含中文与 `#` 的路径后启动，宿主日志为
  `Using app-local location ...` → `Executing as a self-contained app as per config file`，
  只读应用目录里的 `coreclr.dll`，界面正常、认证成功。
- **`Build-Installer.ps1` 增加形态自检**：`-SkipPublish` 复用已有发布目录时，用
  `coreclr.dll` / `Microsoft.ui.xaml.dll` 是否存在来比对形态，不一致就报错——
  避免把上一次导出的形态套上本次的文件名（例如把中间形态印成「全内置」）。
- 三种形态都**内含** `AutoLoginNet.pri` 与 `App.xbf`；`-fd` 版裁剪后仍有 24.9 MB 是
  `Microsoft.Windows.SDK.NET.dll`（WinRT 托管投影，再省无可省）。

#### 打包：接入 Visual Studio / MSBuild（生成即出包）

- **新增 SDK 式 WiX 工程 `Setup\AutoLoginNet.Setup.wixproj`，并加入 `Auto_Login_Net_JXUST.sln`**：
  在 VS 里点「生成解决方案」，或命令行 `dotnet build Setup\AutoLoginNet.Setup.wixproj -c Release`，
  就能直接产出 MSI 与免安装 ZIP。它**不重写打包规则**，只是把命令行那几步挂到 MSBuild 上：
  生成前 `Export-Installer.ps1 -PrepareOnly`（编译原生自定义动作 → `dotnet publish` → 裁剪 →
  生成 `Setup\obj\Product.wxs` / `Install.wxs`）→ WiX SDK 编译 → 生成后 `Build-Installer.ps1 -FinalizeMsi`
  （形态自检 → 中文化 13 项断言 → 落 `dist\` 规范命名 → 免安装 ZIP）。**不需要任何 WiX 的 VS 扩展**
  （靠 NuGet 还原 `WixToolset.Sdk` / `WixToolset.UI.wixext` 即可）；反过来说，装成 WiX **v3** 的
  Votive 扩展对本项目没有用——它按 v3 语法提供 IntelliSense，编译不了 v4/v5 语法的
  `Setup\Product.wxs.template`。
- 交付形态用属性切换：`-p:SetupFlavor=SelfContained`（默认，约 31 MB）/ `FrameworkDependent`（`-fd`，约 7 MB）/
  `AllBundled`（`-was-fd`，约 47 MB）；`-p:SetupSkipPublish=true` 复用已有载荷。
  形态一变会强制重新准备载荷，且 `-FinalizeMsi` 会比对载荷是否真与该形态相符，不符直接报错。
- **`Build-NativeCustomActions.ps1` 修掉一个只在「被 MSBuild / IDE 拉起」时才暴露的失败**：
  调用方进程的 `PATH` 里混进了不可用条目（本机实测 6 个：含 `"`、`%` 的畸形项与已不存在的目录），
  `vcvars64.bat` 在这样的 `PATH` 下会直接报 `此时不应有 \common。`，`cl.exe` 随之以 255 退出。
  现在先把 `PATH` 过滤成「存在、且不含 `"` 与 `%` 的目录」，再写一个临时 `.cmd` 依次执行
  `call vcvars64.bat` 与 `cl.exe`（避免外面再套一层引号），最后统一检查退出码；
  不可用条目数量被剔除的项都会打印出来。
- **原生自定义动作改为编译到暂存目录再复制出来**：以前直接往 `bin\AutoLoginNet.SetupActions.Native.dll`
  上覆盖，上一次的原始输出（`*.lib` / `*.exp` / `*.obj`）与 `selftest` 中间产物会残留在 `bin\` 里；
  现在编译进 `bin\staging\`，成功后才复制成正式产物并清掉暂存目录。
- **`.wixproj` 记住本次形态**：换 `SetupFlavor` 会在 `Setup\obj\setup-flavor.txt` 留戳并强制重跑准备步骤，
  避免「增量跳过发布」把上一次形态的载荷配上这一次的文件名。实测：无改动时重复生成 **2.08 秒**
  （跳过发布/裁剪/编译），换形态则自动重新发布。
- **载荷固定按 Release 编译**（`SetupPayloadConfiguration`，默认 `Release`）：解决方案当前配置只决定
  程序本体的编译配置，安装包内容永远是 Release 载荷。这条是踩出来的——在 VS 里用 Debug 生成时，原本
  会 `dotnet publish -c Debug` 把 Debug 载荷灌进 `dist\AutoLoginNet`，再用它生成 MSI，并盖上与之前
  Release 那一对同名的 `dist\AutoLoginNet-2.0.8-x64.msi` / `-portable-x64.zip`，于是 dist 里留下两份
  互不相配的产物。要故意出 Debug 载荷的包就传 `-p:SetupPayloadConfiguration=Debug`。
- **三个新脚本开关**（给 MSBuild 工程复用，手跑一般用不到）：`Export-Installer.ps1 -PrepareOnly`、
  `Build-Installer.ps1 -GenerateOnly -SkipPublish`、`Build-Installer.ps1 -FinalizeMsi <MSI 路径>`。
  命令行导出流程本身没变：`Export-Installer.ps1` 仍然默认跑「裁剪后启动验证」；
  MSBuild 那条路默认跳过它（`-p:SetupSkipVerify=false` 可打开），因为它会真的启动应用做 UI 探测，
  IDE 每次生成都跑太重。
- 前提是机器上有 **PowerShell 7**（脚本是无 BOM 的 UTF-8 且用了 PS7 语法，**不能用 Windows PowerShell 5.1**）；
  没有 `pwsh` 时 `.wixproj` 会先探测再给出明确报错，也可以用 `-p:PowerShellHost=<pwsh.exe 路径>` 指定。
- 实测（Release / x64）：单独生成 `.wixproj` 55.1 秒，生成整个解决方案 47.0 秒；
  默认自包含形态产出 `dist\AutoLoginNet-2.0.8-x64.msi`（32,832,588 B）与
  `dist\AutoLoginNet-2.0.8-portable-x64.zip`（41,404,899 B），13 项中文化断言全过。

#### 协议正文换成新版免责声明

- **协议来源改为仓库根目录的 `免责声明.txt`**（64 行，用户提供的最新全文），同步一份到
  `Setup\LicenseText.txt` 供打包脚本使用；相比旧正文多了「开源许可与 MIT 协议」一节，
  并补上了作者、本地加密存储、修改版分发义务等条款。
- **`Setup\Test-InstallerLocalization.ps1` 的「协议正文逐行包含」断言此前形同虚设**：
  它拿裸文本去 RTF 里找，而正文在 MSI 的 `Control` 表里形如 `\ql\f1\fs20 \u26412?...`
  （带段落样式前缀 + Unicode 转义），永远匹配不到。现已改为连样式前缀一起探测；
  `Setup\New-LicenseRtf.ps1` 也加了同规则的自检，任何一行没进 RTF 就直接抛错。
  修正后：**45 行正文逐行命中，缺失 0 行**，RTF 长度 18343。

#### 体积：改为框架依赖发布（安装包缩小到约 1/6）

自包含发布把 .NET 运行时与 Windows App Runtime 一起打进了包，这是体积的大头：
解包 151.58 MB 里，真正属于程序自己的只有约 **2.2 MB**，其余是运行时（.NET 约 63 MB）、
WinUI 原生组件（约 50 MB）和 WinRT 投影（约 33 MB）。

- **`AutoLoginNet.App.csproj`**：`SelfContained` 与 `WindowsAppSDKSelfContained` 都改为 `false`，
  并写明代价（目标机必须预装两个运行时，Windows App Runtime 版本要与 SDK 引用对齐）。
- **实测对比**：解包 151.58 MB / 291 个文件 → **34.62 MB / 25 个文件**；
  MSI 46.8 MB → **7.4 MB**；免安装 ZIP 59.8 MB → **9.3 MB**。
  减少的正是随包分发的运行时本体。裁剪后体积的最大单项变成 `Microsoft.Windows.SDK.NET.dll`
  （24.9 MB，WinRT 托管投影），框架依赖下已无法再省——运行时只提供 Windows App Runtime 本身。
  （后来用户要求「连 Windows App Runtime 也内置」，于是有了本文档开头的**全内置**形态；
  这里说的「默认自包含」指只含 .NET、仍需系统 Windows App Runtime 的那一版，现在约 31.3 MB / 99.6 MB 解包。）
- **代价是要先装运行时**，否则程序启动即闪退（`0xC000027B` / “找不到指定的模块”，
  没有任何界面提示）：
  - Windows App Runtime **1.8**（对应 `Microsoft.WindowsAppSDK 1.8`）
  - .NET 桌面运行时 **10.x**
  - 新增 `Setup\Install-Runtime.ps1`：先检测再安装，缺哪个装哪个、两个都装好时不做任何改动，
    需要时自动提权；`-WhatIf` 只打印计划。
  - `Setup\Runtime\README.md` 说明安装器获取方式（两个安装器共约 160 MB，**不入库**）。
- **`Setup\Export-Installer.ps1` 新增 `-BundleRuntime`**：把 `Setup\Runtime\` 下的两个安装器
  一并复制到 `dist\Runtime\`，产出「离线也能装」的交付物；目录里没有安装器时给出明确警告，
  而不是悄悄产出一个装完打不开的包。
- `Setup\PublishPruneRules.ps1` 的裁剪规则保留，但框架依赖下命中的条目会少很多——
  大部分被裁掉的文件本来就属于运行时。

#### 安装程序中文化

- **安装向导全中文**：`Setup\WixUI_zh-CN.wxl` 覆盖 WiX 内置的全部对话框文案
  （欢迎、许可协议、目标文件夹、就绪、进度、完成、错误提示与各按钮），
  `Product.wxs` 的 `Language` 早已是 `2052`，但真正让界面变中文的是打包时显式传入
  `-loc`；`Setup\Build-Installer.ps1` 已固定带上它。**`.wxl` 不会被自动发现**——
  把 `.wxl` 放在 `.wxs` 同目录里 WiX 连看都不看（同目录放一个故意写坏的 `.wxl`，
  编译照样成功），只有 `-loc` 才生效，所以这一步不能省。
- **许可协议页换成第三方非官方版免责声明**：正文来源是仓库根目录的 `免责声明.txt`
  （用户提供的全文，逐字保存；包内使用同步副本 `Setup\LicenseText.txt`），
  由 `Setup\New-LicenseRtf.ps1` 生成 `Setup\license.rtf`，
  再经 `WixUILicenseRtf` 属性注入 `LicenseAgreementDlg` 的正文框——不自己改对话框，
  也不把几千个 RTF 字符塞进 `.wxl` 字符串里。`license.rtf` 属于生成物，需要时重新生成即可。
- **中文化现在是打包的硬断言**：新增 `Setup\Test-InstallerLocalization.ps1`，
  `Build-Installer.ps1` 在编译完 MSI 后直接读 MSI 的表校验 13 项
  （10 个关键界面串、协议正文控件非空、**协议正文逐行包含** `LicenseText.txt`、
  `ProductLanguage=2052`），任何一项不过就中止打包并列出失败项。
  之前只靠「编译成功」判断，很容易在忘记 `-loc` 时悄悄退回英文安装界面。

#### 修复

| 问题 | 根因 | 修复 |
| --- | --- | --- |
| 从别的页面返回首页后，已填好的表单内容全丢 | `MainWindow` 每次导航都新建页面实例（`Content = new DashboardPage()`）；WinUI 的 `NavigationCacheMode` 默认 `Disabled` | 改为按页面类型缓存实例并置 `NavigationCacheMode="Required"`；同时给「加载」加幂等保护，缓存命中时不再重复拉取网络状态、不再清空用户已填内容 |
| 改 hosts 只能手动编辑 | 没有一键写入入口 | 网络工具页新增 hosts 区块：读现状、列出待写入的校园站点、一键写入（自动提权）、写入后回读比对 |
| 点「应用推荐 DNS / 修改 hosts」后没有任何反馈 | 提权子进程执行完把结果丢了，主进程无从判断 | 提权子进程把结果写入约定文件，主进程等待其退出后读取；**只有回读确认真实生效才报告成功**，失败会带出具体原因 |
| **hosts 一键注入永远提示「没有修改 hosts 文件的权限，需要管理员授权」，即使已通过 UAC 提权** | 写入用的是「先写 `drivers\etc\hosts.aln.tmp`，再 `Move(..., overwrite: true)` 同目录改名替换」。**安全软件（实测火绒）的 HIPS 驱动会拦截对 hosts 的同目录改名并返回 `Access denied`**；而同一个临时文件写到 `%TEMP%` 再覆盖 `hosts`、以及直接原地写入，都被放行。也就是说提权本身没问题，日志里「应用启动」与失败记录成对出现就是提权子进程自己在写、自己失败 | 改成**原地截断写入**：备份 → 用 `FileStream(FileMode.Create)` 覆盖 `hosts` → **读回逐字节校验**，不一致立刻用写入前内容回滚；写入成功后顺手清理旧版本遗留的 `hosts.aln.tmp`。失败文案也不再笼统说「没权限」，而是带出失败在哪一步、以及是否是安全软件拦截 |
| 运行日志页只显示登录与凭据两类，与日志文件不符 | 界面读的是内存环形缓冲；`FileLogService` 从磁盘读全文并解析后合并进列表 | 日志页合并「磁盘历史 + 内存最近」两路来源，并在过滤后显示「显示 N / 共 M 条」，避免误判为丢日志 |
| 输入框弹出的下拉列表是白色不透明的 | WinUI 默认 `ComboBoxDropDownBackgroundBrush` 是半透明亚克力，叠在 Mica 背景上会透出后面内容 | 在 `AppStyles.xaml` 的 `ThemeDictionaries` 里把该画刷连同 PointerOver / Pressed 三个状态全部换成实心主题色（三个都要给，否则悬停时会短暂变回半透明） |
| 启动时先白屏一段时间，窗口也不出现在最前 | 主窗口 `Activate()` 之前先做了服务初始化与静默登录；且 `Activate()` 不保证抢到前台 | 静默登录改由 `--autostart` 分支执行，GUI 启动路径不再阻塞；`Activate()` 之后调用 `SetForegroundWindow` 前置窗口 |
| 历史遗留兼容代码无人清理 | 换架构时留下的死分支 | 删除旧 WPF / 控制台路径与已无引用的兼容分支，详见下方「打包」小节 |

#### 打包

- **新增一键导出脚本 `Setup\Export-Installer.ps1`**：检查并（必要时）编译原生自定义动作 →
  `dotnet publish` → 裁剪 → 运行可用性验证 → 生成 MSI 与免安装 ZIP → 打印大小与 SHA256，
  可选 `-Desktop` 直接复制到桌面；`-SkipPrune` 用于出问题时对照排查。
- **裁剪规则改为实测驱动**：`Setup\PublishPruneRules.ps1` 里的每一条删除规则，都先用
  「复制一份完整发布目录 → 只删这一个文件 → 启动并等主窗口出现」逐文件验证过。
  44 个候选里 43 个可安全删除，**唯一不能删的是 `Microsoft.UI.Xaml.Phone.dll`**——
  静态看没有任何程序集引用它，删掉后应用却在启动阶段以 `0xC000027B` 崩溃在
  `Microsoft.UI.Xaml.dll`（`combase.dll` 报 `0x8007007E` 找不到模块）。
  该文件已列入 `$MustKeep` 并写明原因，避免以后有人「优化」掉它。
- **裁剪量**：解包 159.59 MB → **151.58 MB**（498 → 291 个文件，移除 125 个文件 / 83 个目录 / 8.01 MB），
  MSI 48.5 MB → **46.8 MB**，免安装包 63.5 MB → **59.8 MB**。
  移除的是 82 个非中文语言资源目录（3.26 MB）与 43 个实测无用的文件（4.75 MB）。
  每次导出都会在 `dist\prune-report-<版本>.txt` 留下「删了什么、为什么、保留了什么」的清单。
- **程序只保留简体中文，但 `en-us` 目录必须留**：发布目录里的语言资源目录现在只剩
  `zh-CN` 与 `en-us` 两个（原先还有 `zh-TW`、`en-GB`）。`en-us` 虽然一个中文字都没有，
  却是 WinUI 自己按目录名加载资源用的，**删掉后应用启动即崩（`0xC000027B`，找不到模块）**，
  已经实测确认，别再当无用目录清理掉。
- **不为了体积做危险优化**：`*.winmd` 共 45 个 / 2.57 MB 默认保留
  （`Microsoft.WindowsAppRuntime.dll` 内有 `RoGetMetaDataFile`，可能按命名空间查找元数据），
  不省这点空间去冒「打不开」的风险。
- `Setup\Verify-PrunedPublish.ps1` 修好了一个自身缺陷：辅助函数会把 `$true/$false`
  混进输出流，导致调用方拿到的不是结果对象而是对象数组（读 `.Checks` 直接报
  「找不到属性」），裁剪后验证会因此**静默失效**。现在验证内容包括：进程存活、主窗口出现、
  四个页面可切换且页面含预期文案、日志页真的从磁盘读到多类记录、可触发网络检测、全程无崩溃、
  事件日志无新增应用错误。

### 安装包：就地升级覆盖、原生自定义动作与体积精简

#### 修复

- **装新版会另起一个目录，旧目录里的东西留在原地**：以前无论旧版装在哪里，升级都装到
  `C:\Program Files\AutoLoginNet`（默认目录），旧目录不会被覆盖，用户看到的是「两份安装」。
  例如旧版装在自定义的 `D:\Apps\AutoLoginNet`，升级后新文件却跑到了 Program Files。
  现在安装时会先定位旧版实际所在目录，再把它作为本次安装目录，做到原地覆盖。

  实现要点（结论都来自本机实测，不是推断）：

  - **不能靠读注册表里的 `InstallLocation`**。本产品历史版本的安装包从未声明
    `ARPINSTALLLOCATION`，因此 ARP 里该值一直是空的 —— 本机 429 个已装产品键中
    **没有一个**带 `InstallLocation`。早期设想的 `AppSearch`/`RegistrySearch` 方案
    在这里永远搜不到东西。
  - **目录名也不能用来猜**。`2.0.7` 的 MSI 里记录的目录名是 `AutoLoginNet`，
    而用户实际装在 `D:\Apps\AutoLoginNet`。
    按名字匹配必然落空。
  - **改为逐产品询问组件路径**：枚举本机已装产品，读它缓存 MSI 的 `File` 表确认
    确实包含本产品主程序，再用 `MsiGetComponentPath` 取到该产品**真实的**安装路径。
    这条路径不受用户改目录、目录改名、注册表缺值的影响。
  - **顺带修好「同一版本号重装」**：`MajorUpgrade` 默认的版本范围上界是**独占**的，
    所以「已装 2.0.7、又装 2.0.7」不被视为升级，会并排装上第二份。
    现启用 `AllowSameVersionUpgrades="yes"`，开发期反复用同一版本号自测也能原地覆盖。
  - **从此开始记录自己的安装目录**：新增 `ARPINSTALLLOCATION`（由 `CostFinalize`
    之后的一条 type 51 动作写入，直接写 `<Property>` 会存进字面量 `[INSTALLFOLDER]`）。
    历史版本缺失这个值正是上面第一个问题的根因，补上之后未来版本有据可查。

  自定义动作用**原生 C++ DLL** 而非托管动作：WiX 4/5 的 SDK 已不再分发 DTF 的
  `WindowsInstaller` 互操作程序集，托管自定义动作在打包环境里无法编译；
  原生 DLL 只依赖 `msi.dll`。

#### 打包：原生自定义动作

- 新增 `Setup\CustomActions.Native\UpgradeLocation.cpp` 与 `Setup\Build-NativeCustomActions.ps1`，
  MSI 打包流程会自动编译并嵌入该动作。
- 新增 `Setup\Test-NativeDetection.ps1`：在普通权限下直接加载**编译产物**跑自检，
  验证的就是即将交付的那份代码（早期夹具另写了一份等价逻辑，结果夹具全绿而功能从未生效）。

#### 打包：体积再精简

- **安装包体积精简约 9%**：MSI 52.8 MB → **48.3 MB**，免安装包 69.6 MB → **63.5 MB**
  （解包后 174.3 MB → 159.6 MB，498 个文件）。移除的是发布包里永远不会被加载的文件：
  调试符号与调试基础设施（`*.pdb`、`mscordaccore*`、`mscordbi`、`DiaSymReader`）、
  未被引用的框架程序集（`System.Private.DataContractSerialization`、`System.Data.Common`、
  `System.Data.DataSetExtensions`、`System.Formats.Tar`、`System.Xml.XPath.XDocument`）、
  `Microsoft.Windows.Widgets.dll` 与 `Microsoft.UI.Xaml.Controls.pri`。
- **刻意不做 IL 裁剪**：试过 `PublishTrimmed=true` + `TrimMode=partial`（解包可降到 76 MB），
  程序能启动、网络检测也正常，但**切到任意带 `x:Bind` 的页面即崩溃**——
  裁剪把 `Microsoft.Windows.SDK.NET.dll` 从 23.7 MB 砍到 0.11 MB，而 WinUI/CsWinRT 是
  **按名字反射**解析 WinRT 投影类型的（`WinRT.TypeExtensions.GetAbiToProjectionVftblPtr`
  返回 null）。补 `TrimmerRootDescriptor` 显式保留投影程序集后仍然崩溃。
  **一个 76 MB 但会崩的包，不如一个 160 MB 能用的包**，因此这里只做文件级删除，不碰 IL。
- **`WinUIEdit.dll` 必须保留**（3.3 MB）：实测删掉后程序无法启动，是 WinUI 输入栈的硬依赖。

#### 修复（打包流程）

- **安装包版本落后于应用**：应用已到 v2.0.7，而 `Build-Installer.ps1` 里另写着默认版本 `2.0.5`，
  导致打出来的安装包仍是没有自动登录、没有重试、跳过检测不被记忆的旧版本。
  包内 `AutoLoginNet.exe` / `.dll` 的文件版本会如实显示 `2.0.5.0`。
  现已改为**只认 csproj 里的 `<Version>`**（未显式传 `-Version` 时自动读取），消除这处重复声明。

## v2.0.7 — 自动登录、记忆跳过检测、开机自启重试

### 新增

- **启动时自动登录**：首页新增开关，勾选后打开程序即用已保存的凭据登录，无需手动点「立即登录」。
  用一次性标记保证每次运行只触发一次——否则切回首页会反复登录，用户手动注销后也会被立刻登回去。
- **登录失败自动重试**：对「瞬时故障」（请求超时、连不上认证服务器）按配置重试。
  手动登录与开机自启共用同一套 `LoginRetryCount` / `LoginRetryDelaySeconds` 策略；
  密码错误、欠费停机等**非瞬时**故障不重试，避免白等。

### 修复

- **「跳过网络检测」现在会被记住**：此前只存在于内存，每次启动都要重新勾选。
- **`LoginRetryCount` / `LoginRetryDelaySeconds` 是死配置**：只在 `AppOptions` 里定义与收敛，
  从未被任何代码读取（README 却宣称可用）。现已真正接入登录流程。
- **开机自启只尝试一次就放弃**：日志实测
  `09:38:19 [自启] 自动登录结束：NetworkError（耗时 51 ms）`——开机瞬间认证服务器尚未就绪，
  程序失败即退出，用户开机后仍处于未认证状态且没有任何提示。现已改为带重试。

### 重构

- 把静默登录流程从 `StartupRouter`（App 层）抽到 Core 层的 `SilentLoginRunner`：
  这段代码只在开机那一刻跑一次，出问题极难复现，因此必须能被单元测试覆盖。
  延迟函数可注入，测试无需真的等待。
- 新增 **10 个** `SilentLoginRunner` 用例：无凭据 / 已在线短路 / 首次即成功 /
  瞬时失败后重试成功 / 重试耗尽 / 非瞬时故障不重试 / 欠费不重试 / 重试次数为 0 /
  `HttpRequestException` 按瞬时处理 / 静默登录必须跳过重复网络检测。测试总数 **177**。

### 排查结论：开机自启功能本身是正常的

逐项核对后确认机制无问题：

| 检查项 | 结果 |
| --- | --- |
| 计划任务存在 | ✓ `\AutologinForDrcom`，状态 Ready |
| 动作 | ✓ `"<安装目录>\AutoLoginNet.exe" --autostart` |
| 触发方式 | ✓ 登录时（At logon time） |
| 权限 | ✓ 最高权限（`/RL HIGHEST`） |
| 目标文件 | ✓ 存在，512 个文件，含 `App.xbf` 与 `AutoLoginNet.pri` |
| 凭据 | ✓ `credentials.json` 存在（无凭据则无法自动登录） |
| 实测 `--autostart` | ✓ 退出码 0，日志正确 |

**两点注意事项**：

1. 任务指向 `<安装目录>\` 下的一份**副本**，而非本仓库构建产物。改完代码需重新发布到该目录，
   否则开机执行的仍是旧版本。
2. 该任务带有「使用电池时不启动」（`Stop On Battery Mode, No Start On Batteries`，schtasks 默认值），
   若希望插拔电源都能自启需调整任务设置。

### 界面

- **ComboBox 下拉列表改为完全不透明**：WinUI 默认给下拉列表用的是带透明的亚克力画刷
  （`ComboBoxDropDownBackgroundBrush`），叠在 Mica 背景上会透出后面的内容，深色主题下尤其影响阅读。
  已在 `AppStyles.xaml` 的 `ThemeDictionaries` 中把该画刷及其 PointerOver / Pressed 三个状态
  全部替换为实心主题色——三个状态都要给，否则悬停时会短暂变回半透明
  （WinUI 对这些画刷做颜色动画）。取色仍用系统主题令牌，浅色/深色/高对比度依然自动跟随。

> 备注：ComboBox 下拉的透明效果最初未被发现，是因为代码里确实**没有任何**透明度覆盖——
> 那是 WinUI 默认样式。经确认指的是 ComboBox 下拉列表后，已按上节改为不透明。

---

## v2.0.0 — 完全重构（WinUI 3）

### 架构

- **重写为三项目分层**，依赖方向严格单向 `App → Windows → Core`：
  - `AutoLoginNet.Core`（net10.0）：领域逻辑，**不含任何 Windows API 调用**，可跨平台测试。
  - `AutoLoginNet.Windows`（net10.0-windows）：DPAPI、netsh、路由选卡、外部进程执行。
  - `AutoLoginNet.App`（WinUI 3）：界面与视图模型。
- **删除冗余项目**：
  - 根目录控制台程序（`Program.cs` / `App/ApplicationRunner.cs` / `ConsoleAdapter`）——与 GUI 存在
    两套重复的编排逻辑；自启改由 GUI 进程静默执行，能力无损失。
  - `BenchmarkSuite1`——只有 BenchmarkDotNet 启动桩，没有任何基准测试代码。
  - 旧 WPF 界面（`Themes/*.xaml`、`Ui.cs`、`ThemeManager`、`UserSettings`、`AutostartHelper`、`DnsService`）。
  - `Setup/*.wxs` 与 `dist/` 旧安装包与产物——其清单指向已不存在的目录结构。
- 主题与控件样式全部改用 **WinUI 系统主题资源**（`CardBackgroundFillColorDefaultBrush` 等），
  不再维护自绘双色板；顺带获得高对比度主题与无障碍支持。

### 界面（全新设计）

- 采用 `NavigationView` 外壳 + Mica 材质背景，四个页面：**首页 / 网络工具 / 运行日志 / 设置**。
- 首页：网络状态卡片（校园网与外网分别展示延迟与判定结论）、账号表单、大号主操作按钮、
  结果 `InfoBar`、可展开的「认证服务器原始响应」。
- 网络工具：DNS 优选（表格化展示各提供商首选/备选延迟与推荐标记）、连通性诊断、测速入口。
- 运行日志：实时滚动、级别与关键字过滤、自动滚动开关、条数与文件路径状态栏。
- 设置：外观、启动行为、认证服务器、工具外链、数据位置，以及一键恢复默认。
- 侧栏底部实时显示连接状态，与首页共享**同一个** `ConnectivityViewModel`，
  不再出现「两处状态互相矛盾」的问题。
- 引入轻量 MVVM 基类（`ObservableObject` / `AsyncRelayCommand`），不引入第三方 MVVM 库。

### 修复的缺陷

| 级别 | 问题 | 修复 |
| --- | --- | --- |
| **安全** | 密码通过 GET 查询串传输，会进入日志、代理与浏览器历史 | 改为 **POST 表单**提交，URL 中不再携带任何业务参数 |
| **功能** | `--autostart` 从未生效：非打包 WinUI 应用的 `LaunchActivatedEventArgs.Arguments` 恒为空 | 改为读取 `Environment.GetCommandLineArgs()`；并把静默登录改为同步等待，确保退出前不创建窗口 |
| **功能** | 开机自启在非管理员下静默失败，界面却显示成功 | 提权子命令流程；并用标记文件记录用户意图，避免状态回跳 |
| **功能** | DNS 优选会改到 Hyper-V / WSL / VPN 虚拟网卡，可能直接断网 | 按**目标地址**（校园网认证服务器）而非默认网关选卡；`netsh` 改用不受语言影响的 `idx=` 定位 |
| **功能** | 登录结果判定依赖返回码，`result=1` 且消息为「已在线」时误判为首次成功 | 文本判定优先于返回码，并补齐欠费/停机/密码错误等关键词 |
| **功能** | Ping 失败即判定网络不可达（对端丢弃 ICMP 时误报） | 增加 **TCP 443 回退探测** |
| **功能** | 日志脱敏正则 `[^&s]` 会在字母 `s` 处截断，导致密码后半段泄漏 | 重写脱敏规则，覆盖 `key=value`、`key: "value"`、JSON 三种形态 |
| **功能** | 内存日志无上限，长时间运行会持续增长 | 环形缓冲上限（默认 1000 条），界面列表同样设限 |
| **功能** | 旧格式凭据因缺少 `userName` 字段被报为「内容无效」，提示无指导意义 | 先判版本再判内容，明确提示「请重新登录以保存新格式」 |
| **功能** | 网卡中文名显示为乱码（PowerShell 按 UTF-8 输出，却按 OEM 代码页解码） | `ProcessRunner` 支持显式指定解码方式；PowerShell 调用强制 UTF-8 |
| **健壮性** | 配置文件损坏会导致启动异常 | 分层回退默认值 + 数值范围收敛（`Normalize()`） |
| **健壮性** | 凭据/配置写入中途失败会留下半截 JSON | 改为临时文件 + 原子替换 |
| **健壮性** | `schtasks` / `netsh` 输出未读取可能导致子进程阻塞 | 统一 `ProcessRunner`：异步读流 + 超时终止 |

### 其他改进

- 登录成功后自动保存凭据（用户可关闭），失败时绝不保存。
- 配置项合并为分组结构（`auth` / `probes` / `logging` / `startup` / `tools`），集中到单一配置对象，
  避免原先配置散落两处。
- 修改「HTTP 超时」后重建 `HttpClient`，使该设置即时生效。
- 测试从 6 个扩充到 **90 个用例**，改用假实现（而非真实网络 / DPAPI）保证可重复执行；
  新增覆盖：密码不入 URL、脱敏规则、凭据版本迁移、`netsh` 中英文本地化解析、日志滚动、配置回退。

## v2.0.1 — 修复实测反馈的四个问题

| 问题 | 根因 | 修复 |
| --- | --- | --- |
| DNS 状态显示不正确（明明有 DNS 却显示「自动获取」） | `netsh interface ipv4 show dnsservers` **只接受位置参数形式的接口名，不接受 `idx=`**，命令直接语法报错，于是永远读不到值 | 改用名称参数；同时补上「通过 DHCP 配置的 DNS 服务器」小节的解析——改回自动获取后不再误报为无 DNS。实机验证：正确显示 `手动设置：114.114.114.114 / 223.5.5.5` |
| 已授权管理员但 DNS 未修改 | 写入命令同样用了 `idx=`，同样语法报错；且提权子进程没有回传结果，主界面无从判断 | 修正写入参数；子进程把结果写入约定文件，主进程等待其退出后读取并回读网卡状态；写入后立即回读比对，**只有真正生效才报告成功**；另增加 `Set-DnsClientServerAddress`（按接口索引）作为独立备用路径 |
| 运行日志页加载慢、卡顿 | `LogsPage` 订阅了 `Entries.CollectionChanged`，而处理器内部又对 `ObservableCollection` 调用 `Clear()`/`Add()`，**重入自触发**，每次加载产生 O(n²) 次集合事件；且每次 `Add` 都调用一次 `ScrollIntoView` | 改为「快照 + 尾部增量」渲染，同一批消息合并为一次界面刷新；自动滚动在一批结束后只做一次，并由 `ScrollViewer.ViewChanged` 感知用户是否停在底部（查看历史时不再被拽回） |
| 测速地址被改成了通用站点 | 重构时误判为「校内地址不可知」而留空 | 恢复原项目地址：内网 `http://speedtest.jxust.edu.cn`、外网 `http://wangsuceshi.bmcx.com` |
| DNS 测速只显示部分结果 / 大量显示 `—` | 用 **ICMP Ping** 判断 DNS 可用性：公共 DNS 普遍丢弃 ICMP（实测 8.8.8.8、119.29.29.29、114.114.114.114 均 ping 不通，却都能正常解析），10 个候选里有 8 个被误判为不可达；而且「ping 得通」根本不等价于「解析快」 | 改为发出**真实 UDP DNS 查询**并计时（构造标准 A 记录报文、校验应答 ID/QR/RCODE），UDP 53 被拦时回退 TCP 53。列表沿用原有排版，在每个地址下方内联显示其解析延迟；底部汇总可达数量与最快/最慢，并列出推荐的首选与备选 |

测试用例增至 **114 个**，新增覆盖：DHCP 地址解析、静态优先于 DHCP、地址比对容错、DNS 结果文件往返、网卡名不得夹带 netsh 语法，以及 DNS 查询报文构造、应答校验（ID 不匹配 / QR=0 / SERVFAIL / 截断包）、测量结果的延迟与占位显示。

## v2.0.6 — 导出安装包（并修复发布包缺文件）

### 安装包

- 新增 `Setup/Build-Installer.ps1`：一条命令完成「自包含发布 → 生成 WiX 清单 → 编译 MSI」。
  文件清单由脚本自动收集（512 个文件、92 个目录），组件 GUID 由文件路径推导为确定值，
  保证重复构建结果稳定、升级安装可正确识别。
- 产出两种分发形式：
  - `AutoLoginNet-2.0.5-x64.msi`（约 53 MB）——按机器安装到 `Program Files`，
    带开始菜单快捷方式，支持同产品升级（自动卸旧版）；
  - `AutoLoginNet-2.0.5-portable-x64.zip`（约 70 MB）——解压即用，免安装。
- 两者均为**自包含**：目标机无需预装 .NET 运行时，也无需 Windows App Runtime。
- `dist/` 与 `*.wixpdb` 已加入 `.gitignore`（发布产物约 170 MB+，不应入库）。

### 修复：发布包缺少编译后的 XAML，装出来无法启动

排查安装包时发现 **`dotnet publish` 不会收集 WinUI 的 `*.xbf`（编译后的 XAML）与
`AutoLoginNet.pri`（资源索引）**。缺失时程序能启动、也会写几行日志，
但随即以 **`0xC000027B`（WinRT 致命错误）** 崩溃 —— 也就是说这样打出来的安装包**装完根本用不了**。

- 旧版本之所以没暴露这个问题，是因为当时的 WiX 清单（`Setup/Files.wxs`）**逐文件列出**了产物，
  恰好把 `xbf`/`pri` 也带上；改用 `dotnet publish` 后就没有这层保护了。
- 现在在 `AutoLoginNet.App.csproj` 里加了 `CopyWinUIResourcesToPublish` 目标，
  在 `ComputeFilesToPublish` 之后把这些文件补进发布目录；
  构建脚本还会**主动校验** `AutoLoginNet.pri` 与 `App.xbf` 是否存在，缺失就直接报错，
  避免再产出装完打不开的包。
- 验证方式：用 `msiexec /a` 管理安装解包（不改系统、不需管理员），
  再直接运行解包出来的 exe —— 窗口正常打开，版本 2.0.5.0，`--autostart` 退出码 0。

### 其他

- 版本号从 2.0.0 同步到 2.0.5（此前五轮改动都没有更新过程序集版本，安装包里会一直显示旧版本号）。
- 安装包未签名，安装时 Windows 会弹出 SmartScreen 提示，属预期行为。

## v2.0.5 — 开机自启移到首页

- 把「开机自启」开关从**设置页**移到**首页**的账号信息区，紧邻「记住账号密码」等登录选项：
  它属于日常登录操作，放在首页比埋在设置里更顺手。
- 设置页移除「启动」卡片，原两列布局改为「外观」独占整行，避免留下半张空卡片；
  页面副标题与说明文案同步更新（不再提"启动行为"）。
- 首页每次显示时回读真实状态：计划任务可能被「任务计划程序」在外部改动。
- 顺带清理：`SettingsViewModel` 中随开关一起失效的 `_suppressPersist` 字段
  已无任何写入点（该判断恒为真），一并删除。

## v2.0.4 — 新增注销（断开校园网认证）

- **新增「注销（断开认证）」按钮**（首页操作区）：调用门户注销接口主动断开会话。
  - 端点与参数取自门户自己声明的配置：`/eportal/?c=ACSetting&a=Logout&ver=1.0`。
  - 只在**明确检测到外网可达**时才可用——注销会断网，不能让用户在离线状态下误点而丢掉恢复能力。
  - 点击前有二次确认，注销后立即重新探测网络状态。
- **实测得出的结果判定规则**（与直觉相反，已写成回归测试）：
  门户注销返回 HTML，成功与失败的 `Dr.COMWebLoginID_n.htm` 标记**都是 `_2`**，
  标记对注销没有区分能力（配置里的 `authsuccess/_3`、`authfail/_2` 是针对登录页的）。
  唯一可靠的信号是正文文案：成功为 `Logout succeed.`，本就不在线为 `Logout failed.`。
  因此实现以正文为准，标记仅作兜底。
  > 我最初按门户配置把 `_2` 当作失败标记，**实机验证时发现注销其实成功了却被报成失败**，
  > 才做了「在线注销 vs 离线注销」的对照实验纠正过来。

### 顺带修复：开机自启状态判断被默认值掩盖

排查过程中发现 `AutoStartMarker`（嵌套类 + 属性初始化器）存在真实缺陷：
反序列化键名不匹配时 `TaskName` 会**静默保留默认值 `AutologinForDrcom`**，
于是 `IsEnabled` 会去查询宿主机上真实存在的同名任务，把「本机从未启用」误报为「已启用」。

- 该类型提为顶层并加显式 `[JsonPropertyName]`，且 `TaskName` 不再设初始化器，
  反序列化失败时即为 `null`，调用方必须显式兜底，问题不再被掩盖。
- 两个相关单测原本依赖宿主机真实状态（在本机开启自启后随即失败），已改为使用唯一任务名与显式标记，
  不再受开发机环境影响。

测试用例增至 **167 个**，新增覆盖：注销响应解析（成功文案 / 失败文案 / 相同标记不同文案的对照 /
`Logout failed` 不被误判为成功 / 标记兜底 / JSONP 形态）、注销端点与参数、注销服务异常处理，
以及开机自启标记的反序列化与状态判定。

## v2.0.3 — 修复登录失败（账号未被服务器读取）

**症状**：登录提示 `dr1003({"result":0,"msg":"无法获取用户认证账号！","ret_code":""})`。

**根因**：我此前把凭据从 URL 改到了 POST body（当时是出于安全考量）。实测证明这个门户
**完全不解析 POST body**——逐个隔离验证如下：

| 账号位置 | 密码位置 | 服务器响应 |
| --- | --- | --- |
| body | body | `无法获取用户认证账号！` ← 之前的实现 |
| query | query | `IP: 10.22.187.75 已经在线！` |
| query | body | `无法获取用户认证密码！`（说明账号已被读到） |
| body | — | `无法获取用户认证账号！` |

结论：`/eportal/portal/login` **只从查询串读取账号**，且密码也必须出现在查询串中。

**修复**：账号与密码都编码进查询串（请求仍用 POST，body 为空）。
新增 `AppOptions.BuildLoginQuery` 集中负责参数拼装与转义，并加注释说明这是服务器端的既有约定。

**顺带修复**：
- **`ret_code=2` 未被识别**：本校园网把「IP 已在线」表达为 `result=0` + `ret_code=2` + 消息「已经在线！」。
  旧实现只看 `result`，会把这种情况误判为登录失败。现在解析 `ret_code` 并映射为「已在线」。
- **URL 转义缺陷**（被新单测抓出）：用 `UriBuilder.Query` 赋值会对已编码内容二次转义，
  把 `%20` 变成裸空格，从而破坏密码。改为直接拼接查询串，并让测试断言 `AbsoluteUri`
  （`Uri.ToString()` 会把 `%20` 还原成空格，容易误判）。

**注意（安全性取舍）**：密码回到 URL 中是**服务器强制要求**，客户端没有别的选择。
风险由以下措施收敛：日志写入前把 `user_password` 脱敏（已有测试守护）、
请求仅发往校园网内网的明文 HTTP 门户。
若将来门户升级为支持 body 传参，应改回 body 并同步修改单测。

实机验证：用假账号请求真实门户，服务器已能读到账号并返回「IP 已经在线」，
不再返回「无法获取用户认证账号」。

测试用例增至 **150 个**，新增覆盖：查询串凭据编码（含 `&`/`=`/空格/`#` 等特殊字符）、
`ret_code=2` 判定为「已在线」、服务器拒绝时如实回显原始消息，以及真实响应体的解析。

## v2.0.2 — 新增 hosts 域名解析功能

- **新增「校内域名解析（hosts）」功能**：把 14 条 JXUST 校内站点的静态解析写入系统 hosts，
  解决「改用公共 DNS 后代理、办事大厅、教务系统等校内站点解析不到」的问题。
  - 覆盖官网（含 IPv4 与 IPv6 两条）、资源列表、办事大厅、系统认证、教务系统、校园卡、
    UAM、数据门户、数据中心、智能填报、研究生系统、仪器预约等。
  - **只维护一个带哨兵注释的托管区块**：幂等（重复应用不累积重复行）、可精确撤销
    （只删自己的块，绝不触碰用户手写条目）、用户可读（打开文件就知道哪些是程序写的）。
  - 写入前**自动备份**原文件到应用数据目录（文件名带时间戳）；先写临时文件再原子替换；
    保留原换行风格且不写 BOM。
  - 通过已有的提权通道执行，结果经约定文件回传，界面显示真实结论而非「已请求授权」。
  - 新增「已被用户手工维护」检测：若 hosts 中已存在同名映射，会明确提示无需重复注入
    （用户条目位于托管块之前，Windows 取首个匹配，因此优先级更高）。
  - 配置项 `tools.hostsEntries` / `tools.enableHostsFeature` 可自定义规则或关闭该功能。
