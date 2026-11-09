[CmdletBinding()]
param(
    [string]$WebRoot,
    [ValidateRange(1, 65535)][int]$Port = 5187,
    [switch]$ScheduledLaunch
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'PersonalRSS-Hosting.ps1')
if ([string]::IsNullOrWhiteSpace($WebRoot)) { $WebRoot = Join-Path $PSScriptRoot '..\src\PersonalRSS.Web' }
Initialize-PRssHosting $WebRoot $Port
$mutex = New-Object Threading.Mutex($false, $script:PRssMutexName)
$ownsMutex = $false
$launcher = $null
function Save-PRssEvent([string]$Message, [switch]$Exited) {
    $previous = $null
    if ([IO.File]::Exists($script:PRssStatePath)) { $previous = Get-Content -LiteralPath $script:PRssStatePath -Raw | ConvertFrom-Json }
    $now = [DateTimeOffset]::UtcNow.ToString('o')
    Write-PRssJson $script:PRssStatePath ([ordered]@{
        at = $now; message = $Message
        lastExit = if ($Exited) { $Message } elseif ($null -ne $previous) { $previous.lastExit } else { $null }
        lastExitAt = if ($Exited) { $now } elseif ($null -ne $previous) { $previous.lastExitAt } else { $null }
    })
}
try {
    if ($ScheduledLaunch) {
        # Scheduler stops wscript.exe directly. Exit when that launcher disappears.
        $parentId = (Get-CimInstance Win32_Process -Filter "ProcessId = $PID").ParentProcessId
        $launcher = Get-Process -Id $parentId -ErrorAction SilentlyContinue
        if ($null -eq $launcher -or $launcher.ProcessName -ne 'wscript') { return }
    }
    try { $ownsMutex = $mutex.WaitOne(0) }
    catch [Threading.AbandonedMutexException] { $ownsMutex = $true }
    if (-not $ownsMutex) { exit 0 }
    New-Item -ItemType Directory -Path $script:PRssHostingDirectory -Force | Out-Null
    while ($null -eq $launcher -or -not $launcher.HasExited) {
        $process = Get-PRssListener
        if ($null -eq $process) {
            if (-not [IO.File]::Exists($script:PRssExecutable)) { throw 'Published PersonalRSS executable is missing. Deploy PersonalRSS again.' }
            # Keep the last five launches rather than letting crash logs grow forever.
            Get-ChildItem -LiteralPath $script:PRssHostingDirectory -Filter 'app-*.log' | Sort-Object LastWriteTime -Descending | Select-Object -Skip 8 | Remove-Item -Force
            $stamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff')
            $stdout = Join-Path $script:PRssHostingDirectory "app-$stamp.out.log"
            $stderr = Join-Path $script:PRssHostingDirectory "app-$stamp.err.log"
            $process = Start-Process -FilePath $script:PRssExecutable -ArgumentList '--urls', $script:PRssBaseUri -WorkingDirectory $script:PRssWebRoot -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
            Save-PRssEvent "Started PersonalRSS (PID $($process.Id))."
        }
        else { Save-PRssEvent "Watching PersonalRSS (PID $($process.Id))." }
        if ($null -eq $launcher) { $process.WaitForExit() }
        else {
            while (-not $process.WaitForExit(250)) {
                if ($launcher.HasExited) { return }
            }
            if ($launcher.HasExited) { return }
        }
        $settings = Get-PRssSettings
        if (-not $settings.restartOnFailure) {
            Save-PRssEvent 'PersonalRSS exited. Automatic recovery is off; use Start PersonalRSS to launch it again.' -Exited
            break
        }
        Save-PRssEvent 'PersonalRSS exited. Restarting in five seconds.' -Exited
        if ($null -eq $launcher) { Start-Sleep -Seconds 5 }
        elseif ($launcher.WaitForExit(5000)) { return }
    }
}
catch {
    Save-PRssEvent "Supervisor error: $($_.Exception.Message)" -Exited
    exit 1
}
finally {
    if ($ownsMutex) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
    if ($null -ne $launcher) { $launcher.Dispose() }
}
