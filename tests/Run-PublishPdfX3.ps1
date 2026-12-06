param(
    [Parameter(Mandatory=$true)][string]$Fixture,
    [string]$OutputPdf,
    [string]$MacroProjectName = 'GlyphOrder'
)

$ErrorActionPreference = 'Stop'
if (Get-Process CorelDRW -ErrorAction SilentlyContinue) {
    throw 'Close CorelDRAW before running the PDF test.'
}
$fixturePath = (Resolve-Path -LiteralPath $Fixture).Path
if ([IO.Path]::GetExtension($fixturePath) -ne '.cdr') { throw 'Choose a CDR fixture.' }
$tests = Split-Path -Parent $MyInvocation.MyCommand.Path
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$work = Join-Path ([IO.Path]::GetTempPath()) ('GlyphOrderPdfTest-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$probe = Join-Path $work 'PublishPdfX3.exe'
$source = Join-Path $work 'fixture.cdr'
$pdf = Join-Path $work 'fixture.pdf'
try {
    [IO.File]::Copy($fixturePath, $source)
    & $compiler /nologo /target:exe /platform:x86 ('/out:' + $probe) /reference:Microsoft.CSharp.dll (Join-Path $tests 'PublishPdfX3.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the PDF test.' }
    $started = Get-Date
    & $probe $source $pdf $MacroProjectName
    $result = $LASTEXITCODE
    $corel = Get-Process CorelDRW -ErrorAction SilentlyContinue
    if ($corel) { [void]$corel.WaitForExit(5000) }
    Start-Sleep -Seconds 4
    $fault = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Id = 1000;
        ProviderName = 'Application Error'; StartTime = $started } -ErrorAction SilentlyContinue |
        Where-Object { $_.Properties.Count -ge 9 -and $_.Properties[0].Value -eq 'CorelDRW.exe' } |
        Select-Object -First 1
    if ($fault) {
        throw ('CorelDRAW logged an application fault in {0} (exception {1}, offset {2}).' -f
            $fault.Properties[3].Value, $fault.Properties[6].Value, $fault.Properties[7].Value)
    }
    if ($result -ne 0) { throw 'The CorelDRAW PDF test failed.' }
    if (Get-Process CorelDRW -ErrorAction SilentlyContinue) { throw 'The CorelDRAW test process did not exit.' }
    if ($OutputPdf) { [IO.File]::Copy($pdf, [IO.Path]::GetFullPath($OutputPdf), $false) }
} finally {
    if (!(Get-Process CorelDRW -ErrorAction SilentlyContinue)) {
        [IO.Directory]::Delete($work, $true)
    }
}
