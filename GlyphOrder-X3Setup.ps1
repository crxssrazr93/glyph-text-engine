function Get-GlyphX3Programs {
    $candidates = @()
    foreach ($key in 'HKLM:\SOFTWARE\Wow6432Node\Microsoft\Windows\CurrentVersion\App Paths\CorelDRW.exe',
                     'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\CorelDRW.exe') {
        if (Test-Path -LiteralPath $key) {
            $value = (Get-Item -LiteralPath $key).GetValue('')
            if ($value) { $candidates += $value.Trim('"') }
        }
    }
    foreach ($root in ${env:ProgramFiles(x86)},$env:ProgramFiles) {
        if ($root) { $candidates += (Join-Path $root 'Corel\CorelDRAW Graphics Suite 13\Programs\CorelDRW.exe') }
    }
    foreach ($file in $candidates) {
        if ((Test-Path -LiteralPath $file -PathType Leaf) -and
            [Diagnostics.FileVersionInfo]::GetVersionInfo($file).FileMajorPart -eq 13) {
            return [IO.Path]::GetDirectoryName($file)
        }
    }
    return $null
}

function Get-GlyphX3Workspace {
    $root = Join-Path $env:APPDATA 'Corel\Graphics13\User Workspace\CorelDRAW'
    $key = 'HKCU:\Software\Corel\CorelDRAW\13.0\CorelDRAW'
    $workspace = Join-Path $root '_default'
    if (Test-Path -LiteralPath $key) {
        $last = (Get-ItemProperty -LiteralPath $key).LastWorkspaceUsed
        if ($last) {
            $last = [IO.Path]::GetFullPath([Environment]::ExpandEnvironmentVariables($last))
            $prefix = [IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
            if (!$last.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) {
                throw 'The active CorelDRAW X3 workspace is outside the standard user folder.'
            }
            if ([IO.Path]::GetExtension($last) -ieq '.CW_') {
                $workspace = [IO.Path]::Combine([IO.Path]::GetDirectoryName($last),[IO.Path]::GetFileNameWithoutExtension($last))
            } else {
                $workspace = $last
            }
        }
    }
    return (Join-Path $workspace 'DRAWUIConfig.xml')
}

function Write-GlyphX3Workspace($source, $output, $factory = $source) {
    $xml = New-Object System.Xml.XmlDocument
    $xml.PreserveWhitespace = $true
    $xml.XmlResolver = $null
    $xml.Load($source)
    $config = $xml.SelectSingleNode('/uiConfig')
    if (!$config) { throw 'The CorelDRAW workspace could not be read.' }
    $items = $config.SelectSingleNode('items')
    if (!$items) {
        $items = $xml.CreateElement('items')
        [void]$config.AppendChild($items)
    }
    $keyTables = $config.SelectSingleNode('shortcutKeyTables')
    if (!$keyTables) {
        # X3 only saves shortcut tables in the user file after customization.
        $defaults = New-Object System.Xml.XmlDocument
        $defaults.XmlResolver = $null
        $defaults.Load($factory)
        $inherited = $defaults.SelectSingleNode('/uiConfig/shortcutKeyTables')
        if (!$inherited) { throw 'The CorelDRAW shortcut tables could not be read.' }
        $keyTables = $xml.ImportNode($inherited,$true)
        [void]$config.AppendChild($keyTables)
    }

    $commands = @(
        @{Proc='PasteTamilSinhala';Key='v';Guid='d892925f-669a-4c75-aa9c-5f78379dd32b';Label='Paste glyph text'},
        @{Proc='EditGlyphOrderText';Key='e';Guid='6c14b241-7f31-4b80-8bb0-476a18a8abfd';Label='Edit saved Unicode'},
        @{Proc='PublishGlyphOrderPDF';Key='p';Guid='75b28446-dbab-4b62-a04f-adfa31dd3c34';Label='Publish Glyph Order PDF'}
    )
    $tables = @(
        @{Id='bc175625-191c-4b95-9053-756e5eee26fe';Label='Main'},
        @{Id='bca0050b-c849-4e5b-b24b-4f82c673dce3';Label='Text Editing'}
    )
    $keyTables.SetAttribute('customized','true')
    foreach ($command in $commands) {
        $macro = 'GlyphOrder.GlyphOrderX3.' + $command.Proc
        $previous = 'GlobalMacros.GlyphOrderX3.' + $command.Proc
        $matches = $items.SelectNodes("itemData[@dynamicCommand='$macro']")
        $item = $null
        foreach ($candidate in $matches) {
            $candidateId = $candidate.GetAttribute('guid')
            if (!$item -or $keyTables.SelectSingleNode("table/keySequence[@itemRef='$candidateId']")) {
                $item = $candidate
            }
        }
        if (!$item) {
            if ($items.SelectSingleNode("itemData[@guid='$($command.Guid)']")) { throw 'A Glyph Order command ID is already in use.' }
            $item = $xml.CreateElement('itemData')
            $item.SetAttribute('guid',$command.Guid)
            $item.SetAttribute('dynamicCommand',$macro)
            $item.SetAttribute('dynamicCategory','2cc24a3e-fe24-4708-9a74-9c75406eebcd')
            $item.SetAttribute('bmpCol','7')
            $item.SetAttribute('bmpRow','1022')
            [void]$items.AppendChild($item)
        }
        $guid = $item.GetAttribute('guid')
        # X3 can save additional item IDs for the same macro after it is used.
        # Keep every existing chord for these commands, including older installations.
        $aliases = $items.SelectNodes("itemData[@dynamicCommand='$macro' or @dynamicCommand='$previous']")
        foreach ($alias in $aliases) {
            $aliasId = $alias.GetAttribute('guid')
            if ($aliasId -ieq $guid) { continue }
            foreach ($sequence in $keyTables.SelectNodes("table/keySequence[@itemRef='$aliasId']")) {
                $sequence.SetAttribute('itemRef',$guid)
            }
            if (!$xml.SelectSingleNode("//*[@guidRef='$aliasId' or @itemRef='$aliasId']")) {
                [void]$items.RemoveChild($alias)
            }
        }
        foreach ($tableSpec in $tables) {
            $table = $keyTables.SelectSingleNode("table[@tableID='$($tableSpec.Id)']")
            if (!$table) { throw ('The '+$tableSpec.Label+' shortcut table is missing.') }
            # X3 reserves Ctrl+Shift+P in the Text Editing table on some workspaces.
            $useAlt = $command.Proc -eq 'PublishGlyphOrderPDF' -and $tableSpec.Label -eq 'Text Editing'
            $binding = $null
            foreach ($sequence in $table.SelectNodes('keySequence')) {
                $keys = $sequence.SelectNodes('key')
                if ($keys.Count -ne 1) { continue }
                $key = $keys.Item(0)
                $hasAlt = $key.GetAttribute('alt') -ieq 'true'
                $hasShift = $key.GetAttribute('shift') -ieq 'true'
                if ($key.InnerText -ieq $command.Key -and
                    $key.GetAttribute('ctrl') -ieq 'true' -and
                    $hasAlt -eq $useAlt -and $hasShift -eq (-not $useAlt)) {
                    $binding=$sequence
                    break
                }
            }
            $modifier = 'Ctrl+Shift+'
            if ($useAlt) { $modifier = 'Ctrl+Alt+' }
            $chord = $modifier + $command.Key.ToUpperInvariant()
            if ($binding) {
                $assigned = $binding.GetAttribute('itemRef')
                if ($assigned -ine $guid) {
                    Write-Host ($chord+' in '+$tableSpec.Label+' is in use. Choose a free shortcut for '+$command.Label+'.')
                    continue
                }
            } else {
                $binding=$xml.CreateElement('keySequence')
                $binding.SetAttribute('itemRef',$guid)
                $key=$xml.CreateElement('key')
                if ($useAlt) { $key.SetAttribute('alt','true') }
                else { $key.SetAttribute('shift','true') }
                $key.SetAttribute('ctrl','true')
                $key.InnerText=$command.Key
                [void]$binding.AppendChild($key)
                [void]$table.AppendChild($binding)
            }
            Write-Host ($chord+' in '+$tableSpec.Label+' runs '+$command.Label+'.')
        }
    }
    $xml.Save($output)
}

function Install-GlyphX3Project($package, $programs, $backup) {
    $workspace = Get-GlyphX3Workspace
    $factory = Join-Path $programs 'UIConfig\CorelDRAW\DrawUI.xml'
    $baseline = $workspace
    if (!(Test-Path -LiteralPath $baseline)) {
        $baseline = $factory
    }
    $gmsDir = Join-Path $env:APPDATA 'Corel\Graphics13\User Draw\GMS'
    [void][IO.Directory]::CreateDirectory($gmsDir)
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($workspace))
    $suffix = '.'+[Guid]::NewGuid().ToString('N')+'.incoming'
    $project = Join-Path $gmsDir 'GlyphOrder.gms'
    $projectSave = Join-Path $backup 'GlyphOrder.gms'
    $workspaceSave = Join-Path $backup 'DRAWUIConfig.xml'
    $hadProject = Test-Path -LiteralPath $project
    $hadWorkspace = Test-Path -LiteralPath $workspace
    $projectChanged = $false
    $workspaceChanged = $false
    try {
        Write-GlyphX3Workspace $baseline ($workspace+$suffix) $factory
        [IO.File]::Copy((Join-Path $package 'GlyphOrder.gms'),($project+$suffix),$false)
        if (Get-Process CorelDRW -ErrorAction SilentlyContinue) {
            throw 'Close CorelDRAW X3 and run setup again to install the shortcuts.'
        }
        if ($hadProject) {[IO.File]::Replace(($project+$suffix),$project,$projectSave)}
        else {[IO.File]::Move(($project+$suffix),$project)}
        $projectChanged=$true
        if ($hadWorkspace) {[IO.File]::Replace(($workspace+$suffix),$workspace,$workspaceSave)}
        else {[IO.File]::Move(($workspace+$suffix),$workspace)}
        $workspaceChanged=$true
        Write-Host 'CorelDRAW X3 setup is ready. Open CorelDRAW to use Glyph Order.'
    } catch {
        if ($workspaceChanged) {
            if ($hadWorkspace) {[IO.File]::Replace($workspaceSave,$workspace,($workspaceSave+'.failed'))}
            else {Remove-Item -LiteralPath $workspace}
        }
        if ($projectChanged) {
            if ($hadProject) {[IO.File]::Replace($projectSave,$project,($projectSave+'.failed'))}
            else {Remove-Item -LiteralPath $project}
        }
        throw
    } finally {
        foreach ($temp in ($workspace+$suffix),($project+$suffix)) {
            if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
        }
    }
}
