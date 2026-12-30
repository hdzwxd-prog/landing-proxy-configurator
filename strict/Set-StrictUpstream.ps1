param([ValidateSet('clash','wanda')][string]$Choice,[string]$Endpoint='127.0.0.1:7980',[switch]$Stop,[ValidateSet('vless','ssh')][string]$ExitServer,[switch]$VerifyInManager,[switch]$FastSwitch,[switch]$VultrSsh,[switch]$VultrVless)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'RouteListener.ps1')
$root=Join-Path $env:USERPROFILE '.ssh\GermanyRouter\StrictGermany'
$mutex=[Threading.Mutex]::new($false,'Local\StrictGermanyRoute18485')
$held=$false

# A private, authenticated loopback controller belongs to this core, never to the upstream.
function New-LocalController($config) {
    $local=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    try {
        $local.Start()
        $address='127.0.0.1:'+$local.LocalEndpoint.Port
    } finally { $local.Stop() }
    $random=[Security.Cryptography.RandomNumberGenerator]::Create()
    $bytes=New-Object byte[] 32
    try { $random.GetBytes($bytes) } finally { $random.Dispose() }
    $config | Add-Member -NotePropertyName 'external-controller' -NotePropertyValue $address -Force
    $config | Add-Member -NotePropertyName secret -NotePropertyValue ([Convert]::ToBase64String($bytes)) -Force
}

