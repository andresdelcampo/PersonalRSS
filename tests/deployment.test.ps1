# Run with: powershell.exe -NoProfile -File tests/deployment.test.ps1
# Execute the actual deployment script with simulated HTTP, processes, and files.
$ErrorActionPreference = 'Stop'
$deploymentScript = Join-Path $PSScriptRoot '..\scripts\Restart-PersonalRSS.ps1'
$expectedExecutable = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\src\PersonalRSS.Web\bin\Release\net8.0\PersonalRSS.Web.exe'))

function Assert-That($Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

function Invoke-WebRequest {
    param($Uri, $Method, [switch]$UseBasicParsing, $TimeoutSec)
    if ($Uri -eq 'https://example.com/') { return }
    if ($Uri -like '*/health') {
        $global:personalRssDeploymentTestState.HealthChecks++
        if ($global:personalRssDeploymentTestState.ProcessId -eq 4202 -and (
            $global:personalRssDeploymentTestState.Scenario -like '*startup failure' -or
            ($global:personalRssDeploymentTestState.Scenario -eq 'health failure after refresh' -and $global:personalRssDeploymentTestState.HealthChecks -gt 1))) {
            throw 'Simulated app health failure'
        }
        return [pscustomobject]@{ StatusCode = 200 }
    }
    if ($Uri -like '*/api/feeds') {
        return [pscustomobject]@{ Content = ConvertTo-Json -InputObject @($global:personalRssDeploymentTestState.Feeds) }
    }
    throw "Unexpected request: $Uri"
}

function Invoke-RestMethod {
    param($Uri, $Method, $TimeoutSec)
    if ($Uri -like '*/health') {
        Invoke-WebRequest -Uri $Uri | Out-Null
        return [pscustomobject]@{ service = 'PersonalRSS'; status = 'healthy' }
    }
    $global:personalRssDeploymentTestState.Refreshes++
    $feed = $global:personalRssDeploymentTestState.Feeds | Where-Object { $Uri -like "*/$($_.id)/refresh" }
    if ($feed.LastError) { throw 'Simulated feed HTTP 500' }
    return [pscustomobject]@{ fetched = 3 }
}

function netstat {
    $listenerId = $global:personalRssDeploymentTestState.ProcessId
    if ($listenerId -eq 0) { return }
    if ($global:personalRssDeploymentTestState.Scenario -eq 'wrong listener after refresh' -and $global:personalRssDeploymentTestState.HealthChecks -gt 1 -and $listenerId -eq 4202) {
        $listenerId = 99999
    }
    "  TCP    127.0.0.1:5187    0.0.0.0:0    LISTENING    $listenerId"
}
function Get-Process {
    param($Id, $ErrorAction)
    if ($Id -ne $global:personalRssDeploymentTestState.ProcessId) { return }
    [pscustomobject]@{ Id = $Id; Path = $expectedExecutable }
}
function Start-Process {
    $global:personalRssDeploymentTestState.Starts++
    $global:personalRssDeploymentTestState.ProcessId = 4201 + $global:personalRssDeploymentTestState.Starts
    [pscustomobject]@{ Id = $global:personalRssDeploymentTestState.ProcessId; HasExited = $false }
}
function Stop-Process {
    param($Id, [switch]$Force, $ErrorAction)
    $global:personalRssDeploymentTestState.Stopped += $Id
    $global:personalRssDeploymentTestState.ProcessId = 0
}
function dotnet {
    $global:LASTEXITCODE = 0
    if ($global:personalRssDeploymentTestState.Scenario -eq 'publish failure') { $global:LASTEXITCODE = 1 }
}
function Get-Date {
    $global:personalRssDeploymentTestState.Clock = $global:personalRssDeploymentTestState.Clock.AddSeconds(30)
    $global:personalRssDeploymentTestState.Clock
}
function Start-Sleep {}
function Get-ScheduledTask {
    if (-not $global:personalRssDeploymentTestState.Managed) { return $null }
    [pscustomobject]@{
        TaskName = $script:PRssTaskName; TaskPath = '\'; State = if ($global:personalRssDeploymentTestState.TaskRunning) { 'Running' } else { 'Ready' }
        Principal = [pscustomobject]@{ UserId = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value }
        Actions = @([pscustomobject]@{
            Execute = (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe')
            WorkingDirectory = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\src\PersonalRSS.Web'))
            Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\scripts\Watch-PersonalRSS.ps1')))`" -WebRoot `"$([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\src\PersonalRSS.Web')))`" -Port 5187"
        })
    }
}
function Start-ScheduledTask { $global:personalRssDeploymentTestState.TaskRunning = $true; Start-Process | Out-Null }
function Stop-ScheduledTask {
    $global:personalRssDeploymentTestState.TaskRunning = $false
    Stop-Process -Id $global:personalRssDeploymentTestState.ProcessId
}
function New-Item {}
function Copy-Item {}
function Remove-Item {}
function Test-Path { $true }
function Write-Host {
    param($Object)
    $global:personalRssDeploymentTestState.Messages += [string]$Object
}
function Write-Warning {
    param($Message)
    $global:personalRssDeploymentTestState.Warnings += [string]$Message
}

foreach ($scenario in @('all feeds healthy', 'two feeds fail', 'all feeds fail', 'startup failure', 'health failure after refresh', 'wrong listener after refresh', 'publish failure', 'managed all feeds healthy', 'managed startup failure')) {
    $state = $global:personalRssDeploymentTestState = [pscustomobject]@{
        Scenario = $scenario; ProcessId = 4201; Starts = 0; Stopped = @(); Managed = $scenario -like 'managed*'; TaskRunning = $true
        HealthChecks = 0; Refreshes = 0; Messages = @(); Warnings = @()
        Clock = [datetime]'2026-01-01'; Feeds = @(
            [pscustomobject]@{ id = 1; name = 'MSX Makers'; LastError = $null }
            [pscustomobject]@{ id = 2; name = 'Road To VR'; LastError = $null }
            [pscustomobject]@{ id = 3; name = 'Healthy feed'; LastError = $null }
        )
    }
    if ($scenario -in @('two feeds fail', 'all feeds fail')) {
        $state.Feeds[0].LastError = 'HTTP 500'
        $state.Feeds[1].LastError = 'HTTP 500'
        if ($scenario -eq 'all feeds fail') { $state.Feeds[2].LastError = 'HTTP 500' }
    }
    $failure = $null
    try { & $deploymentScript -HealthTimeoutSeconds 5 | Out-Null }
    catch { $failure = $_ }

    if ($scenario -in @('all feeds healthy', 'two feeds fail', 'all feeds fail', 'managed all feeds healthy')) {
        Assert-That ($null -eq $failure) "$scenario unexpectedly failed: $failure"
        Assert-That ($state.ProcessId -eq 4202 -and $state.Starts -eq 1) "$scenario rolled back the replacement"
        Assert-That ($state.Stopped -notcontains 4202) "$scenario stopped the replacement"
        $expectedHealthChecks = if ($state.Managed) { 3 } else { 2 }
        Assert-That ($state.HealthChecks -eq $expectedHealthChecks) "$scenario did not recheck app health"
        if ($scenario -like '*all feeds healthy') {
            Assert-That ($state.Warnings.Count -eq 0) 'Healthy feeds produced warnings'
            Assert-That ($state.Messages -match 'all 3 feeds refreshed successfully') 'Missing successful refresh summary'
        }
        else {
            Assert-That ($state.Warnings -match 'feed errors do not fail deployment') 'Missing nonfatal feed warning'
            Assert-That ($state.Messages -match 'deployment completed with feed refresh warnings') 'Misleading deployment summary'
            $expectedRefreshes = if ($scenario -eq 'two feeds fail') { 5 } else { 6 }
            Assert-That ($state.Refreshes -eq $expectedRefreshes) 'Failed feeds were not retried'
        }
    }
    elseif ($scenario -eq 'publish failure') {
        Assert-That ($null -ne $failure) 'Failed publish was accepted'
        Assert-That ($state.ProcessId -eq 4201 -and $state.Stopped.Count -eq 0) 'Failed publish disturbed the live app'
    }
    else {
        Assert-That ($null -ne $failure) "$scenario was accepted"
        Assert-That ($state.Stopped -contains 4202 -and $state.ProcessId -eq 4203) "$scenario did not restore the previous app"
    }
    Write-Output "PASS: $scenario"
}
