# Shared by the launcher, supervisor, deployment script and local settings API.
function Initialize-PRssHosting([string]$WebRoot, [int]$Port = 5187) {
    $script:PRssWebRoot = [IO.Path]::GetFullPath($WebRoot)
    $script:PRssExecutable = Join-Path $script:PRssWebRoot 'bin\PersonalRSS\PersonalRSS.Web.exe'
    # Existing checkouts can deploy in place so their running instance and rollback are still recognized.
    $legacyExecutable = Join-Path $script:PRssWebRoot 'bin\Release\net8.0\PersonalRSS.Web.exe'
    if (-not [IO.File]::Exists($script:PRssExecutable) -and [IO.File]::Exists($legacyExecutable)) {
        $script:PRssExecutable = $legacyExecutable
    }
    $script:PRssBaseUri = "http://127.0.0.1:$Port"
    $script:PRssHostingDirectory = Join-Path $script:PRssWebRoot 'data\hosting'
    $script:PRssSettingsPath = Join-Path $script:PRssHostingDirectory 'settings.json'
    $script:PRssStatePath = Join-Path $script:PRssHostingDirectory 'state.json'
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes("$sid|$($script:PRssWebRoot.ToLowerInvariant())"))).Replace('-', '').Substring(0, 16) }
    finally { $sha.Dispose() }
    $script:PRssTaskName = "PersonalRSS-$hash"
    $script:PRssMutexName = "Local\$script:PRssTaskName"
}

function Write-PRssJson([string]$Path, $Value) {
    New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($Path)) -Force | Out-Null
    $temporaryPath = "$Path.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        [IO.File]::WriteAllText($temporaryPath, ($Value | ConvertTo-Json -Depth 5), (New-Object Text.UTF8Encoding($false)))
        if ([IO.File]::Exists($Path)) { [IO.File]::Replace($temporaryPath, $Path, [System.Management.Automation.Language.NullString]::Value) }
        else { [IO.File]::Move($temporaryPath, $Path) }
    }
    finally { if ([IO.File]::Exists($temporaryPath)) { [IO.File]::Delete($temporaryPath) } }
}

function Get-PRssSettings {
    if ([IO.File]::Exists($script:PRssSettingsPath)) {
        return Get-Content -LiteralPath $script:PRssSettingsPath -Raw | ConvertFrom-Json
    }
    [pscustomobject]@{ startAtSignIn = $false; restartOnFailure = $true }
}

function Get-PRssTask {
    # Distinguish an absent task from an unavailable scheduler/access failure.
    Get-ScheduledTask -ErrorAction Stop | Where-Object { $_.TaskName -eq $script:PRssTaskName -and $_.TaskPath -eq '\' } | Select-Object -First 1
}

function New-PRssTaskAction([switch]$Legacy) {
    $port = ([Uri]$script:PRssBaseUri).Port
    if ($Legacy) {
        $supervisor = Join-Path $PSScriptRoot 'Watch-PersonalRSS.ps1'
        $executable = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$supervisor`" -WebRoot `"$script:PRssWebRoot`" -Port $port"
    }
    else {
        $launcher = Join-Path $PSScriptRoot 'Launch-PersonalRSS.vbs'
        $executable = Join-Path $env:SystemRoot 'System32\wscript.exe'
        $arguments = "//B //NoLogo `"$launcher`" `"$script:PRssWebRoot`" $port"
    }
    New-ScheduledTaskAction -Execute $executable -Argument $arguments -WorkingDirectory $script:PRssWebRoot
}

function Test-PRssTaskAction($Task, $Expected) {
    $action = @($Task.Actions)
    return $action.Count -eq 1 -and $action[0].Arguments -eq $Expected.Arguments -and
        $action[0].Execute -eq $Expected.Execute -and $action[0].WorkingDirectory -eq $Expected.WorkingDirectory
}

function Assert-PRssTask($Task) {
    if ($null -eq $Task) { return }
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $taskUser = $Task.Principal.UserId
    if ($taskUser -notlike 'S-1-*') { $taskUser = (New-Object Security.Principal.NTAccount($taskUser)).Translate([Security.Principal.SecurityIdentifier]).Value }
    if ($taskUser -ne $sid -or (-not (Test-PRssTaskAction $Task (New-PRssTaskAction)) -and -not (Test-PRssTaskAction $Task (New-PRssTaskAction -Legacy)))) {
        throw "The task $script:PRssTaskName does not belong to this PersonalRSS installation and user."
    }
}

function Get-PRssListener {
    $port = ([Uri]$script:PRssBaseUri).Port
    $matches = @(netstat -ano | Select-String "^\s*TCP\s+127\.0\.0\.1:$port\s+\S+\s+LISTENING\s+(\d+)\s*$")
    $ids = @($matches | ForEach-Object { [int]$_.Matches[0].Groups[1].Value } | Sort-Object -Unique)
    if ($ids.Count -gt 1) { throw "Multiple listeners found at $script:PRssBaseUri." }
    if ($ids.Count -eq 0) { return $null }
    $process = Get-Process -Id $ids[0] -ErrorAction Stop
    if ([IO.Path]::GetFullPath($process.Path) -ne $script:PRssExecutable) {
        throw "Port $port is occupied by another application; PersonalRSS will not stop it."
    }
    return $process
}

function Test-PRssHealth {
    try {
        $health = Invoke-RestMethod -Uri "$script:PRssBaseUri/health" -TimeoutSec 2
        return $health.service -eq 'PersonalRSS' -and $health.status -eq 'healthy'
    }
    catch { return $false }
}

function Get-PRssStatus {
    $settings = Get-PRssSettings
    $task = Get-PRssTask
    Assert-PRssTask $task
    $state = $null
    if ([IO.File]::Exists($script:PRssStatePath)) { $state = Get-Content -LiteralPath $script:PRssStatePath -Raw | ConvertFrom-Json }
    [pscustomobject]@{
        supported = $true; installed = $null -ne $task
        startAtSignIn = $null -ne $task -and $null -ne $task.Triggers -and @($task.Triggers).Count -gt 0
        restartOnFailure = [bool]$settings.restartOnFailure
        supervising = $null -ne $task -and $task.State -eq 'Running'
        lastEvent = if ($null -ne $state) { $state.message } else { $null }
        lastEventAt = if ($null -ne $state) { $state.at } else { $null }
        lastExit = if ($null -ne $state) { $state.lastExit } else { $null }
        lastExitAt = if ($null -ne $state) { $state.lastExitAt } else { $null }
        error = $null
    }
}
