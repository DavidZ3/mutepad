<#
.SYNOPSIS
  Write winget manifests (schema 1.6.0) for a MutePad release MSI.

.DESCRIPTION
  Reads the ProductCode from the MSI, hashes it, and writes the three manifest files to
  packaging/winget/manifests/d/DavidZ3/MutePad/<version>/, the layout microsoft/winget-pkgs
  uses. winget installs from InstallerUrl, so the release asset must be publicly downloadable
  before the manifests can be submitted there.

.EXAMPLE
  ./New-WingetManifest.ps1 -Version 2.0.0 -Msi ./MutePad-2.0.0.msi
#>
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Msi,
    [string]$Repo = 'DavidZ3/mutepad'
)
$ErrorActionPreference = 'Stop'

$id = 'DavidZ3.MutePad'
$msiPath = (Resolve-Path $Msi).Path
$url = "https://github.com/$Repo/releases/download/v$Version/MutePad-$Version.msi"
$sha = (Get-FileHash $msiPath -Algorithm SHA256).Hash.ToUpperInvariant()

# ProductCode from the MSI's Property table
$installer = New-Object -ComObject WindowsInstaller.Installer
$db = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @($msiPath, 0))
$view = $db.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $db, @("SELECT Value FROM Property WHERE Property='ProductCode'"))
$view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null) | Out-Null
$record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
$productCode = $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, 1)
$view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null) | Out-Null
[System.Runtime.InteropServices.Marshal]::ReleaseComObject($db) | Out-Null

$dir = Join-Path $PSScriptRoot "manifests/d/DavidZ3/MutePad/$Version"
New-Item -ItemType Directory -Force $dir | Out-Null
$utf8 = New-Object System.Text.UTF8Encoding($false)

[IO.File]::WriteAllText((Join-Path $dir "$id.yaml"), @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.1.6.0.schema.json
PackageIdentifier: $id
PackageVersion: $Version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: 1.6.0
"@, $utf8)

[IO.File]::WriteAllText((Join-Path $dir "$id.installer.yaml"), @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.1.6.0.schema.json
PackageIdentifier: $id
PackageVersion: $Version
MinimumOSVersion: 10.0.17763.0
InstallerType: msi
Scope: user
UpgradeBehavior: install
Dependencies:
  PackageDependencies:
    - PackageIdentifier: Microsoft.DotNet.DesktopRuntime.8
Installers:
  - Architecture: x64
    InstallerUrl: $url
    InstallerSha256: $sha
    ProductCode: '$productCode'
ManifestType: installer
ManifestVersion: 1.6.0
"@, $utf8)

[IO.File]::WriteAllText((Join-Path $dir "$id.locale.en-US.yaml"), @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.1.6.0.schema.json
PackageIdentifier: $id
PackageVersion: $Version
PackageLocale: en-US
Publisher: DavidZ3
PublisherUrl: https://github.com/DavidZ3
PackageName: MutePad
PackageUrl: https://github.com/$Repo
License: Proprietary
ShortDescription: Tray app for the MutePad desk mute button and mic mute indicator.
Description: |-
  MutePad pairs a Waveshare ESP32-S3-Touch-LCD-1.28 round touchscreen with this tray app. Tap the
  pad to mute or unmute your microphone in Windows; the pad always shows the real mute state, a
  live input level ring and which mic it controls, and can be updated from the tray.
Tags:
  - microphone
  - mute
  - esp32
  - tray
ReleaseNotesUrl: https://github.com/$Repo/releases/tag/v$Version
ManifestType: defaultLocale
ManifestVersion: 1.6.0
"@, $utf8)

"Wrote manifests for $id $Version to $dir"
"  ProductCode: $productCode"
"  SHA256:      $sha"
