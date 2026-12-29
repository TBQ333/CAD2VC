[CmdletBinding()]
param([string] $InstallRoot, [string] $CommandDirectory, [switch] $PlanOnly)
$ErrorActionPreference = 'Stop'
$version = '@VC_VERSION@'
$edition = '@EDITION@'
$utf8 = [Text.UTF8Encoding]::new($false)
function Assert-Local([string] $Path) {
    if ($Path -notmatch '^[A-Za-z]:[\\/]') { throw 'Choose an absolute path on a local drive.' }
    $full = [IO.Path]::GetFullPath($Path)
    $root = [IO.Path]::GetPathRoot($full)
    $cursor = $root
    foreach ($bit in ($full.Substring($root.Length) -split '[\\/]+')) {
        if ($bit -eq '') { continue }
        if ($bit -match '[:*?"<>|]' -or $bit -match '[. ]$') { throw 'Unsafe path component.' }
        if (($bit -split '\.')[0] -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$') { throw 'Reserved device name.' }
        $cursor = Join-Path $cursor $bit
        $item = Get-Item -LiteralPath $cursor -Force -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Symbolic links, junctions and other reparse points are not supported.'
        }
    }
    return $full.TrimEnd('\','/')
}
function Under([string] $Child,[string] $Parent) {
    return ($Child -ceq $Parent -or ($Child+'\').StartsWith($Parent+'\', [StringComparison]::OrdinalIgnoreCase))
}
function FileHash([string] $Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
function VerifyFile([string] $Path,$Row) {
    $full = Assert-Local $Path
    $info = Get-Item -LiteralPath $full
    if ($info.PSIsContainer -or $info.Length -ne $Row.bytes -or (FileHash $full) -cne $Row.sha256) {
        throw 'A package member did not match its manifest.'
    }
}
function FilesVerify([string] $Base,$Records) {
    foreach ($row in $Records) {
        VerifyFile (Join-Path $Base $row.path.Replace('/','\')) $row
    }
}
$base = Assert-Local $PSScriptRoot
$manifestPath = Assert-Local (Join-Path $base 'manifest.json')
$manifest = [IO.File]::ReadAllText($manifestPath,$utf8) | ConvertFrom-Json
if ($manifest.schema -cne 'cad2vc-portable.v1' -or $manifest.vcVersion -cne $version -or
    $manifest.edition -cne $edition) { throw 'Package and installer identity differ.' }
$fingerprint = FileHash $manifestPath
if ([bool]$InstallRoot -ne [bool]$CommandDirectory) { throw 'Specify both custom directories or neither.' }
if (-not $InstallRoot) {
    $local = [Environment]::GetFolderPath('LocalApplicationData')
    $docs = [Environment]::GetFolderPath('MyDocuments')
    $InstallRoot = Join-Path $local "CAD2VC\$version\$($fingerprint.Substring(0,16))"
    $CommandDirectory = Join-Path $docs "Visual Components\$version\My Commands\Python 3"
}
$dst = Assert-Local $InstallRoot
$commands = Assert-Local $CommandDirectory
foreach ($pair in @(@($base,$dst),@($base,$commands),@($dst,$commands))) {
    if ((Under $pair[0] $pair[1]) -or (Under $pair[1] $pair[0])) { throw 'Package, install and command directories must be separate.' }
}
$launcher = Assert-Local (Join-Path $commands 'cmd_CAD2VC.py')
$runtimePaths = @('__init__.py','blueprint.py','cmd_CAD2VC.py','engine_runner.py','geometry_host.py',
                  'icon_cad2vc.svg','parametric.py','placement.py','scheduler.py','session.py','vc_host.py','winui.py','bin/CAD2VC.exe')
$expected = @($runtimePaths | ForEach-Object {'vc_plugin/'+$_})
if ($edition -ceq 'Full') { $expected += 'vc_plugin/cache/prebuilt_topview.sqlite' }
$approved = $expected + @('README_INSTALL.md','Install-CAD2VC.ps1',
 'notices/DotNet-LICENSE.txt','notices/DotNet-THIRD-PARTY-NOTICES.txt','notices/ACadSharp-LICENSE.txt')
$seen = @{}
foreach ($row in $manifest.files) {
    if ($row.path -cnotin $approved -or $seen.ContainsKey($row.path) -or
        $row.sha256 -cnotmatch '^[0-9a-f]{64}$' -or $row.bytes -lt 1 -or $row.bytes -gt 110000000) {
        throw 'Unexpected or duplicate manifest member.'
    }
    $seen[$row.path] = $true
}
if ($seen.Count -ne $approved.Count) { throw 'Incomplete manifest.' }
$records = @($manifest.files | Where-Object { $_.path -cin $expected })
FilesVerify $base $manifest.files
if ($PlanOnly) {
    Write-Output "PLAN_OK VC=$version edition=$edition scope=explicit-or-known-folders"
    return
}
$installed = Join-Path $dst 'vc_plugin'
$rootLiteral = ConvertTo-Json -InputObject $installed -Compress
$launcherText = "# CAD2VC managed launcher for VC $version, package $fingerprint" + [Environment]::NewLine +
    "from pathlib import Path" + [Environment]::NewLine +
    "CAD2VC_PLUGIN_ROOT = $rootLiteral" + [Environment]::NewLine +
    "entry = Path(CAD2VC_PLUGIN_ROOT) / 'cmd_CAD2VC.py'" + [Environment]::NewLine +
    "exec(compile(entry.read_bytes(), str(entry), 'exec'))" + [Environment]::NewLine
if (Test-Path -LiteralPath $launcher -ErrorAction Stop) {
    if (-not [IO.File]::Exists($launcher) -or [IO.File]::ReadAllText($launcher,$utf8) -cne $launcherText) {
        throw 'A different command already exists. Preserve it; move that command aside yourself before switching packages.'
    }
}
if (Test-Path -LiteralPath $dst) {
    $receipt = Assert-Local (Join-Path $dst 'package-manifest.json')
    if (-not [IO.File]::Exists($receipt) -or (FileHash $receipt) -cne $fingerprint) {
        throw 'The existing installation directory is not this exact package; it will not be overwritten.'
    }
    FilesVerify $dst $records
} else {
    $parent = [IO.Path]::GetDirectoryName($dst)
    [IO.Directory]::CreateDirectory($parent) | Out-Null
    $stage = Assert-Local (Join-Path $parent ('.cad2vc-package-'+[guid]::NewGuid().ToString('N')))
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    # Publish by non-overwriting same-volume rename. On an unexpected I/O
    # error retain the new staging folder; never recursively delete a tree.
    foreach ($row in $records) {
        $relative = $row.path.Replace('/','\')
        $to = Join-Path $stage $relative
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($to)) | Out-Null
        [IO.File]::Copy((Join-Path $base $relative),$to)
    }
    FilesVerify $stage $records
    [IO.File]::Copy($manifestPath,(Join-Path $stage 'package-manifest.json'))
    [IO.Directory]::Move($stage,$dst)
}
if (-not [IO.File]::Exists($launcher)) {
    [IO.Directory]::CreateDirectory($commands) | Out-Null
    $tmp = Assert-Local (Join-Path $commands ('.cad2vc-command-'+[guid]::NewGuid().ToString('N')+'.tmp'))
    [IO.File]::WriteAllText($tmp,$launcherText,$utf8)
    [IO.File]::Move($tmp,$launcher)
}
Write-Output "INSTALL_OK VC=$version edition=$edition; restart this Visual Components version."

