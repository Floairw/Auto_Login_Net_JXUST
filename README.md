# Auto_Login_Net_JXUST

纯ai编写，工具为Deepseek Harness,模型为deepseek v4.1f
原本我写了个C#脚本自用，只有单纯的CLI界面，最近没事就用ai重写了，所以changelog有包含旧版修改信息，无需在意，我没公开发表过。

江西理工大学（JXUST）校园网 **Dr.COM ePortal** 认证客户端。基于 **WinUI 3（Windows App SDK）** 的桌面应用，一键认证、开机自动登录、DNS 优选与校内域名解析。

> **第三方非官方软件**：与学校及学校网络中心、信息中心无隶属或授权关系。完整条款见仓库根目录 [免责声明.txt](免责声明.txt)（安装向导的许可协议页即此全文）。

---

## 下载与安装

安装包都是**简体中文向导**，装到 `Program Files`、自动创建开始菜单快捷方式；**桌面快捷方式默认创建**，「目标文件夹」页底部的「创建桌面快捷方式」勾选框可取消（同一页也能改安装目录）。升级时自动卸载已安装的版本并原地覆盖。两种版本的界面和功能完全相同，**只有携带的运行时不同**，按目标机器情况选一个即可（同一 `UpgradeCode`，不能同时装）。

**日常只出两种版本：全内置（文件名带 `-was-fd`）与框架依赖（不带形态后缀）。** 早先那个「自包含 .NET」版（只带 .NET、仍要求系统装 Windows App Runtime，31.3 MB）已停止交付——它省下的 16 MB 换来的是「装不上就闪退」，不划算。

| 选它 | 文件 | 大小 | 目标机需预装 |
| --- | --- | --- | --- |
| **不确定目标机装过什么（默认出这个）** | `AutoLoginNet-<版本>-was-fd-x64.msi` | 46.7 MB | **什么都不用装** |
| 两个运行时都已装、只要最小包 | `AutoLoginNet-<版本>-x64.msi` | 7.5 MB | Windows App Runtime 1.8 + .NET 10 |

- **`-was-fd`（全内置，默认）**：`.NET 10` 与 Windows App Runtime 原生层都在包里，目标是「拷到任何 Windows 10 1809+ 机器上都能跑」。
- **框架依赖（不带后缀）**：两个运行时都不带，体积最小。

只提供 MSI 安装包，不再出免安装 ZIP（便携版已停止交付）。

> **版本号有两张面孔，属预期行为。** 安装包文件名用带标签的完整版本（当前为 `2.0.9.5.dev`），而「应用和功能」/ ARP 里只显示纯数字 `2.0.9.5`——Windows Installer 的 `ProductVersion` 只接受 1~4 段数字，`dev` 这类标签进不了 MSI。程序自己（设置页与启动日志）显示完整版本 `2.0.9.5.dev`。

> **两种形态二选一，不能同时安装。** 带 `-was-fd` 的全内置版与不带后缀的框架依赖版是**同一个产品、两种载荷**：`UpgradeCode` 相同（同一条升级链），`ProductCode` 由 WiX 每次构建自动生成。所以先装了其中一种、再装另一种时，Windows Installer 会把它当成「同版本升级」——自动卸载旧包、装上新包（仍装回原来的目录），不会并排出现两份，ARP 里也始终只有一条记录。要换形态，卸载当前版本再装另一个即可。

### 缺运行时会怎样

程序**启动即闪退，退出码 `0xC000027B` 或提示「找不到指定的模块」，界面上没有任何提示**。所以拿不准目标机状态时，直接用全内置版。

两个运行时都装一下只要两条命令（缺哪个装哪个，都装好了则什么都不做）：

| 运行时 | 版本要求 | 下载 |
| --- | --- | --- |
| Windows App Runtime | **1.8**（须与 `Microsoft.WindowsAppSDK` 引用版本对齐） | <https://aka.ms/windowsappsdk/1.8/latest/windowsappruntimeinstall-x64.exe> |
| .NET 桌面运行时 | **10.x**（仅框架依赖版需要） | <https://dotnet.microsoft.com/download/dotnet/10.0> |

```powershell
# 先把上面两个安装器放进 Setup\Runtime\（获取方式见 Setup\Runtime\README.md）
pwsh -NoProfile -File .\Setup\Install-Runtime.ps1

# 只想看会做什么、不动系统
pwsh -NoProfile -File .\Setup\Install-Runtime.ps1 -WhatIf
```

> Windows App Runtime 是**按主版本并行**的产品线：装了 2.x **不等于**满足 1.8 的依赖。

### 离线分发

