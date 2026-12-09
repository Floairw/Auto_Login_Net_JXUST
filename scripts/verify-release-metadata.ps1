# AutoLoginNet 版本文档一致性校验
#
# 比较三处来源，任一不一致即以退出码 1 结束，供 CI 的「校验版本文档一致性」步骤使用：
#   1. AutoLoginNet.App/AutoLoginNet.App.csproj 的 <Version>：版本号的唯一来源；
#   2. docs/DEPLOYMENT.md 中「当前为 `x.y.z.w`」声明的版本号；
#   3. 测试源码里的实际用例数，与 README.md、docs/DEPLOYMENT.md 写的「N 个用例」。
#
# 用例数算法：普通 [TestMethod] 记 1 个；带 [DataRow] 的测试方法按数据行数计（不再额外计基础用例），
# 例如 3 个 [DataRow] 的方法记 3 个用例。算法只读源码特性，不构建、不运行测试；
# 若将来改用 DynamicData 或继承来的测试方法，需要同步调整这里。
#
# 本地运行：pwsh -NoProfile -File .\scripts\verify-release-metadata.ps1

[CmdletBinding()]
param(
    # 仓库根目录；默认取脚本所在目录的上一级。
    [string]$RepoRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $RepoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
}
else {
    $RepoRoot = [System.IO.Path]::GetFullPath($RepoRoot)
}

$failures = [System.Collections.Generic.List[string]]::new()

# 记录一条比较结果：通过就打印，失败就留到结尾统一报告。
function Compare-Metadata {
    param(
        [Parameter(Mandatory)][string]$Description,
        [Parameter(Mandatory)][string]$Expected,
        [Parameter(Mandatory)][string]$Actual
    )

    if ($Expected -ceq $Actual) {
        Write-Host ("[通过] {0}：{1}" -f $Description, $Actual)
        return
    }

    $failures.Add(("{0}：期望 {1}，实际 {2}" -f $Description, $Expected, $Actual))
    Write-Host ("[失败] {0}：期望 {1}，实际 {2}" -f $Description, $Expected, $Actual) -ForegroundColor Red
}

$csprojPath = Join-Path $RepoRoot 'AutoLoginNet.App/AutoLoginNet.App.csproj'
$deploymentPath = Join-Path $RepoRoot 'docs/DEPLOYMENT.md'
$readmePath = Join-Path $RepoRoot 'README.md'
$testProjectDir = Join-Path $RepoRoot 'AutoLoginNet.Tests'

foreach ($path in @($csprojPath, $deploymentPath, $readmePath)) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "找不到待校验的文件：$path"
    }
}

if (-not (Test-Path -LiteralPath $testProjectDir -PathType Container)) {
    throw "找不到测试项目目录：$testProjectDir"
}

# 1. 应用工程里的版本号：唯一来源。
$csproj = [xml](Get-Content -LiteralPath $csprojPath -Raw -Encoding utf8)
$declaredVersion = @(
    $csproj.Project.PropertyGroup | ForEach-Object { $_.Version } |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
) | Select-Object -First 1

if ([string]::IsNullOrWhiteSpace($declaredVersion)) {
    throw 'AutoLoginNet.App.csproj 中没有 <Version>，无法校验版本一致性。'
}

# 2. 部署文档声明的当前版本。
$deploymentText = Get-Content -LiteralPath $deploymentPath -Raw -Encoding utf8
$readmeText = Get-Content -LiteralPath $readmePath -Raw -Encoding utf8

$versionMatch = [regex]::Match($deploymentText, '当前为\s*`(?<version>[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+(?:\.dev)?)`')
if (-not $versionMatch.Success) {
    throw 'docs/DEPLOYMENT.md 中找不到版本声明，格式应为「当前为 `x.y.z.w`」。'
}

Compare-Metadata -Description 'csproj <Version> 与 DEPLOYMENT.md 版本号' -Expected $declaredVersion -Actual $versionMatch.Groups['version'].Value

# 3. 测试源码里的实际用例数：特性块里带 [DataRow] 的方法按行数计，其余记 1。
$testSources = @(
    Get-ChildItem -LiteralPath $testProjectDir -Recurse -File -Filter '*.cs' |
        Where-Object { $_.FullName -notmatch '[\\/](obj|bin)[\\/]' }
)

if ($testSources.Count -eq 0) {
    throw 'AutoLoginNet.Tests 下没有找到 .cs 源文件，无法统计用例数。'
}

# 逐行识别特性块：DataRow 的参数里可能含 ] 或引号，不能用整块正则去切。
$methodSignature = '^\s*(public|private|internal|protected)\s+[^{;]*\('
$testMethodCount = 0
$caseCount = 0
foreach ($source in $testSources) {
    $pendingTestMethod = $false
    $dataRowCount = 0
    foreach ($line in (Get-Content -LiteralPath $source.FullName -Encoding utf8)) {
        $trimmed = $line.Trim()
        if ($trimmed -match '^\[TestMethod\]') {
            $pendingTestMethod = $true
            $dataRowCount = 0
            continue
        }

        if ($pendingTestMethod -and $trimmed -match '^\[DataRow\(') {
            $dataRowCount++
            continue
        }

        if ($pendingTestMethod -and $line -match $methodSignature) {
            $testMethodCount++
            $caseCount += [Math]::Max(1, $dataRowCount)
            $pendingTestMethod = $false
            $dataRowCount = 0
        }
    }
}

if ($testMethodCount -eq 0) {
    throw '测试源码中没有识别到 [TestMethod]，无法统计用例数。'
}

# 4. 两个文档声明的用例数都必须等于源码实际用例数。
$readmeCountMatch = [regex]::Match($readmeText, '(?<count>[0-9]+)\s*个用例')
$deploymentCountMatch = [regex]::Match($deploymentText, '(?<count>[0-9]+)\s*个用例')

if (-not $readmeCountMatch.Success) {
    throw 'README.md 中找不到「N 个用例」。'
}

if (-not $deploymentCountMatch.Success) {
    throw 'docs/DEPLOYMENT.md 中找不到「N 个用例」。'
}

Compare-Metadata -Description 'README.md 用例数与测试源码实际用例数' -Expected "$caseCount" -Actual $readmeCountMatch.Groups['count'].Value
Compare-Metadata -Description 'DEPLOYMENT.md 用例数与测试源码实际用例数' -Expected "$caseCount" -Actual $deploymentCountMatch.Groups['count'].Value

if ($failures.Count -gt 0) {
    Write-Host ''
    Write-Host '版本文档一致性校验未通过：' -ForegroundColor Red
    foreach ($failure in $failures) {
        Write-Host ("  - {0}" -f $failure)
    }

    exit 1
}

Write-Host ''
Write-Host ("版本文档一致性校验通过：版本 {0}，用例 {1} 个（测试方法 {2} 个）。" -f $declaredVersion, $caseCount, $testMethodCount)
exit 0
