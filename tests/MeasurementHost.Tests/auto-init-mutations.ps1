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
        @{ File = 'FirstState.fs'; Old = 'inspection.CompleteScopes && inspection.NoPriorInstall && inspection.NoLoss && inspection.AccessHeld'; New = 'inspection.CompleteScopes && inspection.NoPriorInstall && inspection.AccessHeld'; Filter = 'automatic initialization activates once'; Evidence = 'Assert\.False\(\) Failure' },
        @{ File = 'InitialChain.fs'; Old = 'state.InitialRegistry.IsNone && state.InitialBarrier.IsNone'; New = 'state.InitialBarrier.IsNone'; Filter = 'automatic initialization activates once'; Evidence = 'Assert\.True\(\) Failure' },
        @{ File = 'FirstState.fs'; Old = 'if shared.ReservationAbandoned && shared.State.Reservation.IsSome then'; New = 'if false && shared.State.Reservation.IsSome then'; Filter = 'automatic initialization restores after abandoned reservation'; Evidence = 'stage 0 restored authority' },
        @{ File = 'FirstState.fs'; Old = 'Service(initial, saved.IsSome && initial.Reservation.IsSome)'; New = 'Service(initial, false)'; Filter = 'automatic initialization restores after abandoned reservation'; Evidence = 'stage 0 restored authority' },
        @{ File = 'FirstState.fs'; Old = 'shared.State <- { shared.State with RestoreRequired = true }'; New = '()'; Filter = 'owner abort immediately fences active anchor'; Evidence = 'Assert\.True\(\) Failure' },
        @{ File = 'FirstState.fs'; Old = 'if token.IsSome then service.ObserveOwnerStopped()'; New = 'service.ObserveOwnerStopped()'; Filter = 'loser cleanup with shared service preserves winner'; Evidence = 'Assert\.False\(\) Failure' }
    )
    foreach ($mutation in $mutations) {
        $path = Join-Path $source $mutation.File
        $original = [IO.File]::ReadAllText($path)
        $modified = $original.Replace($mutation.Old, $mutation.New)
        if ($modified -eq $original) { throw "Mutation did not match: $($mutation.File)" }
        try {
            [IO.File]::WriteAllText($path, $modified)
            $output = & mise exec -- dotnet test (Join-Path $test 'MeasurementHost.Tests.fsproj') --filter "FullyQualifiedName~$($mutation.Filter)" --nologo 2>&1 | Out-String
            Write-Host $output
            if ($LASTEXITCODE -eq 0 -or $output -notmatch '\[FAIL\]' -or $output -notmatch $mutation.Evidence) { throw "Mutation was not rejected by the assertion: $($mutation.File)" }
            Write-Host "Mutation rejected: $($mutation.File), $($mutation.Evidence)"
        } finally { [IO.File]::WriteAllText($path, $original) }
    }
} finally {
    if (Test-Path -LiteralPath $scratch) { Remove-Item -LiteralPath $scratch -Recurse -Force }
}
exit 0
