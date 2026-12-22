$ErrorActionPreference = 'Stop'
function Assert-AppLandingReady {
    $routerDir = Join-Path $env:USERPROFILE '.ssh\GermanyRouter'
    if(-not (Test-Path (Join-Path $routerDir 'StrictGermany\isolation-install.json'))){throw '未找到应用隔离记录。'}
    & (Join-Path $routerDir 'StrictGermany\Start-StrictGermany.ps1') -CheckOnly
}
function Set-AppLandingEnvironment {
    $proxy='http://127.0.0.1:18485'
    foreach ($name in @('HTTP_PROXY','HTTPS_PROXY','ALL_PROXY')) {
        [Environment]::SetEnvironmentVariable($name, $proxy, 'Process')
    }
    $env:NO_PROXY = ''
}
