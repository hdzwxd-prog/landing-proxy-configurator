# Exercise the actual selection and validation code, without starting a core or touching live routes.
$ErrorActionPreference='Stop'
$source=Join-Path $PSScriptRoot '..\strict'
$work=Join-Path $env:TEMP ('vultr-test-'+[guid]::NewGuid().ToString('N'))
$saved=$env:USERPROFILE
try {
    $env:USERPROFILE=$work
    $dir=Join-Path $work '.ssh\GermanyRouter\StrictGermany'
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $apply=Get-Content (Join-Path $source 'Set-StrictUpstream.ps1') -Raw
    $check=Get-Content (Join-Path $source 'Start-StrictGermany.ps1') -Raw
    $build=$apply.Substring($apply.IndexOf('$vultr=@('),$apply.IndexOf('$hot=$listener')-$apply.IndexOf('$vultr=@('))
    $validate=$check.Substring($check.IndexOf('$nas='),$check.IndexOf('$listener=Get-RouteListener')-$check.IndexOf('$nas='))
    $identity=Join-Path $work '.ssh\id_rsa'
    New-Item -ItemType File -Path $identity | Out-Null
    $known=Join-Path $work '.ssh\known_hosts'
    # Synthetic strings test the lookup and retention of two distinct pins.
    @('192.248.188.234 ssh-ed25519 AAAA','212.121.132.230 ssh-ed25519 BBBB') | Set-Content $known -Encoding ASCII
    $config=[pscustomobject]@{rules=@('MATCH,Germany-VLESS');proxies=@(
        [pscustomobject]@{name='Germany-VLESS';type='vless';server='192.248.188.234';port=443;'dialer-proxy'='STRICT-UPSTREAM'}
    )}
    $port=7892
    foreach($step in @('legacy','migrate','reconnect','nas','back')){
        $VultrSsh=$step -eq 'migrate'
        $ExitServer=if($step -eq 'nas'){'ssh'}else{'vless'}
        . ([scriptblock]::Create($build))
        $config=$config | ConvertTo-Json -Depth 16 | ConvertFrom-Json
        . ([scriptblock]::Create($validate))
        if($ssh -ne ($step -ne 'legacy') -or $nas -ne ($step -eq 'nas')){throw "Wrong transport at $step"}
        if($ssh){
            $pin=if($nas){'ssh-ed25519 BBBB'}else{'ssh-ed25519 AAAA'}
            if($node.'host-key'[0] -ne $pin -or $node.port -ne 22){throw "Wrong host at $step"}
        }
        if($config.rules.Count -ne 1 -or $config.proxies[0].port -ne 7892){throw "Unexpected upstream at $step"}
    }
    $node.server='212.121.132.230'
    $rejected=$false
    try { . ([scriptblock]::Create($validate)) } catch { $rejected=$_.Exception.Message -eq 'Invalid exit destination' }
    if(!$rejected){throw 'Wrong endpoint accepted'}
    'PASS: legacy, SSH migration, reconnect, NAS04, Vultr, invalid destination'
} finally {
    $env:USERPROFILE=$saved
    if([IO.Path]::GetFullPath($work).StartsWith([IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')+'\vultr-test-')){
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
