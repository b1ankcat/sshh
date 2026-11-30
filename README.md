# SSH 隧道管理器

一个面向 Windows 的轻量 SSH 端口转发工具，交互方式参考 MobaXterm 的 Tunneling：常驻系统托盘，保存多条隧道，右键即可连接或断开，支持本地、远程和动态（SOCKS5）转发，以及密码、公钥和 TOTP 多因素认证。

![主界面](docs/screenshot.png)

> 截图中的主机名、用户名和端口均为示例数据。

## 功能

- **三种转发**
  - 本地转发：`ssh -L 本地端口:目标地址:目标端口`
  - 远程转发：`ssh -R 远程端口:目标地址:目标端口`
  - 动态转发：本机 SOCKS5 代理，等价于 `ssh -D 端口`
- **认证**
  - 密码
  - 公钥（OpenSSH / PEM / PKCS#8 / PuTTY 私钥，支持私钥口令）
  - 密码 + TOTP，公钥 + TOTP
  - TOTP 支持 Base32 密钥和 `otpauth://` URI，可设置位数、周期和算法（SHA1/SHA256/SHA512）
- **自动化**
  - 连接断开后自动重连，指数退避，最长 60 秒
  - 自动重连会重新完成 keyboard-interactive 认证并生成 TOTP；如果仍在同一个 TOTP 周期内，会等待下一个周期，避免复用验证码
  - SSH 心跳保活，及时发现半开连接
  - 程序启动时自动连接指定隧道
  - 开机自启（启动文件夹快捷方式，不写注册表）
- **桌面体验**
  - 主界面管理多条隧道，实时显示连接状态、转发摘要和运行日志
  - 关闭窗口/最小化时隐藏到右下角托盘
  - 托盘右键菜单：逐条连接/断开、全部连接/断开、打开主界面、设置、开机自启、退出
  - 连接成功和连接故障时可选气泡通知
- **安全**
  - 密码、私钥口令和 TOTP 密钥使用 Windows DPAPI 加密保存，仅当前 Windows 用户可解密
  - TOTP 密钥输入框始终遮蔽，不能查看，只能重新输入；当前验证码仍会实时预览
  - 不支持旧版明文敏感字段：启动时若发现明文，会清除并写回加密空值，需要重新填写
  - 首次连接采用 TOFU 记录服务器主机密钥；之后指纹变化会拒绝连接，防止中间人攻击
  - 支持关闭“自动信任新主机密钥”，改为先登记再连接

## 使用

1. 运行 `dist\win-x64\SshTunnels.exe`。
2. 点击左侧 `+` 新建隧道，填写 SSH 地址、端口和用户名。
3. 选择认证方式：
   - 密码：填写密码；
   - 公钥：选择私钥文件，按需填写私钥口令；
   - 带 TOTP 的方式：在 TOTP 区域填写 Base32 密钥或 `otpauth://` URI，右侧会显示当前验证码和剩余秒数。
4. 选择转发类型并填写监听地址、端口和目标地址。
5. 按需勾选“程序启动时自动连接”和“连接断开后自动重连”。
6. 点击“连接”。连接成功后，可以直接使用本地端口或 SOCKS5 代理。

默认情况下关闭主窗口不会退出程序，而是隐藏到托盘；要完全退出请使用托盘菜单的“退出”。该行为可以在“设置”中关闭。

### 字段说明

| 转发类型 | 监听端 | 目标端 |
| --- | --- | --- |
| 本地转发 | 本机 `本地监听地址:本地端口` | 从 SSH 服务器侧访问的目标地址 |
| 远程转发 | SSH 服务器上的 `远程监听地址:远程端口` | 从本机侧访问的目标地址 |
| 动态转发 | 本机 SOCKS5 `监听地址:端口` | 由 SOCKS 客户端在握手时指定 |

> 本地监听地址可以填 `0.0.0.0`（所有 IPv4 网卡）、`::`（所有 IPv6 网卡，同时接受 IPv4）或 `*`，也可以填 `127.0.0.1` 或指定网卡地址。
> SSH.NET 本身无法直接监听通配地址，程序会改为在 `127.0.0.1` 的临时端口上建立转发，再由本地中继在所有网卡上监听你填的端口。

远程转发还要求服务器的 `sshd_config` 允许 `AllowTcpForwarding yes`。如果希望其他机器访问服务器上的监听端口，通常需要 `GatewayPorts clientspecified`，并把远程监听地址设为 `0.0.0.0`。

> 动态转发是未认证的本地 SOCKS 代理，绑定 `0.0.0.0` / `::` 时同一网段的其他机器（例如 WSL）也能使用，请只在可信网络中这样配置。