框架依赖版要发给别人，用 `-BundleRuntime` 把两个运行时安装器一起放进 `dist\Runtime\`，得到一份完全离线的交付物（安装器共约 160 MB，不入库）：

```powershell
pwsh -NoProfile -File .\Setup\Export-Installer.ps1 -FrameworkDependent -BundleRuntime
```

> 安装包未签名，首次安装时 Windows SmartScreen 会提示「未知发布者」，属预期行为。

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
| **上网网卡选择** | 默认「自动选择（按默认路由）」，也可在网络工具页或托盘右键菜单里手动指定（按网卡名持久化）。指定后**只认这张卡**：它不存在或未连接时直接提示不可用，不会偷偷改用路由表选出的另一张。托盘菜单选中某张卡与在网络工具页点「设为系统首选网卡」**等价**：同样会真正改系统跃点（程序以管理员身份运行，不再弹 UAC），不再是「只改偏好」；选「自动选择」等价于「恢复系统自动跃点」（有恢复记录就恢复） |
| **系统首选网卡** | 把选中的上网网卡真正改成系统首选：同时调 **IPv4 接口跃点**（首选 10、其余 9000）和 **IPv4 默认路由跃点**（首选 0、其余 9000）——只改接口跃点不够，默认路由自带跃点时 Windows 仍按路由选路；不禁用网卡、不改 IPv6；改前把原值存成快照，随时可「恢复系统自动跃点」；程序以管理员身份运行、无需 UAC，回环接口不参与；默认路由改动只到下次重启（重启后由系统重建）；改完自动清系统目标缓存，**新建连接立即按新跃点选路**，已建立的连接需重启对应软件 |
| **校内域名解析** | 「网络工具 → 修改 hosts 文件」把 16 条 JXUST 校内站点映射写入 hosts，解决「改用公共 DNS 后教务、办事大厅、校园卡等访问不了」；只维护带标记的区块，不动手写条目，写入前自动备份 |
| **连通性诊断** | Ping 失败自动回退 TCP 443，避免对端丢弃 ICMP 时误判为断网 |
| **运行日志** | 实时查看、按级别/关键字过滤；密码等敏感字段写入前已脱敏；增量渲染，长日志不卡顿 |
| **最小化到托盘** | 点「最小化」时窗口收进系统托盘而不是任务栏；可在设置里让「关闭主窗口」也收进托盘；左键/双击图标还原，右键菜单提供「显示主窗口」/「上网网卡」（选中网卡会真正改系统跃点，直接生效）/「退出程序」 |
| **主题** | 跟随系统 / 浅色 / 深色，全部使用系统 Fluent 主题资源 |

---

## 项目结构

```
AutoLoginNet.Core      # 领域逻辑（net10.0，无 Windows 依赖，可跨平台测试）
├─ Auth/               # Dr.COM ePortal 认证与响应解析
├─ Configuration/      # 配置模型与校验
├─ Credentials/        # 凭据存储（加密算法通过接口注入）
├─ Diagnostics/        # 日志与脱敏
├─ Network/            # 网络探测、认证需求判定
└─ Services/           # 配置读写、登录编排、开机自启、Ping

AutoLoginNet.Windows   # 平台实现（net10.0-windows）
├─ DpapiCredentialProtector      # DPAPI 加解密
├─ WindowsNetworkAdapterResolver # 按路由选择上网网卡
├─ WindowsAdapterPriorityService  # netsh 读写 IPv4 接口跃点与默认路由跃点（先存快照、回读校验、失败回滚）
├─ WindowsDnsService             # netsh 读写 DNS
├─ WindowsHostsFileService       # hosts 托管块写入（原地写 + 回读校验 + 失败回滚）
└─ ProcessRunner                 # 外部进程执行（含编码处理）

AutoLoginNet.App       # WinUI 3 界面（net10.0-windows10.0.19041.0）
├─ Pages/              # 首页 / 网络工具 / 运行日志 / 设置
├─ ViewModels/         # MVVM 视图模型
├─ Infrastructure/     # 主题、界面设置、托盘图标、网卡切换、单实例守卫、Shell 辅助
└─ Mvvm/               # 轻量 MVVM 基类（无第三方依赖）

AutoLoginNet.Tests     # 单元测试（MSTest，337 个用例）

Setup/                 # 打包与安装脚本 + WiX 工程（见「构建」）
                       #   AutoLoginNet.Setup.wixproj：接进解决方案，VS / 命令行一键出 MSI

docs/                  # 技术记录（不含代码）
                       #   uu-blocking-analysis-report.md：UU 阻断修复的完整分析报告（阻断方式 / 实现方法 / 验证 / 风险）
                       #   uu-blocking-bypass.md：三层封锁与绕过的实验记录与数据

