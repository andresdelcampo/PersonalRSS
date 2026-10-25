# Runs the real supervisor with simulated processes; no Windows tasks are changed.
$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$testRoot = Join-Path $repositoryRoot "data\hosting-test-$([Guid]::NewGuid().ToString('N'))"
$supervisor = Join-Path $repositoryRoot 'scripts\Watch-PersonalRSS.ps1'
. (Join-Path $repositoryRoot 'scripts\PersonalRSS-Hosting.ps1')
Initialize-PRssHosting $testRoot
New-Item -ItemType Directory -Path (Split-Path $script:PRssExecutable) -Force | Out-Null
[IO.File]::WriteAllText($script:PRssExecutable, '')
$global:hostingTestExecutable = $script:PRssExecutable

function Assert-That($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function netstat {
    if ($global:hostingTest.Adopt) { '  TCP    127.0.0.1:5187    0.0.0.0:0    LISTENING    4001' }
}
function New-TestProcess {
    $process = [pscustomobject]@{ Id = 4001; Path = $global:hostingTestExecutable }
    $process | Add-Member ScriptMethod WaitForExit {
        $global:hostingTest.Exits++
        $global:hostingTest.Adopt = $false
        if ($global:hostingTest.Exits -eq 2) {
            $settingsPath = Join-Path $global:hostingTestRoot 'data\hosting\settings.json'
            [IO.File]::WriteAllText($settingsPath, '{"startAtSignIn":false,"restartOnFailure":false}')
        }
    }
    return $process
}
function Get-Process {
    if ($global:hostingTest.Unrelated) { return [pscustomobject]@{ Id = 4001; Path = 'C:\unrelated.exe' } }
    New-TestProcess
}
function Start-Process { $global:hostingTest.Starts++; New-TestProcess }
function Start-Sleep { $global:hostingTest.Delays++ }

try {
    $global:hostingTestRoot = $testRoot
    foreach ($scenario in @('adopt without recovery', 'recover after exit', 'reject unrelated listener')) {
        $global:hostingTest = [pscustomobject]@{ Starts = 0; Exits = 0; Delays = 0; Adopt = $scenario -ne 'recover after exit'; Unrelated = $scenario -eq 'reject unrelated listener' }
        Write-PRssJson $script:PRssSettingsPath @{ startAtSignIn = $false; restartOnFailure = $scenario -eq 'recover after exit' }
        & $supervisor -WebRoot $testRoot
        $state = Get-Content -LiteralPath $script:PRssStatePath -Raw | ConvertFrom-Json
        if ($scenario -eq 'adopt without recovery') {
            Assert-That ($global:hostingTest.Starts -eq 0 -and $global:hostingTest.Exits -eq 1) 'Did not adopt the existing process or ignored recovery off'
            Assert-That ($state.message -match 'recovery is off') 'Missing stopped status'
        }
        elseif ($scenario -eq 'recover after exit') {
            Assert-That ($global:hostingTest.Starts -eq 2 -and $global:hostingTest.Delays -eq 1) 'Exited process was not restarted exactly once'
        }
        else {
            Assert-That ($global:hostingTest.Starts -eq 0 -and $state.message -match 'occupied by another application') 'Supervisor adopted or replaced an unrelated application'
        }
        Write-Output "PASS: $scenario"
    }
    function Get-ScheduledTask {
        [pscustomobject]@{
            TaskName = $script:PRssTaskName; TaskPath = '\'; State = 'Running'; Triggers = $null
            Principal = [pscustomobject]@{ UserId = [Security.Principal.WindowsIdentity]::GetCurrent().Name }
            Actions = @([pscustomobject]@{
                Execute = (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe')
                WorkingDirectory = $testRoot
                Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$supervisor`" -WebRoot `"$testRoot`" -Port 5187"
            })
        }
    }
    $status = Get-PRssStatus
    Assert-That ($status.installed -and -not $status.startAtSignIn) 'Windows null triggers must mean sign-in startup is off'
    Write-Output 'PASS: account-name normalization and on-demand-only task status'
}
finally {
    $resolved = [IO.Path]::GetFullPath($testRoot)
    if (-not $resolved.StartsWith((Join-Path $repositoryRoot 'data\hosting-test-'), [StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected hosting test cleanup path' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
