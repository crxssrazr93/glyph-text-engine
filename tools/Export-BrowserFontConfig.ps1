param([string]$HelperDirectory = (Join-Path $env:LOCALAPPDATA 'GlyphOrder'))

$ErrorActionPreference = 'Stop'
$checkout = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$helper = Join-Path $HelperDirectory 'GlyphClipboardFonts.exe'
foreach ($name in 'GlyphClipboardFonts.exe','GlyphFontProfiles.xml','GlyphOrderMappings.js') {
    if (!(Test-Path -LiteralPath (Join-Path $HelperDirectory $name) -PathType Leaf)) {
        throw ('The helper folder is missing ' + $name + '. Run Glyph Order setup or provide a complete helper folder.')
    }
}
$start = New-Object Diagnostics.ProcessStartInfo
$start.FileName = (Resolve-Path -LiteralPath $helper).Path
$start.Arguments = '--browser-config'
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardOutput = $true
$process = [Diagnostics.Process]::Start($start)
try {
    $output = $process.StandardOutput.ReadToEnd().TrimEnd()
    $process.WaitForExit()
    if ($process.ExitCode -ne 0 -or !$output.StartsWith('window.GlyphOrderFonts = ') -or !$output.EndsWith(';')) {
        throw 'Glyph Order could not generate the browser font configuration.'
    }
    $destination = Join-Path $checkout 'glyph-order-fonts.js'
    [IO.File]::WriteAllText($destination, $output + [Environment]::NewLine, [Text.Encoding]::ASCII)
    Write-Output $destination
} finally { $process.Dispose() }
