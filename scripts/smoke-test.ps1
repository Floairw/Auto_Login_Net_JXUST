# AutoLoginNet 命令行冒烟测试
#
# 对已构建的 AutoLoginNet.App 依次执行 --status 与 --diagnose，检查退出码与诊断包是否生成。
# 这两个参数不依赖账号口令，适合无人值守；登录/注销的界面流程由 UI 测试覆盖。
#
# 前提：请在管理员会话中运行。
#   程序清单是 requireAdministrator（见 AutoLoginNet.App\app.manifest），
#   普通权限启动会被 UAC 拦截或直接失败，测到的退出码不代表命令行逻辑本身。
#
# 未纳入自动冒烟的参数：
#   --login / --logout 需要真实的校园网账号与口令，且结果依赖当时的网络与认证服务器状态，
#   无法在无人值守环境里判定，留给人工验证清单手工执行。
#
# 实现说明：每个参数都用 Start-Process -Wait -PassThru 启动，读取进程对象的 ExitCode，
# 不使用 $LASTEXITCODE（Start-Process 不设置它）。任一断言失败时脚本以 1 退出。

[CmdletBinding()]
param(
    # 被测可执行文件；默认取 Debug 的 win-x64 输出。
    [string]$ExePath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($ExePath)) {
    $ExePath = Join-Path $PSScriptRoot '..\AutoLoginNet.App\bin\Debug\net10.0-windows10.0.19041.0\win-x64\AutoLoginNet.App.exe'
}

$ExePath = [System.IO.Path]::GetFullPath($ExePath)

$failed = $false
$rows = [System.Collections.Generic.List[object]]::new()

# 往结果表里追加一行；失败时同时把整体结论置为失败。
function Add-Row {
    param(
        [string]$Argument,
        [string]$ExitCode,
        [string]$Expectation,
        [bool]$Passed,
        [string]$Note
    )

    if (-not $Passed) {
        $script:failed = $true
    }

    $script:rows.Add([pscustomobject]@{
        '参数'   = $Argument
        '退出码' = $ExitCode
        '断言'   = $Expectation
        '结果'   = $(if ($Passed) { 'PASS' } else { 'FAIL' })
        '说明'   = $Note
    })
}

# 启动一次命令行模式并返回真实退出码。
function Invoke-Cli {
    param([string]$Argument)

    $process = Start-Process -FilePath $ExePath -ArgumentList $Argument -Wait -PassThru
    return $process.ExitCode
}

# 诊断目录下 zip 文件的数量与最新一份的时间，用于对比运行前后。
function Get-ZipSnapshot {
    param([string]$Directory)

    if (-not (Test-Path -LiteralPath $Directory)) {
        return [pscustomobject]@{ Count = 0; NewestTime = $null; NewestName = $null }
    }

    $zips = @(Get-ChildItem -LiteralPath $Directory -Filter *.zip -File)
    if ($zips.Count -eq 0) {
        return [pscustomobject]@{ Count = 0; NewestTime = $null; NewestName = $null }
    }

    $newest = $zips | Sort-Object -Property LastWriteTimeUtc -Descending | Select-Object -First 1
    return [pscustomobject]@{
        Count      = $zips.Count
        NewestTime = $newest.LastWriteTimeUtc
        NewestName = $newest.Name
    }
}

$principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Warning '当前不是管理员会话：程序清单要求提升，UAC 可能拦截启动，退出码不可信。'
}

if (-not (Test-Path -LiteralPath $ExePath)) {
    Add-Row -Argument '(前置检查)' -ExitCode '-' -Expectation '可执行文件存在' -Passed $false -Note "找不到 $ExePath"
}
else {
    Write-Host "被测程序：$ExePath"

    # --status：0 表示至少一个探测可达，1 表示两个探测都不可达（程序对「没网」的正常返回）。
    try {
        $statusCode = Invoke-Cli -Argument '--status'
        $statusOk = ($statusCode -eq 0) -or ($statusCode -eq 1)
        Add-Row -Argument '--status' -ExitCode "$statusCode" -Expectation '0 或 1（1 = 两个探测均不可达）' -Passed $statusOk -Note $(if ($statusCode -eq 0) { '至少一个探测可达' } elseif ($statusCode -eq 1) { '两个探测均不可达' } else { '非预期退出码' })
    }
    catch {
        Add-Row -Argument '--status' -ExitCode '-' -Expectation '0 或 1（1 = 两个探测均不可达）' -Passed $false -Note "启动失败：$($_.Exception.Message)"
    }

    # --diagnose：要求 0，且诊断目录下新增 zip（文件数增加、最新文件时间变新）。
    # 诊断目录跟随 AppPaths：默认是 exe 所在目录下的 Diagnostics，可用 AUTOLOGIN_DATA_DIR 覆盖。
    $diagnosticsRoot = if ([string]::IsNullOrWhiteSpace($env:AUTOLOGIN_DATA_DIR)) {
        Split-Path -Parent $ExePath
    }
    else {
        $env:AUTOLOGIN_DATA_DIR
    }

    $diagnosticsDir = Join-Path $diagnosticsRoot 'Diagnostics'
    $before = Get-ZipSnapshot -Directory $diagnosticsDir

    try {
        $diagnoseCode = Invoke-Cli -Argument '--diagnose'
        $after = Get-ZipSnapshot -Directory $diagnosticsDir

        $countIncreased = $after.Count -gt $before.Count
        $timeAdvanced = ($null -ne $after.NewestTime) -and
            (($null -eq $before.NewestTime) -or ($after.NewestTime -gt $before.NewestTime))

        $diagnoseOk = ($diagnoseCode -eq 0) -and $countIncreased -and $timeAdvanced

        $note = "zip 数 $($before.Count) -> $($after.Count)"
        if ($null -ne $after.NewestName) {
            $note += "，最新 $($after.NewestName)"
        }
        if (-not $timeAdvanced) {
            $note += '，最新文件时间未更新'
        }

        Add-Row -Argument '--diagnose' -ExitCode "$diagnoseCode" -Expectation '0 且 Diagnostics 下出现新的 zip' -Passed $diagnoseOk -Note $note
    }
    catch {
        Add-Row -Argument '--diagnose' -ExitCode '-' -Expectation '0 且 Diagnostics 下出现新的 zip' -Passed $false -Note "启动失败：$($_.Exception.Message)"
    }
}

Write-Host ''
Write-Host '命令行冒烟结果：'
$rows | Format-Table -Property '参数', '退出码', '断言', '结果', '说明' -AutoSize | Out-String -Width 8192 | Write-Host

if ($failed) {
    Write-Host '结论：存在断言失败。' -ForegroundColor Red
    exit 1
}

Write-Host '结论：全部断言通过。' -ForegroundColor Green
exit 0
