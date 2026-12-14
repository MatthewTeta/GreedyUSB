<#
.SYNOPSIS
    Builds, tests and publishes GreedyUSB into .\publish\{Service,Tray}.
.PARAMETER SelfContained
    Bundle the .NET runtime (no runtime install needed on the target machine).
.PARAMETER SkipTests
    Skip running unit tests.
#>
[CmdletBinding()]
param(
    [switch]$SelfContained,
    [switch]$SkipTests,
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$out = Join-Path $repo 'publish'

Push-Location $repo
try {
    dotnet build GreedyUSB.slnx -c $Configuration
    if ($LASTEXITCODE) { throw "Build failed" }

    if (-not $SkipTests) {
        dotnet test GreedyUSB.slnx -c $Configuration --no-build
        if ($LASTEXITCODE) { throw "Tests failed" }
    }

    $sc = if ($SelfContained) { 'true' } else { 'false' }
    foreach ($p in @(
            @{ Project = 'src/GreedyUSB.Service/GreedyUSB.Service.csproj'; Dir = 'Service' },
            @{ Project = 'src/GreedyUSB.Tray/GreedyUSB.Tray.csproj'; Dir = 'Tray' })) {
        $target = Join-Path $out $p.Dir
        if (Test-Path $target) { Remove-Item $target -Recurse -Force }
        dotnet publish $p.Project -c $Configuration -r win-x64 --self-contained $sc -o $target
        if ($LASTEXITCODE) { throw "Publish of $($p.Project) failed" }
    }
    Write-Host "Published to $out" -ForegroundColor Green
}
finally {
    Pop-Location
}