```

依赖方向严格单向：`App → Windows → Core`。Core 不引用任何 Windows API，因此认证解析、凭据格式、日志脱敏等关键逻辑都能在测试中直接验证。

---

## 构建

要求：**Windows 10 1809+**、**.NET 10 SDK**。

```powershell
dotnet build Auto_Login_Net_JXUST.sln -c Release
```

产物：`AutoLoginNet.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\AutoLoginNet.exe`

> 解决方案里还挂着 `Setup\AutoLoginNet.Setup.wixproj`，所以这条命令会**顺带产出安装包**（发布 → 裁剪 → 出 MSI，约 50 秒）。只想编译程序、不打包就单独构建 `AutoLoginNet.App`。

> 该产物是**非打包 + 框架依赖**形态（csproj 里 `SelfContained` 与 `WindowsAppSDKSelfContained` 均为 `false`），本机开发跑得动是因为开发机装了运行时。命令行上的 `--self-contained` 会覆盖 csproj 的 `<SelfContained>`，所以两种交付形态全靠打包脚本显式传参区分。

### 打包安装包

一次性准备 WiX v5：

```powershell
dotnet tool install --global wix --version 5.0.2
wix extension add -g WixToolset.UI.wixext/5.0.2
```

一条命令完成「发布 → 裁剪 → 验证 → 出 MSI」，两种形态各一条（**不加形态开关就是全内置**）：

```powershell
# 全内置（默认，含 .NET 与 Windows App Runtime，约 47 MB，文件名带 -was-fd）
pwsh -NoProfile -File .\Setup\Export-Installer.ps1 -Desktop

# 框架依赖（文件名不带形态后缀）
pwsh -NoProfile -File .\Setup\Export-Installer.ps1 -FrameworkDependent -Desktop