function Invoke-RouteApi($config,$core,[string]$method,[string]$suffix,[string]$body='') {
    $address=$config.'external-controller'
    if($address -notmatch '^127\.0\.0\.1:(\d+)$' -or $config.secret.Length -lt 40){throw 'Controller unavailable'}
    $api=Get-RouteListener ([int]$Matches[1])
    if(!$api -or $api.OwningProcess -ne $core.Id -or $core.HasExited){throw 'Controller owner changed'}
    $req=[Net.HttpWebRequest]::Create("http://$address/$suffix")
    $req.Proxy=$null
    $req.Method=$method
    $req.AllowAutoRedirect=$false
    $req.KeepAlive=$false
    $req.Timeout=$req.ReadWriteTimeout=1800
    $req.ServicePoint.Expect100Continue=$false
    $req.Headers['Authorization']='Bearer '+$config.secret
    if($body){
        $data=[Text.Encoding]::UTF8.GetBytes($body)
        $req.ContentType='application/json'
        $req.ContentLength=$data.Length
        $stream=$req.GetRequestStream()
        try { $stream.Write($data,0,$data.Length) } finally { $stream.Dispose() }
    }
    $response=$req.GetResponse()
    try {
        if($method -eq 'GET'){
            $reader=[IO.StreamReader]::new($response.GetResponseStream())
            try { return ($reader.ReadToEnd()|ConvertFrom-Json) } finally { $reader.Dispose() }
        }
        if([int]$response.StatusCode -ne 204){throw 'Controller rejected operation'}
    } finally { $response.Dispose() }
}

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
        if(($Choice -eq 'clash' -and $port -eq 7892) -or $port -lt 1 -or $port -gt 65535 -or $port -in @(18484,18485,18583,18584,19090)){throw 'Invalid or recursive upstream port'}
        $originalStamp=[IO.File]::GetLastWriteTimeUtc($path)
        $config=Get-Content $path -Raw | ConvertFrom-Json
        if(@($config.rules).Count -ne 1 -or $config.rules[0] -notin @('MATCH,Germany-VLESS','MATCH,Germany-SSH') -or
            $config.mode -ne 'rule' -or $config.'mixed-port' -ne 18485 -or $config.'allow-lan' -or $config.'bind-address' -ne '127.0.0.1' -or
            $config.'proxy-groups' -or $config.'proxy-providers' -or $config.listeners){throw 'Unexpected route structure'}
        if(!$ExitServer){$ExitServer=if($config.rules[0] -eq 'MATCH,Germany-SSH'){'ssh'}else{'vless'}}
        # The 0.7 UI uses Germany-VLESS as the stable Vultr exit ID, independent of transport.
        $vultr=@($config.proxies|Where-Object name -eq 'Germany-VLESS')[0]
        if($vultr.server -ne '192.248.188.234' -or $vultr.'dialer-proxy' -ne 'STRICT-UPSTREAM' -or
            !(($vultr.type -eq 'vless' -and $vultr.port -eq 443) -or ($vultr.type -eq 'ssh' -and $vultr.port -eq 22))){throw 'Invalid Vultr definition'}
        if(($VultrSsh -or $VultrVless) -and $ExitServer -ne 'vless'){throw 'Select Vultr before changing its transport'}
        if($VultrSsh -and $VultrVless){throw 'Specify only one transport'}
        $upstream=[pscustomobject]@{name='STRICT-UPSTREAM';type='http';server='127.0.0.1';port=$port}
        $config.proxies=@($upstream,$vultr)
        $config.rules=@('MATCH,Germany-VLESS')
        $identity=Join-Path $env:USERPROFILE '.ssh\id_rsa'
        function New-PinnedSshNode($name,$address,$userName) {
            $known=Join-Path $env:USERPROFILE '.ssh\known_hosts'
            if(!(Test-Path -LiteralPath $identity -PathType Leaf)){throw 'SSH identity missing'}
            $trusted=@(& "$env:WINDIR\System32\OpenSSH\ssh-keygen.exe" -F $address -f $known |
                ForEach-Object {if($_ -match '^\S+\s+(ssh-ed25519\s+[A-Za-z0-9+/=]+)'){$Matches[1]}} | Sort-Object -Unique)
            if($trusted.Count -ne 1){throw 'Missing or ambiguous pinned SSH host key'}
            return [pscustomobject]@{
                name=$name;type='ssh';server=$address;port=22;username=$userName
                'private-key'=$identity;'host-key'=$trusted;'host-key-algorithms'=@('ssh-ed25519')
                'dialer-proxy'='STRICT-UPSTREAM'
            }
        }
        $useVultrSsh=!$VultrVless -and ($VultrSsh -or $vultr.type -eq 'ssh')
        if($useVultrSsh){
            $config.proxies[1]=New-PinnedSshNode 'Germany-VLESS' '192.248.188.234' 'root'
        }
        if($ExitServer -eq 'ssh'){
            $config.proxies+= New-PinnedSshNode 'Germany-SSH' '212.121.132.230' 'h50055690'
            $config.rules=@('MATCH,Germany-SSH')
        }
        $hot=$listener -and $FastSwitch -and $config.'external-controller' -and $config.secret
        . (Join-Path $PSScriptRoot 'RouteCandidate.ps1')
        if($ExitServer -eq 'ssh'){
            $config.proxies[2]=Select-VerifiedNode $root $upstream @($config.proxies[2])
        } else {
            $sshNode=$tlsNode=$null
            if(!$VultrVless){
                try {$sshNode=New-PinnedSshNode 'Germany-VLESS' '192.248.188.234' 'root'} catch {if($VultrSsh){throw}}
            }
            if(!$VultrSsh){
                try {$tlsNode=Get-VultrTlsNode $vultr $root} catch {if(!$sshNode){throw}}
            }
            if($VultrVless -and !$tlsNode){throw 'VLESS profile unavailable'}
            $options=if($Choice -eq 'clash'){@($tlsNode,$sshNode)}else{@($sshNode,$tlsNode)}
            $config.proxies[1]=Select-VerifiedNode $root $upstream $options
            $useVultrSsh=$config.proxies[1].type -eq 'ssh'
        }
        if([IO.File]::GetLastWriteTimeUtc($path) -ne $originalStamp -or
           (Get-RouteListener 18485).OwningProcess -ne $listener.OwningProcess -or
           ($listener -and $p.HasExited)){throw 'Route changed during verification'}
        if($hot){
            if($config.'external-controller' -eq $endpointValue){throw 'Invalid upstream port'}
        } else { New-LocalController $config }
        $newPath=$path+'.pending'
        [IO.File]::WriteAllText($newPath,($config|ConvertTo-Json -Depth 30),[Text.UTF8Encoding]::new($false))
        if($hot){
            try {
                Invoke-RouteApi $config $p PUT 'configs?force=true' (@{path=$newPath}|ConvertTo-Json -Compress)
                Invoke-RouteApi $config $p DELETE 'connections'
                $runtime=Invoke-RouteApi $config $p GET 'configs'
                if($runtime.mode -ne 'rule'){throw 'Unexpected runtime mode'}
                $active=Invoke-RouteApi $config $p GET 'rules'
                $expectedName=$config.rules[0].Substring(6)
                if(@($active.rules).Count -ne 1 -or $active.rules[0].type -ne 'Match' -or $active.rules[0].proxy -ne $expectedName -or
                   (Get-RouteListener 18485).OwningProcess -ne $p.Id){throw 'Config not active'}
                [IO.File]::Replace($newPath,$path,($path+'.previous'))
                Set-Content (Join-Path $root 'upstream-choice.txt') $Choice -Encoding ASCII
                [IO.File]::Delete((Join-Path $root 'exit-blocked.txt'))
                Set-Content (Join-Path $root 'enabled.txt') 'true' -Encoding ASCII
            } catch {
                # Ambiguous cutover must not leave the old exit active.
                Set-Content (Join-Path $root 'enabled.txt') 'false' -Encoding ASCII
                if(!$p.HasExited){Stop-Process -InputObject $p -ErrorAction Stop}
                throw 'Live route change unconfirmed. Stopped the application proxy.'
            }
            if(!$VerifyInManager){ & (Join-Path $root 'Start-StrictGermany.ps1') -CheckOnly }
            return
        }
        $savedPaths=$env:SAFE_PATHS
        try {
            if($ExitServer -eq 'ssh' -or $useVultrSsh){$env:SAFE_PATHS=$identity}
            & $exe -t -d $root -f $newPath *> $null
            if($LASTEXITCODE -ne 0){throw 'Candidate configuration rejected'}
        } finally {$env:SAFE_PATHS=$savedPaths}
    }
    if($Stop){Set-Content (Join-Path $root 'enabled.txt') 'false' -Encoding ASCII}
    if($listener){
        Stop-Process -InputObject $p -ErrorAction Stop
        if(!$p.WaitForExit(5000)){throw 'Could not stop existing route'}
    }
    if($Stop){Write-Output 'Germany-only stopped; Firefox and Claude remain network-restricted.';exit 0}
    [IO.File]::Replace($newPath,$path,($path+'.previous'))
    Set-Content (Join-Path $root 'upstream-choice.txt') $Choice -Encoding ASCII
    [IO.File]::Delete((Join-Path $root 'exit-blocked.txt'))
    Set-Content (Join-Path $root 'enabled.txt') 'true' -Encoding ASCII
    # Only the verified choice can reach application startup.
    & (Join-Path $root 'Start-StrictGermany.ps1') -VerifyInManager:$VerifyInManager
} finally {if($held){$mutex.ReleaseMutex()};$mutex.Dispose()}
