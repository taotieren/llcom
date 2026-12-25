#!/usr/bin/env pwsh
#Requires -Version 5.1
<#
.SYNOPSIS
    Build the per-user Windows NSIS installer for llcom.Arc (win-x64 / win-arm64).

.DESCRIPTION
    Requires NSIS 3.x (makensis). If makensis is not on PATH, the script installs
    NSIS via Chocolatey (choco install nsis -y), as available on windows-latest.
    The installer defaults to %LOCALAPPDATA%\Programs\llcom, makes the install
    directory read-only so llcom.Arc routes settings/logs/user scripts to
    %LOCALAPPDATA%\llcom, registers Start Menu/Desktop shortcuts and an
    "Apps & features" uninstall entry, and never deletes user data on uninstall.
#>
[CmdletBinding()]
param(
    [string]$Rid = '',
    [string]$DistDir = '',
    [string]$OutDir = '',
    [string]$Version = '',
    [string]$NsisExe = ''
)

$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($Rid)) {
    $Rid = if (-not [string]::IsNullOrWhiteSpace($env:RID)) { $env:RID } else { 'win-x64' }
}
if ($Rid -notin @('win-x64', 'win-arm64')) {
    throw "Unsupported Windows RID: $Rid (expected win-x64|win-arm64)"
}
$Arch = if ($Rid -eq 'win-arm64') { 'arm64' } else { 'x64' }
$ExpectedPeMachine = if ($Rid -eq 'win-arm64') { [uint16]0xAA64 } else { [uint16]0x8664 }

if ([string]::IsNullOrWhiteSpace($DistDir)) {
    $DistDir = if (-not [string]::IsNullOrWhiteSpace($env:DIST_DIR)) { $env:DIST_DIR } else { Join-Path $RepoRoot 'dist/llcom' }
}
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = if (-not [string]::IsNullOrWhiteSpace($env:OUT_DIR)) { $env:OUT_DIR } else { Join-Path $RepoRoot 'temp' }
}
if ([string]::IsNullOrWhiteSpace($Version)) {
    if (-not [string]::IsNullOrWhiteSpace($env:VERSION)) {
        $Version = $env:VERSION
    } else {
        $csproj = Join-Path $RepoRoot 'llcom.Arc/llcom.Arc.csproj'
        $versionMatch = Select-String -LiteralPath $csproj -Pattern '<Version>([^<]+)</Version>'
        if (-not $versionMatch) { throw "Unable to read <Version> from $csproj" }
        $Version = $versionMatch.Matches[0].Groups[1].Value
    }
}
if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(\.[0-9]+)?(-[A-Za-z0-9.]+)?$') {
    throw "Invalid VERSION: $Version"
}

$CsprojPath = Join-Path $RepoRoot 'llcom.Arc/llcom.Arc.csproj'
$LibUsbMatch = Select-String -LiteralPath $CsprojPath -Pattern '<PackageReference Include="LibUsbDotNet" Version="([^"]+)"'
if (-not $LibUsbMatch) { throw 'Unable to read LibUsbDotNet version from csproj' }
$LibUsbVersion = $LibUsbMatch.Matches[0].Groups[1].Value

function Find-Makensis {
    param([string]$Explicit)
    if (-not [string]::IsNullOrWhiteSpace($Explicit)) {
        if (Test-Path -LiteralPath $Explicit -PathType Leaf) { return (Resolve-Path -LiteralPath $Explicit).Path }
        $cmd = Get-Command $Explicit -ErrorAction SilentlyContinue
        if ($cmd) { return $cmd.Source }
        throw "makensis not found at '$Explicit'."
    }
    $cmd = Get-Command makensis -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($candidate in @(
        "${env:ProgramFiles(x86)}\NSIS\makensis.exe",
        "$env:ProgramFiles\NSIS\makensis.exe",
        "$env:ChocolateyInstall\bin\makensis.exe"
    )) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            return $candidate
        }
    }
    return $null
}

$Makensis = Find-Makensis $NsisExe
if (-not $Makensis) {
    if (-not (Get-Command choco -ErrorAction SilentlyContinue)) {
        throw 'NSIS (makensis) is not installed and Chocolatey is unavailable; install NSIS 3.x.'
    }
    & choco install nsis -y --no-progress
    if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne 3010) {
        throw "choco install nsis failed with exit code $LASTEXITCODE"
    }
    $Makensis = Find-Makensis ''
    if (-not $Makensis) { throw 'makensis still not found after choco install nsis -y.' }
}

