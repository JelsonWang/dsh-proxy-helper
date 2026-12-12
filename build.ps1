[CmdletBinding()]
param([switch]$Test,[switch]$Integration)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$fw = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath $fw)) { $fw = Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319' }
$csc = Join-Path $fw 'csc.exe'
$common = @('/nologo','/optimize+','/warnaserror+','/langversion:5','/codepage:65001','/r:System.Security.dll','EnvFile.cs','Proxy.cs','ClientPorts.cs')
$ui = @('/platform:anycpu','/resource:Main.xaml,Main.xaml','/r:System.Xaml.dll','App.cs')
foreach($lib in 'PresentationFramework','PresentationCore','WindowsBase') {
    $ui += "/r:$fw\WPF\$lib.dll"
}
& $csc /nologo /optimize+ /r:System.Drawing.dll /out:MakeIcon.exe MakeIcon.cs
if($LASTEXITCODE -ne 0) { throw 'Icon build failed.' }
& .\MakeIcon.exe
if($LASTEXITCODE -ne 0) { throw 'Icon generation failed.' }
& $csc /target:winexe /win32icon:DSHProxy.ico /out:DSHProxy.exe @ui @common
if($LASTEXITCODE -ne 0) { throw 'Application build failed.' }
if($Test -or $Integration) {
    & $csc /out:EnvTests.exe @common EnvTests.cs
    if($LASTEXITCODE -ne 0) { throw 'EnvTests build failed.' }
    & .\EnvTests.exe
    if($LASTEXITCODE -ne 0) { throw 'EnvTests failed.' }
}
if($Integration) {
    & $csc /main:TestView /out:TestView.exe @ui @common TestView.cs
    if($LASTEXITCODE -ne 0) { throw 'TestView build failed.' }
    & .\TestView.exe
    if($LASTEXITCODE -ne 0) { throw 'Application smoke test failed.' }
}
Get-FileHash -LiteralPath .\DSHProxy.exe -Algorithm SHA256 | Format-List
