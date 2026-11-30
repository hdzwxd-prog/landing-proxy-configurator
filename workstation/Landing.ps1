param([ValidateSet('status','germany','nas04','stop','start')][string]$Action='status')
$ErrorActionPreference='Stop'
$service='ClaudeLandingA6000'
$data=Join-Path $env:ProgramData 'ClaudeLandingA6000'
$choicePath=Join-Path $data 'exit.txt'
$mutex=New-Object Threading.Mutex($false,'Global\ClaudeLandingA6000-Selection')
$locked=$false
try {
try {$locked=$mutex.WaitOne(15000)} catch [Threading.AbandonedMutexException] {$locked=$true}
if(!$locked){throw 'Another route change is still running'}
if ($Action -eq 'stop') {Stop-Service $service;return}
if ($Action -in 'germany','nas04') {
    Stop-Service $service
    $tmp=$choicePath+'.'+[guid]::NewGuid().ToString('N')
    [IO.File]::WriteAllText($tmp,$Action)
    $backup=$tmp+'.previous'
    try {[IO.File]::Replace($tmp,$choicePath,$backup)} finally {
        if([IO.File]::Exists($backup)){[IO.File]::Delete($backup)}
    }
    Start-Service $service
}
if ($Action -eq 'start' -and (Get-Service $service).Status -ne 'Running') {Start-Service $service}
$choice=(Get-Content $choicePath -Raw).Trim()
Write-Output ('service='+ (Get-Service $service).Status+' selected='+$choice)
if ((Get-Service $service).Status -ne 'Running') {exit 1}
$expected=@((Get-Content (Join-Path $data 'exits.json') -Raw|ConvertFrom-Json).$choice)
$deadline=[DateTime]::UtcNow.AddSeconds($(if ($Action -eq 'status'){0}else{80}))
do {
    foreach($url in 'https://api.ipify.org','https://ipinfo.io/ip'){
        $ip = & "$env:SystemRoot\System32\curl.exe" -q -4 -fs --noproxy 'invalid.invalid' --proxy http://127.0.0.1:28485 --connect-timeout 4 --max-time 7 $url
        if($LASTEXITCODE -ne 0){continue}
        if("$ip".Trim() -in $expected){Write-Output ('exit='+"$ip".Trim());exit 0}
        if("$ip".Trim() -as [ipaddress]){throw 'Exit address mismatch'}
    }
    if([DateTime]::UtcNow -lt $deadline){Start-Sleep -Seconds 2}
} while([DateTime]::UtcNow -lt $deadline)
Write-Output 'exit=unverified'
exit 1
} finally {
    if($locked){$mutex.ReleaseMutex()}
    $mutex.Dispose()
}
