param([Parameter(Mandatory)][int]$ExpectedOwner,[Parameter(Mandatory)][long]$Stamp,[switch]$VerifyInManager)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'RouteListener.ps1')
$root=Join-Path $env:USERPROFILE '.ssh\GermanyRouter\StrictGermany'
$path=Join-Path $root 'config.json'
$exe=Join-Path $root 'strict-germany-core.exe'
$mutex=[Threading.Mutex]::new($false,'Local\StrictGermanyRoute18485')
$held=$false
function Assert-SameSelection {
    if((Test-Path -LiteralPath "$root\exit-blocked.txt") -or (Get-Content -LiteralPath "$root\enabled.txt" -Raw).Trim() -ne 'true' -or
       [IO.File]::GetLastWriteTimeUtc($path).Ticks -ne $Stamp){throw 'Selection changed'}
    $listener=Get-RouteListener 18485
    if([int]$listener.OwningProcess -ne $ExpectedOwner){throw 'Listener changed'}
}
try {
    try{$held=$mutex.WaitOne(3000)}catch [Threading.AbandonedMutexException]{$held=$true}
    if(!$held){throw 'Manual operation in progress'}
    Assert-SameSelection
    $config=Get-Content -LiteralPath $path -Raw|ConvertFrom-Json
    if($config.'mixed-port' -ne 18485 -or $config.'allow-lan' -or $config.'bind-address' -ne '127.0.0.1' -or
       $config.mode -ne 'rule' -or $config.'proxy-providers' -or $config.'proxy-groups' -or $config.listeners -or
       @($config.rules).Count -ne 1 -or $config.rules[0] -notin @('MATCH,Germany-VLESS','MATCH,Germany-SSH')){throw 'Unexpected route'}
    $source=@($config.proxies|Where-Object name -eq 'STRICT-UPSTREAM')
    $nodes=@($config.proxies|Where-Object name -eq $config.rules[0].Substring(6))
    $dest=if($config.rules[0] -eq 'MATCH,Germany-SSH'){'212.121.132.230'}else{'192.248.188.234'}
    if($nodes.Count -ne 1 -or $nodes[0].server -ne $dest -or $nodes[0].'dialer-proxy' -ne 'STRICT-UPSTREAM' -or
       $source.Count -ne 1 -or $source[0].type -ne 'http' -or $source[0].server -ne '127.0.0.1' -or
       $source[0].port -in @(18484,18485) -or $source[0].'dialer-proxy'){throw 'Unexpected upstream or destination'}
    if($ExpectedOwner -gt 0){
        $process=Get-Process -Id $ExpectedOwner
        if($process.Path -ne $exe){throw 'Wrong executable'}
        Assert-SameSelection
        if($process.HasExited){throw 'Process changed'}
        Stop-Process -InputObject $process -ErrorAction Stop
        if(!$process.WaitForExit(5000)){throw 'Original core did not stop'}
    }
    & "$root\Start-StrictGermany.ps1" -VerifyInManager:$VerifyInManager
} finally {
    if($held){$mutex.ReleaseMutex()}
    $mutex.Dispose()
}
