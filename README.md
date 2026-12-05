# IIS Ops

IIS Ops 在一台 Windows 机器上查看和管理本机 IIS 站点。它回答站点现在是 Running、Idle 还是 Stopped，挂在哪个应用程序池，对应的 `w3wp.exe` 是哪个，从什么时候开始跑、占用多少内存。也可以启动、停止、重启站点，查看 IIS 配置，以及把压缩包部署到已经设置好的目录。

其中部署站点这个操作，是启发我做这个项目的初衷，每次部署时都需要先停止站点并等待文件占用结束，而且等待的时间还不是固定的，为了提高效率最开始是写了一个 .bat 脚本来操作指定目录的文件覆盖到指定站点目录。后来随着站点多起来脚本用起来就不方便了，后来脚本一步步升级成了这个桌面应用程序。

## 程序

| 程序 | 作用 |
| --- | --- |
| `IisOps.Desktop` | 桌面终端。日常操作从这里开始。默认管理本机 IIS，也可以在 Settings 里切到“服务端执行” |
| `IisOps.Service` | Windows 服务，以 LocalSystem 运行。所有 IIS 操作和 `Data` 数据库都在这里，通过 SignalR（`/hubs/iis`，默认 `http://127.0.0.1:5090`）给 Web 使用 |
| `IisOps.Web` | 网页，默认 `http://127.0.0.1:5080`。可看站点、部署记录和用户，也可以重启和部署。它自己不碰 IIS，也不碰数据库，全部转给 `IisOps.Service` |
| `IisOps.Probe` | 命令行采集。把结果写入自己的 `logs`，用来确认这台机器读得了 IIS |

Web 站点不需要管理员权限的应用程序池。重启、部署由 `IisOps.Service` 执行，所以通过 Web 部署 Web 自己也能完成：Web 停下时，服务仍在把文件覆盖完并重新启动站点。

Web 和 Service 可以不在同一台机器（例如 Web 放在 nginx 后面）。这时在 Web 的 `appsettings.json` 里把 `IisOpsService:Url` 指向服务所在机器，并把服务 `appsettings.json` 里的 `Urls` 改成那台机器能访问的地址，两边配置同一个 `Key`。

### 服务端执行

桌面右上角 ▾ 菜单里的 Settings 可以启用“服务端执行”，填写 IisOps.Web 地址（从浏览器复制）和 Web 帐号。点“应用”后，所有选项卡关闭，重新打开一个终端，第一行显示是否连上：

- 启用时，`iis ps`、`stats`、启停、`inspect`、部署和部署路径都经 IisOps.Web 交给服务器上的 IisOps.Service，数据写在服务端的 `Data` 里。本机这时只是一个终端。连不上时命令直接报错，不会改用本机数据。
- 本地压缩包会按切片（默认 1 MiB）上传到 Web 的 `StorageUrl`，再由服务端部署，几百 MB 的包也不会撞上 IIS 或 nginx 的请求大小限制。部署目录是服务器上的路径，在部署窗口里手动填写。
- 关闭后回到本机环境，功能和以前一样。

`cd`、`ls` 仍然浏览本机目录，方便挑选要上传的压缩包。

## 命令

![IIS Ops Main](docs/Images/main.png)

终端里的命令由程序自己解析，不会交给 `cmd.exe`、PowerShell 或 Docker。

日常写法用 `iis`。`docker` 开头的同名命令只是为了顺手，效果和对应的 `iis` 命令相同。例如 `docker ps` 就是 `iis ps`。

```text
iis ps
iis ps -a
iis ps | grep 文本
iis ps --filter "status=Idle"
iis ps -a --filter "status=Idle" --filter "name=站点"
iis ps -a \
  --filter "status=Idle" \
  --filter "status=Running" \
  --filter "name=Termb"
iis start 站点
iis stop 站点
iis restart 站点
iis inspect 站点
iis stats
iis deploy 站点 压缩包 --frontend
iis deploy 站点 压缩包 --backend
pwd
cd 目录
cd /d 目录
ls
ls -l
ls -la
history
help
clear
exit
```

`ps` 默认不显示 Stopped。`-a` 与 `--all` 相同。`grep` 与 `findstr` 相同，按整行文本筛选。

`--filter`、`-f`、`--f` 是同一种筛选，可以重复，也可以写成 `--filter=status=Idle`。同一字段取并集，例如两个 `status` 会同时留下 Idle 和 Running。不同字段要同时满足，例如再加 `name=Termb` 就只留名称匹配的那些。可用字段是 `name`、`id`、`status`。`name` 的值按正则匹配，忽略大小写。`id` 是站点编号，精确匹配。写了 `status` 之后，不再额外隐藏 Stopped。`docker ps -a --filter "status=Idle"` 与上面的 `iis` 写法是同一条命令。

