# wd-poc：WinDivert 协议伪装验证程序

验证「UU 加速器在校园网下被三层封锁」的绕过方案。技术分析见 [docs/uu-blocking-bypass.md](../../docs/uu-blocking-bypass.md)。

**这是验证用的独立工具，不是产品功能。** 产品化方案见文档最后一节。

## 做什么

| 层 | 处理方式 |
| --- | --- |
| TCP 私有协议（8764/8080/部分 443） | 拦截每个连接的**首包**，拆成 10 字节一段、间隔 15ms 重新发出 |
| UDP 节点探测（9999） | 出站翻转 payload 末字节（长度不变），入站再翻回来 |

两个要点：

1. **TCP 只处理首包**，后续数据原样转发，不影响吞吐。
2. **UDP 必须保持长度不变**。插前缀那种改长度的做法会让系统 UDP 连接跟踪失效，回包被上游防火墙驱动丢弃（表现为抓包能看到回包、应用层收不到）。

## 前置条件

### 1. WinDivert 二进制

从 [WinDivert Releases](https://github.com/basil00/WinDivert/releases) 下载 WinDivert-2.2.2-A.zip，把 x64 目录下两个文件放到本目录（或编译输出目录）：

```
WinDivert.dll
WinDivert64.sys
```

仓库不提交这两个文件（驱动二进制）。

### 2. 安全软件放行

驱动加载被拦时 WinDivertOpen 返回 ERROR_NO_SYSTEM_RESOURCES (1450)，实际是被安全软件（实测火绒）拦截，不是资源不足。需要手动放行：

```
<程序目录>\WinDivert64.sys
<程序目录>\WinDivert.dll
<程序目录>\wd_poc.exe
C:\Windows\System32\drivers\WinDivert64.sys
```

火绒：菜单 → 信任区 → 添加文件；并检查「安全日志」中驱动加载的拦截记录。

### 3. 同名僵尸服务

若 sc query WinDivert 显示服务存在但 BINARY_PATH_NAME 指向的文件已不存在（常见于卸载某加速器后的残留），会报 ERROR_FILE_NOT_FOUND (2)。先 sc delete WinDivert 再运行。

### 4. 管理员权限

加载驱动需要管理员，直接以管理员身份运行或通过计划任务 /RL HIGHEST 启动。

## 编译运行

```powershell
dotnet build wd-poc.csproj -c Release
cd bin\Release\net10.0
.\wd_poc.exe 10 15 9999 8764,8080
```

参数：

| 参数 | 说明 | 默认 |
| --- | --- | --- |
| tcpChunk | TCP 首包拆分粒度（字节） | 10 |
| tcpDelayMs | 每段之间的间隔 | 15 |
| udpPort | 要处理的 UDP 目标端口 | 9999 |
| tcpPorts | 要处理的 TCP 目标端口（逗号分隔） | 8764,8080 |

除端口外，程序还会拦截发往以下 UU 服务器 IP 的 443 端口流量（这些 IP 上跑的是私有协议而非 TLS）：

```
42.186.111.140  42.186.111.111  42.186.78.193
42.186.225.91   42.186.118.60   59.111.44.23
```

服务器 IP 可能变化，长期使用应改为按「首包不是 TLS 握手」判断，或从抓包重新确认。

## 日志与统计

日志写在程序目录下的 poc.log：

```
TCP first packet 20027->8080 payload=93 seq=...
    TCP split 93B -> 10 chunks
udp-out #1234 dst=1.71.89.27 payload=8B 翻转末字节
udp-in  #567 8B 还原末字节
```

## 验证方法

不依赖 UU，可直接验证 UDP 那条链路：发 UU 真实探测包到某个节点，能收到同样内容的回包即成功。

UU 探测包固定 8 字节：98 17 69 84 06 00 00 00（前 4 字节是序号，会变）。

**注意**：不是所有节点都响应。实测 1.71.89.27:9999 稳定回包，其余多个节点即使绕过 DPI 也不回（节点侧问题，与方案无关）。

## 退出清理

程序退出时驱动服务会自动卸载。若异常退出留下残留：

```powershell
sc stop WinDivert
sc delete WinDivert
```