# 已有发布目录、只要 MSI 时（形态必须与发布目录一致，脚本会自检）
pwsh -NoProfile -File .\Setup\Build-Installer.ps1 -SkipPublish -FrameworkDependent
```

> 早先的第三种形态「自包含 .NET」（只带 .NET，仍需系统 Windows App Runtime）已停止交付：`-SelfContained` 现在直接报错，不会再导出一个名字和内容都容易搞混的中间包。

`Export-Installer.ps1` 依次做：编译原生自定义动作（升级时定位已安装目录）→ `dotnet publish`（按形态决定是否自包含）→ 按「运行时不会被加载」的证据裁剪（`Setup\PublishPruneRules.ps1`）→ 跑裁剪后可用性验证（`Setup\Verify-PrunedPublish.ps1`）→ 生成 MSI → 打印大小与 SHA256。

裁剪后可用性验证不会碰真实数据：它通过环境变量 `AUTOLOGIN_DATA_DIR`（见 `AutoLoginNet.Core\AppPaths.cs`）把应用的数据目录指向临时目录，先塞一份种子日志，再启动应用切页、读日志、跑一次网络检测，结束后删掉临时目录。

常用参数：`-Version 2.1.0`（默认读 csproj）、`-VersionLabel 2.0.9.5.dev`（默认读 csproj 的 `InformationalVersion`；标签只进文件名与程序界面，MSI 里的 `ProductVersion` 始终是纯数字的 `Version`）、`-SkipPrune` / `-SkipVerify`（排查用）、`-BundleRuntime`（连带运行时安装器）、`-Desktop`（复制到桌面）。

另有三个开关是给 MSBuild 工程复用的（见下一节），直接手跑一般用不到：`Export-Installer.ps1 -PrepareOnly`（只准备载荷与 WiX 源文件）、`Build-Installer.ps1 -GenerateOnly -SkipPublish`（只生成 WiX 源文件）、`Build-Installer.ps1 -FinalizeMsi <MSI 路径>`（定稿并落盘一个外部编译好的 MSI）。

**实测体积（2.0.9.5.dev）**：

| 形态 | 发布目录 | 裁剪后 | MSI |
| --- | --- | --- | --- |
| 全内置（`-was-fd`，默认） | 159.7 MB / 498 个文件 | **151.65 MB / 288 个文件** | **46.7 MB** |
| 框架依赖（不带后缀） | 36.9 MB / 51 个文件 | **34.76 MB / 26 个文件** | **7.5 MB** |

体积主要来自三块，与程序自身代码无关（程序自身约 2.2 MB）：`.NET 10` 运行时 63 MB、WinUI 原生层 50 MB、WinRT 托管投影 33 MB（其中 `Microsoft.Windows.SDK.NET.dll` 单个 23.7 MB，且**不能裁剪**——WinUI 3 + CsWinRT 按名字反射解析投影类型，`PublishTrimmed` 会让带 `x:Bind` 的页面直接崩）。

体积优化的坑记在这里，改打包脚本前先读：

- `-p:WindowsAppSDKSelfContained=true` **必须与 `--self-contained true` 同时传**。只传前者时，csproj 的 `<SelfContained>false</SelfContained>` 会让它退化成「有 Windows App Runtime、没有 .NET」的中间形态（发布目录 93.88 MB），装到干净机器上照样闪退。
- `Microsoft.UI.Xaml.Phone.dll`、`WinUIEdit.dll`、`marshal.dll`、`MRU.dll`、`*.winmd` 等**不能删**，删了启动即失败；`en-us` 语言目录也不能删（WinUI 按目录名加载，删了崩溃）。
- 裁剪只做有证据的删除（程序集引用闭包、内嵌 Reg-Free WinRT 清单、源码 grep），规则与理由见 `Setup\PublishPruneRules.ps1`。
- `AutoLoginNet.pri` 与 `App.xbf` 缺失会导致加载 XAML 时崩溃，构建阶段直接报错，不会产出坏包。

### 在 Visual Studio / MSBuild 里一键出包

`Setup\AutoLoginNet.Setup.wixproj` 是 SDK 式 WiX v5 工程，已经加进 `Auto_Login_Net_JXUST.sln`。
它**不重写打包规则**，只把命令行那几步挂到 MSBuild 上：生成前跑 `Export-Installer.ps1 -PrepareOnly`（编译原生自定义动作 → `dotnet publish` → 裁剪 → 生成 `Setup\obj\Product.wxs` / `Install.wxs`），WiX SDK 编译出 MSI，生成后再跑 `Build-Installer.ps1 -FinalizeMsi`（形态自检 → 中文化断言 → 落 `dist\` 规范命名）。于是 Visual Studio 的「生成解决方案」、`dotnet build`、VS MCP 的 `build_solution` 与命令行脚本产出的是同一套产物。

```powershell
# 在 VS 里直接「生成解决方案」即可；命令行等价于：
dotnet build Setup\AutoLoginNet.Setup.wixproj -c Release                                   # 全内置（默认）
dotnet build Setup\AutoLoginNet.Setup.wixproj -c Release -p:SetupFlavor=FrameworkDependent # 框架依赖
```

- **交付形态**：`-p:SetupFlavor=` 取 `AllBundled`（默认，全内置）/ `FrameworkDependent`（框架依赖）。形态一变会强制重新准备载荷；万一载荷与所要求的形态不符，`-FinalizeMsi` 会直接报错，绝不会印出名字和内容对不上的包。`SelfContained` 已于 2026-10-15 停用，传了会报错。
- **载荷固定按 Release 编译**：解决方案当前配置只影响程序自身，安装包内容永远是 Release 载荷。否则在 VS 里用 Debug 生成，会把 Debug 载荷灌进 `dist\AutoLoginNet`、并盖上与之前 Release 那个同名的 MSI（实测踩到过）。真要出 Debug 载荷的包，用 `-p:SetupPayloadConfiguration=Debug`。
- **复用已有载荷**：`-p:SetupSkipPublish=true`（跳过发布与裁剪，只用现有 `dist\AutoLoginNet`）。
- **默认跳过「裁剪后可用性验证」**：那一步会真的启动应用做 UI 自动化探测，IDE 里每次生成都跑太重；想跑就加 `-p:SetupSkipVerify=false`。命令行直接跑 `Export-Installer.ps1` 时它仍然是默认开启的。
- **增量**：应用源码或打包输入没变就整段跳过（不重新发布/裁剪/编译），实测重复生成 2 秒；改了源码或换了形态才重跑。
- **前提**：机器上有 PowerShell 7（`pwsh`）。脚本是无 BOM 的 UTF-8 且用了 PowerShell 7 语法，**不能用 Windows PowerShell 5.1 代替**；没有 `pwsh` 时工程会先探测再给出明确报错，也可以用 `-p:PowerShellHost=D:\path\pwsh.exe` 指定。
- **不需要任何 WiX 的 VS 扩展**：SDK 式 `.wixproj` 靠 NuGet 还原（`WixToolset.Sdk` / `WixToolset.UI.wixext`），`dotnet build` 就能出 MSI。反过来，装成 WiX **v3** 的 Votive 扩展对本项目没用（它按 v3 语法提供 IntelliSense，编译不了 v4/v5 语法的 `Product.wxs.template`）。
- 新加入解决方案的工程，要先在 VS 里**重新加载解决方案**才会出现。
- WiX 的直接产物是 `Setup\bin\<配置>\AutoLoginNet.Setup.msi`，`-FinalizeMsi` 再把它校验、复制成 `dist\AutoLoginNet-<版本>[-was-fd]-x64.msi`。

### 安装包中文化是硬断言

MSI 打完后会读安装包的表逐项校验（`Setup\Test-InstallerLocalization.ps1`）：10 个关键界面串、许可协议正文**逐行**比对 `Setup\LicenseText.txt`、`ProductLanguage=2052`，任何一项不过就中止打包。

- 界面文案：`Setup\WixUI_zh-CN.wxl`。注意 **`.wxl` 不会被 WiX 自动发现**，只有打包时显式传 `-loc` 才生效，这一步不能省。
- 协议正文：维护入口是仓库根目录 `免责声明.txt`，同步副本 `Setup\LicenseText.txt`；改完跑 `pwsh -File .\Setup\New-LicenseRtf.ps1` 重新生成 RTF，再重新打包。

---

## 运行

```powershell
.\AutoLoginNet.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\AutoLoginNet.exe
```

### 托盘图标与退出

程序常驻系统托盘：主窗口隐藏 / 最小化后从托盘图标左键（或双击）还原，右键菜单提供「显示主窗口」「上网网卡 ▸」「退出程序」。
关闭主窗口的行为由「设置 → 外观 → 关闭主窗口时最小化到系统托盘」决定：默认关闭即退出程序（托盘图标随之移除）；
勾选后关闭按钮只把窗口收进托盘，退出请用托盘右键菜单的「退出程序」。
开机自启（`--autostart`）同样常驻：勾选「开机自启时最小化到系统托盘」时登录完成后只留托盘图标，否则显示主窗口。

**托盘里的「上网网卡」菜单与网络工具页共用同一条链路**：选中某张网卡会先保存偏好，再直接改
IPv4 接口跃点与默认路由跃点（程序以管理员身份运行，操作直接生效、不再弹 UAC）；
选「自动选择」等价于点「恢复系统自动跃点」，没有恢复记录时只保存偏好。失败时会先把窗口从托盘还原再提示原因，
避免用户以为已经切过去了、而认证其实仍走旧网卡。
托盘图标由自己 P/Invoke `Shell_NotifyIconW` 实现（WinUI 3 没有托盘 API）；图标创建失败时自动退化为普通最小化，
不会出现「窗口藏起来却点不回来」的情况。

**Windows 11 默认把新出现的托盘图标折叠进任务栏右下角的「^」**，本程序会尽量把它改成常驻显示：
系统把每个托盘图标的显示状态记在 `HKCU\Control Panel\NotifyIconSettings\<id>` 的 `IsPromoted` 里
（1 = 显示在任务栏，缺失 = 折叠进「^」），程序启动后按 `ExecutablePath` 找到自己的条目写入 1，
再删掉重新添加图标让资源管理器重新读取——图标随即出现在「^」左边的常驻区。
注意系统的条目是**懒创建**的（用户第一次点开「^」或托盘设置页之后才出现），所以没找到条目时程序会轮询重试
（前 10 分钟每 15 秒一次，之后每 5 分钟一次，直到条目出现）；如果你自己把它改回折叠（`IsPromoted` 写成 0），
程序会尊重这个选择，不再动它。

万一图标仍然只能在「^」里找到，**每次运行第一次最小化时会弹一个说明框**（窗口藏进托盘后就没法再弹自己的提示了，
所以这次是先提示、点「确定」再收进托盘），告诉你图标在右下角「^」里怎么找。

> 注：从本机命令行直接运行构建产物时，如果 exe 所在目录被打过低完整性标签（例如某些沙箱环境），
> 进程会是低 IL 而无法与资源管理器通信，托盘图标会加不上并退化为普通最小化（日志会记一条
> 「托盘图标不可用，已改为普通最小化」）。

### 命令行参数

日常使用只需要前两项；其余是内部子命令，供自动化与安装验证脚本复用（界面操作已直接调用服务，不再拉起这些子进程）。

| 参数 | 说明 |
| --- | --- |
| （无） | 正常启动图形界面 |
| `--autostart` | 由开机自启计划任务调用：先静默完成登录，再按设置只留托盘图标或显示主窗口（进程常驻） |
| `--hosts apply` / `--hosts restore` | 内部子命令：写入 / 还原 hosts 托管块（另有 `--hosts-file` 供测试覆盖路径） |
| `--register-autostart 0\|1` | 内部子命令：注册 / 移除自启任务 |
| `--apply-dns apply\|automatic` | 内部子命令：应用 DNS；可带 `--adapter-name <网卡名>` 指定目标网卡，缺失则按路由自动选择 |
| `--adapter-priority apply\|restore` | 内部子命令：设置系统首选网卡的跃点，或按恢复记录还原；可带 `--adapter-name <网卡名>` |

自启登录结果码：`0` 成功 / `1` 无凭据 / `2` 认证失败 / `3` 异常 / `4` 超时（用于决定界面初始状态，进程不再据此退出）；内部子命令仍以 `0`/`1` 表示成功 / 失败。

---

## 配置

业务配置位于安装目录下的 `Appdata\`，按功能拆成 6 个 YAML 文件：首次在设置页保存时生成；从旧版升级则在首次启动时自动迁移（见「旧版配置的自动迁移」）。每个文件只放一类配置，改其中一项不会牵动其余文件。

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

```yaml
auth:
  host: 10.17.8.18
  port: 801
  loginPath: /eportal/portal/login
  loginCallback: dr1003
  jsVersion: 4.1.3
  httpTimeoutSeconds: 12

