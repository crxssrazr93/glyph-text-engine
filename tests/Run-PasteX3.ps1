param([string]$ArticleFixture = '', [string]$ReportFolder = '', [switch]$MultilineOnly, [switch]$DirectMacro,
    [switch]$CheckHistory,
    [ValidateSet('win7-existing-text','win10-existing-text','stress-existing-text','win7-empty-frame','win10-empty-frame')]
    [string]$Fixture)

$ErrorActionPreference = 'Stop'
$tests = Split-Path -Parent $MyInvocation.MyCommand.Path
$source = Split-Path -Parent $tests
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
$wpf = Join-Path $framework 'WPF'
$work = Join-Path ([IO.Path]::GetTempPath()) ('GlyphOrderPasteTest-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$probe = Join-Path $work 'PasteX3.exe'
$hostFile = Join-Path $work 'corel-pid.txt'
$oldFixtures = $env:GLYPH_PASTE_TEST_FIXTURES
$oldFixture = $env:GLYPH_PASTE_TEST_FIXTURE
$oldShortCase = $env:GLYPH_PASTE_TEST_SHORT_CASE
$oldReports = $env:GLYPH_PASTE_TEST_REPORTS
$oldMultiline = $env:GLYPH_PASTE_TEST_MULTILINE_ONLY
$oldDirect = $env:GLYPH_PASTE_TEST_DIRECT
$oldHistory = $env:GLYPH_PASTE_TEST_HISTORY
$oldHostFile = $env:GLYPH_PASTE_TEST_HOST_FILE

function Invoke-PasteProbe([bool]$IncludeArticle = $false) {
    if (Test-Path -LiteralPath $hostFile) { [IO.File]::Delete($hostFile) }
    $started = Get-Date
    if ($IncludeArticle) { & $probe $ArticleFixture }
    else { & $probe }
    $result = $LASTEXITCODE
    $testWindowStayedOpen = $false
    if (Test-Path -LiteralPath $hostFile) {
        $hostId = [IO.File]::ReadAllText($hostFile)
        $corel = Get-Process -Id ([Convert]::ToInt32($hostId, 16)) -ErrorAction SilentlyContinue
        if ($corel -and $corel.ProcessName -eq 'CorelDRW' -and $corel.StartTime -ge $started) {
            $testWindowStayedOpen = !$corel.WaitForExit(10000)
        }
        Start-Sleep -Seconds 4
        $fault = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Id = 1000;
            ProviderName = 'Application Error'; StartTime = $started } -ErrorAction SilentlyContinue |
            Where-Object {
                $_.Properties.Count -ge 9 -and $_.Properties[0].Value -eq 'CorelDRW.exe' -and
                ($_.Properties[8].Value -replace '^(0x)?0*', '') -eq $hostId
            } | Select-Object -First 1
        if ($fault) {
            throw ('CorelDRAW logged an application fault at {0} in {1} (exception {2}, offset {3}).' -f
                $fault.TimeCreated, $fault.Properties[3].Value, $fault.Properties[6].Value, $fault.Properties[7].Value)
        }
    }
    if ($result -ne 0) { throw 'The CorelDRAW paste test failed.' }
    if ($testWindowStayedOpen) { throw 'The CorelDRAW test process did not exit after the drawing closed.' }
}

try {
    $references = @('System.Xml.dll', 'System.Drawing.dll', 'System.Web.Extensions.dll',
        'System.Windows.Forms.dll', 'Microsoft.CSharp.dll')
    $references += 'PresentationCore.dll', 'PresentationFramework.dll', 'WindowsBase.dll' |
        ForEach-Object { Join-Path $wpf $_ }
    $sources = 'GlyphClipboardFonts.cs', 'GlyphFontResolver.cs', 'GlyphTextEngine.cs', 'GlyphPdfLayout.cs' |
        ForEach-Object { Join-Path $source $_ }
    $arguments = @('/nologo', '/codepage:65001', '/target:exe', '/platform:x86', '/main:PasteX3', ('/out:' + $probe))
    $arguments += $references | ForEach-Object { '/reference:' + $_ }
    $arguments += $sources
    $arguments += Join-Path $tests 'PasteX3.cs'

    & (Join-Path $framework 'csc.exe') @arguments
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the CorelDRAW paste test.' }
    $env:GLYPH_PASTE_TEST_FIXTURES = Join-Path $tests 'fixtures'
    $env:GLYPH_PASTE_TEST_FIXTURE = $Fixture
    $env:GLYPH_PASTE_TEST_SHORT_CASE = ''
    $env:GLYPH_PASTE_TEST_REPORTS = ''
    $env:GLYPH_PASTE_TEST_MULTILINE_ONLY = [int]($MultilineOnly.IsPresent -or [bool]$Fixture)
    $env:GLYPH_PASTE_TEST_DIRECT = [int]$DirectMacro.IsPresent
    $env:GLYPH_PASTE_TEST_HISTORY = [int]$CheckHistory.IsPresent
    $env:GLYPH_PASTE_TEST_HOST_FILE = $hostFile
    if ($ReportFolder) {
        $env:GLYPH_PASTE_TEST_REPORTS = [IO.Path]::GetFullPath($ReportFolder)
        [void][IO.Directory]::CreateDirectory($env:GLYPH_PASTE_TEST_REPORTS)
    }
    if (!$Fixture) {
        # Long runs that reuse an X3 instance have logged native faults even
        # when every paste and history assertion passed.
        $fixtureFolder = $env:GLYPH_PASTE_TEST_FIXTURES
        $env:GLYPH_PASTE_TEST_FIXTURES = ''
        if (!$MultilineOnly) {
            $shortCases = & $probe --list-short
            if ($LASTEXITCODE -ne 0 -or !$shortCases) { throw 'Could not list the short paste cases.' }
            foreach ($case in $shortCases) {
                $env:GLYPH_PASTE_TEST_SHORT_CASE = $case
                Invoke-PasteProbe
            }
            $env:GLYPH_PASTE_TEST_SHORT_CASE = ''
        }
        $env:GLYPH_PASTE_TEST_MULTILINE_ONLY = '1'
        if ($ArticleFixture) { Invoke-PasteProbe $true }
        $env:GLYPH_PASTE_TEST_FIXTURES = $fixtureFolder
        foreach ($case in @('win7-existing-text', 'win10-existing-text', 'stress-existing-text',
                'win7-empty-frame', 'win10-empty-frame')) {
            $env:GLYPH_PASTE_TEST_FIXTURE = $case
            Invoke-PasteProbe
        }
    } else {
        Invoke-PasteProbe ([bool]$ArticleFixture)
    }
} finally {
    $env:GLYPH_PASTE_TEST_FIXTURES = $oldFixtures
    $env:GLYPH_PASTE_TEST_FIXTURE = $oldFixture
    $env:GLYPH_PASTE_TEST_SHORT_CASE = $oldShortCase
    $env:GLYPH_PASTE_TEST_REPORTS = $oldReports
    $env:GLYPH_PASTE_TEST_MULTILINE_ONLY = $oldMultiline
    $env:GLYPH_PASTE_TEST_DIRECT = $oldDirect
    $env:GLYPH_PASTE_TEST_HISTORY = $oldHistory
    $env:GLYPH_PASTE_TEST_HOST_FILE = $oldHostFile
    if (Test-Path -LiteralPath $probe) { [IO.File]::Delete($probe) }
    if (Test-Path -LiteralPath $hostFile) { [IO.File]::Delete($hostFile) }
    [IO.Directory]::Delete($work)
}
