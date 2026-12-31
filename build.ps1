param([switch]$Tests, [string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path -LiteralPath "$fx\csc.exe")) { $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$src = Join-Path $PSScriptRoot 'src'
$items = @(Get-ChildItem -LiteralPath $src -File -Filter '*.cs' | Sort-Object Name | ForEach-Object {$_.FullName})
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory=$PSScriptRoot }
$OutputDirectory=[IO.Directory]::CreateDirectory($OutputDirectory).FullName
$out = Join-Path $OutputDirectory 'PairDesk.exe'
$values = @('/nologo','/target:winexe','/platform:anycpu','/optimize+','/utf8output','/codepage:65001','/warn:4',
    '/reference:System.dll','/reference:System.Core.dll','/reference:System.Drawing.dll','/reference:System.Security.dll',
    '/reference:System.Xaml.dll','/reference:System.Web.Extensions.dll','/reference:System.Net.Http.dll',
    '/reference:System.Windows.Forms.dll','/reference:System.Xml.dll',
    "/reference:$fx\WPF\PresentationFramework.dll","/reference:$fx\WPF\PresentationCore.dll","/reference:$fx\WPF\WindowsBase.dll",
    "/resource:$src\Theme.xaml,PairDesk.Theme","/win32icon:$src\PairDesk.ico","/win32manifest:$src\app.manifest")
if ($Tests) {
    $out=Join-Path $OutputDirectory 'PairDesk.Tests.exe'
    $items+=@(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'tests') -File -Filter '*.cs' | ForEach-Object {$_.FullName})
    $values+=@('/define:TESTS','/main:PairDesk.Tests','/target:exe')
}
$values+="/out:$out"
& (Join-Path $fx 'csc.exe') @values @items
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
if (!$Tests -and $OutputDirectory.TrimEnd('\') -ne $PSScriptRoot.TrimEnd('\')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'PairDesk.exe.config') -Destination $OutputDirectory
}
Write-Output "Built $out"
