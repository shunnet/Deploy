<h1 align="center">🚀 Snet.Deploy</h1>

<p align="center">
  <img width="120" height="120" src="https://api.snet.cn/pic/nuget.png" alt="Snet Logo"/>
</p>

<p align="center"><b>开源 · 免费 · 从 Windows 批量部署 .NET 服务到 Ubuntu</b></p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-11.0-blue?logo=dotnet" alt=".NET 11"/>
  <img src="https://img.shields.io/badge/WPF-Windows%20x64%20%2F%20x86-success?logo=windows" alt="Windows x64 / x86"/>
  <img src="https://img.shields.io/badge/Ubuntu-x64%20%2F%20ARM64-orange?logo=ubuntu" alt="Ubuntu x64 / ARM64"/>
  <img src="https://img.shields.io/badge/license-MIT-green" alt="MIT"/>
  <img src="https://img.shields.io/github/stars/shunnet/Deploy?style=social" alt="GitHub stars"/>
</p>

<p align="center">
  <a href="https://www.bilibili.com/video/BV1392jzPEhb/"><b>🎬 B 站项目介绍 · 只搜到一台，为什么八台都可能更新？</b></a><br/>
  先在一台主机上试发，再分批部署，排查超时原因并确认哪些内容能回滚。<br/>
  <sub>普通话讲解 · 简体中文字幕</sub>
</p>

<p align="center">
  <a href="https://github.com/shunnet/Deploy/releases/latest"><b>📥 下载最新版</b></a> ·
  <a href="https://snet.cn">🌐 Snet.cn</a> ·
  <a href="https://github.com/shunnet/Deploy">🐙 GitHub</a> ·
  <a href="RELEASING.md">📋 发布与审查</a> · <a href="LICENSE">⚖️ MIT</a>
</p>

<p align="center">📖 <a href="README.en.md">English</a> | 简体中文</p>

## ✨ 项目简介

**Snet.Deploy** 是一款面向 .NET 开发和现场运维人员的 Windows 桌面工具。你可以直接选择本地项目或发布好的 ZIP，将程序部署到一台或多台 Ubuntu 服务器，并交给 systemd 管理。默认目标为 .NET 11。

### 💡 为什么做 Snet.Deploy

假设现场有 10 台 Ubuntu 设备，都运行监控服务，其中 3 台还运行采集网关。每台设备的生产配置各不相同。一次普通的版本更新，就要逐台上传、解压、核对配置、重启服务、查看日志。更新到一半，有台设备启动失败了。哪些机器已经更新？失败的那台还能恢复到上一版吗？重试时会不会覆盖现场参数？

Snet.Deploy 的初衷是让**第一次部署时确认过的配置，下次更新时可以直接复用**。把“运行什么、怎么启动”放在部署包里，把“部署到哪里”交给服务器列表。监控服务和采集网关各建一个包，只给需要网关的 3 台设备同时勾选两个包。以后监控服务的启动参数变了，修改一次共享包，关联设备下次部署时就会使用新设置。

> 点击服务器行的播放按钮会依次部署该机的**全部关联包**。批量部署前，请核对所选项目和确认清单。

## 🚀 部署痛点与解决方案

| 手工部署时容易遇到的问题 | Snet.Deploy 如何解决 |
| --- | --- |
| 📦 反复发布、压缩、上传，容易拿错架构或传错包 | 选择可信的 `.csproj` 或 ZIP。项目按目标架构在本地发布打包，再通过 SFTP 上传到 Ubuntu 并解压。 |
| 🔎 SSH 能连上，部署时才发现缺少运行时或服务名冲突 | 连接后打开[部署预检](images/wpf-preflight.png)，自动检查该机所有关联包。缺少依赖时先询问是否安装。 |
| ⚙️ 复制上一台机器的服务文件，容易漏改路径、端口或自启设置 | 每个包独立设置监听地址、环境变量、自启和重启策略。工具自动识别远端 dotnet 路径，生成可预览的 [systemd 服务配置](images/wpf-unit.png)。 |
| 🛡️ 更新程序时把现场配置一起覆盖了 | 默认沿用服务器当前版本的 `appsettings.Production.json`，也可按包关闭保留选项。 |
| 🚦 新版本有问题，一次更新影响全部设备 | 在[发布策略](images/wpf-policy.png)中设置每批台数，失败时可停止后续批次、单独重试失败目标。还可配置 HTTP 健康检查，验证应用能否响应。 |
| ⏪ 服务启动失败，查不清当前版本，也不知道能否恢复 | [版本记录](images/wpf-history.png)自动读取当前版和上一版。结合服务日志排查，上一版可用时可回滚程序。业务数据不会随之回退。 |

