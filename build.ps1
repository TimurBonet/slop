<#
.SYNOPSIS
Проверяет код и собирает установщик dist\SLOP-Setup-<версия>.exe.

.PARAMETER SkipTests
Не запускать модульные тесты.

.PARAMETER ArtifactsFolder
Папка для промежуточных файлов сборки.
#>
param(
    [switch]$SkipTests,
    [string]$ArtifactsFolder = (Join-Path $PSScriptRoot 'artifacts')
)

$ErrorActionPreference = 'Stop'
$appProject = Join-Path $PSScriptRoot 'src\Slop.App\Slop.App.csproj'
$testProject = Join-Path $PSScriptRoot 'tests\Slop.Core.Tests\Slop.Core.Tests.csproj'
$publishFolder = Join-Path $ArtifactsFolder 'setup'
$outputFolder = Join-Path $PSScriptRoot 'dist'

function Invoke-Tool([string]$Tool, [string[]]$Arguments) {
    & $Tool @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Tool завершился с кодом $LASTEXITCODE"
    }
}

if (-not $SkipTests) {
    Invoke-Tool dotnet @('test', $testProject, '--artifacts-path', $ArtifactsFolder)
}

if (Test-Path $publishFolder) {
    Remove-Item $publishFolder -Recurse -Force
}

# .NET кладётся внутрь, поэтому на компьютере пользователя его устанавливать не нужно.
Invoke-Tool dotnet @(
    'publish', $appProject,
    '--configuration', 'Release',
    '--runtime', 'win-x64',
    '--self-contained', 'true',
    '--artifacts-path', $ArtifactsFolder,
    '--output', $publishFolder,
    '-p:PublishReadyToRun=true',
    '-p:DebugType=none')

$packages = (dotnet nuget locals global-packages --list) -replace '^global-packages:\s*', ''
$innoVersion = ([xml](Get-Content $appProject)).SelectSingleNode("//PackageDownload[@Include='Tools.InnoSetup']").Version.Trim('[', ']')
$compiler = Join-Path $packages "tools.innosetup\$innoVersion\tools\ISCC.exe"
$version = ([xml](Get-Content (Join-Path $PSScriptRoot 'Directory.Build.props'))).Project.PropertyGroup.Version
Invoke-Tool $compiler @(
    '/Qp',
    "/DAppVersion=$version",
    "/DSourceFolder=$publishFolder",
    "/DOutputFolder=$outputFolder",
    (Join-Path $PSScriptRoot 'installer\Slop.iss'))

Get-Item (Join-Path $outputFolder "SLOP-Setup-$version.exe")
