$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('morph-auto-init-' + [Guid]::NewGuid().ToString('N'))
$scratch = [IO.Path]::GetFullPath($scratch)
if (-not $scratch.StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()), [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid temporary path' }
try {
    $source = Join-Path $scratch 'tools/MeasurementHost'
    $test = Join-Path $scratch 'tests/MeasurementHost.Tests'
    New-Item -ItemType Directory -Force -Path $source, $test | Out-Null
    Copy-Item (Join-Path $root 'tools/MeasurementHost/*.fs') $source
    Copy-Item (Join-Path $root 'tools/MeasurementHost/*.fsproj') $source
    Copy-Item (Join-Path $root 'tests/MeasurementHost.Tests/*.fs') $test
    Copy-Item (Join-Path $root 'tests/MeasurementHost.Tests/*.fsproj') $test
    $mutations = @(
        @{ File = 'FirstState.fs'; Old = 'inspection.CompleteScopes && inspection.NoPriorInstall && inspection.NoLoss && inspection.AccessHeld'; New = 'inspection.CompleteScopes && inspection.NoPriorInstall && inspection.AccessHeld' },
        @{ File = 'InitialChain.fs'; Old = 'state.InitialRegistry.IsNone && state.InitialBarrier.IsNone'; New = 'state.InitialBarrier.IsNone' }
    )
    foreach ($mutation in $mutations) {
        $path = Join-Path $source $mutation.File
        $original = [IO.File]::ReadAllText($path)
        $modified = $original.Replace($mutation.Old, $mutation.New)
        if ($modified -eq $original) { throw "Mutation did not match: $($mutation.File)" }
        try {
            [IO.File]::WriteAllText($path, $modified)
            $output = & mise exec -- dotnet test (Join-Path $test 'MeasurementHost.Tests.fsproj') --filter 'FullyQualifiedName~automatic initialization activates once' --nologo 2>&1 | Out-String
            Write-Host $output
            if ($LASTEXITCODE -eq 0 -or $output -notmatch 'automatic initialization activates once and refuses ambiguity.*\[FAIL\]' -or $output -notmatch 'Assert\.(True|False)\(\) Failure') { throw "Mutation was not rejected by the assertion: $($mutation.File)" }
            Write-Host "Mutation rejected: $($mutation.File)"
        } finally { [IO.File]::WriteAllText($path, $original) }
    }
} finally {
    if (Test-Path -LiteralPath $scratch) { Remove-Item -LiteralPath $scratch -Recurse -Force }
}
