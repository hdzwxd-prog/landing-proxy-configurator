$ErrorActionPreference='Stop'
try {
    & "$env:SystemDrive\Xiangdong\ClaudeLanding\WorkstationNetworkLock.exe" verify --app "$env:SystemDrive\Xiangdong\ClaudeLanding\claude.exe" 28485 | Out-Null
    if($LASTEXITCODE -ne 0){throw 'Missing application network rules'}
    $data=Join-Path $env:ProgramData 'ClaudeLandingA6000'
    $listeners=@(Get-NetTCPConnection -State Listen -LocalPort 28485 -ErrorAction Stop)
    if($listeners.Count -ne 1 -or $listeners[0].LocalAddress -ne '127.0.0.1'){throw 'Unexpected listener'}
    $p=Get-Process -Id $listeners[0].OwningProcess
    if($p.Path -ne (Join-Path $data 'core.exe')) {throw 'Unexpected listener owner'}
    $null=& "$PSScriptRoot\Manage-Landing.ps1" status
    if($LASTEXITCODE -ne 0){throw 'Exit unavailable'}
    exit 0
} catch { [Console]::Error.WriteLine('Selected landing unavailable. CLI launch blocked.');exit 1 }