probes:
  campusProbeUrl: http://10.17.8.18/
  campusProbeTimeoutMs: 3000
  externalProbeHost: baidu.com
  externalProbeTimeoutMs: 1500
  externalFallbackTcpPort: 443
```

### app.yaml —— 日志与启动策略

```yaml
logging:
  maxFileSizeMb: 5
  retainedFileCount: 5
  inMemoryCapacity: 1000

startup:
  networkReadyMaxRetries: 12
  networkReadyRetryDelayMs: 1000
  healthCheckIntervalMinutes: 5
  loginRetryCount: 2
  loginRetryDelaySeconds: 3
```

### dns.yaml —— DNS 优选的提供商列表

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

### hosts.yaml —— 校内域名解析（hosts 注入）

`enabled` 控制「修改 hosts 文件」功能是否可用；`entries` 是要注入的校内映射（内置 16 条，下面节选 3 条）：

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

### sni-fix.yaml —— 游戏平台 SNI 修复

`enabled` 是功能总开关（关闭时界面整块隐藏）；`groups` 下的键名固定为 `uu-remote` / `uu-accelerator` / `tencent-httpdns`，分组开关默认全部关闭，需要时把对应分组的 `enabled` 改为 `true`。`domains` 里 `host` 是要接管的域名，`fallbackIp` 是它的兜底地址：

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
```

