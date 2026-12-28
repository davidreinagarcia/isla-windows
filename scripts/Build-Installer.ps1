param(
    [switch]$Verify,
    [switch]$PrivateBuild,
    [ValidateSet('win-x64', 'win-arm64')][string]$Runtime = 'win-x64',
    [string]$CompilerPath,
    [string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
if ($Verify) {
    $hostRuntime = 'win-' + [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
    if ($Runtime -ne $hostRuntime) { throw "Installer verification requires the matching Windows architecture ($hostRuntime)." }
}
$projectRoot = Split-Path -Parent $PSScriptRoot
$localCompiler = Join-Path $projectRoot '.tools/inno-setup/compiler/ISCC.exe'
if (!$CompilerPath) {
    $candidates = @(
        $localCompiler,
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs/Inno Setup 6/ISCC.exe')
    )
    $CompilerPath = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (!$CompilerPath -or !(Test-Path -LiteralPath $CompilerPath)) {
    throw 'Install Inno Setup 6 from https://jrsoftware.org/isdl.php, then pass -CompilerPath to ISCC.exe.'
}
$CompilerPath = [IO.Path]::GetFullPath($CompilerPath)
$installerDirectory = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $projectRoot 'dist/installer' }
$publishDirectory = Join-Path $projectRoot "artifacts/installer/publish/$Runtime"
& (Join-Path $PSScriptRoot 'Build.ps1') -SelfContained -PrivateBuild:$PrivateBuild -Runtime $Runtime -OutputDirectory $publishDirectory
[xml]$props = Get-Content -LiteralPath (Join-Path $projectRoot 'Isla.props') -Encoding UTF8
$isla = $props.Project.PropertyGroup
$version = [string]$isla.Version
if ($version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') { throw 'Isla.props: Version must be numbers, like 1.2.0.' }
& $CompilerPath /Qp "/DPublishDirectory=$publishDirectory" "/DInstallerOutputDirectory=$installerDirectory" "/DAppVersion=$version" "/DAppRuntime=$Runtime" "/DAppName=$($isla.IslaName)" "/DAppPublisher=$($isla.IslaAuthor)" "/DAppUrl=$($isla.RepositoryUrl)" (Join-Path $projectRoot 'installer/Winisland.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
$installerPath = Join-Path $installerDirectory $(if ($Runtime -eq 'win-arm64') { 'Instalar-Isla-arm64.exe' } else { 'Instalar-Isla.exe' })
if (!(Test-Path -LiteralPath $installerPath)) { throw 'Compiled installer not found.' }
$hash = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($installerPath + '.sha256', "$hash  $([IO.Path]::GetFileName($installerPath))`n")
Write-Output "Installer: $installerPath"
if ($Verify) {
    # Verify the exact self-contained payload without installing on the user's
    # computer. Installation/registry scenarios belong in a disposable VM.
    & (Join-Path $PSScriptRoot 'Invoke-Verification.ps1') -ExecutablePath (Join-Path $publishDirectory 'Winisland.exe') -OutputDirectory (Join-Path $projectRoot 'artifacts/installer-verification/payload')
}
