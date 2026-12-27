param(
    [switch]$SelfContained
)

$ErrorActionPreference = "Stop"

# 确保能找到系统刚安装的 dotnet SDK
$env:PATH = [System.Environment]::GetEnvironmentVariable("Path", "Machine") + ";" + [System.Environment]::GetEnvironmentVariable("Path", "User")

$repoRoot = Split-Path -Parent $PSScriptRoot
$projPath = Join-Path $repoRoot "src\PathPilot\PathPilot.csproj"
$outDir   = Join-Path $repoRoot "dist\PathPilot"

Write-Host "=== PathPilot v2 绿色便携版构建脚本 ===" -ForegroundColor Cyan

# 若当前有正在运行的 PathPilot，先温和停止并等待内核释放原生 DLL 映射锁
$running = Get-Process -Name "PathPilot" -ErrorAction SilentlyContinue
if ($running) {
    $running | Stop-Process -Force -ErrorAction SilentlyContinue
    $running | Wait-Process -Timeout 5 -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 400
}

if (Test-Path $outDir) {
    # 保留用户可能已放在 dist\PathPilot\data 里的便携数据，仅清理程序二进制
    Get-ChildItem -Path $outDir -Exclude "data" | Remove-Item -Recurse -Force
} else {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

$scFlag = if ($SelfContained) { "true" } else { "false" }
Write-Host "模式: $(if ($SelfContained) { '独立自带运行时 (Self-Contained R2R)' } else { '轻量绿色版 (依赖本机 .NET 8 R2R，零临时目录解压)' })" -ForegroundColor Yellow

# 关键点：
# - PublishSingleFile=true + IncludeNativeLibrariesForSelfExtract=false：
#   PathPilot.exe 与 libSkiaSharp.dll / e_sqlite3.dll 同目录绿色运行，开机零 %TEMP% 解压延迟；
# - PublishReadyToRun=true：预编译为原生机器码，最大化开机抢跑冷启动速度。
dotnet publish $projPath `
    -c Release `
    -r win-x64 `
    --self-contained $scFlag `
    -p:PublishSingleFile=true `
    -p:PublishReadyToRun=true `
    -p:IncludeNativeLibrariesForSelfExtract=false `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $outDir `
    --nologo

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish 失败（退出码 $LASTEXITCODE）"
}

# 生成同目录一键卸载清理脚本（清注册表/极速自启任务，可选保留或清除 data 目录）
$uninstallBat = @'
@echo off
chcp 65001 >nul
echo ====================================================
echo   PathPilot v2 绿色版清理与卸载工具
echo ====================================================
echo.
echo [1] 仅移除开机自启项并退出程序（保留同级 data 目录）
echo [2] 彻底清理：移除开机自启项 + 删除同级 data 目录并退出
echo [0] 取消
echo.
set /p choice=请选择 (1/2/0): 
if "%choice%"=="1" (
    "%~dp0PathPilot.exe" --uninstall
    if errorlevel 1 (
        echo.
        echo 清理未完成（可能取消了 UAC 授权，极速自启任务尚未移除）。
        pause
        exit /b 1
    )
    echo.
    echo 已清除自启项并退出程序，data 目录已保留。直接删除本文件夹即可完成卸载。
    pause
    exit /b 0
)
if "%choice%"=="2" (
    "%~dp0PathPilot.exe" --uninstall-all
    if errorlevel 1 (
        echo.
        echo 清理未完成（可能取消了 UAC 授权，已保护 data 目录不被误删）。
        pause
        exit /b 1
    )
    echo.
    echo 已彻底清除自启项与 data 数据目录。直接删除本文件夹即可实现零残留卸载。
    pause
    exit /b 0
)
echo 已取消。
pause
'@

[System.IO.File]::WriteAllText((Join-Path $outDir "uninstall.bat"), $uninstallBat, [System.Text.UTF8Encoding]::new($false))

$exeInfo = Get-Item (Join-Path $outDir "PathPilot.exe")
$totalBytes = (Get-ChildItem -Path $outDir -File | Measure-Object -Property Length -Sum).Sum
Write-Host ""
Write-Host "构建完成！绿色便携目录: $outDir" -ForegroundColor Green
Write-Host ("PathPilot.exe 大小: {0:N2} MB | 便携目录总大小: {1:N2} MB" -f ($exeInfo.Length / 1MB), ($totalBytes / 1MB)) -ForegroundColor Green
Write-Host "提示：所有历史与配置保存在同级 data\ 目录，升级时只需覆盖 exe 保留 data\ 即可。" -ForegroundColor DarkGray
