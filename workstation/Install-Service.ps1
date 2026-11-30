$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$data=Join-Path $env:ProgramData 'ClaudeLandingA6000'
$program=Join-Path $env:ProgramFiles 'ClaudeLandingA6000'
$cliDir='C:\Xiangdong\ClaudeLanding'
$bin=Join-Path $cliDir 'bin'
$service='ClaudeLandingA6000'
$core=Join-Path $data 'core.exe'
if((Get-Service $service -ErrorAction SilentlyContinue).Status -eq 'Running'){throw 'Stop the existing landing before upgrading'}
foreach($choice in 'germany','nas04'){
    $cfg=Join-Path $data ($choice+'.json')
    $output=& $core -d $data -f $cfg -t 2>&1
    if($LASTEXITCODE){throw "Core rejected $choice config"}
}
[void][IO.Directory]::CreateDirectory($bin)
$compiler=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$svcExe=Join-Path $program 'LandingService.exe'
& $compiler /nologo /platform:x64 /target:winexe /r:System.ServiceProcess.dll "/out:$svcExe" "$data\LandingService.cs"
if($LASTEXITCODE){throw 'Compiling Windows service failed'}
& $compiler /nologo /target:exe "/out:$bin\LoginBrowser.exe" "$data\LoginBrowser.cs"
if($LASTEXITCODE){throw 'Compiling browser handoff failed'}
foreach($file in 'Claude.cmd','Check-Entry.ps1','landing.cmd'){Copy-Item -LiteralPath (Join-Path $data $file) -Destination $bin -Force}
Copy-Item -LiteralPath (Join-Path $data 'Landing.ps1') -Destination (Join-Path $bin 'Manage-Landing.ps1') -Force
if(!(Get-Service $service -ErrorAction SilentlyContinue)){
    $result=Invoke-CimMethod -ClassName Win32_Service -MethodName Create -Arguments @{
        Name=$service; DisplayName='A6000 landing proxy';PathName=('"'+$svcExe+'"')
        StartMode='Manual'; StartName='NT AUTHORITY\LocalService';ServiceType=[byte]16;ErrorControl=[byte]1
    }
    if($result.ReturnValue){throw ('Service creation failed '+$result.ReturnValue)}
}
$record=Get-CimInstance Win32_Service -Filter "Name='ClaudeLandingA6000'"
if($record.StartName -ne 'NT AUTHORITY\LocalService' -or $record.PathName -ne ('"'+$svcExe+'"')){throw 'Unexpected service identity or binary'}
$null=& sc.exe sidtype $service unrestricted
if($LASTEXITCODE){throw 'Failed to enable per-service access token'}
$sid=(New-Object Security.Principal.NTAccount("NT SERVICE",$service)).Translate([Security.Principal.SecurityIdentifier]).Value
function Grant-ServiceAccess([string]$Path,[string]$Perm) {
    $null=& icacls.exe $Path /grant ("*"+$sid+":"+$Perm)
    if($LASTEXITCODE){throw 'Failed to grant scoped service access'}
}
Grant-ServiceAccess $program '(OI)(CI)RX'
Grant-ServiceAccess $data '(OI)(CI)RX'
Grant-ServiceAccess (Join-Path $data 'nas04.key') 'R'
Grant-ServiceAccess (Join-Path $data 'providers') '(OI)(CI)M'
foreach($name in 'cache.db','health.txt','germany.preferred','nas04.preferred'){
    $p=Join-Path $data $name
    if(!(Test-Path $p)){[IO.File]::WriteAllBytes($p,[byte[]]@())}
    Grant-ServiceAccess $p 'M'
}
$defaultCli=(Get-Command claude.exe -CommandType Application).Source
& "$cliDir\WorkstationNetworkLock.exe" verify --app $defaultCli 28485 --app "$cliDir\claude.exe" 28485 --app "$cliDir\isolation-check.exe" 28485
if($LASTEXITCODE){throw 'CLI or probe missing required OS rules'}
Start-Service $service
Write-Output 'Service started'
