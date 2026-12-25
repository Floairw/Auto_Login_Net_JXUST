# 部署与构建

本文档覆盖安装包形态、运行时前置、离线分发、构建与打包、运行参数、升级卸载、测试验证与部署排障。
功能与日常使用说明见 [README](../README.md)。

---

## 1. 下载与安装

安装包都是**简体中文向导**，装到 `Program Files`、自动创建开始菜单快捷方式；**桌面快捷方式默认创建**，「目标文件夹」页底部的「创建桌面快捷方式」勾选框可取消（同一页也能改安装目录）。升级时自动卸载已安装的版本并原地覆盖。

**日常只出两种版本：全内置（文件名带 `-was-fd`）与框架依赖（不带形态后缀）。** 早先那个「自包含 .NET」版（只带 .NET、仍要求系统装 Windows App Runtime，约 31 MB）已停止交付——它省下的体积换来的是「装不上就闪退」，不划算。

| 选它 | 文件 | 大小 | 目标机需预装 |
| --- | --- | --- | --- |
| **不确定目标机装过什么（默认出这个）** | `AutoLoginNet-<版本>-was-fd-x64.msi` | 46.7 MB | **什么都不用装** |
| 两个运行时都已装、只要最小包 | `AutoLoginNet-<版本>-x64.msi` | 7.5 MB | Windows App Runtime 1.8 + .NET 10 |

- **`-was-fd`（全内置，默认）**：.NET 10 与 Windows App Runtime 原生层都在包里，目标是「拷到任何 Windows 10 1809+ 机器上都能跑」。
- **框架依赖（不带后缀）**：两个运行时都不带，体积最小。

只提供 MSI 安装包，不再出免安装 ZIP（便携版已停止交付）。

> **版本号有两张面孔，属预期行为。** 安装包文件名用完整版本（当前为 `2.3.1.0`；若 `InformationalVersion` 带 `.dev` 这类标签，标签只进文件名与程序界面），而「应用和功能」/ ARP 里只显示纯数字 `2.3.1.0`——Windows Installer 的 `ProductVersion` 只接受 1~4 段数字，标签进不了 MSI。程序自己（设置页与启动日志）显示完整版本 `2.3.1.0`。版本号的唯一来源是 `AutoLoginNet.App/AutoLoginNet.App.csproj`（`Version` 与 `InformationalVersion`），打包脚本不在别处另写默认值。

> **两种形态二选一，不能同时安装。** 带 `-was-fd` 的全内置版与不带后缀的框架依赖版是**同一个产品、两种载荷**：`UpgradeCode` 相同（同一条升级链），`ProductCode` 由 WiX 每次构建自动生成。所以先装了其中一种、再装另一种时，Windows Installer 会把它当成「同版本升级」——自动卸载旧包、装上新包（仍装回原来的目录），不会并排出现两份，ARP 里也始终只有一条记录。要换形态，卸载当前版本再装另一个即可。

### 1.1 缺运行时会怎样

程序**启动即闪退，退出码 `0xC000027B` 或提示「找不到指定的模块」，界面上没有任何提示**。所以拿不准目标机状态时，直接用全内置版。

框架依赖形态需要两个运行时（缺哪个装哪个，都装好了则什么都不做）：

| 运行时 | 版本要求 | 下载 |
| --- | --- | --- |
| Windows App Runtime | **1.8**（须与 `Microsoft.WindowsAppSDK` 引用版本对齐） | <https://aka.ms/windowsappsdk/1.8/latest/windowsappruntimeinstall-x64.exe> |
| .NET 桌面运行时 | **10.x**（仅框架依赖版需要） | <https://dotnet.microsoft.com/download/dotnet/10.0> |

```powershell
# 先把上面两个安装器放进 Setup\Runtime\（该目录不入库，运行时安装器是二进制大文件，需自行从官方下载）
pwsh -NoProfile -File .\Setup\Install-Runtime.ps1

# 只想看会做什么、不动系统
pwsh -NoProfile -File .\Setup\Install-Runtime.ps1 -WhatIf
```

> Windows App Runtime 是**按主版本并行**的产品线：装了 2.x **不等于**满足 1.8 的依赖。

### 1.2 离线分发

