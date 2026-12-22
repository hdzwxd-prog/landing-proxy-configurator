param([ValidateSet('Enable','Restore','Status')][string]$Action = 'Enable')
$ErrorActionPreference = 'Stop'
if(Test-Path (Join-Path $PSScriptRoot 'StrictGermany\isolation-install.json')){
    if($Action -eq 'Restore'){throw 'Claude 已启用德国强制策略。此操作不能移除网络隔离。'}
    $managed=Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Claude' -ErrorAction Stop
    if($managed.egressProxyUrl -ne 'http://127.0.0.1:18485' -or $managed.egressProxyPacUrl){throw '德国强制策略异常，请重新安装并验证隔离。'}
    Write-Output 'Claude 使用系统管理的德国强制入口 18485。'
    exit 0
}
$stateDir = Join-Path $env:USERPROFILE '.ssh\GermanyRouter'
$stateFile = Join-Path $stateDir 'claude-landing-config.json'
function Write-JsonFile($path,$value) {
    [IO.File]::WriteAllText($path,($value | ConvertTo-Json -Depth 100),[Text.UTF8Encoding]::new($false))
}
if ($Action -eq 'Status') {
    if (Test-Path $stateFile) {Get-Content $stateFile -Raw -Encoding UTF8 | ConvertFrom-Json | Select-Object enabled,appliedAt}
    exit 0
}
if ($Action -eq 'Restore') {
    if (-not (Test-Path $stateFile)) {throw '没有本程序保存的 Claude 设置。'}
    $state=Get-Content $stateFile -Raw -Encoding UTF8 | ConvertFrom-Json
    $config=Get-Content $state.configPath -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach($name in @('egressProxyUrl','egressProxyPacUrl')) {
        if ($state.original.$name.exists) {$config | Add-Member NoteProperty $name $state.original.$name.value -Force}
        else {$config.PSObject.Properties.Remove($name)}
    }
    Copy-Item -LiteralPath $state.configPath -Destination ($state.configPath+'.bak-'+(Get-Date -Format 'yyyyMMdd-HHmmssfff'))
    Write-JsonFile $state.configPath $config
    $state.enabled=$false;Write-JsonFile $stateFile $state
    Write-Output 'Claude 原代理设置已恢复；完全退出并重开 Claude 后生效。'
    exit 0
}
throw '缺少应用隔离记录，未启用代理。'
