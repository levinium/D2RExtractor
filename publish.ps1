<#
.SYNOPSIS
    Builds the packages a release is made of, for Windows or Linux.

.DESCRIPTION
    Everything is self-contained: nothing else has to be installed on the machine.

      Windows  D2RExtractor-win-x64-Setup.exe       the installer
               D2RExtractor-win-x64-Portable.zip    unzip anywhere and run
      Linux    D2RExtractor-linux-x64.AppImage      one file, mark as executable and run

    Beside them go the .nupkg and .json files the app updates itself from. They all have to be
    on the release.

    The portable zip has a second job: versions up to 1.1.8 update by unpacking the first .zip on
    the latest release over themselves. It must stay the only .zip on a release, and
    D2RExtractor.exe must stay at its root.

.EXAMPLE
    ./publish.ps1
    ./publish.ps1 -Runtime linux-x64
    ./publish.ps1 -SponsorUrl "https://github.com/sponsors/levinium?frequency=one-time&amount={amount}"
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'linux-x64')]
    [string] $Runtime = $(if ($IsLinux) { 'linux-x64' } else { 'win-x64' }),

    # Where the packages land: this version's only, ready to go on a release.
    [string] $OutputDirectory,

    # A folder holding the previous version's packages, to make a small update from it.
    [string] $Previous,

    # Publish without running the tests first. For a local trial build only.
    [switch] $SkipTests,

    # Where the app's heart button sends people. Unset, there is no button, so a fork cannot ship
    # one asking on someone else's behalf. An {amount} placeholder turns the ask into a picker.
    [string] $SponsorUrl,

    # Extra build properties, such as UpdateFeedUrl=http://localhost:8000/latest.json to try an
    # update out locally.
    [string[]] $Property = @()
)

$ErrorActionPreference = 'Stop'
$root   = $PSScriptRoot
$csproj = Join-Path $root 'D2RExtractor/D2RExtractor.csproj'
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root 'dist' }

$version = $Property | Where-Object { $_ -like 'Version=*' } | ForEach-Object { $_.Substring(8) }
if (-not $version) {
    $version = ([xml](Get-Content $csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
if (-not $version) { throw "No <Version> found in $csproj." }

# The build succeeds without the native library, and the result cannot open a Battle.net install.
$library = if ($Runtime -eq 'win-x64') { 'CascLib.dll' } else { 'libcasc.so' }
if (-not (Test-Path (Join-Path $root "D2RExtractor/Tools/$library"))) {
    $message = "$library is missing from D2RExtractor/Tools. Battle.net installs would not open."
    if ($SkipTests) { Write-Warning $message } else { throw $message }
}

# What the tests cover fails silently in the app, so a release never skips them.
if (-not $SkipTests) {
    dotnet test (Join-Path $root 'D2RExtractor.sln') -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed; not publishing.' }
}

Write-Host "Publishing D2RExtractor $version for $Runtime"
$staging = Join-Path $root "D2RExtractor/bin/publish/$Runtime"
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }

if ($SponsorUrl) { $Property += "SponsorUrl=$SponsorUrl" }
# Quoted values, because a URL may hold a character MSBuild splits properties on.
$properties = @($Property | ForEach-Object { $name, $value = $_ -split '=', 2; "-p:$name=`"$value`"" })

dotnet publish $csproj -c Release -p:Platform=x64 -r $Runtime --self-contained true -p:DebugType=none -o $staging --nologo @properties
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

$windows = $Runtime -eq 'win-x64'
$packing = Join-Path $root "D2RExtractor/bin/pack/$Runtime"
if (Test-Path $packing) { Remove-Item $packing -Recurse -Force }
New-Item -ItemType Directory -Force $packing, $OutputDirectory | Out-Null
if ($Previous -and (Test-Path $Previous)) { Copy-Item (Join-Path $Previous '*') $packing }

$pack = @(
    $(if ($windows) { '[win]' } else { '[linux]' }), 'pack'
    '--packId', 'D2RExtractor', '--packVersion', $version, '--packDir', $staging
    '--mainExe', $(if ($windows) { 'D2RExtractor.exe' } else { 'D2RExtractor' })
    # The title also names the launcher at the root of the portable zip; see the note above.
    '--packTitle', 'D2RExtractor', '--packAuthors', 'levinium'
    '--icon', (Join-Path $root $(if ($windows) { 'D2RExtractor/Assets/app.ico' } else { 'assets/d2rextractor.png' }))
    '--channel', $Runtime, '--runtime', $Runtime, '-o', $packing
)
if (-not $windows) { $pack += '--categories', 'Game;Utility' }

Push-Location $root
try {
    dotnet tool restore | Out-Null
    dotnet vpk @pack
    if ($LASTEXITCODE -ne 0) { throw 'Packing failed.' }
}
finally { Pop-Location }

if ($windows) {
    $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $packing 'D2RExtractor-win-x64-Portable.zip'))
    try { $names = $zip.Entries.FullName } finally { $zip.Dispose() }
    foreach ($needed in 'D2RExtractor.exe', 'Update.exe', 'current/D2RExtractor.exe', 'current/CascLib.dll') {
        if ($needed -notin $names) { throw "$needed is missing from the portable zip, so 1.1.8 could not update to it." }
    }
}

# The list the app reads, cut down to this version: each release describes only its own files.
$feed = Get-Content (Join-Path $packing "releases.$Runtime.json") -Raw | ConvertFrom-Json
$feed.Assets = @($feed.Assets | Where-Object Version -eq $version)
$feed | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $OutputDirectory "releases.$Runtime.json") -Encoding utf8NoBOM
(Get-Content (Join-Path $packing "assets.$Runtime.json") -Raw | ConvertFrom-Json).RelativeFileName |
    ForEach-Object { Copy-Item (Join-Path $packing $_) $OutputDirectory }

Get-ChildItem $OutputDirectory -File | ForEach-Object { '{0,8:N1} MB  {1}' -f ($_.Length / 1MB), $_.Name }
