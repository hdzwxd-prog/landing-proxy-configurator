param([int]$ProxyPort=28485,[int]$ControlPort=28486)
$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot
$choice = (Get-Content (Join-Path $dir 'exit.txt') -Raw).Trim()
if ($choice -notin 'germany','nas04') { throw 'Invalid exit selection' }
$config = Join-Path $dir ($choice+'.json')
$expected = @((Get-Content (Join-Path $dir 'exits.json') -Raw |ConvertFrom-Json).$choice)
if(!$expected.Count){throw 'Missing exit addresses'}
$token = (Get-Content $config -Raw -Encoding UTF8 | ConvertFrom-Json).secret
$client=New-Object Net.WebClient
$client.Proxy=$null
$client.Encoding=[Text.Encoding]::UTF8
$client.Headers['Authorization']='Bearer '+$token
$client.Headers['Content-Type']='application/json'
$endpoint = "http://127.0.0.1:$ControlPort/proxies/Upstream"
$preference=Join-Path $dir ($choice+'.preferred')
$core = Start-Process -FilePath (Join-Path $dir 'core.exe') -ArgumentList ('-d "'+$dir+'" -f "'+$config+'"') -WindowStyle Hidden -PassThru
$curl = Join-Path $env:SystemRoot 'System32\curl.exe'
function Test-Exit {
    foreach ($url in 'https://api.ipify.org','https://ipinfo.io/ip') {
        $ip = & $curl -q -4 -fs --noproxy 'invalid.invalid' --proxy "http://127.0.0.1:$ProxyPort" --connect-timeout 4 --max-time 7 $url
        if ($LASTEXITCODE -eq 0 -and "$ip".Trim() -in $expected) { return $true }
    }
    return $false
}
function Select-Upstream([string]$name) {
    $body=[Text.Encoding]::UTF8.GetBytes((@{name=$name}|ConvertTo-Json -Compress))
    $null=$client.UploadData($endpoint,'PUT',$body)
}
try {
    Start-Sleep -Seconds 2
    if([IO.File]::Exists($preference)){
        $saved=[IO.File]::ReadAllText($preference).Trim()
        if($saved){try{Select-Upstream $saved}catch{}}
    }
    while (-not $core.HasExited) {
        $good = Test-Exit
        $state = if ($good) { 'verified' } else { 'unavailable' }
        [IO.File]::WriteAllText((Join-Path $dir 'health.txt'),([DateTime]::UtcNow.ToString('s')+'Z '+$choice+' '+$state))
        if ($good) {
            try {
                $active=($client.DownloadString($endpoint)|ConvertFrom-Json).now
                if($active -and [IO.File]::ReadAllText($preference) -ne $active){[IO.File]::WriteAllText($preference,$active)}
            } catch {}
            if ($core.WaitForExit(45000)) {break}
            continue
        }
        try {$group = $client.DownloadString($endpoint) | ConvertFrom-Json}
        catch {Start-Sleep -Seconds 2;continue}
        # Interleave providers so a failed subscription does not delay the others.
        $sets = @($group.all | Where-Object {$_ -notin 'REJECT','DIRECT','COMPATIBLE'} | Group-Object { ($_ -split '~',2)[0] })
        if(-not $sets.Count){Start-Sleep -Seconds 5;continue}
        $ordered = @(for ($i=0;$i -lt ($sets | Measure-Object Count -Maximum).Maximum;$i++) {
            foreach ($set in $sets) { if ($set.Count -gt $i) { $set.Group[$i] } }
        })
        if ($ordered.Count -gt 1 -or $group.now -notin $ordered) {
            $next = $ordered[([array]::IndexOf($ordered,$group.now)+1) % $ordered.Count]
            try {Select-Upstream $next}
            catch {
                [IO.File]::WriteAllText((Join-Path $dir 'health.txt'),([DateTime]::UtcNow.ToString('s')+'Z '+$choice+' upstream-selection-failed'))
            }
        }
        Start-Sleep -Seconds 1
    }
    throw 'Core exited'
} catch {
    [IO.File]::WriteAllText((Join-Path $dir 'health.txt'),([DateTime]::UtcNow.ToString('s')+'Z '+$choice+' worker-error '+$_.Exception.GetType().Name+' line='+$_.InvocationInfo.ScriptLineNumber))
    throw
} finally {
    $client.Dispose()
    if (-not $core.HasExited) {$core.Kill();$core.WaitForExit()}
}
