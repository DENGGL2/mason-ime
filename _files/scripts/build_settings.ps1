param(
    [string]$SourcePath,
    [string]$OutputPath,
    [string]$ManifestPath
)
$ErrorActionPreference = 'Stop'
$taskUi = Join-Path (Split-Path $PSScriptRoot -Parent) 'ui'
if (-not $SourcePath) { $SourcePath = Join-Path $taskUi 'MasonSettings.cs' }
if (-not $OutputPath) { $OutputPath = Join-Path $taskUi 'Mason.Settings.exe' }
if (-not $ManifestPath) { $ManifestPath = Join-Path (Split-Path $SourcePath -Parent) 'Mason.Settings.manifest' }
$taskFramework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath (Join-Path $taskFramework 'csc.exe'))) { $taskFramework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$taskWpf = Join-Path $taskFramework 'WPF'
$taskArgs = @('/nologo','/target:winexe','/optimize+','/codepage:65001',('/out:' + $OutputPath),('/win32manifest:' + $ManifestPath),'/r:System.dll','/r:System.Core.dll','/r:System.Xaml.dll','/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Xml.dll')
foreach ($taskName in @('PresentationFramework.dll','PresentationCore.dll','WindowsBase.dll')) { $taskArgs += '/r:' + (Join-Path $taskWpf $taskName) }
$settingsUnionRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/UnionMetadata'
$settingsKitVersion = Get-ChildItem -LiteralPath $settingsUnionRoot -Directory -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (-not $settingsKitVersion) { throw 'Windows SDK UnionMetadata was not found.' }
$settingsWinmd = Join-Path $settingsKitVersion.FullName 'Windows.winmd'
if (-not (Test-Path -LiteralPath $settingsWinmd)) { throw 'Windows.winmd was not found.' }
$taskArgs += '/r:' + $settingsWinmd
$settingsGac = Join-Path $env:WINDIR 'Microsoft.NET/assembly/GAC_MSIL'
foreach ($settingsAssembly in @('System.Runtime.WindowsRuntime','System.Runtime.InteropServices.WindowsRuntime','System.Runtime')) {
    $settingsReference = Get-ChildItem -LiteralPath (Join-Path $settingsGac $settingsAssembly) -Filter ($settingsAssembly + '.dll') -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $settingsReference) { throw "$settingsAssembly.dll was not found in the .NET Framework GAC." }
    $taskArgs += '/r:' + $settingsReference.FullName
}
$taskArgs += @($SourcePath,(Join-Path (Split-Path $SourcePath -Parent) 'MasonPaths.cs'),(Join-Path (Split-Path $SourcePath -Parent) 'MasonNavigationIcons.cs'),(Join-Path (Split-Path $SourcePath -Parent) 'MasonColorMemory.cs'),(Join-Path (Split-Path $SourcePath -Parent) 'MasonUpdates.cs'),(Join-Path (Split-Path $SourcePath -Parent) 'MasonSettingsVoice.cs'),(Join-Path (Split-Path $SourcePath -Parent) 'MasonVoiceOptions.cs'))
$taskArgs += Join-Path (Split-Path $SourcePath -Parent) 'MasonVoiceSmtcMediaSession.cs'
$taskArgs += Join-Path (Split-Path $SourcePath -Parent) 'MasonVoiceKeyboardHook.cs'
$taskArgs += Join-Path (Split-Path $SourcePath -Parent) 'MasonVoiceIcons.cs'
$taskArgs += Join-Path (Split-Path $SourcePath -Parent) 'MasonNoticeMotion.cs'
$taskArgs += Join-Path (Split-Path $SourcePath -Parent) 'MasonMobileLaunch.cs'
$taskIcon=Join-Path (Split-Path $SourcePath -Parent) 'Mason.ico'
if(Test-Path -LiteralPath $taskIcon){$taskArgs += '/win32icon:'+$taskIcon}
& (Join-Path $taskFramework 'csc.exe') @taskArgs
if ($LASTEXITCODE -ne 0) { throw '设置程序编译失败。' }