function Assert-PeMachine {
    param([string]$Path, [uint16]$Expected)
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    if ($bytes.Length -lt 0x40 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) {
        throw "Not a PE executable: $Path"
    }
    $peOffset = [BitConverter]::ToInt32($bytes, 0x3C)
    if ($peOffset -lt 0 -or $peOffset + 6 -gt $bytes.Length) {
        throw "Invalid PE header offset in: $Path"
    }
    $machine = [BitConverter]::ToUInt16($bytes, $peOffset + 4)
    if ($machine -ne $Expected) {
        throw "Architecture mismatch in $Path (PE machine 0x$('{0:X4}' -f $machine), expected 0x$('{0:X4}' -f $Expected) for $Rid)"
    }
}

$ExePath = Join-Path $DistDir 'llcom.exe'
if (-not (Test-Path -LiteralPath $ExePath -PathType Leaf)) {
    throw "Missing published executable: $ExePath (run scripts/publish-arc.sh with RID=$Rid first)"
}
Assert-PeMachine -Path $ExePath -Expected $ExpectedPeMachine

$Work = Join-Path ([System.IO.Path]::GetTempPath()) ("llcom-nsis-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $Work -Force | Out-Null
try {
    $Payload = Join-Path $Work 'payload'
    New-Item -ItemType Directory -Path $Payload -Force | Out-Null
    Get-ChildItem -LiteralPath $DistDir -Force | Copy-Item -Destination $Payload -Recurse -Force

    # 移除 Windows 安装器不需要的跨平台元数据与跨平台可执行文件。
    foreach ($relative in @(
        'llcom.desktop', 'llcom.metainfo.xml', 'llcom.icns',
        'icons/llcom.icns', 'llcom'
    )) {
        $target = Join-Path $Payload $relative
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force -Recurse }
    }
    $IconsDir = Join-Path $Payload 'icons'
    if (Test-Path -LiteralPath $IconsDir -PathType Container) {
        Get-ChildItem -LiteralPath $IconsDir -Filter '*.png' -File | Remove-Item -Force
    }

    $SettingsPollution = @(Get-ChildItem -LiteralPath $Payload -Filter 'settings.json*' -Force -ErrorAction SilentlyContinue)
    if ($SettingsPollution.Count -gt 0) {
        throw 'Publish payload contains runtime settings.json*; run --check with LLCOM_PROFILE_PATH.'
    }

    # Windows 原生 libusb 严格按目标 RID 从 NuGet runtimes 取得，验证架构后放入安装目录。
    $NugetCache = if (-not [string]::IsNullOrWhiteSpace($env:NUGET_PACKAGES)) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' }
    $LibUsbSrc = Join-Path $NugetCache "libusbdotnet/$LibUsbVersion/runtimes/$Rid/native/libusb-1.0.dll"
    if (-not (Test-Path -LiteralPath $LibUsbSrc -PathType Leaf)) {
        throw "Missing $Rid libusb-1.0.dll (restore LibUsbDotNet $LibUsbVersion for $Rid or set NUGET_PACKAGES)"
    }
    $LibUsbDst = Join-Path $Payload 'libusb-1.0.dll'
    Copy-Item -LiteralPath $LibUsbSrc -Destination $LibUsbDst -Force
    Assert-PeMachine -Path $LibUsbDst -Expected $ExpectedPeMachine

    # U+53CD U+9988 U+7F51 U+5740 ".txt" = "反馈网址.txt"; keep this script pure ASCII for Windows PowerShell 5.1.
    $FeedbackFile = -join ([char[]]@(0x53CD, 0x9988, 0x7F51, 0x5740, 0x002E, 0x0074, 0x0078, 0x0074))
    $Required = @(
        'llcom.exe', 'libusb-1.0.dll', 'LICENSE', 'THIRD-PARTY-NOTICES.txt', $FeedbackFile,
        'icons/llcom.ico', 'core_script/head.lua', 'Languages/en-US.json', 'Languages/zh-CN.json'
    )
    foreach ($relative in $Required) {
        if (-not (Test-Path -LiteralPath (Join-Path $Payload $relative) -PathType Leaf)) {
            throw "Missing required payload file: $relative"
        }
    }

    $PayloadBytes = (Get-ChildItem -LiteralPath $Payload -Recurse -File | Measure-Object -Property Length -Sum).Sum
    $EstimatedSize = [math]::Max(1, [int][math]::Ceiling($PayloadBytes / 1KB))
    $VersionParts = $Version -split '\.'
    $ViVersion = (($VersionParts + @('0', '0', '0', '0'))[0..3]) -join '.'

    New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
    $InstallerName = "llcom_arc_win_${Arch}.exe"
    $InstallerPath = Join-Path $OutDir $InstallerName
    if (Test-Path -LiteralPath $InstallerPath) { Remove-Item -LiteralPath $InstallerPath -Force }

    $NsiPath = Join-Path $Work 'llcom.nsi'
    $Nsi = @'
!include "MUI2.nsh"

Name "LLCOM"
OutFile "__OUTFILE__"
InstallDir "$LOCALAPPDATA\Programs\llcom"
InstallDirRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\LLCOM" "InstallLocation"
RequestExecutionLevel user
SetCompressor /SOLID lzma

VIProductVersion "__VIVERSION__"
VIAddVersionKey "ProductName" "LLCOM"
VIAddVersionKey "FileDescription" "LLCOM - Debug serial port with Lua scripts"
VIAddVersionKey "FileVersion" "__VERSION__"
VIAddVersionKey "ProductVersion" "__VERSION__"
VIAddVersionKey "LegalCopyright" "chenxuu"

!define UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\LLCOM"

!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Section "Install" SecInstall
  SetShellVarContext current
  SetOutPath "$INSTDIR"
  File /r "__PAYLOAD__\*"

  CreateDirectory "$SMPROGRAMS\LLCOM"
  CreateShortcut "$SMPROGRAMS\LLCOM\LLCOM.lnk" "$INSTDIR\llcom.exe" "" "$INSTDIR\icons\llcom.ico"
  CreateShortcut "$SMPROGRAMS\LLCOM\Uninstall LLCOM.lnk" "$INSTDIR\uninstall.exe" "" "$INSTDIR\icons\llcom.ico"
  CreateShortcut "$DESKTOP\LLCOM.lnk" "$INSTDIR\llcom.exe" "" "$INSTDIR\icons\llcom.ico"

  WriteRegStr HKCU "${UNINSTKEY}" "DisplayName" "LLCOM"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayVersion" "__VERSION__"
  WriteRegStr HKCU "${UNINSTKEY}" "Publisher" "chenxuu"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayIcon" "$INSTDIR\icons\llcom.ico"
  WriteRegStr HKCU "${UNINSTKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTKEY}" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegStr HKCU "${UNINSTKEY}" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoRepair" 1
  WriteRegDWORD HKCU "${UNINSTKEY}" "EstimatedSize" __ESTIMATED_SIZE__

  WriteUninstaller "$INSTDIR\uninstall.exe"

  ; 将安装目录设为只读（拒绝 Users 写入，含创建文件/子目录），
  ; 使 llcom.Arc 通过 ProfilePath 把 settings.json/日志/用户脚本分流到 %LOCALAPPDATA%\llcom。
  nsExec::ExecToLog 'icacls "$INSTDIR" /deny *S-1-5-32-545:(OI)(CI)(W)'
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  ; 先移除拒绝写入的 ACL 以便清理安装目录；不删除 %LOCALAPPDATA%\llcom 用户配置。
  nsExec::ExecToLog 'icacls "$INSTDIR" /remove:d *S-1-5-32-545 /t'

  Delete "$SMPROGRAMS\LLCOM\LLCOM.lnk"
  Delete "$SMPROGRAMS\LLCOM\Uninstall LLCOM.lnk"
  Delete "$DESKTOP\LLCOM.lnk"
  RMDir "$SMPROGRAMS\LLCOM"
  DeleteRegKey HKCU "${UNINSTKEY}"

  Delete "$INSTDIR\uninstall.exe"
  SetOutPath "$TEMP"
  RMDir /r "$INSTDIR"
SectionEnd
'@
    $Nsi = $Nsi.Replace('__OUTFILE__', $InstallerPath.Replace('\', '/'))
    $Nsi = $Nsi.Replace('__PAYLOAD__', $Payload.Replace('\', '/'))
    $Nsi = $Nsi.Replace('__VIVERSION__', $ViVersion)
    $Nsi = $Nsi.Replace('__VERSION__', $Version)
    $Nsi = $Nsi.Replace('__ESTIMATED_SIZE__', "$EstimatedSize")
    # NSIS 3 recognizes UTF-8 BOM; avoid ANSI codepage ambiguity on Windows PowerShell 5.1.
    $Utf8Bom = New-Object System.Text.UTF8Encoding -ArgumentList $true
    [System.IO.File]::WriteAllText($NsiPath, $Nsi, $Utf8Bom)

    & $Makensis "/NOCD" $NsiPath
    if ($LASTEXITCODE -ne 0) {
        throw "makensis failed with exit code $LASTEXITCODE"
    }
    if (-not (Test-Path -LiteralPath $InstallerPath -PathType Leaf)) {
        throw "NSIS did not produce expected installer: $InstallerPath"
    }
    Write-Host "Package Windows installer: $InstallerPath"
} finally {
    Remove-Item -LiteralPath $Work -Force -Recurse -ErrorAction SilentlyContinue
}
