param([ValidateSet('Debug','Release')][string]$Configuration='Release', [switch]$Portable)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    # Locked mode fails if a package version or content hash differs from the reviewed lock files.
    foreach ($project in 'tests/SableLatch.Tests','tests/SableLatch.ModuleTests') {
        dotnet restore $project --configfile NuGet.Config --locked-mode
        if ($LASTEXITCODE) { throw 'Dependency restore failed' }
    }
    dotnet build tests/SableLatch.Tests -c $Configuration --no-restore
    if ($LASTEXITCODE) { throw 'Test build failed' }
    dotnet run --project tests/SableLatch.Tests -c $Configuration --no-build
    if ($LASTEXITCODE) { throw 'Security and storage checks failed' }
    dotnet run --project tests/SableLatch.ModuleTests -c $Configuration -p:RestoreLockedMode=true
    if ($LASTEXITCODE) { throw 'Windows module/pipe checks failed' }
    if ($Portable) {
        dotnet publish src/SableLatch.Desktop -c $Configuration -r win-x64 --self-contained true -p:RestoreLockedMode=true -p:DebugType=None -p:DebugSymbols=false -o artifacts/Sable-portable
    } else { dotnet build src/SableLatch.Desktop -c $Configuration }
    if ($LASTEXITCODE) { throw 'Desktop build failed' }
} finally { Pop-Location }
