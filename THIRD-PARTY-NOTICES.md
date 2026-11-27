# 第三方声明

IIS Ops 使用 MIT License。下面的组件不是本项目的代码。发布包通过 NuGet 引用程序集；目标服务器自己的 IIS 安装提供运行所需的系统组件。本仓库不拷贝这些组件的源代码，也不在 MIT 许可下重新发布 IIS 的本机文件。

## Microsoft.Web.Administration 11.1.0

- 包 ID：`Microsoft.Web.Administration`
- 版本：11.1.0（2018-01-23）
- 项目站点：https://www.nuget.org/packages/Microsoft.Web.Administration/11.1.0
- 包内目标框架：`netstandard1.5`
- 用途：读取本机 IIS 配置和运行时对象。本项目不做远程 IIS。
- 许可：Microsoft .NET Library 许可，不是 MIT。包内没有单独的许可文件，nuspec 给出的地址是 <https://www.microsoft.com/web/webpi/eula/net_library_eula_enu.htm>。
- 版权声明：Copyright 2016，作者 Microsoft。

探测程序的发布目录包含这个程序集。测试项目使用的 `Microsoft.NET.Test.Sdk` 和 xUnit 只在开发时运行，不进入发布目录。

测试项目使用 `Microsoft.NET.Test.Sdk` 和 xUnit。它们只在开发时运行，不进入 `IisOps.Probe` 的发布目录。

## SharpCompress 0.48.1

- 包 ID：`SharpCompress`
- 版本：0.48.1
- 用途：读取 ZIP、7Z 和 RAR，把压缩包覆盖到站点目录。解压前会拒绝逃出目标目录的路径，不调用会写出目录项的 `WriteToDirectory`。
- 许可：MIT。RAR 只读取，不创建 RAR 压缩包。
