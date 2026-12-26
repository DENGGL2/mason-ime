param([string]$OutputDir, [string]$DependencyDir)
$ErrorActionPreference = 'Stop'
$ui = Join-Path (Split-Path $PSScriptRoot -Parent) 'ui'
if (!$OutputDir) { $OutputDir = $ui }
if (!$DependencyDir) { $DependencyDir = Join-Path (Split-Path $ui -Parent) '../build/voice-dependencies' }
New-Item -ItemType Directory -Path $OutputDir,$DependencyDir -Force | Out-Null
$output = (Resolve-Path -LiteralPath $OutputDir).Path
$cache = (Resolve-Path -LiteralPath $DependencyDir).Path
$version = '2.2.1'
$packages = @(
    @{ Name = 'NAudio.Core'; Hash = '794645DBFD30E4880663D52D9D9224D55C301FA54228FF623C95D572C7887347' },
    @{ Name = 'NAudio.WinMM'; Hash = '48DA978D715F219489C050EE8C32C64F80FF73718EBA237EBCBC636BA5902BE3' }
)
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach ($dependency in $packages) {
    $id = $dependency.Name.ToLowerInvariant()
    $package = Join-Path $cache "$id.$version.nupkg"
    if (!(Test-Path -LiteralPath $package)) {
        $pending = $package + '.download'
        try {
            Invoke-WebRequest -UseBasicParsing -TimeoutSec 60 -Uri "https://api.nuget.org/v3-flatcontainer/$id/$version/$id.$version.nupkg" -OutFile $pending
            if ((Get-FileHash -Algorithm SHA256 -LiteralPath $pending).Hash -ne $dependency.Hash) { throw "$id checksum mismatch" }
            Move-Item -LiteralPath $pending -Destination $package -Force
        } finally {
            if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending }
        }
    }
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $package).Hash -ne $dependency.Hash) { throw "$id checksum mismatch" }
    $archive = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        $dll = $dependency.Name + '.dll'
        $entry = $archive.GetEntry("lib/netstandard2.0/$dll")
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $output $dll), $true)
    } finally { $archive.Dispose() }
}
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
if (!(Test-Path -LiteralPath (Join-Path $framework 'csc.exe'))) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319'
}
$speech = Get-ChildItem -LiteralPath (Join-Path $env:WINDIR 'Microsoft.NET/assembly/GAC_MSIL/System.Speech') -Filter 'System.Speech.dll' -Recurse -File | Select-Object -First 1
if (!$speech) { throw 'System.Speech.dll was not found in .NET Framework.' }
$refs = @('System.dll','System.Core.dll','System.Xaml.dll','System.Web.Extensions.dll')
$refs += $speech.FullName
$refs += Join-Path $framework 'netstandard.dll'
$windowsUnionRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/UnionMetadata'
$windowsKitVersion = Get-ChildItem -LiteralPath $windowsUnionRoot -Directory -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$windowsKitVersion) { throw 'Windows SDK UnionMetadata was not found.' }
$windowsWinmd = Join-Path $windowsKitVersion.FullName 'Windows.winmd'
if (!(Test-Path -LiteralPath $windowsWinmd)) { throw 'Windows.winmd was not found.' }
$refs += $windowsWinmd
$runtimeGac = Join-Path $env:WINDIR 'Microsoft.NET/assembly/GAC_MSIL'
foreach ($runtimeAssembly in @('System.Runtime.WindowsRuntime','System.Runtime.InteropServices.WindowsRuntime','System.Runtime')) {
    $runtimeReference = Get-ChildItem -LiteralPath (Join-Path $runtimeGac $runtimeAssembly) -Filter ($runtimeAssembly + '.dll') -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 1
    if (!$runtimeReference) { throw "$runtimeAssembly.dll was not found in the .NET Framework GAC." }
    $refs += $runtimeReference.FullName
}
foreach ($name in @('PresentationFramework.dll','PresentationCore.dll','WindowsBase.dll','UIAutomationClient.dll','UIAutomationTypes.dll')) {
    $refs += Join-Path $framework "WPF/$name"
}
foreach ($dependency in $packages) { $refs += Join-Path $output ($dependency.Name + '.dll') }
$compile = @('/nologo','/target:winexe','/optimize+','/codepage:65001',('/out:' + (Join-Path $output 'Mason.Voice.exe')),('/win32icon:' + (Join-Path $ui 'Mason.ico')))
$compile += '/win32manifest:' + (Join-Path $ui 'Mason.Voice.manifest')
$compile += $refs | ForEach-Object { '/r:' + $_ }
foreach ($file in @('MasonPaths.cs','MasonVoiceOptions.cs','MasonVoiceKeyboardHook.cs','MasonVoiceSmtcMediaSession.cs','MasonVoiceAudio.cs','MasonVoiceActivity.cs','MasonVoicePauses.cs','MasonVoiceOnline.cs','MasonVoiceOffline.cs','MasonVoiceTarget.cs','MasonVoiceIcons.cs','MasonNoticeMotion.cs','MasonVoiceNotice.cs','MasonVoiceProgram.cs')) {
    $compile += Join-Path $ui $file
}
& (Join-Path $framework 'csc.exe') @compile
if ($LASTEXITCODE -ne 0) { throw 'Desktop voice build failed.' }
foreach ($file in @('NAudio-LICENSE.txt', 'Mason.Voice.exe.config', 'Mason.SileroVad.onnx', 'Mason.SileroVad-LICENSE.txt')) {
    if ($output -ne $ui) { Copy-Item -LiteralPath (Join-Path $ui $file) -Destination $output -Force }
}
