[CmdletBinding()]
param(
    [ValidateSet('Status', 'Configure', 'Start', 'Pause')][string]$Action = 'Start',
    [string]$WebRoot,
    [ValidateRange(1, 65535)][int]$Port = 5187,
    [ValidateSet('true', 'false')][string]$StartAtSignIn = 'true',
    [ValidateSet('true', 'false')][string]$RestartOnFailure = 'true',
    [switch]$OpenBrowser
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'PersonalRSS-Hosting.ps1')
if ([string]::IsNullOrWhiteSpace($WebRoot)) { $WebRoot = Join-Path $PSScriptRoot '..\src\PersonalRSS.Web' }
Initialize-PRssHosting $WebRoot $Port

function Register-PRssHosting([bool]$AtSignIn, [bool]$Recovery) {
    if (-not [IO.File]::Exists($script:PRssExecutable)) { throw 'Deploy PersonalRSS first using Deploy-PersonalRSS.cmd, then start it again.' }
    $existing = Get-PRssTask
    Assert-PRssTask $existing
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $supervisor = Join-Path $PSScriptRoot 'Watch-PersonalRSS.ps1'
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$supervisor`" -WebRoot `"$script:PRssWebRoot`" -Port $Port"
    $taskAction = New-ScheduledTaskAction -Execute $powershell -Argument $arguments -WorkingDirectory $script:PRssWebRoot
    $principal = New-ScheduledTaskPrincipal -UserId $sid -LogonType Interactive -RunLevel Limited
    $settingsParameters = @{ ExecutionTimeLimit = [TimeSpan]::Zero; AllowStartIfOnBatteries = $true; DontStopIfGoingOnBatteries = $true; MultipleInstances = 'IgnoreNew'; StartWhenAvailable = $true }
    if ($Recovery) { $settingsParameters.RestartCount = 10; $settingsParameters.RestartInterval = New-TimeSpan -Minutes 1 }
    $settings = New-ScheduledTaskSettingsSet @settingsParameters
    $parameters = @{ Action = $taskAction; Principal = $principal; Settings = $settings; Description = 'PersonalRSS for this signed-in user. Starts on demand and optionally at sign-in.' }
    if ($AtSignIn) { $parameters.Trigger = New-ScheduledTaskTrigger -AtLogOn -User $sid }
    $task = New-ScheduledTask @parameters
    Register-ScheduledTask -TaskName $script:PRssTaskName -InputObject $task -Force | Out-Null
    # Commit preferences only after Windows accepted the task configuration.
    Write-PRssJson $script:PRssSettingsPath ([ordered]@{ startAtSignIn = $AtSignIn; restartOnFailure = $Recovery })
}

function Start-PRssHosting {
    $task = Get-PRssTask
    if ($null -eq $task) {
        $settings = Get-PRssSettings
        Register-PRssHosting ([bool]$settings.startAtSignIn) ([bool]$settings.restartOnFailure)
        $task = Get-PRssTask
    }
    Assert-PRssTask $task
    # Check port ownership before starting/adopting a process or opening a browser.
    Get-PRssListener | Out-Null
    if ($task.State -ne 'Running') { Start-ScheduledTask -TaskName $script:PRssTaskName }
    $deadline = (Get-Date).AddSeconds(30)
    do {
        $task = Get-PRssTask
        $listener = Get-PRssListener
        if ($null -ne $listener -and $task.State -eq 'Running' -and (Test-PRssHealth)) { return }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    throw "PersonalRSS did not start within 30 seconds. See $script:PRssHostingDirectory for logs."
}

switch ($Action) {
    'Status' { Get-PRssStatus | ConvertTo-Json -Compress }
    'Configure' {
        Register-PRssHosting ($StartAtSignIn -eq 'true') ($RestartOnFailure -eq 'true')
        Start-PRssHosting
        Get-PRssStatus | ConvertTo-Json -Compress
    }
    'Start' {
        Start-PRssHosting
        if ($OpenBrowser) { Start-Process $script:PRssBaseUri }
        Write-Output "PersonalRSS is ready at $script:PRssBaseUri."
    }
    'Pause' {
        $task = Get-PRssTask
        Assert-PRssTask $task
        if ($null -ne $task -and $task.State -eq 'Running') {
            Stop-ScheduledTask -TaskName $script:PRssTaskName
            $deadline = (Get-Date).AddSeconds(15)
            while ((Get-PRssTask).State -eq 'Running') {
                if ((Get-Date) -ge $deadline) { throw 'PersonalRSS supervisor did not pause.' }
                Start-Sleep -Milliseconds 200
            }
        }
    }
}
