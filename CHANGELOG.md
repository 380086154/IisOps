# 变更记录

本文件的格式基于 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，版本号遵循[语义化版本](https://semver.org/lang/zh-CN/)。

1.0.0 之前，快照 JSON 的形状仍可能调整。探测程序还没有对外的 JSON 输出。

## [未发布]

### 新增

- 公开仓库骨架：许可、贡献说明、行为准则、安全报告入口、变更记录和第三方声明。
- `IisOps.Probe`。它读取本机 IIS 并写入 `logs/iisps-yyyyMMdd.log`。2026-11-13 已在 Windows 10.0.17763 上用提升后的管理员完成一次采集。未提升的管理员会被拒绝。
- `IisOps.Core` 与 `IisOps.Infrastructure`。状态计算、运行时长、内存去重、命令解析和文本表可以不打开 IIS 做测试。探测程序改为通过 `IIisStatusProvider` 采集。
- `IisOps.Desktop`。深色等宽终端，提示符是 `iis` 加上当前目录，跟在输出后面，从窗口上方开始往下排。空回车只换一行。`docker ps` 增加 Threads。`docker stats` 每 2 秒刷新同一张表。`docker start`、`stop`、`restart` 按独占应用程序池的规则启停。Tab 补全命令、路径和站点名。窗口用 Windows 11 终端那种选项卡，可以加开和关闭。站点名悬停后可以 Deploy Frontend、Deploy Backend 或 Explore。压缩包支持 ZIP、7Z、RAR，套了一层目录时会展开里面的内容。
- 解决方案和代码都在 `src`。根目录保留开源文件和 `docs`。
- `IisOps.Web`。只监听环回地址，默认 `http://127.0.0.1:5080`。`/api/health` 不读 IIS。仪表盘可以搜索、筛选、排序和展开。
- 开发计划移到 `docs/PLAN.md`。仓库约定见 `docs/说明.md`：这是个人日常辅助项目，说明文字优先使用中文。
- `IisOps.Service`。以 Windows 服务（LocalSystem）运行，独占 IIS 操作和 `Data` 数据库，通过 SignalR `/hubs/iis` 提供快照、启停、`inspect`、部署（流式进度）、部署路径、部署记录和用户登录。请求必须带 `X-IisOps-Key`，密钥默认由服务写在 `Data\service.key`。快照按单次采集合并请求并缓存 5 秒，站点目录、站点名和部署路径短期缓存，启停和部署后立即失效，多个 Web 站点和桌面端共用。附带 `install-service.ps1`。
- 桌面 ▾ 菜单增加 Settings。可以启用“服务端执行”：经 IisOps.Web 使用服务器上的 IIS 与数据，本地压缩包切片上传后部署。连不上时不会改用本机数据。关闭后回到本机环境。
- Web 增加切片上传接口 `/api/uploads`，配置 `StorageUrl`、`Upload:ChunkBytes`（默认 1 MiB）、`Upload:MaxBytes`、`Upload:RetentionDays`。页面上的部署也改为选择本地文件切片上传，进度逐行显示。新增 `/api/snapshot`、`/api/service` 和站点 `start`、`stop`、`resolve`、`inspect`、`root`、`deploy-path` 接口。
- Web 站点表与 `docker ps` 对齐，并在右侧增加 Operation 列。重启、前两个部署项可以直接点，其余项收在第二个部署项下面。停止、启动和 Details 收在重启下面。
- 部署项默认仍是 Frontend 和 Backend，可以新增、删除、改名、改目录、设置部署后是否重启，以及排序。桌面端右键菜单按这个顺序从上到下显示，Explore 始终在最后。名称里的 `_` 是快捷键，例如 `_Nuget` 对应 N。
- 部署可以拖放多个文件或文件夹，确认后才开始切片上传。只有单独一个压缩包时才解压覆盖；多个文件或文件夹里的压缩包按原样覆盖。
- 部署记录增加终端列，区分 IisOps.Web 和 IisOps.Desktop。
- 部署记录的主键改为雪花编号。同一次上传的文件放在这个编号的目录里，部署日志也用它做文件名前缀。部署记录可以重新部署，日志追加到同一个文件，多次记录之间用空行和横线分开。
- 覆盖部署时跳过配置文件：`appsettings.json`、`appsettings.*.json`、`web.config`、`web.*.config`、`app.config`。只看文件名，不区分大小写。

### 变更

- 重启会等站点和独占应用程序池真正停止后再启动，并按站点绑定发一次预热请求。避免应用程序池还在 Stopping 时启动失败、池停在停止状态。
- 在 Web 上重启或部署当前这个 Web 站点时，页面会提示需要等待，连接中断后自动重试到操作有结果，不用手动刷新。
- 部署日志和 Details 改为弹窗，只出现竖向滚动条，可以点关闭或按 Esc。
- 浅色主题里的 Idle 改为深金色，避免和浅底混在一起。
- Web 顶部提示区固定高度。重启和重新部署使用页面内确认框，回车或空格确认，Esc 取消。操作列和顶部的刷新、退出、深色/浅色改为无下划线链接。拖放的文件显示在拖放区里，可以继续添加或删除，文件大小右对齐。桌面端部署窗口同样处理。重启菜单用固定定位，刷新时如果菜单还开着就不重画表格。

- `IisOps.Web` 不再直接操作 IIS，也不再直接读写数据库，全部经 `IisOps.Service`。Web 站点因此不需要管理员权限的应用程序池，并且可以通过 Web 部署 Web 自己。服务连不上时接口返回 503 和 `ServiceUnavailable`。
- `SnapshotCache` 移到 `IisOps.Core`，支持按调用指定 `maxAge` 和主动失效。
- 终端里的启停、`inspect` 和部署前的路径查询放到线程池上执行，界面不再被同步调用卡住。
