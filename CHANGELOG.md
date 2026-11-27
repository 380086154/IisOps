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
