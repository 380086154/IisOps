# 贡献

路线以 [docs/PLAN.md](docs/PLAN.md) 为准。初期由仓库维护者决定哪些改动进入当前里程碑。不使用贡献者许可协议（CLA）。

这是个人日常辅助项目，不是公司同事之间的合作项目。说明、注释、界面文字、日志和变更记录优先使用中文。代码标识符保持英文。详见 [docs/说明.md](docs/说明.md)。

## 分支与提交

在短生命周期的分支上修改，再合并到 `main`。

提交说明使用 Developer Certificate of Origin。每条提交都带一行：

```text
Signed-off-by: 名字 <邮箱>
```

签名表示你同意 [Developer Certificate of Origin 1.1](https://developercertificate.org/)。

不要提交密码、连接字符串、生产配置或未脱敏的绑定。

## 构建与测试

需要 .NET 10 SDK。仓库用 `global.json` 固定在 10.0 功能带。

```text
dotnet test IisOps.sln
dotnet publish tools/IisOps.Probe/IisOps.Probe.csproj -c Release -r win-x64 --self-contained true -o artifacts/IisOps.Probe-win-x64
```

单元测试不需要 IIS。需要真实 IIS 的检查必须单独记录，不能在没有 IIS 的机器上算作通过。持续集成以后也按这个边界执行：构建和单元测试可以在没有 IIS 的 Windows 运行器上跑，服务器验收不能。

## 行为边界

当前版本不要添加这些能力：启动或停止站点、回收应用程序池、修改配置、上传部署包、监听非环回地址、读取或记录密码。`ServerManager` 用完即释放，缓存的是快照数据，不是这个对象。

功能请求如果属于 [docs/PLAN.md](docs/PLAN.md) 第 14 节的非目标，维护者会关闭并指回计划。
