param(
    [ValidateSet('Debug', 'Release')] [string] $Configuration = 'Debug',
    [ValidateSet('x64', 'ARM64')] [string] $Platform = 'x64',
    # Release + NativeAOT into dist\<platform>: the files the installer copies.
    [switch] $Publish,
    [switch] $Run
)
$ErrorActionPreference = 'Stop'

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -prerelease -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'Visual Studio with the C++ desktop workload is required.' }
$msbuild = Join-Path $vs 'MSBuild\Current\Bin\MSBuild.exe'
$rid = if ($Platform -eq 'ARM64') { 'win-arm64' } else { 'win-x64' }
# The NativeAOT linker step finds the C++ toolchain through vswhere.exe on PATH.
$env:PATH = "$(Split-Path $vswhere);$env:PATH"

if ($Publish) {
    $Configuration = 'Release'
    $dist = Join-Path $PSScriptRoot "dist\$Platform"
    if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }

    # The elevated hook host is native only; the app publish below builds StartHook.dll itself.
    & $msbuild "$PSScriptRoot\src\StartHookHost\StartHookHost.vcxproj" -nologo -v:minimal `
        "-p:Configuration=Release" "-p:Platform=$Platform"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    & $msbuild "$PSScriptRoot\src\StartMenu\StartMenu.csproj" -restore -nologo -v:minimal -t:Publish `
        "-p:Configuration=Release" "-p:Platform=$Platform" "-p:RuntimeIdentifier=$rid" "-p:PublishDir=$dist\"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Copy-Item "$PSScriptRoot\bin\native\$Platform\Release\StartHookHost.exe" $dist
    # Debug symbols aren't shipped.
    Get-ChildItem $dist -Filter *.pdb | Remove-Item
    $size = (Get-ChildItem $dist -Recurse | Measure-Object Length -Sum).Sum / 1MB
    Write-Host ("Published: {0}\Doorstep.exe ({1:N1} MB total)" -f $dist, $size)
    if ($Run) { Start-Process "$dist\Doorstep.exe" }
    return
}

# Full MSBuild builds the C++ hook (via the csproj's BuildNativeHook target) and the WinUI app.
& $msbuild "$PSScriptRoot\src\StartMenu\StartMenu.csproj" -restore -nologo -v:minimal `
    "-p:Configuration=$Configuration" "-p:Platform=$Platform"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $msbuild "$PSScriptRoot\src\StartHookHost\StartHookHost.vcxproj" -nologo -v:minimal `
    "-p:Configuration=$Configuration" "-p:Platform=$Platform"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$outDir = Get-ChildItem "$PSScriptRoot\src\StartMenu\bin\$Platform\$Configuration" -Recurse -Filter Doorstep.exe |
    Where-Object { $_.DirectoryName -like "*$rid*" } | Select-Object -First 1
Copy-Item "$PSScriptRoot\bin\native\$Platform\$Configuration\StartHookHost.exe" $outDir.DirectoryName
Write-Host "Built: $($outDir.FullName)"
if ($Run) { Start-Process $outDir.FullName }
