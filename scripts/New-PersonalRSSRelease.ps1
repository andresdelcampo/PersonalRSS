[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z')]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$artifacts = Join-Path $repositoryRoot 'artifacts'
$staging = Join-Path $artifacts "package-$([Guid]::NewGuid().ToString('N'))"
$package = Join-Path $staging 'PersonalRSS'
$publishedApp = Join-Path $package 'src\PersonalRSS.Web\bin\PersonalRSS'
$project = Join-Path $repositoryRoot 'src\PersonalRSS.Web\PersonalRSS.Web.csproj'
$runtimeVersion = '10.0.15'
$name = "PersonalRSS-$Version-win-x64.zip"
$zip = Join-Path $staging $name

New-Item -ItemType Directory -Path $staging -Force | Out-Null
Push-Location -LiteralPath $repositoryRoot
try {
    & dotnet publish $project -c Release -r win-x64 --self-contained true -o $publishedApp "-p:Version=$Version" "-p:RuntimeFrameworkVersion=$runtimeVersion" -p:DebugType=None
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

    if (-not (Test-Path -LiteralPath (Join-Path $publishedApp 'PersonalRSS.Web.exe') -PathType Leaf)) {
        throw 'The published Windows executable is missing.'
    }
    if (Test-Path -LiteralPath (Join-Path $publishedApp 'data')) {
        throw 'The publish output contains a data folder. Refusing to package local data.'
    }

    $packageScripts = New-Item -ItemType Directory -Path (Join-Path $package 'scripts')
    foreach ($scriptName in @('Startup-PersonalRSS.ps1', 'PersonalRSS-Hosting.ps1', 'Watch-PersonalRSS.ps1', 'Launch-PersonalRSS.vbs')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $scriptName) -Destination $packageScripts.FullName
    }
    Copy-Item -LiteralPath (Join-Path $repositoryRoot 'Start-PersonalRSS.cmd') -Destination $package
    Copy-Item -LiteralPath (Join-Path $repositoryRoot 'docs\windows-zip.md') -Destination (Join-Path $package 'README.md')
    foreach ($license in @(Get-ChildItem -LiteralPath $repositoryRoot -File -Filter 'LICENSE*')) {
        Copy-Item -LiteralPath $license.FullName -Destination $package
    }

    $notices = New-Item -ItemType Directory -Path (Join-Path $package 'licenses')
    Copy-Item -LiteralPath (Join-Path $repositoryRoot 'docs\SQLitePCLRaw-LICENSE.txt') -Destination $notices.FullName
    Copy-Item -LiteralPath (Join-Path $repositoryRoot 'docs\third-party-notices.md') -Destination $notices.FullName
    $assets = Get-Content -LiteralPath (Join-Path (Split-Path -Parent $project) 'obj\project.assets.json') -Raw | ConvertFrom-Json
    $noticePackages = @(
        "microsoft.netcore.app.runtime.win-x64/$runtimeVersion"
        "microsoft.aspnetcore.app.runtime.win-x64/$runtimeVersion"
        $assets.libraries.PSObject.Properties.Name -like 'Microsoft.Extensions.DependencyModel/*'
    )
    foreach ($noticePackage in $noticePackages) {
        $packagePath = $assets.packageFolders.PSObject.Properties.Name |
            ForEach-Object { Join-Path $_ $noticePackage.ToLowerInvariant() } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Container } |
            Select-Object -First 1
        if (-not $packagePath) { throw "NuGet package $noticePackage is missing from the restored package folders." }
        $packageNotices = Get-ChildItem -LiteralPath $packagePath -File |
            Where-Object { $_.Name -in @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT') }
        if (-not $packageNotices) { throw "NuGet package $noticePackage is missing its notices." }
        foreach ($notice in $packageNotices) {
            $noticeName = ($noticePackage -replace '/', '-') + '-' + $notice.Name
            Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $notices.FullName $noticeName)
        }
    }

    Compress-Archive -LiteralPath $package -DestinationPath $zip
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($zip)
    try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
    finally {
        $stream.Dispose()
        $sha.Dispose()
    }
    "$hash  $name" | Set-Content -LiteralPath "$zip.sha256" -Encoding Ascii
    Move-Item -LiteralPath $zip, "$zip.sha256" -Destination $artifacts -Force
    Write-Output (Join-Path $artifacts $name)
    Write-Output (Join-Path $artifacts "$name.sha256")
}
finally {
    Pop-Location
    # The only recursive removal is the unique staging directory created above.
    $resolvedStaging = (Resolve-Path -LiteralPath $staging).ProviderPath
    if ($resolvedStaging -eq $staging -and (Split-Path -Parent $resolvedStaging) -eq $artifacts) {
        Remove-Item -LiteralPath $resolvedStaging -Recurse -Force
    }
}
