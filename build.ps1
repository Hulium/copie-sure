param(
    [string]$OutputPath = (Join-Path $PSScriptRoot 'bin\CopieSure.exe'),
    [switch]$Tests
)

$ErrorActionPreference = 'Stop'
$sourceDirectory = Join-Path $PSScriptRoot 'src'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$desktop = Join-Path $framework 'WPF'

$OutputPath = [IO.Path]::GetFullPath($OutputPath)
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutputPath) | Out-Null
$compilerArguments = @(
    '/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/unsafe+', '/warn:4', '/warnaserror+', '/codepage:65001',
    "/out:$OutputPath",
    "/win32manifest:$(Join-Path $sourceDirectory 'app.manifest')",
    "/win32icon:$(Join-Path $sourceDirectory 'CopieSure.ico')",
    "/resource:$(Join-Path $sourceDirectory 'MainWindow.xaml'),MainWindow.xaml",
    "/resource:$(Join-Path $sourceDirectory 'PortablePicker.xaml'),PortablePicker.xaml",
    "/reference:$(Join-Path $desktop 'WindowsBase.dll')",
    "/reference:$(Join-Path $framework 'System.Xaml.dll')",
    "/reference:$(Join-Path $desktop 'PresentationCore.dll')",
    "/reference:$(Join-Path $desktop 'PresentationFramework.dll')",
    "/reference:$(Join-Path $desktop 'UIAutomationTypes.dll')"
)
$sources = (Get-ChildItem -LiteralPath $sourceDirectory -Filter '*.cs').FullName
if ($Tests) {
    $compilerArguments += '/main:CopieSure.Verification', '/target:exe'
    $compilerArguments += "/reference:$(Join-Path $desktop 'UIAutomationProvider.dll')"
    $sources += (Join-Path $PSScriptRoot 'tests\Verification.cs')
}
& $compiler @compilerArguments $sources
if ($LASTEXITCODE -ne 0) { throw "Échec de la compilation ($LASTEXITCODE)." }
Get-Item -LiteralPath $OutputPath
