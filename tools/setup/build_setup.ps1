param(
    [Parameter(Mandatory=$true)][string]$PackageZip,
    [Parameter(Mandatory=$true)][string]$OutputExe,
    [Parameter(Mandatory=$true)][string]$BuildDir
)
$ErrorActionPreference='Stop'
$taskRepo=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$taskZip=[IO.Path]::GetFullPath($PackageZip)
$taskOutput=[IO.Path]::GetFullPath($OutputExe)
$taskBuild=[IO.Path]::GetFullPath($BuildDir)
if(-not(Test-Path -LiteralPath $taskZip -PathType Leaf)){throw '找不到安装 ZIP。'}
if(Test-Path -LiteralPath $taskBuild){throw '构建目录已存在；请保留现有内容并选择新目录。'}
if(Test-Path -LiteralPath $taskOutput){throw '安装器输出已存在；为避免覆盖，请选择新文件名。'}
$taskOutputParent=Split-Path -Parent $taskOutput
if(-not(Test-Path -LiteralPath $taskOutputParent -PathType Container)){throw '安装器输出目录不存在。'}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$taskArchive=[IO.Compression.ZipFile]::OpenRead($taskZip)
try{
    $taskEntry=$taskArchive.GetEntry('_files/install-manifest.json')
    if(-not $taskEntry){throw '安装 ZIP 缺少清单。'}
    $taskReader=New-Object IO.StreamReader($taskEntry.Open(),[Text.Encoding]::UTF8)
    try{$taskManifest=$taskReader.ReadToEnd() | ConvertFrom-Json}finally{$taskReader.Dispose()}
    if($taskManifest.Product -ne 'Mason' -or $taskManifest.Version -notmatch '^\d+\.\d+\.\d+$'){throw '安装 ZIP 的产品或版本信息无效。'}
}finally{$taskArchive.Dispose()}

New-Item -ItemType Directory -Path $taskBuild | Out-Null
$taskZipName='Mason-'+$taskManifest.Version+'-Windows.zip'
$taskStagedZip=Join-Path $taskBuild $taskZipName
Copy-Item -LiteralPath $taskZip -Destination $taskStagedZip
$taskHash=(Get-FileHash -LiteralPath $taskStagedZip -Algorithm SHA256).Hash.ToLowerInvariant()
$taskInfo=Join-Path $taskBuild 'setup-info.txt'
Set-Content -LiteralPath $taskInfo -Value @($taskManifest.Version,$taskHash) -Encoding ASCII

$taskIcon=Join-Path $taskBuild 'Mason.ico'
$taskArchive=[IO.Compression.ZipFile]::OpenRead($taskStagedZip)
try{
    $taskIconEntry=$taskArchive.GetEntry('_files/ui/Mason.ico')
    if(-not $taskIconEntry){throw '安装 ZIP 缺少 Mason 图标。'}
    [IO.Compression.ZipFileExtensions]::ExtractToFile($taskIconEntry,$taskIcon,$false)
}finally{$taskArchive.Dispose()}

$taskFramework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if(-not(Test-Path -LiteralPath (Join-Path $taskFramework 'csc.exe'))){$taskFramework=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'}
$taskBootstrap=Join-Path $taskBuild 'Mason.SetupBootstrap.exe'
$taskSource=Join-Path $PSScriptRoot 'MasonSetupBootstrap.cs'
$taskVersionSource=Join-Path $taskBuild 'SetupVersion.cs'
$taskVersion=[string]$taskManifest.Version
$taskAssemblyVersion=$taskVersion+'.0'
@(
    'using System.Reflection;'
    '[assembly: AssemblyProduct("Mason")]'
    ('[assembly: AssemblyVersion("'+$taskAssemblyVersion+'")]')
    ('[assembly: AssemblyFileVersion("'+$taskAssemblyVersion+'")]')
    ('[assembly: AssemblyInformationalVersion("'+$taskVersion+'")]')
) | Set-Content -LiteralPath $taskVersionSource -Encoding ASCII
$taskManifest=Join-Path $PSScriptRoot 'MasonSetupBootstrap.manifest'
$taskArgs=@('/nologo','/target:winexe','/optimize+','/codepage:65001',('/out:'+$taskBootstrap),('/win32icon:'+$taskIcon),('/win32manifest:'+$taskManifest),('/resource:'+$taskStagedZip+',Mason.Setup.PackageZip'),('/resource:'+$taskInfo+',Mason.Setup.Info'),'/r:System.dll','/r:System.Core.dll','/r:System.Drawing.dll','/r:System.Windows.Forms.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll',$taskSource,$taskVersionSource)
& (Join-Path $taskFramework 'csc.exe') @taskArgs
if($LASTEXITCODE -ne 0){throw '安装启动器编译失败。'}
Copy-Item -LiteralPath $taskBootstrap -Destination $taskOutput
if(-not(Test-Path -LiteralPath $taskOutput -PathType Leaf)){throw '未生成安装器。'}
Get-Item -LiteralPath $taskOutput | Select-Object FullName,Length,LastWriteTime
