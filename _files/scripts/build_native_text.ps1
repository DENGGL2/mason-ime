param([Parameter(Mandatory=$true)][string]$PackageDir,[Parameter(Mandatory=$true)][string]$BuildDir)
$ErrorActionPreference='Stop'
$taskNative=Join-Path $PackageDir '_files\native'
$taskVc=$null
foreach($taskBase in @(${env:ProgramFiles(x86)},$env:ProgramFiles)){
    foreach($taskEdition in @('BuildTools','Enterprise','Community','Professional')){
        $taskCandidate=Join-Path $taskBase ('Microsoft Visual Studio\2022\'+$taskEdition+'\VC\Tools\MSVC')
        if(Test-Path -LiteralPath $taskCandidate){
            $taskVc=(Get-ChildItem -LiteralPath $taskCandidate -Directory | Sort-Object Name -Descending | Select-Object -First 1).FullName
        }
        if($taskVc){break}
    }
    if($taskVc){break}
}
$taskSdk=Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10'
$taskVersion=$null
if(Test-Path -LiteralPath (Join-Path $taskSdk 'Include')){
    $taskVersion=(Get-ChildItem -LiteralPath (Join-Path $taskSdk 'Include') -Directory | Sort-Object Name -Descending | Select-Object -First 1).Name
}
if(-not $taskVc -or -not $taskVersion){
    # 没有 C++ 工具链时沿用仓库内已提交的 x86 / x64 组件，只跳过重编译。
    Write-Warning '未找到 Visual C++ Build Tools 和 Windows SDK，复用仓库内的原生标红组件。'
    exit 0
}
[IO.Directory]::CreateDirectory($BuildDir)|Out-Null
$env:INCLUDE=$taskVc+'\include;'+$taskSdk+'\Include\'+$taskVersion+'\ucrt;'+$taskSdk+'\Include\'+$taskVersion+'\um;'+$taskSdk+'\Include\'+$taskVersion+'\shared'
foreach($taskArch in @('x64','x86')){
  $taskOut=Join-Path $taskNative $taskArch
  [IO.Directory]::CreateDirectory($taskOut)|Out-Null
  $env:LIB=$taskVc+'\lib\'+$taskArch+';'+$taskSdk+'\Lib\'+$taskVersion+'\ucrt\'+$taskArch+';'+$taskSdk+'\Lib\'+$taskVersion+'\um\'+$taskArch
  $taskResource=Join-Path $BuildDir ('MasonTextAdapter-'+$taskArch+'.res')
  & (Join-Path $taskSdk ('bin\'+$taskVersion+'\x64\rc.exe')) /nologo /c65001 ('/fo'+$taskResource) (Join-Path $taskNative 'MasonTextAdapter.rc')
  if($LASTEXITCODE -ne 0){throw '标红绘制版本资源编译失败。'}
  $taskDef=Join-Path $taskNative $(if($taskArch -eq 'x86'){'MasonTextAdapter.x86.def'}else{'MasonTextAdapter.def'})
  & (Join-Path $taskVc ('bin\Hostx64\'+$taskArch+'\cl.exe')) /nologo /LD /EHsc /MT /utf-8 /std:c++17 /O2 /DUNICODE /D_UNICODE ('/Fe:'+(Join-Path $taskOut 'Mason.dll')) ('/Fo:'+(Join-Path $BuildDir ('MasonTextAdapter-'+$taskArch+'.obj'))) (Join-Path $taskNative 'MasonTextAdapter.cpp') $taskResource /link ('/DEF:'+$taskDef) ('/IMPLIB:'+(Join-Path $BuildDir ('MasonTextAdapter-'+$taskArch+'.lib'))) ('/MAP:'+(Join-Path $BuildDir ('MasonTextAdapter-'+$taskArch+'.map'))) user32.lib gdi32.lib comctl32.lib advapi32.lib ole32.lib
  if($LASTEXITCODE -ne 0){throw ('原生标红绘制编译失败：'+$taskArch)}
}
