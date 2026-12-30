# Read only. An installation receipt is weaker evidence than a live WFP query.
$ErrorActionPreference='Stop'
$root=Join-Path $env:USERPROFILE '.ssh\GermanyRouter\StrictGermany'
$evidence=[ordered]@{firefox=$false;desktop=$false;cli=$false;engines=-1;unrecorded=-1;live=$false}
$targets=@()
try{
    $receipt=Get-Content -LiteralPath "$root\isolation-install.json" -Raw -Encoding UTF8|ConvertFrom-Json
    if($receipt.ok){$targets=@($receipt.targets)}
} catch {}
$ff=Join-Path $env:LOCALAPPDATA 'Programs\Mozilla Firefox'
$browser=Join-Path $ff 'firefox.exe'
try{
    $p=(Get-Content -LiteralPath "$ff\distribution\policies.json" -Raw -Encoding UTF8|ConvertFrom-Json).policies
    $evidence.firefox=($browser -in $targets -and (Test-Path $browser) -and $p.Proxy.Locked -and
        $p.Proxy.Mode -eq 'manual' -and !$p.Proxy.Passthrough -and $p.Proxy.HTTPProxy -eq '127.0.0.1:18485' -and
        $p.Proxy.SSLProxy -eq '127.0.0.1:18485' -and $p.Preferences.'network.proxy.failover_direct'.Value -eq $false -and
        $p.Preferences.'network.proxy.failover_direct'.Status -eq 'locked')
} catch {}
$binary=Join-Path $env:APPDATA 'npm\node_modules\@anthropic-ai\claude-code\bin\claude.exe'
try{
    $cli=Get-Content -LiteralPath "$root\cli-isolation.json" -Raw -Encoding UTF8|ConvertFrom-Json
    $stream=[IO.File]::OpenRead($binary)
    $sha=[Security.Cryptography.SHA256]::Create()
    try {$hash=[BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','')}
    finally {$stream.Dispose();$sha.Dispose()}
    $evidence.cli=($cli.ok -and $cli.exe -eq $binary -and $hash -eq $cli.hash)
} catch {}
try{
    $pkg=Get-AppxPackage -Name Claude|Sort-Object Version -Descending|Select-Object -First 1
    $app=Join-Path $pkg.InstallLocation 'app\claude.exe'
    $policy=Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Policies\Claude'
    $evidence.desktop=($policy.egressProxyUrl -eq 'http://127.0.0.1:18485' -and !$policy.egressProxyPacUrl -and
                       (Test-Path -LiteralPath $app) -and $app -in $targets)
    $code=Join-Path $env:LOCALAPPDATA ('Claude-Data\'+$pkg.PackageFamilyName+'\claude-code')
    $engines=@(Get-ChildItem -LiteralPath $code -Filter claude.exe -File -Recurse|ForEach-Object {$_.FullName})
    $evidence.engines=$engines.Count
    $evidence.unrecorded=@($engines|Where-Object {$_ -notin $targets}).Count
    $params=@('verify')
    foreach($path in @($app,$binary,$browser)+$engines){$params+=@('--app',$path,'18485')}
    & "$root\StrictNetworkLock.exe" @params *> $null
    $evidence.live=($LASTEXITCODE -eq 0)
} catch {}
[pscustomobject]$evidence|ConvertTo-Json -Compress
