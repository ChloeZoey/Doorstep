<#
.SYNOPSIS
Makes the release zip from a published build (build.ps1 -Publish).
#>
param([ValidateSet('x64', 'ARM64')] [string] $Platform = 'x64')
$ErrorActionPreference = 'Stop'

$dist = Join-Path $PSScriptRoot "dist\$Platform"
if (-not (Test-Path "$dist\Doorstep.exe")) { throw 'Run .\build.ps1 -Publish first.' }
$project = Join-Path $PSScriptRoot 'src\StartMenu\StartMenu.csproj'
$version = ([xml](Get-Content $project)).SelectSingleNode('//Version').InnerText
$name = "Doorstep-$version-$($Platform.ToLowerInvariant())"
$stage = Join-Path $PSScriptRoot "obj\package\$name"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory "$stage\licenses" -Force | Out-Null

Copy-Item $dist "$stage\app" -Recurse
foreach ($file in 'install.ps1', 'uninstall.ps1', 'README.md', 'LICENSE', 'LICENSE-EXCEPTION.md', 'THIRD-PARTY-NOTICES.md') {
    Copy-Item (Join-Path $PSScriptRoot $file) $stage
}

# License texts of what's compiled in or shipped alongside, from the exact packages restored.
$assets = Get-Content (Join-Path $PSScriptRoot 'src\StartMenu\obj\project.assets.json') -Raw | ConvertFrom-Json
$root = $assets.project.restore.packagesPath
$packages = @($assets.libraries.PSObject.Properties.Name | Where-Object { $_ -match '^Microsoft\.(WindowsAppSDK|Web\.WebView2)' })
$rid = if ($Platform -eq 'ARM64') { 'win-arm64' } else { 'win-x64' }
foreach ($framework in $assets.project.frameworks.PSObject.Properties.Value) {
    $packages += $framework.downloadDependencies | Where-Object { $_.name -eq "Microsoft.NETCore.App.Runtime.NativeAOT.$rid" } |
        ForEach-Object { "$($_.name)/$(($_.version -split '[\[, ]+' | Where-Object { $_ })[0])" }
}
foreach ($package in $packages) {
    $folder = Join-Path $root $package.ToLowerInvariant()
    foreach ($text in Get-ChildItem $folder -File | Where-Object { $_.Name -match '^(license|notice|third-?party-?notices)\.(txt|md)$' }) {
        Copy-Item $text.FullName (Join-Path "$stage\licenses" "$(($package -split '/')[0])-$($text.Name)")
    }
}
$found = (Get-ChildItem "$stage\licenses").Name -join "`n"
foreach ($needed in 'Microsoft.WindowsAppSDK-', 'WebView2', 'NETCore.App.Runtime') {
    if ($found -notmatch [regex]::Escape($needed)) { throw "License text for $needed wasn't found." }
}

$zip = Join-Path $PSScriptRoot "dist\$name.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path $stage -DestinationPath $zip
Write-Host ("Packaged: {0} ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
Write-Host "SHA-256: $((Get-FileHash $zip).Hash)"