## 🖥️ 工作台预览

![Windows WpfMUI 中文深色界面，服务器为演示数据](images/wpf.png)

[☀️ 英文浅色界面](images/wpf-en.png) · [🌐 网卡与 IP](images/wpf-network.png) · [⌨️ SSH 命令台](images/wpf-terminal.png) · [📁 文件与目录](images/wpf-files.png)

> 上图来自当前源码的离线演示。网卡设置、命令台和文件页尚未包含在下方的 v0.6.1 安装包中。

## 📦 运行环境与安装

### 📥 选择 Windows 安装包

> 📌 [**v0.6.1 发布说明**](https://github.com/shunnet/Deploy/releases/tag/v0.6.1) · [SHA256SUMS 校验文件](https://github.com/shunnet/Deploy/releases/download/v0.6.1/SHA256SUMS)

| 部署方式 | 适用场景 | Windows x64 | Windows x86 |
| --- | --- | --- | --- |
| 📦 独立版 | 自带桌面运行时。不确定本机环境时推荐此版。 | [下载 x64](https://github.com/shunnet/Deploy/releases/download/v0.6.1/Snet.Deploy-v0.6.1-win-x64-self-contained.zip) | [下载 x86](https://github.com/shunnet/Deploy/releases/download/v0.6.1/Snet.Deploy-v0.6.1-win-x86-self-contained.zip) |
| 🧩 依赖框架版 | 体积较小，需预装同架构的 .NET 11 桌面运行时。 | [下载 x64](https://github.com/shunnet/Deploy/releases/download/v0.6.1/Snet.Deploy-v0.6.1-win-x64.zip) | [下载 x86](https://github.com/shunnet/Deploy/releases/download/v0.6.1/Snet.Deploy-v0.6.1-win-x86.zip) |

按运行客户端的 Windows 电脑选择架构，Ubuntu 目标架构由工具另行检测。完整解压 ZIP 后运行 `Snet.Deploy.exe`。

从项目发布还需要在本机安装支持该项目的 .NET SDK。首次使用可先运行离线演示，查看页签、服务器和曲线，不会读取真实服务器列表或发起 SSH 连接。

```bash
dotnet run --project Snet.Deploy -- --preview
```

Windows 标题栏右上角的地球和调色板切换语言和主题。添加、编辑、复制和导入自检沿用工作台弹窗。SSH 指纹、依赖安装、批量部署、导入来源、回滚和移除等操作统一用 [Snet MessageBox](images/wpf-confirm.png) 确认，按 Esc 取消。打开和保存文件使用系统选择器。

[👋 首次启动](images/wpf-empty.png) · [📦 发布配置](images/wpf-address.png) · [⚙️ 启动选项](images/wpf-editor.png) · [🖥️ 为服务器选择多个部署包](images/wpf-server.png) · [🚦 发布策略](images/wpf-policy.png) · [📊 资源监控](images/wpf-resources.png) · [🔍 导入自检](images/wpf-import.png)

正常模式会保存语言和主题偏好。远端命令输出和系统异常保留原文。

## 🛠️ 第一次部署

[添加服务器](images/wpf-add-server.png) 在服务器列表右上角，紧靠搜索框。可以直接填写 SSH 信息，再勾选已有部署包。若还没有包，可在弹窗右上角点击 **+** 新建。保存后会自动勾选，已填写的服务器信息会保留。新包独立保存，取消添加服务器不会删除该包。

1. 📦 点击右上部署包列表的加号，选择可信的 `.csproj` 或 ZIP。本地项目会执行 `dotnet publish`，按选定框架和 linux-x64 或 linux-arm64 生成框架依赖发布包。现有 ZIP 的根目录需包含入口 DLL 和对应的 `.runtimeconfig.json`。
2. ⚙️ 设置包名称、启动 IP、端口、重启策略，指定独立目录（如 `/opt/snet/monitor`）、服务名（如 `snet-monitor`）和开机自启策略。可选填目标主机回环地址的 HTTP 健康检查。
3. 🖥️ 点击服务器列表搜索框右侧的 **+**，勾选一个或多个包，填写项目名、服务器名、SSH 地址、端口和非 root 部署账户。支持密码或私钥。密码、私钥口令及 sudo 密码使用 Windows 当前用户 DPAPI 在本机加密保存。私钥只保存路径。清空口令后保存可移除当前记录的密文，上一版备份仍可能保有密文。
4. 🔐 在服务器行点击连接图标，向服务器管理员核对首次显示的 SHA256 主机指纹。指纹变化时停止连接。确认服务器身份后可从更多菜单清除旧指纹，再次核验。
5. 🔎 打开「部署预检」后自动检查当前服务器的所有关联包，切换服务器时重新检查。核对本地文件、SSH、目标架构、运行时、目录和服务冲突。点击该行播放图标部署。首次建议使用测试主机。
6. 🚀 批量发布前检查项目选择和确认清单。点击右上角导出按钮旁的齿轮，调整本次会话所有项目共用的[发布策略](images/wpf-policy.png)。搜索框只定位服务器，不改变批次范围。默认每批两台，某批失败时暂停后续批次。可停止或重试失败目标。连接测试、预检和查看状态均保留最近的部署结果。准备部署时会结束该机正在进行的预检或实时查看。若有主机正在执行其他不可中断的操作，整批暂不启动，运行日志会给出原因。

服务器编辑器可在保存前测试 SSH。搜索可定位部署包，清空搜索后可用上下箭头调整已勾选包的发布顺序。选中服务器后，绿色勾表示已关联，**当前**标记表示服务操作的目标。点击已关联的包可切换服务控制、日志和回滚目标，发布顺序保持不变。行内播放部署该服务器的全部包。同机先预检和构建全部包，再逐个发布。某包失败时停止该机后续发布，保留已成功的服务。共享包的修改在关联主机下次部署时生效，删除前须先解除关联。旧配置自动迁移为每台服务器一个独立包，首次写入保留备份。

### 🔧 启动命令和版本

- 选择来源后从项目或 ZIP 识别入口和 .NET 版本。多目标或多入口时打开「手动设置入口和版本」。常规配置只需在「环境变量」框粘贴下列内容，按需修改或留空。

```ini
NO_PROXY=localhost,127.0.0.1
ASPNETCORE_URLS=http://127.0.0.1:7000
```

- [高级 · systemd 服务配置](images/wpf-unit.png) 支持整段复制、粘贴和回填。工具根据目标重建用户、工作目录、dotnet 路径和启动目标，只解析支持的指令。启动参数不支持 shell 语法。
- 「异常退出自动重启」默认开启，对应 on-failure。勾选「正常退出也重启」时为 always，两者关闭时为 no。默认重启间隔 5 秒，可在高级配置修改 RestartSec。
- 「保留服务器生产配置」默认沿用当前版本的 appsettings.Production.json。关闭后使用新包中的文件，若包内没有该文件，新版本也不会保留它。
- 新增部署包时直接预填上述两行，可选中编辑或清空。已有记录不自动改写，点击环境变量旁的 + 可补入缺少的示例。多个监听地址用分号隔开，例如 `http://127.0.0.1:7000;http://0.0.0.0:7001`。
- 监听地址写入 `ASPNETCORE_URLS`，例如 `http://127.0.0.1:7000`。确需对外监听再填 `http://0.0.0.0:7000`，工具不会开放防火墙。留空沿用应用设置。界面显示配置值，实际监听以应用为准。健康检查可另填 `http://127.0.0.1:7000/health`。
- 环境变量每行一个，例如 `NO_PROXY=localhost,127.0.0.1`。启动参数和环境变量会保存、导出并写入服务文件，禁止填入机密。默认失败重启，开启 `Restart=always` 后始终重启，间隔 5 秒。
- 版本优先采用手动填写的发布版本，其次读取入口程序的 `.deps.json`。与当前版本相同时，验证新包成功后替换并清理原包，保留上一不同版本。旧数据或包清单无法确定版本时使用独立发布编号，避免误覆盖。

### 🐧 Ubuntu 目标要求

- SSH/SFTP、Bash、systemd、Python 3、flock、标准 Linux 工具及相应的 .NET Runtime。Web 项目还需要匹配的 ASP.NET Core Runtime。HTTP 探测使用 Python 标准库。测试连接、预检、部署会识别架构和 dotnet。自动预检只报告缺失依赖，连接测试或部署时经确认后使用 sudo 安装并复检。Python、flock 和所需的 curl 走 APT。缺少 .NET 时从 https://dot.net/v1/dotnet-install.sh 下载官方脚本，默认执行 `sudo ./dotnet-install.sh --version latest --install-dir /usr/share/dotnet --channel 11.0`。其他版本按包指定的主版本调整通道。Web 运行时按实际发布包核对。取消安装不影响 SSH 登录，依赖未满足时停止部署。导入自检不会安装。
- 无需管理员权限时可勾选「用户级服务」，目录须可写，例如用户家目录下的独立子目录。此时使用 systemctl --user，登录自启受用户会话和 linger 状态影响，不自动更改 linger。默认仍为系统级服务。
- 系统服务需要账号获准执行安装和服务管理。sudo 密码留空使用 SSH 登录密码，私钥口令不会复用。无需密码时支持已授权的非交互 sudo。密码通过已核验的 SSH 通道标准输入传递。预检检查重启授权，其他命令仍由服务器逐项授权。工具不修改 sudoers。
- 发布包经 SFTP 暂存到远端 `/tmp`，解压到目标的 `releases/<id>`。服务从 `current` 链接启动，旧版由 `previous` 指向。不会直接接管非空的未托管目录或其他程序的同名服务。
- 升级保留已有的 `appsettings.Production.json`。数据库、上传文件及业务数据应独立存放并单独备份。成功发布后保留当前版和上一不同版本。清理更早的版本或被替换的同版目录时，会比对文件清单、大小、文件标识和时间戳。缺少清单或检测到本地变动的旧包将保留。元数据检查无法代替备份。
- 服务操作会核对部署标记、运行账户、目录和 systemd 作用域。切换系统级与用户级前请先迁移原服务。HTTP 健康检查限本机回环地址，目标端口须由本服务主进程直接处理并返回 2xx。反向代理、跳转或其他进程的响应不会通过验证。
- 启动或健康检查失败时尝试恢复旧链接和服务文件。打开[版本记录](images/wpf-history.png)或切换服务器、部署包后自动读取当前和上一版。未连接时点击插头测试连接，成功后自动加载。手动回滚要求入口兼容。版本页默认只回滚程序。服务器更多菜单另有「回滚程序和服务配置」，会同步恢复匹配的服务单元、健康地址与自启设置。旧版本没有快照时只能回滚程序。回滚不恢复数据库。取消、断网或中断后要重新核实服务状态。

## 📊 监控与配置交换

服务器列表按每页 20 条显示。状态变化只更新当前页的对应行，日志合并刷新。大包上传期间显示进度和平均速率。

[服务器信息](images/wpf-snapshot.png)、资源监控、部署预检、版本记录、命令台、文件和设置共用 SSH 连接状态。连接测试成功时读取一次系统、硬件与资源快照，只在内存保留。系统和资源数据直接列在 SSH 下方。点击顶部编辑按钮左侧的刷新按钮可重新读取，切换页签不会反复采集。[SSH 未连接](images/wpf-disconnected.png)时点击插头测试连接。在[部署预检](images/wpf-offline-check.png)页点击插头，连接成功后会自动执行预检。保存过指纹也需要在本次启动后验证连接。测试、预检或部署成功后，当前监控页自动建立独立 SSH 通道，认证成功后约每两秒采集一次，显示最近 90 次读数。[无显卡示例](images/wpf-cpu.png) 中曲线按已有采样时间铺满宽度，首次采样只显示一个点。支持 CPU、内存、根分区和 NVIDIA GPU。每张卡分别显示负载、显存和温度。[GPU 查询超时](images/wpf-gpu-timeout.png)时保留已识别的显卡，缺测指标显示横线。采样恢复后自动更新。按暂停键可保留当前画面，再按播放键恢复采样。切换目标或离开页签会取消上一轮采样。

运行日志可按当前服务器筛选。暂停时保留屏幕内容，后台继续接收新消息。恢复后显示最近约 24,000 个字符。复制和导出使用当前画面，请在分享前检查敏感信息。

右上角导出包含所有包、服务器和绑定关系的 JSON 清单，不含密码、私钥路径或受信任指纹。清单仍含主机名、用户名和路径。环境变量及启动参数以明文导出，存在这些字段时会先提示确认。请勿在这些字段中填写密钥或密码。导入先确认来源，再检查重复服务、目录冲突、本机路径和 SSH 可达性。对于已信任且用户匹配的目标，使用本机凭据进行远端预检。新主机只探测指纹。部署包与服务器分行审核，未绑定的包也需勾选确认。格式错误和冲突项会标出原因，其他有效记录仍能导入。离线项可手动选择。导入后重新编辑保存并核对指纹，尤其注意 Windows 和 Linux 的路径差异。

数据存放在可执行文件旁的 `config` 目录。`servers.json` 保存服务器、部署包及关联信息，`servers.json.bak` 保留上一次保存的内容。主题和语言也保存在此目录。请使用可写目录，升级到新文件夹时先复制原来的 `config`，避免读取旧版本数据。首次启动且本地没有主文件或备份时，程序会校验并复制旧版用户目录中的配置，保留原件。凭据仍绑定当前 Windows 账户，请勿分享整个配置目录。多个窗口并行编辑时，保存前会校验文件版本。其他窗口已写入时，请重新打开程序核对最新配置。

> ⚠️ 从源码运行时，配置也在当前输出目录。清理构建产物前先备份其中的 `config`，使用 `dotnet clean Snet.Deploy.slnx`，避免递归删除 `bin` 或 `obj`。

更多菜单支持服务启停、重启、重载、自启、状态和日志。实时状态或日志启动后，运行日志标题旁出现停止实时查看入口，点击结束全部查看。单台可使用行内停止按钮。两种方式均不会停掉正在查看的服务。

## 🌐 网卡与固定 IP

选中服务器，打开最右侧的「设置」。尚未连接时点击插头完成 SSH 验证。连接成功后自动读取所有网卡，优先选中当前 SSH 所在的网卡。切换服务器或重新进入页面会重新读取，也可点击网卡列表右上角的刷新按钮。

[中文界面](images/wpf-network.png) · [English](images/wpf-network-en.png)

- 左侧显示网卡类型、连接状态和可用的链路速率。右侧列出 MAC、IPv4 来源、网关、DNS，以及已生效和已保存的 IPv4、IPv6 地址。地址末尾的 `/24` 等数字是网络前缀长度。
- 点击「IP 地址」旁的 **＋** 添加固定 IPv4，填写地址和前缀后点 **✓** 查看变更。支持同一卡绑定多个地址。铅笔用于修改，垃圾桶用于移除。当前 SSH 地址、云端托管地址、虚拟或无法确定配置归属的网卡受保护。IPv6 仅展示。
- 实时读取需要 Python 3 和 iproute2。持久配置依赖 sudo、Netplan 和 `python3-yaml`，无法安全读取时仍展示运行数据和只读原因。写入需要 systemd 定时任务。添加或更换 IP 时还需网卡在线并安装 `iputils-arping`，先核对地址冲突。
- 应用网络配置可能中断连接。确认前请核对目标机器和网卡，并保留服务器控制台访问方式。工具先备份到服务器的 `/var/lib/snet-deploy-network/`，试运行后用新的 SSH 连接复核运行地址与配置，再保存到 Netplan。验证失败或 120 秒内未确认时尝试恢复。恢复范围限于 Netplan 配置，外部工具添加的临时 IP 可能需要另行恢复。
- 本机 `config/network/` 保存上次变更的复核记录，不随服务器清单导出。服务器下次重启后，重新连接并打开「设置」可比对地址。工具不会主动重启服务器。

## ⌨️ SSH 命令台

「版本记录」与「文件」之间的「命令台」使用当前服务器已验证的 SSH 账户，独立打开一个按行交互的 Shell。同一会话内保留工作目录。执行前请核对顶部的服务器名称和 SSH 地址。

[中文界面](images/wpf-terminal.png) · [English](images/wpf-terminal-en.png)

| 操作 | 用法 |
| --- | --- |
| 发送 | 输入一行命令后按 Enter 或点击发送，例如 `pwd`。单行最多 4096 个字符。 |
| sudo 认证 | 看到自己刚发起的 `sudo` 请求后，确认服务器和命令，在带锁的 [sudo 密码框](images/wpf-terminal-sudo.png) 中手动输入密码，按 Enter 或点击发送。输错后等服务器再次提示，按 Ctrl+C 可取消。 |
| 历史 | ↑ / ↓ 调取本次会话的最近输入，按 Enter 才会执行。 |
| 中断 | 点击停止图标或按 Ctrl+C。已有选区时 Ctrl+C 用于复制。 |
| 查看输出 | 支持滚动、复制和清屏。保留最近约 32,768 个字符。 |
| 重连 | 重新打开 Shell。切换服务器、离开页签或重连会清空本地会话，不重放命令。 |

命令台可识别常见的中英文 `[sudo]` 和 `[sudo: authenticate]` 密码提示。提示来自远端，若请求不符合预期或没有出现专用密码框，请勿在普通命令行输入密码。命令台不会代填已保存的凭据，也不会把密码框的输入加入本地命令历史。其他交互式认证和全屏终端程序暂不支持。命令与回显不写入部署日志或本机配置，远端历史和审计遵循服务器自身设置。关闭会话后，已启动的后台进程仍可能运行。

## 📁 上传文件与整个文件夹

[文件页](images/wpf-files.png) 位于「命令台」与「设置」之间。连接 SSH 后点击「文件」即可读取目录，未连接时点击插头，验证成功后自动加载。首次进入优先打开当前部署包已有的 Ubuntu 目录，否则打开登录用户主目录。再次进入会刷新上次浏览的位置。

- **点击部署包**会定位到这台服务器上已存在的包目录。目录不存在时保持当前路径和选择。未关联的包只尝试定位，不会因此绑定服务器。
- **点击上传过的队列项**会打开上次成功上传到的目录。上传整个文件夹后，点击该行可直接进入远程同名文件夹。没有成功记录或目标目录已不存在时保持原位置。重新添加相同本地路径也能定位。每台服务器按端口、登录用户和主机指纹隔离，保留最近 500 条记录。本地绝对路径只存 SHA256 摘要。

1. 点击右上角的文件加号或**文件夹加号**，一次选择多个文件或文件夹。也可以把两者一起拖到上方队列。上传保留顶层目录、子目录、隐藏文件和空目录。例如把本地 `assets` 传到 `/opt/snet/models`，结果会包含 `/opt/snet/models/assets`。
2. 在下方输入已有绝对路径并按 Enter，或从目录树、收藏和最近访问中跳转。单击子目录将其设为上传目标，双击进入，Esc 清除选择。鼠标移到地址栏、目录树或文件列表上，按侧键 1 后退、侧键 2 前进。每台服务器独立保留本次会话的浏览顺序。Ctrl+F 按名称筛选当前目录，F5 刷新。目录列表隐藏以 `.` 开头的条目。
3. 核对底部目标路径，点击云上传图标。盾牌可开启 SHA256 回读校验。遇到同名文件默认跳过，也可保留两份或覆盖，勾选后仅应用于本批后续冲突。同名文件夹合并，远端独有内容保留。
4. 圆环中央显示进度。点击行内或底部的暂停按钮，等待日志提示断点已保存，就可以关闭程序。重新连接原服务器，打开「文件」页，点击行内的绿色播放图标继续单项，或点击底部的绿色播放图标继续原批次。也可以右键选择「继续传输」。切换浏览目录不会改变原目标。

### ⏯️ 异常退出后恢复传输

支持上传文件、整个文件夹和下载单个文件。开始写入前，程序会在 `config/files/transfers` 中保存加密的传输计划，接收端在目标目录内写入隐藏的 `.snet-*.part` 分片。重启后请使用同一个 Windows 账户，保留原配置，用原服务器、端口、SSH 账户及已核验的主机指纹重新连接。恢复的任务会等待你点击继续。

- 继续时读取分片的实际长度，比对两端已有内容的 SHA256，只补传后续字节。文件夹按原计划逐项核对，已完成且内容一致的文件会跳过。仅开放 SFTP 或缺少 Python 3 的服务器需要通过 SFTP 回读校验。
- 所有续传在改为正式文件名前强制核对整个文件的 SHA256。即使盾牌未开启也会检查。源文件、目标或分片不匹配时停止，保留现场。完成后清除该项的断点记录。
- 暂停可保留进度。主动取消可能清理未提交的分片，已提交的文件和目录不受影响。移除暂停项或清空队列会丢弃本机断点，接收端的分片需要自行清理。仅添加到队列但还没点上传的文件不会跨重启保留。断点记录不随服务器列表导出。

右键队列项可定位本地文件、复制路径、置顶、立即上传或移除。右键远程条目可下载单个文件、查看属性、复制路径、收藏目录、新建子目录、重命名或删除。默认使用登录用户权限，禁止跟随链接传输和修改受保护路径。在当前部署包的安装目录或其父目录内新建文件夹时，如果 SFTP 返回权限不足，工具会询问是否使用一次 sudo。仅支持 `/opt`、`/srv` 和 `/var/www` 下由 root 管理的部署位置。确认后只新建指定文件夹，归登录账户所有，不调整已有目录权限。辅助创建和删除需要远端 Python 3，删除非空目录需要再次确认。目录收藏、最近访问和上传位置保存在程序的 `config/files` 内，不随服务器列表导出。

### 📦 在 Ubuntu 上解压

在下方的 Ubuntu 文件列表中右键压缩包，选择 **解压到新文件夹…**，确认或修改文件夹名称。例如 `backup.tar.gz` 默认解压到同级的 `backup` 文件夹。解压在服务器上完成，成功后自动刷新目录。原包保留，已有文件和文件夹不会被覆盖。

- Python 3 可直接处理 ZIP、TAR、TAR.GZ、TAR.BZ2、TAR.XZ、TAR.LZMA 及对应的单文件压缩格式，也支持 TGZ、TBZ、TBZ2、TXZ。
- RAR、RAR5、7z、ZST、TAR.ZST 和 TZST 需要服务器上的 libarchive。缺少时按提示安装 `libarchive-tools` 后重试。
- 使用 SSH 登录账户权限。请确保当前目录可写。暂不支持密码包、分卷包、链接或特殊文件。每次最多处理 10 万个条目，解压大小上限为原包的 200 倍（最低 8 GiB，最高 256 GiB），并为磁盘预留 64 MiB。

## 🗂️ WPF 项目结构

客户端使用 WPF、[WpfMUI](https://github.com/shunnet/WpfMUI)、MaterialDesignInXAML 和 WPF-UI。

- [启动入口](Snet.Deploy/App.xaml.cs) 使用 Snet 的 `InjectionWpf` 注入主窗口和 `MainWindowModel`。模型继承 `BindNotify`，通过 `GetProperty`、`SetProperty` 通知绑定，按需创建命令。
- [视图](Snet.Deploy/views) 负责 XAML 模板和窗口交互。[服务器编辑](Snet.Deploy/views/ServerEditor.xaml) 与[部署包编辑](Snet.Deploy/views/PackageEditor.xaml) 使用 `PropertyControl`，先编辑副本，校验成功才替换本机记录。
- [视图模型](Snet.Deploy/viewmodels) 管理筛选、命令、分批任务和采样生命周期。[服务](Snet.Deploy/services) 处理配置、打包、SSH 和 Ubuntu 脚本。

## 🧪 构建和验证

```bash
dotnet restore Snet.Deploy.slnx
dotnet build Snet.Deploy.slnx -c Release --no-restore -warnaserror
dotnet run --project tests -c Release --no-build
dotnet publish Snet.Deploy -c Release -r win-x64 --self-contained true -o releases/v0.6.1/win-x64
```

安装 PyYAML 后运行 `python -B tests/netplan_test.py`，在临时目录用模拟网卡和命令检查固定 IP、冲突保护、确认与回滚。使用 `Snet.Deploy.exe --preview` 可离线查看界面，命令台仅模拟 `pwd`、`echo` 和 `demo`。文件页使用模拟目录，不进行真实传输。

Ubuntu 下可运行 `bash tests/rollout.sh` 检查隔离目录中的版本切换和失败恢复。它使用模拟的 sudo、systemctl 和 dotnet，不能替代真实服务验收。界面截图来自离线演示模式。

SSH 通过 SSH.NET 实现。项目版本统一由 [Directory.Build.props](Directory.Build.props) 管理。
