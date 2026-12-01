param([string]$Output = (Join-Path $PSScriptRoot 'Croma.exe'))
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$wpf = Join-Path $framework 'WPF'
if (!(Test-Path -LiteralPath $compiler)) { throw 'O compilador x64 do .NET Framework precisa estar disponível.' }
$references = @(
    (Join-Path $wpf 'WindowsBase.dll'),
    (Join-Path $wpf 'PresentationCore.dll'),
    (Join-Path $wpf 'PresentationFramework.dll'),
    (Join-Path $wpf 'UIAutomationTypes.dll'),
    (Join-Path $framework 'System.Xaml.dll'),
    (Join-Path $framework 'System.Web.Extensions.dll'),
    (Join-Path $framework 'System.Windows.Forms.dll'),
    (Join-Path $framework 'System.Drawing.dll')
) | ForEach-Object { "/reference:$_" }
$resources = @(
    "/resource:$PSScriptRoot/Main.xaml,Croma.Main.xaml",
    "/resource:$PSScriptRoot/Croma.ico,Croma.icon.ico"
)
$sources = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' | ForEach-Object { $_.FullName }
& $compiler /nologo /utf8output /codepage:65001 /target:winexe /platform:x64 /optimize+ "/out:$Output" `
    "/win32icon:$PSScriptRoot/Croma.ico" "/win32manifest:$PSScriptRoot/Croma.manifest" @references @resources @sources
if ($LASTEXITCODE -ne 0) { throw "Falha de compilação ($LASTEXITCODE)." }
