param(
    [double]$MinimumLinePercent = 83,
    [double]$MinimumBranchPercent = 76
)

$ErrorActionPreference = 'Stop'

# dnx downloads the collector on every run, here and on the build server, and runs it with whatever
# the session can reach. An exact version means a newer upload is never run unseen; raise it by hand
# after looking at the release, since nothing else in the repository tracks it.
$coverageTool = 'dotnet-coverage@18.12.0'
$coveragePath = Join-Path ([System.IO.Path]::GetTempPath()) "UsageAI.coverage.$PID.cobertura.xml"

try {
    dotnet build .\UsageAI.sln -c Debug
    if ($LASTEXITCODE -ne 0) {
        throw "The Debug build failed before coverage collection."
    }

    $testCommand = 'dotnet run --project .\UsageAI.Tests\UsageAI.Tests.csproj -c Debug --no-build'
    dnx --yes $coverageTool -- collect -f cobertura -o $coveragePath $testCommand
    if ($LASTEXITCODE -ne 0) {
        throw "Desktop coverage collection failed."
    }

    $report = [xml](Get-Content -LiteralPath $coveragePath -Raw)
    $package = $report.coverage.packages.package |
        Where-Object { $_.name -eq 'UsageAI' } |
        Select-Object -First 1
    if ($null -eq $package) {
        throw "The coverage report did not contain the UsageAI package."
    }

    $culture = [System.Globalization.CultureInfo]::InvariantCulture
    $linePercent = [double]::Parse([string]$package.'line-rate', $culture) * 100
    $branchPercent = [double]::Parse([string]$package.'branch-rate', $culture) * 100
    Write-Host ("UsageAI coverage: {0:N2}% line, {1:N2}% branch" -f $linePercent, $branchPercent)

    if ($linePercent -lt $MinimumLinePercent) {
        throw ("UsageAI line coverage {0:N2}% is below the {1:N2}% minimum." -f $linePercent, $MinimumLinePercent)
    }
    if ($branchPercent -lt $MinimumBranchPercent) {
        throw ("UsageAI branch coverage {0:N2}% is below the {1:N2}% minimum." -f $branchPercent, $MinimumBranchPercent)
    }
}
finally {
    if (Test-Path -LiteralPath $coveragePath) {
        Remove-Item -LiteralPath $coveragePath -Force
    }
}
