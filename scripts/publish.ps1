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

# 生成同目录一键卸载清理脚本（严格 CRLF 换行 + start /wait 等待 GUI 退出码 + 无括号 goto 防 cmd 语法坑）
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
set "choice="
set /p "choice=请选择 (1/2/0): "
if "%choice%"=="1" goto DO_UNINSTALL
if "%choice%"=="2" goto DO_UNINSTALL_ALL
echo.
echo 已取消。
pause
exit /b 0

:DO_UNINSTALL
echo.
echo 正在退出 PathPilot 并清理开机自启项...
start "" /wait "%~dp0PathPilot.exe" --uninstall
if errorlevel 1 goto UNINSTALL_FAIL
echo.
echo 已清除自启项并退出程序，data 目录已保留。直接删除本文件夹即可完成卸载。
pause
exit /b 0

:DO_UNINSTALL_ALL
echo.
echo 正在退出 PathPilot 并彻底清理自启项与 data 数据目录...
start "" /wait "%~dp0PathPilot.exe" --uninstall-all
if errorlevel 1 goto UNINSTALL_ALL_FAIL
echo.
echo 已彻底清除自启项与 data 数据目录。直接删除本文件夹即可实现零残留卸载。
pause
exit /b 0

:UNINSTALL_FAIL
echo.
echo 清理未完成（可能取消了 UAC 授权，极速自启任务尚未移除）。
pause
exit /b 1

:UNINSTALL_ALL_FAIL
echo.
echo 清理未完成（可能取消了 UAC 授权，已保护 data 目录不被误删）。
pause
exit /b 1
'@

# Windows cmd.exe 在 chcp 65001 下要求批处理文件必须为 CRLF (\r\n) 换行，否则会算错偏移闪退！
$uninstallBatCrlf = ($uninstallBat -replace "`r?`n", "`r`n")
[System.IO.File]::WriteAllText((Join-Path $outDir "uninstall.bat"), $uninstallBatCrlf, [System.Text.UTF8Encoding]::new($false))

# 生成面向用户的极简使用说明
$guideTxt = @'
PathPilot v2.0 绿色便携版 · 使用说明
====================================

1. 安装与运行
   - 请将整个 PathPilot 文件夹解压到任意固定目录（如 D:\Tools\PathPilot\），切勿直接在压缩包预览内双击运行。
   - 双击 PathPilot.exe 启动，屏幕右侧边缘即出现呼吸光波；点击系统托盘图标可切换停靠边缘、拖放默认与「开机自动启动」。
   - 所有历史记录与偏好设置保存在同级 data\ 目录中，不污染系统盘 AppData。

2. 常用交互手势（零焦点抢占）
   - 唤醒光波：鼠标轻触屏幕停靠边缘，或拖拽文件靠近屏幕边缘
   - 打开目录：左键点击任意主节点 / 左侧支脉某段 / 上方面包屑某段
   - 收藏/取消：右键点击主节点
   - 复制路径：鼠标中键点击，或在光波展开悬停时按 Ctrl + C
   - 删除单条/分组：光波内悬停在节点或支脉段上按 Delete（上游面包屑受保护防误删）
   - 清空非收藏历史：光波内按 Ctrl + A 选中全部非收藏项，再按 Delete 清空（Esc 取消）；或直接盲打 clear + Enter
   - 清理失效路径：后台自动静默清理，也可盲打 clean + Enter 立即巡检
   - 盲打搜索：展开光波后直接打英文或中文拼音（如 sjms、notes sjms、docs/design）
   - 终端直达：悬停目录直接输入 wt / pwsh / powershell / cmd + Enter；
               末尾加 ! 或空格 admin 即管理员权限（如 pwsh!、cmd!）；
               支持搜索组合如 sjms >pwsh!
   - 拖放归档：拖文件到光波边缘松手即移动/复制（按住 Ctrl 复制，Shift 移动）

3. 升级与彻底卸载
   - 保留数据升级：将新版 PathPilot.exe 与 dll 覆盖进本目录，保留 data\ 即可。
   - 零残留卸载：双击同级 uninstall.bat 清除自启项与 data\，然后直接删除整个文件夹即可。
'@
$guideTxtCrlf = ($guideTxt -replace "`r?`n", "`r`n")
[System.IO.File]::WriteAllText((Join-Path $outDir "使用说明.txt"), $guideTxtCrlf, [System.Text.UTF8Encoding]::new($false))

# 自动打包标准分发 ZIP（严格排除开发期可能残留的 data\ 目录，包含顶层 PathPilot\ 文件夹）
$distRoot = Join-Path $repoRoot "dist"
$zipName  = if ($SelfContained) { "PathPilot-v2.0.0-win-x64-standalone.zip" } else { "PathPilot-v2.0.0-win-x64.zip" }
$zipPath  = Join-Path $distRoot $zipName
$stageDir = Join-Path $env:TEMP ("PathPilot_Stage_" + [Guid]::NewGuid().ToString("N"))
$stageApp = Join-Path $stageDir "PathPilot"

try {
    New-Item -ItemType Directory -Path $stageApp -Force | Out-Null
    Get-ChildItem -Path $outDir -File | Copy-Item -Destination $stageApp -Force
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    Compress-Archive -Path $stageApp -DestinationPath $zipPath -CompressionLevel Optimal
}
finally {
    if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force -ErrorAction SilentlyContinue }
}

$exeInfo = Get-Item (Join-Path $outDir "PathPilot.exe")
$zipInfo = Get-Item $zipPath
$totalBytes = (Get-ChildItem -Path $outDir -File | Measure-Object -Property Length -Sum).Sum
Write-Host ""
Write-Host "构建完成！绿色便携目录: $outDir" -ForegroundColor Green
Write-Host ("PathPilot.exe 大小: {0:N2} MB | 便携目录总大小: {1:N2} MB" -f ($exeInfo.Length / 1MB), ($totalBytes / 1MB)) -ForegroundColor Green
Write-Host ("分发压缩包: {0} ({1:N2} MB，不含 data\)" -f $zipPath, ($zipInfo.Length / 1MB)) -ForegroundColor Cyan
Write-Host "提示：所有历史与配置保存在同级 data\ 目录，升级时只需覆盖 exe 保留 data\ 即可。" -ForegroundColor DarkGray
