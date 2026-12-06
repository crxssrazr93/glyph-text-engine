param([string]$OutputDirectory = (Join-Path (Get-Location).Path 'dist'))

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw 'Install the Windows .NET Framework 4.x compiler.' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
[void][IO.Directory]::CreateDirectory($output)
$references = @('System.Xml.dll', 'System.Drawing.dll', 'System.Web.Extensions.dll', 'System.Windows.Forms.dll')
$references += 'PresentationCore.dll', 'PresentationFramework.dll', 'WindowsBase.dll' |
    ForEach-Object { Join-Path (Join-Path $framework 'WPF') $_ }
$sources = 'GlyphClipboardFonts.cs', 'GlyphFontResolver.cs', 'GlyphTextEngine.cs', 'GlyphPdfLayout.cs' |
    ForEach-Object { Join-Path $root $_ }
$exe = Join-Path $output 'GlyphClipboardFonts.exe'
$flags = @('/nologo', '/codepage:65001', '/target:winexe', '/platform:x86', '/optimize+', ('/out:' + $exe))
$flags += $references | ForEach-Object { '/reference:' + $_ }
& $compiler @flags @sources
if ($LASTEXITCODE -ne 0) { throw 'Glyph Clipboard Fonts build failed.' }
Write-Output $exe
