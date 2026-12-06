param([string]$MacroProject)

$ErrorActionPreference = 'Stop'
$checkout = Split-Path -Parent $MyInvocation.MyCommand.Path
. (Join-Path $checkout 'GlyphOrder-X3Setup.ps1')

$programs = Get-GlyphX3Programs
if ($MacroProject) {
    $MacroProject = (Resolve-Path -LiteralPath $MacroProject).Path
    if ([IO.Path]::GetFileName($MacroProject) -ine 'GlyphOrder.gms') {
        throw 'Provide the compiled GlyphOrder.gms project.'
    }
    if (!$programs) { throw 'Install 32-bit CorelDRAW X3 and VBA before adding the compiled macro.' }
}
if (Get-Process CorelDRW -ErrorAction SilentlyContinue) {
    throw 'Close CorelDRAW before running setup.'
}

$work = Join-Path ([IO.Path]::GetTempPath()) ('GlyphOrderSetup-' + [Guid]::NewGuid().ToString('N'))
$runtime = Join-Path $env:LOCALAPPDATA 'GlyphOrder'
$backup = Join-Path $runtime ('Backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,6))
$installed = @()
try {
    Write-Host 'Building the Windows helper...'
    [void](& (Join-Path $checkout 'tools\Build-WindowsHelper.ps1') -OutputDirectory $work)
    foreach ($name in 'GlyphFontProfiles.xml','GlyphOrderMappings.js') {
        [IO.File]::Copy((Join-Path $checkout $name), (Join-Path $work $name))
    }
    if ($MacroProject) { [IO.File]::Copy($MacroProject, (Join-Path $work 'GlyphOrder.gms')) }

    if (Get-Process CorelDRW -ErrorAction SilentlyContinue) {
        throw 'CorelDRAW opened during setup. Close it and run setup again.'
    }
    [void][IO.Directory]::CreateDirectory($runtime)
    [void][IO.Directory]::CreateDirectory($backup)
    foreach ($name in 'GlyphClipboardFonts.exe','GlyphFontProfiles.xml','GlyphOrderMappings.js') {
        $target = Join-Path $runtime $name
        $previous = Join-Path $backup ('Helper-' + $name)
        $staged = $target + '.' + [Guid]::NewGuid().ToString('N') + '.incoming'
        $existed = Test-Path -LiteralPath $target -PathType Leaf
        try {
            [IO.File]::Copy((Join-Path $work $name), $staged)
            if ($existed) { [IO.File]::Replace($staged, $target, $previous) }
            else { [IO.File]::Move($staged, $target) }
            $installed += @{ Target = $target; Previous = $previous; Existed = $existed }
        } finally {
            if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged }
        }
    }
    if ($MacroProject) {
        Install-GlyphX3Project $work $programs $backup
    } else {
        Write-Host 'The helper is ready. See GlyphOrder-Setup.txt for the VBA import and shortcut steps.'
    }
    Write-Host ('Helper and font profiles installed in ' + $runtime)
} catch {
    for ($i = $installed.Count - 1; $i -ge 0; $i--) {
        $entry = $installed[$i]
        try {
            if ($entry.Existed) { [IO.File]::Replace($entry.Previous, $entry.Target, ($entry.Previous + '.failed')) }
            else { Remove-Item -LiteralPath $entry.Target }
        } catch {
            Write-Warning ('Could not restore ' + $entry.Target + '. See ' + $backup)
        }
    }
    throw
} finally {
    if (Test-Path -LiteralPath $work) {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}
