$ErrorActionPreference = 'Stop'
try {
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    if ($sid -ne (Get-Content -LiteralPath "$PSScriptRoot\user.sid" -Raw).Trim()) {
        throw 'Open a session with your personal Windows account.'
    }
    $scheduler = New-Object -ComObject Schedule.Service
    $scheduler.Connect()
    $task = $scheduler.GetFolder('\').GetTask("ClaudeLanding-Verify-$sid")
    $deadline = [DateTime]::UtcNow.AddSeconds(50)
    while ($task.State -in 2,4 -or (Get-Date) -lt $task.LastRunTime.AddSeconds(1)) {
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Landing check busy.' }
        Start-Sleep -Milliseconds 200
    }
    $previous = $task.LastRunTime
    $null = $task.Run($null)
    do {
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Landing check timed out.' }
        Start-Sleep -Milliseconds 200
    } while ($task.State -in 2,4 -or $task.LastRunTime -le $previous)
    if ($task.LastTaskResult -ne 0) { throw 'Network rules, listener or selected exit could not be verified.' }
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
