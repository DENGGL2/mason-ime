param([string]$OutputDir, [string]$PackagePath)
$ErrorActionPreference = 'Stop'
$ui = Join-Path (Split-Path $PSScriptRoot -Parent) 'ui'
if (!$OutputDir) { $OutputDir = $ui }
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
$output = (Resolve-Path -LiteralPath $OutputDir).Path
$qr = Join-Path $output 'QRCoder.dll'
$qrHash = '5AE2792C76262943A4E34140BBD64B2AA7D9ED5C5822680C00D9EAA322412680'
if (!(Test-Path -LiteralPath $qr)) {
    $download = $null
    try {
        if (!$PackagePath) {
            $download = Join-Path $output ('qrcoder.' + [Guid]::NewGuid().ToString('N') + '.download')
            Invoke-WebRequest -UseBasicParsing -TimeoutSec 60 -Uri 'https://api.nuget.org/v3-flatcontainer/qrcoder/1.6.0/qrcoder.1.6.0.nupkg' -OutFile $download
            $PackagePath = $download
        }
        $package = (Resolve-Path -LiteralPath $PackagePath).Path
        if ((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne 'D84BFFE9DECF1FA2B8755610407959F998209029C3B6B95A1B282CEB9983A36F') {
            throw 'QRCoder package checksum did not match.'
        }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($package)
        try { [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('lib/net40/QRCoder.dll'), $qr) }
        finally { $archive.Dispose() }
    } finally {
        if ($download -and (Test-Path -LiteralPath $download)) { Remove-Item -LiteralPath $download }
    }
}
if ((Get-FileHash -LiteralPath $qr -Algorithm SHA256).Hash -ne $qrHash) { throw 'QRCoder library checksum did not match.' }
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
if (!(Test-Path -LiteralPath (Join-Path $framework 'csc.exe'))) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319'
}
$compile = @('/nologo', '/target:winexe', '/optimize+', '/codepage:65001',
    ('/out:' + (Join-Path $output 'Mason.Mobile.exe')), ('/win32icon:' + (Join-Path $ui 'Mason.ico')),
    '/r:System.Web.Extensions.dll', '/r:System.Security.dll', '/r:System.Xaml.dll', ('/r:' + $qr))
foreach ($library in @('PresentationFramework.dll', 'PresentationCore.dll', 'WindowsBase.dll', 'UIAutomationClient.dll', 'UIAutomationTypes.dll')) {
    $compile += '/r:' + (Join-Path $framework ('WPF/' + $library))
}
foreach ($source in @('MasonMobileProgram.cs', 'MasonMobileTransport.cs', 'MasonMobileTarget.cs', 'MasonMobileLaunch.cs',
                      'MasonVoiceTarget.cs', 'MasonVoiceOptions.cs', 'MasonVoiceKeyboardHook.cs', 'MasonPaths.cs')) {
    $compile += Join-Path $ui $source
}
& (Join-Path $framework 'csc.exe') @compile
if ($LASTEXITCODE -ne 0) { throw 'Mason mobile receiver build failed.' }
if ($output -ne $ui) { Copy-Item -LiteralPath (Join-Path $ui 'QRCoder-LICENSE.txt') -Destination $output -Force }