### tools.yaml —— 工具页外链与诊断目标

```yaml
campusSpeedTestUrl: http://speedtest.jxust.edu.cn
internetSpeedTestUrl: http://wangsuceshi.bmcx.com
pingTargets:
  - 10.17.8.18
  - baidu.com
  - 223.5.5.5
  - www.jxust.edu.cn
```

### 旧版配置的自动迁移

- 旧版数据目录 `%AppData%\AutologinForDrcom` 下的文件会先整体复制到安装目录的三个子目录（配置类进 `Appdata`、`autologin.log*` 进 `Log`、
  `hosts.backup.*.txt` / `adapter-priority.json` / `*.bak` 进 `Backup`；目标已存在则跳过；复制成功后删除旧文件，旧目录清空后自动删除）。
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
| `{安装目录}\Appdata\adapter-priority-result-*.json` 等 | 内部子命令的结果文件（旧版提权流程的历史残留；定时清理按 1 天保留） |
| `{安装目录}\Log\autologin.log` | 日志（按大小滚动，自动脱敏） |
| `{安装目录}\Backup\hosts.backup.yyyyMMdd-HHmmss.txt` | 写入 hosts 前的原文备份（内容没变化不备份、相同内容复用；保留最近 10 份） |
| `{安装目录}\Backup\appsettings.json.bak` | 旧版单一 JSON 配置迁移成 YAML 后的备份（可回滚，程序不再读取） |
| `{安装目录}\Backup\adapter-priority.json` | 系统首选网卡的恢复记录（修改系统跃点前的备份，恢复成功后删除） |

**从旧版升级**：首次启动时若发现旧数据目录 `%AppData%\AutologinForDrcom`（程序自动识别），会按类别把文件复制到安装目录的
`Appdata` / `Log` / `Backup`（目标已存在则跳过）；**复制成功后删除旧文件，旧目录清空后自动删除**（处理失败的文件保留在旧目录，下次启动重试）。之后只读写安装目录。**卸载程序会删除这三个目录及其全部内容**
（升级安装不删，否则会丢配置与日志）。打包验证脚本通过环境变量 `AUTOLOGIN_DATA_DIR` 把数据根目录指向临时目录，不影响真实数据。