## 数据位置

所有用户数据位于 `%AppData%\SshTunnels\`：

| 文件/目录 | 内容 |
| --- | --- |
| `config.json` | 隧道与全局设置；敏感字段为 DPAPI 密文 |
| `config.json.bak` | 上一次成功保存的备份（敏感字段同样为 DPAPI 密文） |
| `config.broken-*.json.dpapi` | 损坏配置的整文件 DPAPI 加密备份 |
| `known_hosts.json` | 已信任的服务器主机密钥指纹 |
| `logs\app-yyyyMMdd.log` | 运行日志，保留 14 天 |

配置损坏时，原文件会被重命名为 `config.broken-yyyyMMdd-HHmmss.json`，程序使用默认配置启动。

开机自启快捷方式位于：

```
%AppData%\Microsoft\Windows\Start Menu\Programs\Startup\SSH 隧道管理器.lnk
```

程序只使用启动文件夹，不修改注册表。移动程序位置后，从设置中重新开关一次开机自启即可刷新快捷方式目标。

## 构建

要求：Windows 10/11、.NET 10 SDK。

```powershell
dotnet build SshTunnels.slnx
```

运行调试版：

```powershell
dotnet run --project src\SshTunnels\SshTunnels.csproj
```

运行测试：

```powershell
dotnet test tests\SshTunnels.Tests\SshTunnels.Tests.csproj
```

测试覆盖 TOTP RFC 6238 向量、Base32/otpauth 解析、配置 DPAPI 往返、known_hosts 和隧道校验。

## 发布

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish.ps1
```

产物为单个自包含文件：

```
dist\win-x64\SshTunnels.exe
```

约 69 MB，包含 .NET 运行时和 WPF 依赖，目标机器不需要安装 .NET。发布使用 `PublishSingleFile`、`EnableCompressionInSingleFile`，未启用 trimming（WPF 不支持裁剪）。首次启动时 .NET 单文件宿主会把原生库解压到临时目录，这是单文件 WPF 应用的正常行为。

### 体积与内存说明

- 自包含 WPF 单文件的理论下限约 69 MB；`PublishTrimmed` 对 WPF/WinForms 不受支持，`InvariantGlobalization` 虽能显著降低内存，但会破坏 WPF 的 `XmlLanguage` 绑定（启动时报 `Cannot find non-neutral culture related to 'en-us'`），因此未启用。
- 主窗口隐藏到托盘后会调用 `EmptyWorkingSet` 回收工作集，常驻物理内存会明显下降；私有提交内存仍由 .NET/WPF 运行时持有，重新打开窗口时按需换页。
- 如果只需要更小的分发包，可以改用依赖 .NET Desktop Runtime 的框架依赖发布，但不再满足“单文件自包含”的要求。

## 自动发布

`.github/workflows/release.yml` 在 push 或手动触发时构建并发布 Release：

- Release 标签和标题：`YYYYMMDD`（按 UTC+8 计算日期）；
- 附件文件名：`sshh-YYYYMMDD.exe`；
- 同一天的多次 push 会更新同一个 Release 的附件和标题，不会重复创建同名 Release；
- 工作流先运行全部单元测试，再发布 `win-x64` 自包含单文件。

## 项目结构

```
src/SshTunnels/
  Models/         配置模型与枚举
  Services/       SSH 运行时、配置、DPAPI、TOTP、主机密钥、开机自启、托盘、日志
  ViewModels/     主界面与单条隧道视图模型
  Views/          主窗口与设置窗口
  Themes/         统一浅色样式
  Assets/         应用与托盘图标
tests/SshTunnels.Tests/   单元测试
tools/            图标生成、发布与端到端测试脚本
```

## 已知限制

- 不包含 SSH 跳板机/ProxyJump、SSH agent 转发和远程命令执行；只专注端口转发。
- 动态转发只提供无认证的 SOCKS5/SOCKS4 本地代理，不监听公网地址。
- 每个 Windows 用户独立运行和保存配置；不支持作为 Windows 服务运行。
- 隧道连接由当前用户会话持有，注销或关机时会尝试断开。

## 测试记录

已在 Windows 本机与独立 sshd 测试环境完成端到端验证：

- 本地转发（密码 / 公钥）通过 HTTP 访问服务器侧目标；
- 动态转发 SOCKS5 握手与 HTTP 请求成功；
- 远程转发监听端口与客户端侧目标转发成功；
- keyboard-interactive 密码 + TOTP 认证成功；
- 杀掉 sshd 后自动重连状态机与端口恢复成功；
- 单文件发布版本可连接、可动态转发、可写入 DPAPI 配置、托盘与开机自启正常。