框架依赖版要发给别人，用 `-BundleRuntime` 把两个运行时安装器一起放进 `dist\Runtime\`，得到一份完全离线的交付物（安装器共约 160 MB，不入库）：

```powershell
pwsh -NoProfile -File .\Setup\Export-Installer.ps1 -FrameworkDependent -BundleRuntime
```

> 安装包未签名，首次安装时 Windows SmartScreen 会提示「未知发布者」，属预期行为。

---

## 2. 环境要求

| 用途 | 要求 |
| --- | --- |
| 运行 | Windows 10 1809+（x64）；框架依赖形态还需 Windows App Runtime 1.8 与 .NET 10 桌面运行时 |
| 构建 | .NET 10 SDK |
| 打包 | PowerShell 7（`pwsh`，**不能用 Windows PowerShell 5.1**）；Visual Studio 生成工具（含 C++ 工具集与 Windows SDK，编译原生自定义动作）；直接运行打包脚本需 WiX 5 命令行工具，走 `wixproj` 则由 NuGet 还原；两条路径均无需 UI 扩展 |

---

## 3. 构建

```powershell
dotnet build Auto_Login_Net_JXUST.sln -c Release
```

产物：`AutoLoginNet.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\AutoLoginNet.exe`

> 解决方案里还挂着 `Setup\AutoLoginNet.Setup.wixproj`，所以这条命令会**顺带产出安装包**（发布 → 裁剪 → 出 MSI，约 50 秒）。只想编译程序、不打包就单独构建 `AutoLoginNet.App`。

> 该产物是**非打包 + 框架依赖**形态（csproj 里 `SelfContained` 与 `WindowsAppSDKSelfContained` 均为 `false`），直接运行得起来是因为开发机安装了运行时。命令行上的 `--self-contained` 会覆盖 csproj 的 `<SelfContained>`，所以两种交付形态全靠打包脚本显式传参区分。

### 3.1 打包依赖

- **直接运行 `Export-Installer.ps1` / `Build-Installer.ps1`**：编译 MSI 调用本机 `wix` 命令，需预装 WiX 5 CLI：

  ```powershell
  dotnet tool install --global wix --version 5.0.2
  ```

- **Visual Studio / `dotnet build Setup\AutoLoginNet.Setup.wixproj`**：`WixToolset.Sdk/5.0.2` 由 NuGet 自动还原，无需全局 `wix`。
- 两条路径都不需要 `WixToolset.UI.wixext`：向导是 `Setup\UiWizard.wxs` 的自定义对话框集，与产品定义一同编译。
- 原生自定义动作（`Setup\CustomActions.Native\UpgradeLocation.cpp`）需要 MSVC C++ 工具链与 Windows SDK，打包脚本会自动调用 `vcvars64.bat`。

### 3.2 打安装包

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

另有三个开关是给 MSBuild 工程复用的（见 3.3），直接手跑一般用不到：`Export-Installer.ps1 -PrepareOnly`（只准备载荷与 WiX 源文件）、`Build-Installer.ps1 -GenerateOnly -SkipPublish`（只生成 WiX 源文件）、`Build-Installer.ps1 -FinalizeMsi <MSI 路径>`（定稿并落盘一个外部编译好的 MSI）。

**实测体积（2.0.9.5.dev）**：

| 形态 | 发布目录 | 裁剪后 | MSI |
| --- | --- | --- | --- |
| 全内置（`-was-fd`，默认） | 159.7 MB / 498 个文件 | **151.65 MB / 288 个文件** | **46.7 MB** |
| 框架依赖（不带后缀） | 36.9 MB / 51 个文件 | **34.76 MB / 26 个文件** | **7.5 MB** |

体积主要来自三块，与程序自身代码无关（程序自身约 2.2 MB）：.NET 10 运行时 63 MB、WinUI 原生层 50 MB、WinRT 托管投影 33 MB（其中 `Microsoft.Windows.SDK.NET.dll` 单个 23.7 MB，且**不能裁剪**——WinUI 3 + CsWinRT 按名字反射解析投影类型，`PublishTrimmed` 会让带 `x:Bind` 的页面直接崩）。

体积优化的坑记在这里，改打包脚本前先读：

- `-p:WindowsAppSDKSelfContained=true` **必须与 `--self-contained true` 同时传**。只传前者时，csproj 的 `<SelfContained>false</SelfContained>` 会让它退化成「有 Windows App Runtime、没有 .NET」的中间形态（发布目录 93.88 MB），装到干净机器上照样闪退。
- `Microsoft.UI.Xaml.Phone.dll`、`WinUIEdit.dll`、`marshal.dll`、`MRU.dll`、`*.winmd` 等**不能删**，删了启动即失败；`en-us` 语言目录也不能删（WinUI 按目录名加载，删了崩溃）。
- 裁剪只做有证据的删除（程序集引用闭包、内嵌 Reg-Free WinRT 清单、源码 grep），规则与理由见 `Setup\PublishPruneRules.ps1`。
- `AutoLoginNet.pri` 与 `App.xbf` 缺失会导致加载 XAML 时崩溃，构建阶段直接报错，不会产出坏包。

### 3.3 在 Visual Studio / MSBuild 里一键出包

`Setup\AutoLoginNet.Setup.wixproj` 是 SDK 式 WiX v5 工程，已经加进 `Auto_Login_Net_JXUST.sln`。它**不重写打包规则**，只把命令行那几步挂到 MSBuild 上：生成前跑 `Export-Installer.ps1 -PrepareOnly`（编译原生自定义动作 → `dotnet publish` → 裁剪 → 生成 `Setup\obj\Product.wxs` / `Install.wxs`），WiX SDK 编译出 MSI，生成后再跑 `Build-Installer.ps1 -FinalizeMsi`（形态自检 → 中文化断言 → 落 `dist\` 规范命名）。于是 Visual Studio 的「生成解决方案」、`dotnet build` 与命令行脚本产出的是同一套产物。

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
- **不需要任何 WiX 的 VS 扩展**：SDK 式 `.wixproj` 靠 NuGet 还原 `WixToolset.Sdk`，`dotnet build` 就能出 MSI；不引用 `WixToolset.UI.wixext`。反过来，装成 WiX **v3** 的 Votive 扩展对本项目没用（它按 v3 语法提供 IntelliSense，编译不了 v4/v5 语法的 `Product.wxs.template`）。
- 新加入解决方案的工程，要先在 VS 里**重新加载解决方案**才会出现。
- WiX 的直接产物是 `Setup\bin\<配置>\AutoLoginNet.Setup.msi`，`-FinalizeMsi` 再把它校验、复制成 `dist\AutoLoginNet-<版本>[-was-fd]-x64.msi`。

### 3.4 安装包中文化是硬断言

MSI 打完后会读安装包的表逐项校验（`Setup\Test-InstallerLocalization.ps1`）：10 个关键界面串、许可协议正文**逐行**比对 `Setup\LicenseText.txt`、`ProductLanguage=2052`，任何一项不过就中止打包。

- 界面文案：`Setup\WixUI_zh-CN.wxl`。注意 **`.wxl` 不会被 WiX 自动发现**，只有打包时显式传 `-loc` 才生效，这一步不能省。
- 协议正文：维护入口是仓库根目录 `免责声明.txt`，同步副本 `Setup\LicenseText.txt`；改完跑 `pwsh -File .\Setup\New-LicenseRtf.ps1` 重新生成 RTF，再重新打包。

---

## 4. 运行与命令行参数

安装后从开始菜单或桌面快捷方式启动。直接运行构建产物的路径见第 3 节。

日常只需要 `--autostart`（由开机自启计划任务传入）；不带参数即正常启动图形界面。旧版本的内部子命令（`--hosts` / `--register-autostart` / `--apply-dns` / `--adapter-priority` 等）已随死代码清理移除，界面操作直接调用服务。

| 参数 | 说明 |
| --- | --- |
| （无） | 正常启动图形界面 |
| `--autostart` | 由开机自启计划任务调用：先静默完成登录，再按设置只留托盘图标或显示主窗口（进程常驻） |

自启登录结果码：`0` 成功 / `1` 无凭据 / `2` 认证失败 / `3` 异常 / `4` 超时（用于决定界面初始状态，进程不再据此退出）。

托盘图标、关闭行为等运行期交互说明见 [README 的「托盘与退出」](../README.md#托盘与退出)。

---

## 5. 升级、卸载与数据目录

程序的数据、日志、备份都在**安装目录**下的三个子目录（`Appdata` / `Log` / `Backup`），具体文件清单见 [README 的「数据与安全」](../README.md#数据与安全)。

- **升级安装**：Windows Installer 自动卸载已安装版本并原地覆盖；正在运行的客户端会响应 Restart Manager 的结束会话请求，先停止校园网守卫、移除 hosts 托管块并退出，再由安装器继续；卸载旧版时**跳过删除** `Appdata` / `Log` / `Backup`，配置、日志与恢复记录保留。
- **卸载**：删除安装目录下 `Appdata` / `Log` / `Backup` 及其全部内容。
- **从旧版数据目录迁移**：首次启动时若发现旧数据目录 `%AppData%\AutologinForDrcom`（程序自动识别），会按类别把文件复制到安装目录的 `Appdata` / `Log` / `Backup`（目标已存在则跳过）；**复制成功后删除旧文件，旧目录清空后自动删除**（处理失败的文件保留在旧目录，下次启动重试）。已运行过「数据已在安装目录、但备份类文件仍在 Appdata」版本的用户，首次启动会自动把备份类文件搬到 `Backup`。
- **打包/验证时的数据隔离**：环境变量 `AUTOLOGIN_DATA_DIR` 可把数据根目录指向别处，打包验证脚本用它避免写坏真实数据。

---

## 6. 测试与验证

### 6.1 运行单元测试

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

当前 **612 个用例**，覆盖认证响应解析与限长（含 GBK 解码与未知 charset 回退）、子进程默认 UTF-8 解码与显式系统 ANSI 解码、真实 netsh 接口表解析、凭据加解密、日志脱敏（分号/JSON 转义/账号）、日志滚动参数热更新、配置校验与回退（含 YAML null 防护、保存失败上报、加载失败体检、副本保存与热重载自动重试、迁移不覆盖已有 YAML）、网络判定与共享写闸排队、hosts 托管块生成与替换（保留文件属性、编码保真与纯 ASCII 托管块、旧标记迁移、备份还原）、系统首选网卡的跃点计划与回滚、DNS 完整列表回读与回滚/解析兜底/候选热更新、SNI 分片（含首包超时与后续 record 已读字节保留）、Qoder CN 固定入口配置与持久化、重定向映射清理与自检、协议伪装选项与配置化参数、更新检查（版本比较、GitHub 响应解析与失败处理、安装包资产选择与 SHA256 下载校验、检查期间禁用通道切换）、自启动计划任务查询与删除结果判定、命令行解析与退出码、开发者日志级别过滤；Qoder CN 入口重定向另做管理员环境实测。

### 6.2 打包验证

- CI（`.github/workflows/ci.yml`）在 windows-latest 上还原依赖、构建并直接运行测试可执行程序，然后构建 WinUI App 与框架依赖安装包（跳过会启动应用的裁剪后可用性验证），最后运行版本文档一致性校验。
- 裁剪后可用性验证（3.2 节）会真实启动应用做 UI 自动化探测，默认在 `Export-Installer.ps1` 中开启。
- 安装包中文化断言见 3.4 节。
- 安装/升级相关验证脚本：`Setup\Verify-ElevatedUpgrade.ps1`、`Setup\Test-CustomActionActivation.ps1`、`Setup\Test-NativeDetection.ps1` 等，按需手动执行。

---

## 7. 部署与安装排障

| 现象 | 处理 |
| --- | --- |
| 程序启动即闪退、没有任何界面 | 缺运行时。装 Windows App Runtime 1.8（框架依赖版还要 .NET 10），或直接用全内置版 `-was-fd` |
| 安装时提示「未知发布者」 | 安装包未签名，属预期行为；确认来源可信后继续 |
| 想从全内置版换成框架依赖版（或反过来） | 两种形态共用同一条升级链，不能并存；先卸载当前版本再安装另一种 |
| 安装被安全软件拦截 | 安装向导与程序都需要写安装目录、注册计划任务、修改 hosts/DNS，请在安全软件中放行 |
| 从命令行直接运行构建产物，托盘图标加不上、日志提示「托盘图标不可用」 | exe 所在目录可能被打低了完整性标签（沙箱环境）；用 `icacls AutoLoginNet.exe /setintegritylevel Medium` 取消，或用安装包安装后运行 |
| 升级后配置/日志在哪 | 仍在安装目录的 `Appdata` / `Log` / `Backup`；升级安装跳过删除 |
| 需要清理干净 | 卸载程序会删除 `Appdata` / `Log` / `Backup` 及全部内容 |

日常使用类问题（登录失败、注销、DNS 优选、网卡跃点、hosts、托盘等）见 [README 的「故障排查」](../README.md#故障排查)。

---

## 8. 相关文档

- [README](../README.md)：功能、界面操作、配置、数据与安全、项目结构。
- [CHANGELOG](../CHANGELOG.md)：版本变更记录。
- [免责声明.txt](../免责声明.txt)：安装向导许可协议全文（维护入口）。
- [uu-blocking-analysis-report.md](uu-blocking-analysis-report.md)、[uu-blocking-bypass.md](uu-blocking-bypass.md)：SNI 修复（游戏平台）的技术记录。
- [qoder-cn-blocking-analysis.md](qoder-cn-blocking-analysis.md)：Qoder CN 阻断抓包与固定 GA 入口修复记录，抓包证据见 [qoder-cn-blocking.pcapng](captures/qoder-cn-blocking.pcapng)。