**数据与备份目录会自己清理**：程序启动时清一次，之后每 24 小时一次（`AutoLoginNet.Core\DataDirectoryCleaner.cs` +
`AutoLoginNet.App\Infrastructure\DataCleanupScheduler.cs`）。策略保守、只动下面两类文件（hosts 备份在 `Backup` 目录、结果文件在 `Appdata` 目录）：

- `hosts.backup.*.txt`：按备份时间保留最近 10 份，更早的删除（只有内容变化时才生成备份，内容相同会复用旧文件；不回收仍会慢慢累积）；
- 内部子命令的结果文件（`adapter-priority-result-*.json` / `dns-result-*.json` / `hosts-result-*.json`）：只删超过 1 天的，
  避免误删刚写出的结果。

配置、凭据、日志、恢复记录等文件一概不碰；单个文件删不掉（被占用/只读）只记日志、不中断其余清理。
每次清理的数量写进日志（分类「维护」），删除 0 个时只记 Debug。

安全设计要点：

- **日志双重脱敏**：写入前用正则把 `password` / `token` / `secret` 等字段值替换为 `***`，且账号只保留前 2 位与末 1 位。
- **凭据格式带版本号**：遇到不受支持的凭据格式会明确提示重新登录，而不是静默降级使用。
- **管理员权限**：应用清单声明 `requireAdministrator`，程序始终以管理员身份运行——计划任务、DNS、hosts、网卡跃点都直接生效，不再反复弹 UAC。
- **hosts 写入可靠**：原地写入而非「临时文件改名替换」（部分安全软件的 HIPS 会拦截对 hosts 的改名覆盖），写完立即回读比对，不一致就用写入前的内容回滚。

> **关于密码传输**：认证服务器 `/eportal/portal/login` **只从 URL 查询串读取账号与密码**，完全不解析 POST body（实测：凭据放在 body 中会返回「无法获取用户认证账号！」）。因此密码必须出现在 URL 中——这是服务器端的既有约定，客户端没有替代方案。风险由两点收敛：请求只发往校园网内网的明文 HTTP 门户（`http://10.17.8.18:801`），且日志在写入前会把 `user_password` 脱敏。

---

## 测试

```powershell
dotnet run --project AutoLoginNet.Tests/AutoLoginNet.Tests.csproj
```

测试使用 MSTest 4 + Microsoft.Testing.Platform：测试项目本身是可执行程序，上面这条命令直接运行测试程序，既不启动 VSTest 的 testhost 子进程，也不走 `dotnet test` 与测试进程之间的 IPC 管道——部分受限终端（禁止打开父进程句柄或命名管道）下这是唯一能完整跑完的方式。在允许上述访问的普通环境里也可以用：

```powershell
dotnet test AutoLoginNet.Tests/AutoLoginNet.Tests.csproj
```

仓库根的 `global.json` 已通过 `test.runner` 打开 .NET 10 的新 `dotnet test` 体验。

测试用例的临时目录优先取环境变量 `AUTOLOGIN_TEST_TEMP`；未设置时用系统临时目录，若系统临时目录不可写（受限终端常见），自动回退到测试程序输出目录下的 `test-temp`，不会在仓库里留下文件。需要固定位置时：

```powershell
$env:AUTOLOGIN_TEST_TEMP = "D:\temp\aln-test"
dotnet run --project AutoLoginNet.Tests/AutoLoginNet.Tests.csproj
```

337 个用例，覆盖认证响应解析、凭据加解密、日志脱敏、配置校验与回退、网络判定、hosts 托管块生成与写入（含「原地写入不替换文件」的回归断言）、系统首选网卡的跃点计划与回滚、DNS 写入回滚与复位回读、SNI 分片与协议伪装选项。

---

## 故障排查

