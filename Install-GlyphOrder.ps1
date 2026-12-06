param([string]$MacroProject, [switch]$SkipFonts, [string]$HelperBinary)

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

function Add-LocalFontProfiles($destination, $previous, $newProfiles) {
    $document = New-Object Xml.XmlDocument
    $document.XmlResolver = $null
    $document.Load($destination)
    foreach ($path in $previous,$newProfiles) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        $local = New-Object Xml.XmlDocument
        $local.XmlResolver = $null
        $local.Load($path)
        foreach ($face in $local.SelectNodes('//legacy[@localRepair="true"]')) {
            $scriptId = $face.GetAttribute('script')
            $targetScript = $document.SelectNodes('/profiles/script') |
                Where-Object { $_.GetAttribute('id') -eq $scriptId } | Select-Object -First 1
            if (!$targetScript) { continue }
            foreach ($old in @($targetScript.SelectNodes('legacy[@localRepair="true"]'))) {
                if ($old.GetAttribute('family') -eq $face.GetAttribute('family')) {
                    [void]$targetScript.RemoveChild($old)
                }
            }
            [void]$targetScript.AppendChild($document.ImportNode($face, $true))
        }
    }
    $document.Save($destination)
}

try {
    if ($HelperBinary) {
        [void][IO.Directory]::CreateDirectory($work)
        [IO.File]::Copy((Resolve-Path -LiteralPath $HelperBinary).Path, (Join-Path $work 'GlyphClipboardFonts.exe'))
    } else {
        Write-Host 'Building the Windows helper...'
        [void](& (Join-Path $checkout 'tools\Build-WindowsHelper.ps1') -OutputDirectory $work)
    }
    foreach ($name in 'GlyphFontProfiles.xml','GlyphOrderMappings.js') {
        [IO.File]::Copy((Join-Path $checkout $name), (Join-Path $work $name))
    }
    if ($MacroProject) { [IO.File]::Copy($MacroProject, (Join-Path $work 'GlyphOrder.gms')) }

    $fontInput = Join-Path $checkout 'font-input'
    $fontStage = Join-Path $work 'repaired-fonts'
    if (!$SkipFonts -and (Test-Path -LiteralPath $fontInput -PathType Container) -and
        (Get-ChildItem -LiteralPath $fontInput -Filter '*.ttf' | Where-Object { !$_.PSIsContainer })) {
        $python = Get-Command py.exe -ErrorAction SilentlyContinue | Select-Object -First 1
        $pythonArgs = @()
        if ($python) { $pythonArgs += '-3' }
        else { $python = Get-Command python.exe -ErrorAction SilentlyContinue | Select-Object -First 1 }
        if ($python) {
            Write-Host 'Checking font-input for verified repair recipes...'
            $pythonArgs += @((Join-Path $checkout 'tools\repair-fonts.py'), '--input', $fontInput, '--output', $fontStage, '--prepare-install')
            $previousErrorAction = $ErrorActionPreference
            try {
                $ErrorActionPreference = 'Continue'
                & $python.Definition @pythonArgs
                $repairExit = $LASTEXITCODE
            } finally { $ErrorActionPreference = $previousErrorAction }
            if ($repairExit -ne 0) {
                Write-Warning 'Some font repairs could not run. Check the messages above and FONT-REPAIR.md for requirements.'
            }
        } else {
            Write-Warning 'Automatic font repair needs Python and the FontTools dependency listed in FONT-REPAIR.md.'
        }
    }
    $priorProfiles = Join-Path $runtime 'GlyphFontProfiles.xml'
    Add-LocalFontProfiles (Join-Path $work 'GlyphFontProfiles.xml') $priorProfiles (Join-Path $fontStage 'font-profiles.xml')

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
    if (Test-Path -LiteralPath (Join-Path $fontStage 'font-install.xml') -PathType Leaf) {
        try {
            & (Join-Path $checkout 'tools\Install-RepairedFonts.ps1') -FontDirectory $fontStage -BackupDirectory $backup
        } catch {
            Write-Warning ('The engine is installed. Some repaired fonts could not be registered. ' + $_.Exception.Message)
        }
    }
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
