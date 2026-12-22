param([ValidateSet('clash','wanda')][string]$Choice,[string]$Endpoint='127.0.0.1:7980',[switch]$Stop,[ValidateSet('vless','ssh')][string]$ExitServer,[switch]$VerifyInManager)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'RouteListener.ps1')
$root=Join-Path $env:USERPROFILE '.ssh\GermanyRouter\StrictGermany'
$mutex=[Threading.Mutex]::new($false,'Local\StrictGermanyRoute18485')
$held=$false
try {
    try{$held=$mutex.WaitOne(30000)}catch [Threading.AbandonedMutexException]{$held=$true}
    if(-not $held){throw 'Another Germany-only operation is in progress.'}
    $exe=Join-Path $root 'strict-germany-core.exe'
    $listener=Get-RouteListener 18485
    if($listener){$p=Get-Process -Id $listener.OwningProcess;if($p.Path -ne $exe){throw 'Unexpected port owner; refused.'}}
    $path=Join-Path $root 'config.json'
    if(-not $Stop){
        if(-not $Choice){throw 'Explicit channel choice required'}
        $endpointValue=if($Choice -eq 'wanda'){'127.0.0.1:7892'}else{$Endpoint.Trim()}
        if($endpointValue -notmatch '^127\.0\.0\.1:(\d+)$'){throw 'Only local HTTP/mixed upstreams are supported'}
        $port=[int]$Matches[1]
        if($port -lt 1 -or $port -gt 65535 -or $port -in @(18484,18485,18583,18584,19090)){throw 'Invalid or recursive upstream port'}
        $config=Get-Content $path -Raw | ConvertFrom-Json
        if(@($config.rules).Count -ne 1 -or $config.rules[0] -notin @('MATCH,Germany-VLESS','MATCH,Germany-SSH') -or
            $config.mode -ne 'rule' -or $config.'mixed-port' -ne 18485 -or $config.'allow-lan' -or
            $config.'proxy-groups' -or $config.'proxy-providers' -or $config.listeners){throw 'Unexpected route structure'}
        if(!$ExitServer){$ExitServer=if($config.rules[0] -eq 'MATCH,Germany-SSH'){'ssh'}else{'vless'}}
        $vless=@($config.proxies|Where-Object name -eq 'Germany-VLESS')[0]
        if($vless.type -ne 'vless' -or $vless.server -ne '192.248.188.234' -or $vless.port -ne 443 -or $vless.'dialer-proxy' -ne 'STRICT-UPSTREAM'){throw 'Missing original VLESS definition'}
        $upstream=[pscustomobject]@{name='STRICT-UPSTREAM';type='http';server='127.0.0.1';port=$port}
        $config.proxies=@($upstream,$vless)
        $config.rules=@('MATCH,Germany-VLESS')
        if($ExitServer -eq 'ssh'){
            $identity=Join-Path $env:USERPROFILE '.ssh\id_rsa'
            $known=Join-Path $env:USERPROFILE '.ssh\known_hosts'
            if(!(Test-Path -LiteralPath $identity -PathType Leaf)){throw 'SSH identity missing'}
            $trusted=@(& "$env:WINDIR\System32\OpenSSH\ssh-keygen.exe" -F '212.121.132.230' -f $known |
                ForEach-Object {if($_ -match '^\S+\s+(ssh-ed25519\s+[A-Za-z0-9+/=]+)'){$Matches[1]}} | Sort-Object -Unique)
            if($trusted.Count -ne 1){throw 'Missing or ambiguous pinned SSH host key'}
            $config.proxies+= [pscustomobject]@{
                name='Germany-SSH';type='ssh';server='212.121.132.230';port=22;username='h50055690'
                'private-key'=$identity;'host-key'=$trusted;'host-key-algorithms'=@('ssh-ed25519')
                'dialer-proxy'='STRICT-UPSTREAM'
            }
            $config.rules=@('MATCH,Germany-SSH')
        }
        $newPath=$path+'.pending'
        [IO.File]::WriteAllText($newPath,($config|ConvertTo-Json -Depth 30),[Text.UTF8Encoding]::new($false))
        $savedPaths=$env:SAFE_PATHS
        try {
            if($ExitServer -eq 'ssh'){$env:SAFE_PATHS=$identity}
            & $exe -t -d $root -f $newPath *> $null
            if($LASTEXITCODE -ne 0){throw 'Candidate configuration rejected'}
        } finally {$env:SAFE_PATHS=$savedPaths}
    }
    if($listener){
        Stop-Process -InputObject $p -ErrorAction Stop
        if(!$p.WaitForExit(5000)){throw 'Could not stop existing route'}
    }
    if($Stop){Set-Content (Join-Path $root 'enabled.txt') 'false' -Encoding ASCII;Write-Output 'Germany-only stopped; Firefox and Claude remain network-restricted.';exit 0}
    [IO.File]::Replace($newPath,$path,($path+'.previous'))
    Set-Content (Join-Path $root 'upstream-choice.txt') $Choice -Encoding ASCII
    Set-Content (Join-Path $root 'enabled.txt') 'true' -Encoding ASCII
    # Keep the user's explicit choice even on failure. Never select a working alternate.
    & (Join-Path $root 'Start-StrictGermany.ps1') -VerifyInManager:$VerifyInManager
} finally {if($held){$mutex.ReleaseMutex()};$mutex.Dispose()}
