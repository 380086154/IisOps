# 以管理员身份运行。把 IisOps.Service 注册为开机自动启动的 Windows 服务（LocalSystem）。
# 用法：.\install-service.ps1            安装并启动
#       .\install-service.ps1 -Uninstall 停止并删除
param([switch]$Uninstall)

$name = "IisOps.Service"
$exe = Join-Path $PSScriptRoot "IisOps.Service.exe"

if ($Uninstall) {
    if (Get-Service $name -ErrorAction SilentlyContinue) {
        Stop-Service $name -ErrorAction SilentlyContinue
        sc.exe delete $name | Out-Null
        Write-Host "已删除服务 $name。"
    }
    return
}

if (-not (Test-Path $exe)) {
    throw "找不到 $exe。请在发布目录里运行这个脚本。"
}

if (-not (Get-Service $name -ErrorAction SilentlyContinue)) {
    New-Service -Name $name -BinaryPathName "`"$exe`"" -DisplayName "IIS Ops Service" -Description "Perform IIS management operations for IisOps.Web and IisOps.Desktop." -StartupType Automatic | Out-Null
    sc.exe failure $name reset= 86400 actions= restart/5000/restart/5000/restart/30000 | Out-Null
}

Start-Service $name
Write-Host "服务 $name 已启动。密钥默认写在 Data\service.key。"
