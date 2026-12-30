param([switch]$CheckOnly,[switch]$VerifyInManager)
. (Join-Path $PSScriptRoot 'RouteListener.ps1')
$ErrorActionPreference='Stop'
$root=Join-Path $env:USERPROFILE '.ssh\GermanyRouter\StrictGermany'
$exe=Join-Path $root 'strict-germany-core.exe'
if((Test-Path -LiteralPath (Join-Path $root 'exit-blocked.txt')) -or
   (Get-Content -LiteralPath (Join-Path $root 'enabled.txt') -Raw).Trim() -ne 'true'){throw 'Landing stopped or locked'}
$configPath=Join-Path $root 'config.json'
$stamp=[IO.File]::GetLastWriteTimeUtc($configPath)
$config=Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
if(@($config.rules).Count -ne 1 -or $config.mode -ne 'rule' -or $config.'mixed-port' -ne 18485){throw 'Unexpected route'}
$up=@($config.proxies|Where-Object name -eq 'STRICT-UPSTREAM')
if($config.'bind-address' -ne '127.0.0.1' -or $config.'allow-lan' -or $config.listeners -or
   $config.'proxy-groups' -or $config.'proxy-providers' -or $up.Count -ne 1 -or
   $up[0].type -ne 'http' -or $up[0].server -ne '127.0.0.1' -or $up[0].'dialer-proxy' -or
   $up[0].port -lt 1 -or $up[0].port -gt 65535 -or $up[0].port -in @(18484,18485)){throw 'Invalid upstream'}
$nas=$config.rules[0] -eq 'MATCH,Germany-SSH'
if($nas){
    $expected=@('212.121.132.230')
} elseif($config.rules[0] -eq 'MATCH,Germany-VLESS'){
    $expected=@('192.248.188.234','2a05:f480:1800:2d04:5400:5ff:fe92:1848')
} else {throw 'Unexpected exit rule'}
$nodes=@($config.proxies|Where-Object name -eq $config.rules[0].Substring(6))
$node=$nodes[0]
if($nodes.Count -ne 1 -or $node.server -ne $expected[0] -or $node.'dialer-proxy' -ne 'STRICT-UPSTREAM'){throw 'Invalid exit destination'}
$ssh=$node.type -eq 'ssh'
if($ssh){
    $identity=Join-Path $env:USERPROFILE '.ssh\id_rsa'
    $login=if($nas){'h50055690'}else{'root'}
    if($node.username -ne $login -or $node.port -ne 22 -or @($node.'host-key').Count -ne 1 -or
       @($node.'host-key')[0] -notmatch '^ssh-ed25519 [A-Za-z0-9+/=]+$' -or
       $node.'private-key' -ne $identity){throw 'Invalid SSH route'}
} elseif($nas -or $node.type -ne 'vless' -or $node.port -ne 443){throw 'Invalid exit transport'}
$listener=Get-RouteListener 18485
if($listener) {
    $owner=Get-Process -Id $listener[0].OwningProcess -ErrorAction Stop
    if($owner.Path -ne $exe){throw '18485 is owned by another program; refused.'}
} elseif($CheckOnly) {
    throw 'Germany entry 127.0.0.1:18485 is not running. Open Landing Proxy Configurator and enable the Claude/Firefox Germany route first. Login was not started; no ordinary proxy fallback.'
} else {
    if(!$ssh) {
        . (Join-Path $root 'RouteCandidate.ps1')
        $null=Get-VultrTlsNode $node $root
        if(!(Test-DestinationBinding $up[0] $node)){throw 'PREFLIGHT_DNS'}
    }
    foreach($name in @('core.out.log','core.err.log')) {
        $log=Join-Path $root $name
        if((Test-Path $log) -and (Get-Item $log).Length -gt 2MB){Move-Item $log ($log+'.previous') -Force}
    }
    $savedPaths=$env:SAFE_PATHS
    try {
        if($ssh -or $config.'external-controller'){
            $env:SAFE_PATHS=Join-Path $env:USERPROFILE '.ssh\id_rsa'
        }
        $owner=Start-Process -FilePath $exe -ArgumentList ('-d "'+$root+'" -f "'+(Join-Path $root 'config.json')+'"') -WindowStyle Hidden -RedirectStandardOutput (Join-Path $root 'core.out.log') -RedirectStandardError (Join-Path $root 'core.err.log') -PassThru
    } finally {$env:SAFE_PATHS=$savedPaths}
    $wait=[Diagnostics.Stopwatch]::StartNew()
    do {
        if($owner.HasExited){throw 'Route process exited before listening'}
        $ready=Get-RouteListener 18485
        if($ready){
            if($ready.OwningProcess -ne $owner.Id){throw 'Unexpected listener during startup'}
            break
        }
        Start-Sleep -Milliseconds 40
    } while($wait.ElapsedMilliseconds -lt 5000)
    if(!$ready){throw 'Route listener did not start in 5 seconds'}
}
# Only the GUI supplies its own fresh IP measurement. Login checks always run here.
if($VerifyInManager -and !$CheckOnly){return}
$verified=$false
$noProxy=$env:NO_PROXY
try {
    $env:NO_PROXY=$null
    foreach($url in @('https://api.ipify.org','https://ipinfo.io/ip')) {
        $result=& "$env:WINDIR\System32\curl.exe" -q --silent --fail --proxy http://127.0.0.1:18485 --connect-timeout 8 --max-time 12 $url
        if($LASTEXITCODE -ne 0){continue}
        if("$result".Trim() -notin $expected){throw 'Exit does not match selected server'}
        $current=Get-RouteListener 18485
        if($owner.HasExited -or $current.OwningProcess -ne $owner.Id -or [IO.File]::GetLastWriteTimeUtc($configPath) -ne $stamp){throw 'Route changed during verification'}
        $verified=$true
        break
    }
} finally {$env:NO_PROXY=$noProxy}
if(-not $verified){throw 'Germany-only exit check failed. No alternative route was selected.'}
Write-Output ('Strict Germany verified: '+$result)