行末是 `\` 时回车续到下一行，不会立刻执行。粘贴进来的多行文本会先按这个规则拼回一行。单引号里的 `\` 不续行，行末连续两个 `\` 表示字面量反斜杠。

`inspect` 打印该站点以及它用到的应用程序池在 IIS 中的配置，密码显示为 `***`。`stats` 每 2 秒刷新同一张表，Ctrl+C 停止。

`deploy` 的压缩包可以是本地路径，也可以是 http 或 https 地址。地址以 `.zip.001`、`.7z.001` 或 `.rar.001` 结尾时，会从 001 一直下载到最后一卷。前端、后端目录先在桌面里设好，写进共用的数据库。

`cd` 的规则与 cmd 相同：不带 `/d` 时只改变当前盘里的目录。`ls -l` 是长格式，权限位按目录、只读和常见可执行扩展名近似。

上下键翻阅命令记录，Tab 补全命令、路径和站点名。空回车只换一行。

## 数据放在哪里

发布相关的数据库是这台机器上各程序共用的，这样换人登录也能看到同一份部署记录。

- 发布后，数据库在 `IisOps.Desktop`、`IisOps.Service`、`IisOps.Probe` 上一级的 `Data` 目录，文件是 `iisops.db`，部署日志在同目录的 `deploy-logs`。Web 不直接读写数据库。
- Web 与 Service 的共享密钥默认是 `Data\service.key`，由服务第一次启动时生成。两者不在同一台机器时，改为在两边的 `appsettings.json` 里写同一个 `Key`。
- Web 上传的压缩包放在 `StorageUrl`（默认 `C:\inetpub\wwwroot\IisOps\Data\deploy-files`），可以改成局域网共享路径，只要服务也能读到。超过 `Upload:RetentionDays`（默认 3 天）的上传会被清理。
- 从仓库里的 `src\IisOps.*` 启动时，数据库在仓库的 `docs\Data`。这个目录不进版本库。

命令历史、窗口大小和桌面端设置（`settings.json`，密码用 DPAPI 加密）仍是每个人自己的，写在 `%LocalAppData%\IisOps\`。

## 运行要求

- Windows，并且安装了 IIS。自包含发布只带走 .NET 运行时，带不走 IIS 的本机组件。
- 读 IIS 配置和查询 `w3wp.exe` 需要足够的权限。默认情况下 `applicationHost.config` 只给 Administrators 和 SYSTEM。未提升的管理员令牌经常被 UAC 过滤，请用提升后的身份运行。
- 开发机可以在没有 IIS 的情况下编译和跑测试。桌面里执行 `iis ps` 时会得到失败说明，而不是一张空表。

## 开发与发布

安装 .NET 10 SDK 后：

```text
dotnet test src/IisOps.sln
dotnet publish src/IisOps.Desktop/IisOps.Desktop.csproj -c Release -r win-x64 --self-contained true
dotnet publish src/IisOps.Web/IisOps.Web.csproj -c Release -r win-x64 --self-contained true
dotnet publish src/IisOps.Service/IisOps.Service.csproj -c Release -r win-x64 --self-contained true
dotnet publish src/IisOps.Probe/IisOps.Probe.csproj -c Release -r win-x64 --self-contained true
```

发布目录是自包含的 `win-x64` 文件夹，不是单文件，也不使用 Native AOT。把 `IisOps.Desktop`、`IisOps.Web`、`IisOps.Service`、`IisOps.Probe` 放到同一层，并在它们旁边放 `Data`。

在服务的发布目录里用提升后的 PowerShell 运行 `.\install-service.ps1` 注册并启动服务，`.\install-service.ps1 -Uninstall` 删除。

Web 自己启动时只监听环回地址。用环境变量 `ASPNETCORE_URLS` 可以改端口，但不能改成非环回地址。要让其他电脑上的桌面端使用服务端执行，把 Web 部署到 IIS（或放在 nginx 后面），由站点绑定决定对外地址。页面有登录。第一次启动如果没有用户，会在 `Data` 里写 `initial-admin.txt`。

探测程序不接受采集参数。`IisOps.Probe --help` 只打印说明。

退出码：

| 退出码 | 代码 | 含义 |
| --- | --- | --- |
| 0 |  | 采集完成。快照可以带警告 |
| 1 | Unexpected | 未分类的失败 |
| 2 | IisNotInstalled | 找不到 IIS 管理组件，或本机没有安装 IIS |
| 3 | AccessDenied | 读不到 IIS 配置 |
| 4 | WasNotRunning | 配置也许可读，但运行时状态不可读 |
| 5 | ServiceUnavailable | 连不上 IisOps.Service 或 IisOps.Web（Web 和服务端执行模式下出现） |

硬性失败不会被报告成“没有站点”。

## 日志

每个程序的日志写在自己的可执行文件旁边的 `logs/iis-yyyyMMdd.log`。按本地日期换文件。单个文件超过 10 MB 后使用下一个序号，最多保留 7 个文件。编码是 UTF-8。一行一个事件，字段用制表符分开：本地时间（带偏移）、级别、类别、消息。异常另起一行写类型、`HResult` 和堆栈，堆栈最多 20 行。

日志不写密码、证书私钥和配置文件正文。站点名称和应用程序池名称会保留，以便和服务器上的 IIS 对照。

## 与 Microsoft、Docker 的关系

IIS、Windows 和 Windows Server 是 Microsoft 的商标。本项目与 Microsoft 无关。

Docker 相关的命令写法只为了用起来顺手。本项目与 Docker 无关，也不会去调用 Docker。

## 许可

本项目使用 [MIT License](LICENSE)。`Microsoft.Web.Administration` 不是本项目的代码，见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

1.0.0 之前，未签名的发布文件可能被 SmartScreen 拦截。默认没有遥测，也没有出站的更新检查。
