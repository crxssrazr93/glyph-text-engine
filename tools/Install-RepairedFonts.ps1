param(
    [Parameter(Mandatory=$true)][string]$FontDirectory,
    [Parameter(Mandatory=$true)][string]$BackupDirectory,
    [string[]]$Registration
)

$ErrorActionPreference = 'Stop'
$fontRegistry = 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts'
$windowsFonts = Join-Path $env:WINDIR 'Fonts'
$catalog = New-Object Xml.XmlDocument
$catalog.XmlResolver = $null
$catalog.Load((Join-Path $FontDirectory 'font-install.xml'))

function Get-FontHash($path) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { return }
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($path)
    try { [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','').ToLowerInvariant() }
    finally { $stream.Dispose(); $sha.Clear() }
}

function Get-RegisteredFontPath($value, $folder) {
    $value = [Environment]::ExpandEnvironmentVariables([string]$value)
    if ([IO.Path]::IsPathRooted($value)) { return $value }
    return (Join-Path $folder $value)
}

function Get-PendingFontRepairs {
    $machine = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($fontRegistry)
    $user = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($fontRegistry)
    try {
        foreach ($font in $catalog.SelectNodes('/fonts/font')) {
            $name = $font.GetAttribute('registration')
            if ($Registration -and $Registration -notcontains $name) { continue }
            $file = $font.GetAttribute('file')
            $hash = $font.GetAttribute('sha256')
            $previousFile = $font.GetAttribute('previousFile')
            $previousHash = $font.GetAttribute('previousSha256')
            if ($file -notmatch '^[A-Za-z0-9_-]+\.ttf$' -or
                $name -notmatch '^.+ \(TrueType\)$' -or
                $hash -notmatch '^[0-9a-f]{64}$') {
                throw 'The font repair catalog contains an invalid entry.'
            }
            $source = Join-Path $FontDirectory $file
            if ((Get-FontHash $source) -ne $hash) { throw ('Repaired font checksum failed: ' + $file) }
            $prior = $machine.GetValue($name)
            $priorPath = $null
            $privateFont = $null
            if ($user) { $privateFont = $user.GetValue($name) }
            if ($privateFont) {
                $localFontPath = Get-RegisteredFontPath $privateFont (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\Fonts')
                if ((Get-FontHash $localFontPath) -ne $hash) {
                    Write-Warning ('Skipped '+$name+'. A different per-user font is registered under that name.')
                    continue
                }
            }
            if ($prior) {
                $priorPath = Get-RegisteredFontPath $prior $windowsFonts
                if ((Get-FontHash $priorPath) -eq $hash) { continue }
                $knownPrevious = $previousFile -match '^[A-Za-z0-9_-]+\.ttf$' -and
                    $previousHash -match '^[0-9a-f]{64}$' -and
                    $priorPath -ieq (Join-Path $windowsFonts $previousFile) -and
                    (Get-FontHash $priorPath) -eq $previousHash
                if (!$knownPrevious) {
                    Write-Warning ('Skipped '+$name+'. The existing font is a different revision.')
                    continue
                }
            } elseif ($privateFont) { continue }
            $target = Join-Path $windowsFonts $file
            if ((Test-Path -LiteralPath $target) -and (Get-FontHash $target) -ne $hash) {
                Write-Warning ('Skipped '+$name+'. A different font file already has the requested filename.')
                continue
            }
            @{ Name = $name; File = $file; Source = $source; Target = $target; Hash = $hash;
               Previous = $prior; PreviousPath = $priorPath }
        }
    } finally {
        if ($machine) { $machine.Close() }
        if ($user) { $user.Close() }
    }
}

$pending = @(Get-PendingFontRepairs)
if ($pending.Count -eq 0) { return }
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Windows may ask for permission to install or upgrade the repaired fonts.'
    $quote = { param($value) "'" + $value.Replace("'","''") + "'" }
    $allowed = ($pending | ForEach-Object { & $quote $_.Name }) -join ','
    $invocation = '& ' + (& $quote $MyInvocation.MyCommand.Path) +
        ' -FontDirectory ' + (& $quote $FontDirectory) +
        ' -BackupDirectory ' + (& $quote $BackupDirectory) +
        ' -Registration @(' + $allowed + ')'
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($invocation))
    $process = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-EncodedCommand',$encoded -Verb RunAs -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw 'Windows did not finish installing the repaired fonts.' }
    return
}

if (Get-Process CorelDRW -ErrorAction SilentlyContinue) {
    throw 'Close CorelDRAW before installing repaired fonts.'
}
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class GlyphOrderFontInstall {
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] public static extern int AddFontResource(string file);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] public static extern bool RemoveFontResource(string file);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
'@
$key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($fontRegistry, $true)
$failed = 0
try {
    foreach ($font in $pending) {
        $copied = $false
        $unloaded = 0
        $added = $false
        try {
            if ($key.GetValue($font.Name) -ne $font.Previous) { throw 'The font registration changed during setup.' }
            if (!(Test-Path -LiteralPath $font.Target)) {
                [IO.File]::Copy($font.Source, $font.Target, $false)
                $copied = $true
            }
            if ((Get-FontHash $font.Target) -ne $font.Hash) { throw 'The font file changed during setup.' }
            if ($font.Previous) {
                [IO.File]::AppendAllText((Join-Path $BackupDirectory 'Previous-Font-Registrations.txt'),
                    $font.Name + [char]9 + $font.Previous + [Environment]::NewLine, [Text.Encoding]::UTF8)
                while ($unloaded -lt 32 -and [GlyphOrderFontInstall]::RemoveFontResource($font.PreviousPath)) {
                    $unloaded++
                }
            }
            if ([GlyphOrderFontInstall]::AddFontResource($font.Target) -le 0) { throw 'Windows could not load the repaired font.' }
            $added = $true
            $key.SetValue($font.Name, $font.File, [Microsoft.Win32.RegistryValueKind]::String)
            if ($font.Previous) { Write-Host ('Upgraded ' + $font.Name) }
            else { Write-Host ('Installed ' + $font.Name) }
        } catch {
            if ($added) { [void][GlyphOrderFontInstall]::RemoveFontResource($font.Target) }
            while ($unloaded -gt 0) {
                [void][GlyphOrderFontInstall]::AddFontResource($font.PreviousPath)
                $unloaded--
            }
            if ($copied) { Remove-Item -LiteralPath $font.Target -ErrorAction SilentlyContinue }
            $failed++
            Write-Warning ('Skipped ' + $font.Name + '. ' + $_.Exception.Message)
        }
    }
} finally { $key.Close() }
[void][GlyphOrderFontInstall]::PostMessage([IntPtr]65535, 29, [IntPtr]::Zero, [IntPtr]::Zero)
if ($failed -gt 0) { throw ("$failed repaired font registrations did not finish.") }
