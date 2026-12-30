# Probes never bind the application port or receive a controller.
function Get-VultrTlsNode($CurrentNode, $Directory) {
    $node=$CurrentNode
    if($node.type -ne 'vless'){
        $ref=Join-Path $Directory 'vultr-source.txt'
        if(!(Test-Path -LiteralPath $ref)){return}
        $source=(Get-Content -LiteralPath $ref -Raw).Trim()
        if($source -notmatch '^config\.json\.bak-[0-9]{14}$'){throw 'Invalid TLS source'}
        $backup=Get-Content -LiteralPath (Join-Path $Directory $source) -Encoding UTF8 -Raw | ConvertFrom-Json
        $node=@($backup.proxies|Where-Object name -eq 'Germany-VLESS')[0]
    }
    if($node.type -ne 'vless' -or $node.server -ne '192.248.188.234' -or $node.port -ne 443 -or
       $node.network -ne 'ws' -or $node.tls -ne $true -or $node.'skip-cert-verify' -or
       !$node.servername -or $node.servername -ne $node.'ws-opts'.headers.Host -or
       !$node.'ws-opts'.path -or !$node.uuid -or $node.'dialer-proxy' -ne 'STRICT-UPSTREAM'){
        throw 'Invalid TLS profile'
    }
    return [pscustomobject]@{
        name='Germany-VLESS';type='vless';server='192.248.188.234';port=443;tls=$true
        uuid=$node.uuid;network='ws';servername=$node.servername;'skip-cert-verify'=$false;udp=$false
        'ws-opts'=@{path=$node.'ws-opts'.path;headers=@{Host=$node.servername}}
        'dialer-proxy'='STRICT-UPSTREAM'
    }
}

# This installation's VLESS identity must still resolve to the pinned VPS.
# No UUID, user login or server path is sent to the resolver.
function Test-DestinationBinding($Source,$Target) {
    if($Target.type -ne 'vless'){return $true}
    if($Target.servername -notmatch '^[a-zA-Z0-9.-]+$'){return $false}
    $question=[uri]::EscapeDataString($Target.servername)
    foreach($base in 'https://dns.google/resolve','https://cloudflare-dns.com/dns-query'){
        try {
            $q=[Net.HttpWebRequest]::Create($base+'?type=A&name='+$question)
            $q.Proxy=[Net.WebProxy]::new('127.0.0.1',[int]$Source.port)
            $q.Accept='application/dns-json'
            $q.AllowAutoRedirect=$false
            $q.KeepAlive=$false
            $q.Timeout=$q.ReadWriteTimeout=4000
            $response=$q.GetResponse()
            try {
                $reader=[IO.StreamReader]::new($response.GetResponseStream())
                try {$record=$reader.ReadToEnd()|ConvertFrom-Json} finally {$reader.Dispose()}
            } finally {$response.Dispose()}
            $addresses=@($record.Answer|Where-Object type -eq 1|ForEach-Object {$_.data}|Sort-Object -Unique)
            if($record.Status -eq 0 -and $addresses.Count){return ($addresses.Count -eq 1 -and $addresses[0] -eq $Target.server)}
        } catch {continue}
    }
    return $false
}

function Test-RouteCandidate($Directory,$Source,$Target) {
    $local=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    try {$local.Start();$probePort=$local.LocalEndpoint.Port} finally {$local.Stop()}
    if($probePort -in @(18485,18484,$Source.port)){throw 'Probe port conflict'}
    $probe=@{
        'mixed-port'=$probePort;'bind-address'='127.0.0.1';'allow-lan'=$false
        mode='rule';'log-level'='error';ipv6=$false
        proxies=@($Source,$Target);rules=@('MATCH,'+$Target.name)
    }
    $scratch=Join-Path $Directory ('check-'+[guid]::NewGuid().ToString('N'))
    $info=[Diagnostics.ProcessStartInfo]::new((Join-Path $Directory 'strict-germany-core.exe'),('-d "'+$scratch+'" -f -'))
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    $info.RedirectStandardInput=$info.RedirectStandardOutput=$info.RedirectStandardError=$true
    if($Target.type -eq 'ssh'){$info.EnvironmentVariables['SAFE_PATHS']=$Target.'private-key'}
    [IO.Directory]::CreateDirectory($scratch)|Out-Null
    $child=$null
    $noProxyBefore=$env:NO_PROXY
    try {
        $env:NO_PROXY=$null
        $child=[Diagnostics.Process]::Start($info)
        $child.BeginOutputReadLine()
        $child.BeginErrorReadLine()
        $bytes=[Text.Encoding]::UTF8.GetBytes(($probe|ConvertTo-Json -Depth 16 -Compress))
        $child.StandardInput.BaseStream.Write($bytes,0,$bytes.Length)
        $child.StandardInput.Close()
        $timer=[Diagnostics.Stopwatch]::StartNew()
        do {
            if($child.HasExited){throw 'Probe process failed'}
            $ready=Get-RouteListener $probePort
            if($ready){break}
            Start-Sleep -Milliseconds 60
        } while($timer.ElapsedMilliseconds -lt 4500)
        foreach($url in @('https://api.ipify.org','https://ipinfo.io/ip')){
            if(!$ready -or $ready.OwningProcess -ne $child.Id -or $child.HasExited){throw 'Probe listener changed'}
            $answer=& "$env:WINDIR\System32\curl.exe" -q --silent --fail --proxy "http://127.0.0.1:$probePort" --connect-timeout 5 --max-time 7 --max-filesize 128 --proto =https --write-out ":%{http_code}" $url
            $code=$LASTEXITCODE
            $ready=Get-RouteListener $probePort
            if($child.HasExited -or $ready.OwningProcess -ne $child.Id){throw 'Probe listener changed'}
            if($code -ne 0){continue}
            $ip=$null
            if(($answer -join "") -notmatch '(?s)^([0-9a-fA-F:.]+)\s*:200$' -or ![Net.IPAddress]::TryParse($Matches[1],[ref]$ip)){continue}
            if($ip.ToString() -eq $Target.server -or ($Target.server -eq '192.248.188.234' -and
               $ip.ToString() -eq '2a05:f480:1800:2d04:5400:5ff:fe92:1848')){return $true}
            $reported=$ip.ToString()
            [Console]::Error.WriteLine('PREFLIGHT_IP_MISMATCH_'+$Target.type+'_'+$reported)
            throw 'PREFLIGHT_IP_MISMATCH'
        }
        return $false
    } finally {
        $env:NO_PROXY=$noProxyBefore
        if($child){
            if(!$child.HasExited){$child.Kill();$null=$child.WaitForExit(3000)}
            $child.Dispose()
        }
        [IO.File]::Delete((Join-Path $scratch 'cache.db'))
        [IO.Directory]::Delete($scratch,$false)
    }
}

function Select-VerifiedNode($Directory,$Source,$Options) {
    $listenerBefore=Get-RouteListener $Source.port
    if(!$listenerBefore){throw 'PREFLIGHT_UPSTREAM'}
    $dnsRejected=$false
    foreach($targetNode in $Options){
        if(!$targetNode){continue}
        if(!(Test-DestinationBinding $Source $targetNode)){$dnsRejected=$true;continue}
        if(Test-RouteCandidate $Directory $Source $targetNode){
            if((Get-RouteListener $Source.port).OwningProcess -ne $listenerBefore.OwningProcess){throw 'PREFLIGHT_UPSTREAM'}
            return $targetNode
        }
    }
    if($dnsRejected){throw 'PREFLIGHT_DNS'}
    throw 'PREFLIGHT_UNREACHABLE'
}