| 现象 | 处理 |
| --- | --- |
| 程序启动即闪退、没有任何界面 | 缺运行时。装 Windows App Runtime 1.8（框架依赖版还要 .NET 10），或直接用全内置版 `-was-fd` |
| 提示「网络异常 / 无法连接认证服务器」 | 确认已连接校园网；在设置页核对认证服务器地址与端口 |
| 提示「账号不可用」 | 账号欠费或停机，需前往网络中心处理 |
| 点了「注销」后上不了网 | 这是预期行为（注销会主动断开会话）。重新点「立即登录」即可恢复 |
| 注销按钮是灰的 | 只在检测到外网可达时才可注销；先点「重新检测」，或本来就没在线 |
| 开机后没有自动认证 | 在「设置 → 启动」确认开机自启已开启（程序以管理员身份运行，会直接注册计划任务） |
| hosts 写入失败，提示被安全软件拦截 | 火绒等 HIPS 会拦截对 `drivers\etc` 目录的改名/新建；程序已改为原地写入，若仍失败请在该安全软件里放行本程序，或临时退出后重试 |
| 校内站点访问不了 | 「网络工具 → 修改 hosts 文件」写一次 hosts；只维护带标记的区块，不动手写条目 |
| 换了地方上网无法认证 | 打开首页的「跳过网络检测，直接认证」再试 |
| 「设为系统首选网卡」提示失败 | 该操作要改系统网络配置（程序以管理员身份运行，不会弹 UAC）；失败时会话日志有 netsh 的原始错误。若系统跃点被改乱，点同一页的「恢复系统自动跃点」 |
| 设了首选网卡，上网/认证还是走别的网卡 | 打开「网络工具」看状态文本是否真的成功；若成功仍走旧网卡，用 `Find-NetRoute -RemoteIPAddress 8.8.8.8` 看 InterfaceAlias。默认路由的跃点只写到下次重启，重启后系统会重建路由——重新点一次「设为系统首选网卡」即可。若 Find-NetRoute 已返回新网卡、但浏览器/客户端仍从旧网卡出去：那是已建立的连接不会迁移，重启该软件即可；想立刻验证可以关掉应用重新打开（App 在 apply/restore 成功后会自动清一次系统目标缓存，普通情况下不用手动清） |
| DNS 优选提示「指定的上网网卡「X」不存在或未连接」 | 之前选的那张网卡被拔掉、禁用或改名了（USB 共享网卡重连后常从「以太网 2」变成「以太网 3」）。在「网络工具 → 上网网卡」里重新选一张，或改回「自动选择（按默认路由）」——程序**不会**替你换一张卡继续改 DNS |
| DNS 优选测出的延迟明显不对 / 像是别的网卡的延迟 | 先确认「上网网卡」选的是哪张、状态文本里的「（经由「X」）」与之是否一致；探测包绑定这张卡的 IP 发出，所以拔掉/断开时会直接测不到而不是走别的卡。「自动选择」模式下则按系统默认路由选卡，换选具体网卡即可固定 |
| DNS 测速中部分服务器显示「—」 | 属正常：这些 DNS 在当前网络下不提供解析服务（校园网通常只放行国内解析器，腾讯 / Google / Cloudflare 的 53 端口会被拦截）。能测出延迟的即为可用，选延迟最低的即可 |
| 托盘切换上网网卡没反应或提示失败 | 选中网卡会真正改系统跃点（程序以管理员身份运行，不再弹 UAC）。失败时窗口会从托盘还原并给出原因；「自动选择」在没有恢复记录时只保存偏好，不报错 |
| 数据目录里为什么只剩 10 份 hosts 备份 | 定时清理按「保留最近 10 份」回收旧备份，同时删除超过 1 天的提权结果文件残留；日志页搜「维护」可看到每次清理的数量 |
| 最小化后找不到程序、只在任务栏「^」里看到图标 | Windows 11 默认把新托盘图标折叠进「^」。程序会自动把自己的条目设为常驻显示（见「托盘图标与退出」）；仍然折叠时点「^」展开图标即可，或右键把图标拖到任务栏。第一次最小化时程序会弹一次说明 |
| 日志说「托盘图标不可用，已改为普通最小化」 | 进程与资源管理器通信失败（低完整性级别、资源管理器刚重启等）。重新启动程序通常就好；若从命令行运行构建产物，先取消 exe 的低完整性标签（`icacls AutoLoginNet.exe /setintegritylevel Medium`） |
| 需要详细排查 | 「运行日志」页可实时查看并过滤，或点「打开日志目录」 |

---

## 第三方组件与参考项目

本项目使用了以下第三方项目的代码/二进制，或参考了其实现，在此声明并致谢（各项目遵循其自身仓库中的许可条款）：

| 项目 | 用途 | 链接 |
| --- | --- | --- |
| WinDivert | UU 协议伪装所依赖的内核级报文拦截库；`WinDivert.dll` / `WinDivert64.sys` 随安装包分发 | https://github.com/basil00/WinDivert |
| uu-remote-tls-fix-portable | TLS SNI 分片修复方案的参考实现 | https://github.com/Earth3Dragon/uu-remote-tls-fix-portable |

> 上述项目版权归各自作者所有；分发或再发布本项目时，请同时遵守对应项目的许可要求（详见各仓库的 LICENSE 文件）。

---

## 许可

[MIT](LICENSE.txt)
