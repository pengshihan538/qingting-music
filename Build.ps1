[CmdletBinding()]
param(
    [string]$Ffmpeg,
    [string]$InnoCompiler,
    [switch]$Test
)

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'The 64-bit .NET Framework 4.x compiler is required.'
}

$source = Join-Path $PSScriptRoot 'src'
$dist = Join-Path $PSScriptRoot 'dist'
$appDir = (New-Item -ItemType Directory -Path (Join-Path $dist 'app') -Force).FullName
$sources = @('Engine.cs','Device.cs','App.cs','Artwork.cs','Preferences.cs','Recovery.cs','SettingsUI.cs','DeviceProtection.cs','Playlists.cs','PlaylistUI.cs','Journey.cs','ProgressUI.cs','GainUI.cs','Originals.cs','OriginalUI.cs') |
    ForEach-Object { Join-Path $source $_ }
$options = @('/nologo','/langversion:5','/optimize+','/platform:x64','/codepage:65001',"/resource:$source\Main.xaml,Main.xaml")
$assemblies = @('System.dll','System.Core.dll','System.Xaml.dll','System.Web.Extensions.dll','System.Windows.Forms.dll',
    'System.Management.dll','Microsoft.VisualBasic.dll','System.Drawing.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll',
    'WPF\PresentationFramework.dll')
$options += $assemblies | ForEach-Object { "/reference:$framework\$_" }

& $compiler @options "/win32icon:$source\logo.ico" '/target:winexe' '/main:QingTing.Start' "/out:$appDir\轻听.exe" @sources
if ($LASTEXITCODE -ne 0) { throw 'Application build failed.' }
if ($Ffmpeg) {
    $tools = (New-Item -ItemType Directory -Path (Join-Path $appDir 'tools') -Force).FullName
    Copy-Item -LiteralPath (Resolve-Path -LiteralPath $Ffmpeg).Path -Destination (Join-Path $tools 'ffmpeg.exe') -Force
}

if ($Test) {
    if (!(Test-Path -LiteralPath (Join-Path $appDir 'tools\ffmpeg.exe') -PathType Leaf)) {
        throw 'Pass the path to ffmpeg.exe using -Ffmpeg to run tests.'
    }
    $testDir = (New-Item -ItemType Directory -Path (Join-Path $dist 'tests') -Force).FullName
    $testSources = @('Verify.cs','SyncTests.cs','PlaylistTests.cs','PlaylistUITests.cs','ProgressTests.cs') | ForEach-Object { Join-Path (Join-Path $PSScriptRoot 'tests') $_ }
    & $compiler @options '/target:exe' '/main:QingTing.Verify' "/out:$testDir\Verify.exe" @sources @testSources
    if ($LASTEXITCODE -ne 0) { throw 'Test build failed.' }
    foreach ($mode in 'test','sync','preview') {
        & "$testDir\Verify.exe" $mode
        if ($LASTEXITCODE -ne 0) { throw "Test failed ($mode)." }
    }
}

if ($InnoCompiler) {
    & $InnoCompiler (Join-Path $PSScriptRoot 'installer\QingTing.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Installer build failed.' }
}
