<#
.SYNOPSIS
    Completes a published app folder for distribution, and checks it.

.DESCRIPTION
    Adds LICENSE, README.md and THIRD-PARTY-NOTICES.txt, then fails unless the folder holds what a package must hold
    and nothing it must not. The notices are made from the packages that were restored, so they match their versions.
#>
param([Parameter(Mandatory)][string]$Path)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$Path = (Resolve-Path $Path).Path

# ----- Files -----

Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'README.md') $Path

# Packages of other platforms, and those that only take part in the build.
$notShipped = 'Linux|macOS|WebAssembly|FreeDesktop|X11|Avalonia\.Native$|BuildServices|ILLink|^runtime\.|^Tmds'
$packages = @{}
foreach ($project in 'App', 'SensorsHost', 'GifBakeHost') {
    $assets = Join-Path $root "src\RSS_II_RGB.$project\obj\project.assets.json"
    $json = Get-Content $assets -Raw -Encoding UTF8 | ConvertFrom-Json
    $folders = @($json.packageFolders.PSObject.Properties.Name)
    foreach ($library in $json.libraries.PSObject.Properties) {
        $id = $library.Name.Split('/')[0]
        if ($library.Value.type -ne 'package' -or $id -match $notShipped) { continue }
        $dir = $folders | ForEach-Object { Join-Path $_ $library.Value.path } | Where-Object { Test-Path $_ } | Select-Object -First 1
        if (-not $dir) { throw "The package $($library.Name) is not in $folders." }
        $packages[$library.Name] = $dir
    }
}

$text = New-Object System.Text.StringBuilder
$seen = @{} # a licence text by its content: several packages carry the same
function Add-Text([string]$Title, [string]$File) {
    $content = [IO.File]::ReadAllText($File).Trim()
    if ($seen.ContainsKey($content)) {
        [void]$text.AppendLine("$Title - the text under '$($seen[$content])'.").AppendLine()
        return
    }
    $seen[$content] = $Title
    [void]$text.AppendLine("----- $Title -----").AppendLine().AppendLine($content).AppendLine()
}

[void]$text.AppendLine('This program is distributed with the components below, each under its own licence.').AppendLine()
foreach ($name in $packages.Keys | Sort-Object) {
    $dir = $packages[$name]
    $nuspec = [xml](Get-Content (Get-ChildItem $dir -Filter *.nuspec | Select-Object -First 1).FullName -Raw -Encoding UTF8)
    $license = $nuspec.SelectSingleNode('//*[local-name()="license"]')
    $copyright = $nuspec.SelectSingleNode('//*[local-name()="copyright"]')
    if (-not $license) { throw "The package $name states no licence." }
    [void]$text.AppendLine('=' * 100).AppendLine("$name  ($($license.InnerText))")
    if ($copyright) { [void]$text.AppendLine($copyright.InnerText) }
    [void]$text.AppendLine()
    $hasLicense = $false
    foreach ($file in Get-ChildItem $dir -File | Where-Object { $_.Name -match '^(licen[sc]e|notice|copyright|third-?party-?notices)' }) {
        Add-Text "$name $($file.Name)" $file.FullName
        $hasLicense = $hasLicense -or $file.Name -match '^licen[sc]e'
    }
    if (-not $hasLicense) {
        Add-Text "$($license.InnerText) licence" (Join-Path $PSScriptRoot "licenses\$($license.InnerText).txt")
    }
}
[void]$text.AppendLine('=' * 100).AppendLine('Inter typeface').AppendLine()
Add-Text 'Inter licence' (Join-Path $PSScriptRoot 'licenses\OFL-1.1-Inter.txt')
[IO.File]::WriteAllText((Join-Path $Path 'THIRD-PARTY-NOTICES.txt'), $text.ToString(), (New-Object System.Text.UTF8Encoding $false))

# ----- Check -----

$problems = @()
foreach ($file in 'RSS_II_RGB.App.exe', 'sensorshost\RSS_II_RGB.SensorsHost.exe', 'gifbakehost\RSS_II_RGB.GifBakeHost.exe',
                  'LICENSE', 'README.md', 'THIRD-PARTY-NOTICES.txt') {
    if (-not (Test-Path (Join-Path $Path $file))) { $problems += "missing: $file" }
}
foreach ($file in Get-ChildItem $Path -Recurse -File) {
    $relative = $file.FullName.Substring($Path.Length).TrimStart('\')
    if ($file.Extension -eq '.pdb') { $problems += "symbols: $relative" }
    if ($file.Extension -in '.so', '.dylib' -or $relative -match '(^|\\)runtimes\\(?!win-x64\\|win\\)') { $problems += "another platform: $relative" }
}
if ($problems) { throw "The package is not right:`n  " + ($problems -join "`n  ") }

$size = (Get-ChildItem $Path -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Package checked: {0}, {1:N1} MB, {2} third-party components." -f $Path, ($size / 1MB), $packages.Count)
