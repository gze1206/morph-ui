# GH-164 unit 15: the host qualification command of section 8 of the anchor trust contract.
# It runs the existing experiments and the prerequisite unit tests on this host, observes the host fields of the management
# directory named by the host settings file (item 192 decision 1: an administrator-owned file, by default at
# %ProgramData%\morph-ui\gh164\host-settings.json, that also names the service and observer versions) and writes an unsigned host evidence record (the input of `host-evidence-sign`) with one item per evidence it ran.
# The record names the clean source commit, the SHA-256 of the measurement host assembly it built and tested, and the TRX
# test run id of each item; keep the TRX files beside the signed record.
# Evidence it cannot produce on this host is left out and listed in summary.json with the reason; a flag whose evidence is
# missing stays false. It never signs, records the evidence in a trust chain, elevates privileges or creates accounts.
param(
    [Parameter(Mandatory)][string]$Output,
    [string]$Settings = '',
    [string]$HostId = 'host',
    [string]$InstallId = 'install',
    [string]$KeyId = 'test-approver'
)
$ErrorActionPreference = 'Stop'
if (-not [OperatingSystem]::IsWindows() -or $env:CI -or $env:GH164_HOST_QUALIFICATION -ne '1') { throw 'Requires Windows, explicit GH164_HOST_QUALIFICATION=1 and no CI' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$project = Join-Path $root 'tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj'
if (Test-Path -LiteralPath $Output) { throw 'The output directory must not exist' }
New-Item -ItemType Directory -Path $Output | Out-Null
$Output = (Resolve-Path $Output).Path

# The record binds the source commit; a working tree with changes is not that commit.
$dirty = & git -C $root status --porcelain
if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'The working tree must be clean' }
$commit = (& git -C $root rev-parse HEAD).Trim()
& dotnet build $project --nologo -v q | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'build failed' }
$hostDll = Get-ChildItem (Join-Path $root 'tests/MeasurementHost.Tests/bin') -Recurse -Filter 'MeasurementHost.dll' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
# Without -Settings the command reads the fixed location.
$observeArgs = if ($Settings) { @('host-observe', $Settings) } else { @('host-observe') }
$observation = & dotnet $hostDll.FullName @observeArgs
if ($LASTEXITCODE -ne 0) { throw 'host observation failed' }
[IO.File]::WriteAllText((Join-Path $Output 'observation.json'), ($observation -join "`n"))
$observed = $observation | ConvertFrom-Json

# Runs one test filter with the given opt-in variables and returns the TRX counters and the hash of the TRX file.
function Invoke-Evidence([string]$name, [string]$filter, [hashtable]$variables, [bool]$experiment, [int]$count) {
    $saved = @{}
    foreach ($key in $variables.Keys) { $saved[$key] = [Environment]::GetEnvironmentVariable($key); [Environment]::SetEnvironmentVariable($key, $variables[$key]) }
    try {
        $trx = Join-Path $Output ($name + '.trx')
        $console = & dotnet test $project --no-build --nologo --filter $filter --logger ('trx;LogFileName=' + $trx) 2>&1 | Out-String
        [IO.File]::WriteAllText((Join-Path $Output ($name + '.txt')), $console)
        $exit = $LASTEXITCODE
    } finally {
        foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key]) }
    }
    if (-not (Test-Path -LiteralPath $trx)) { return @{ Name = $name; Passed = $false; Hash = ''; Reason = 'no test result' } }
    [xml]$result = Get-Content -LiteralPath $trx -Raw
    $run = ([string]$result.TestRun.id).ToLowerInvariant()
    $counters = $result.TestRun.ResultSummary.Counters
    $total = [int]$counters.total; $passedCount = [int]$counters.passed; $failed = [int]$counters.failed; $notExecuted = [int]$counters.notExecuted
    # An experiment passes only when exactly its expected tests ran and passed. A unit pass record allows the skipped opt-in experiments.
    $passed = $exit -eq 0 -and $passedCount -gt 0 -and $failed -eq 0 -and ((-not $experiment) -or ($notExecuted -eq 0 -and $passedCount -eq $total -and $total -eq $count))
    $hash = (Get-FileHash -LiteralPath $trx -Algorithm SHA256).Hash.ToLowerInvariant()
    @{ Name = $name; Passed = $passed; Hash = $hash; Run = $run; Total = $total; PassedCount = $passedCount; Failed = $failed; NotExecuted = $notExecuted }
}

$runs = @(
    @{ Names = @('lock-race-reacquire', 'publication-race-flush'); Filter = 'FullyQualifiedName~publish flush and lock between processes'; Variables = @{ GH164_PUBLISH_LOCK_EXPERIMENT = '1' }; Experiment = $true; Count = 1 }
    @{ Names = @('publication-kill-injection'); Filter = 'FullyQualifiedName~publisher termination preserves complete visible file'; Variables = @{ GH164_FILE_STORE_CRASH_EXPERIMENT = '1' }; Experiment = $true; Count = 1 }
    @{ Names = @('isolation-job-parent-exit'); Filter = 'FullyQualifiedName~WindowsJobParentDeathExperiment'; Variables = @{ GH164_WINDOWS_JOB_EXPERIMENT = '1' }; Experiment = $true; Count = 3 }
    @{ Names = @('isolation-inheritable-breakaway'); Filter = 'FullyQualifiedName~windows job boundary refuses inheritable job handle|FullyQualifiedName~windows job boundary rejects breakaway'; Variables = @{ GH164_WINDOWS_JOB_BOUNDARY_EXPERIMENT = '1' }; Experiment = $true; Count = 2 }
    @{ Names = @('unit-1-pass'); Filter = 'FullyQualifiedName~FilePublicationTests'; Variables = @{}; Experiment = $false }
    @{ Names = @('unit-3-pass'); Filter = 'FullyQualifiedName~FileRootRegistryTests'; Variables = @{}; Experiment = $false }
    @{ Names = @('unit-4-pass'); Filter = 'FullyQualifiedName~WindowsJobBoundaryTests'; Variables = @{}; Experiment = $false }
    @{ Names = @('unit-5-pass'); Filter = 'FullyQualifiedName~CollectionAdapterTests|FullyQualifiedName~FixedInputChecksTests'; Variables = @{}; Experiment = $false }
    @{ Names = @('unit-7-pass'); Filter = 'FullyQualifiedName~AnchorServiceTests|FullyQualifiedName~FileAnchorCopyTests'; Variables = @{}; Experiment = $false }
    @{ Names = @('unit-8-pass'); Filter = 'FullyQualifiedName~ObserverDirectoryTests|FullyQualifiedName~ObserverGateTests|FullyQualifiedName~ObserverReplayTests|FullyQualifiedName~ObserverSignerTests'; Variables = @{}; Experiment = $false }
    @{ Names = @('unit-9-pass'); Filter = 'FullyQualifiedName~ObserverSignerTests'; Variables = @{}; Experiment = $false }
    @{ Names = @('unit-10-pass'); Filter = 'FullyQualifiedName~AnchorAuthenticationTests|FullyQualifiedName~AuthenticatedAnchorRequestTests|FullyQualifiedName~HostTransportTests|FullyQualifiedName~SignerTransportTests'; Variables = @{}; Experiment = $false }
    @{ Names = @('unit-11-pass'); Filter = 'FullyQualifiedName~AnchorRecordTests|FullyQualifiedName~AnchorServiceTests|FullyQualifiedName~FileAnchorCopyTests|FullyQualifiedName~ObserverSignerTests'; Variables = @{}; Experiment = $false }
)
# Required evidence this command does not produce on this host, with the reason.
$missing = [ordered]@{
    'lock-management-path-acl' = 'no approved ACL policy for the management directory exists'
    'lock-nonadmin-path-replacement' = 'needs a separate non-administrator account; no account was created'
    'anchor-deployed-units-7-11' = 'no anchor service or observer signer is deployed'
    'anchor-nonadmin-key-refusal' = 'no anchor service is deployed and no non-administrator account was created'
    'anchor-service-crash-durability' = 'no anchor service is deployed'
    'anchor-provider-consistency' = 'no log provider is selected'
    'collector-workloads' = 'unit 5 has not shown completeness of the transitive inputs of the four workloads'
}

$items = @()
$results = @()
foreach ($run in $runs) {
    $result = Invoke-Evidence $run.Names[0] $run.Filter $run.Variables $run.Experiment ([int]$run.Count)
    $results += [pscustomobject]@{ names = $run.Names; filter = $run.Filter; passed = $result.Passed; hash = $result.Hash; run = $result.Run; total = $result.Total; passedCount = $result.PassedCount; failed = $result.Failed; notExecuted = $result.NotExecuted }
    if ($result.Hash) { foreach ($name in $run.Names) { $items += [pscustomobject]@{ name = $name; passed = $result.Passed; hash = $result.Hash; run = $result.Run } } }
}
# The record lists evidence names in ordinal order.
$list = [Collections.Generic.List[object]]::new()
foreach ($item in $items) { $list.Add($item) }
$list.Sort([Comparison[object]] { param($left, $right) [string]::CompareOrdinal($left.name, $right.name) })
$items = @($list)

$record = [ordered]@{
    scopeVersion = 'gh164-host-scope-v2'; hostId = $HostId; installId = $InstallId
    osBuild = $observed.osBuild; fileSystem = $observed.fileSystem; volume = $observed.volume; device = $observed.device; runtime = $observed.runtime
    managementPath = $observed.managementPath; acl = $observed.acl; serviceVersion = $observed.serviceVersion; observerVersion = $observed.observerVersion
    hostSettings = $observed.hostSettings
    sourceCommit = $commit; build = $observed.build
    evidence = $items; keyId = $KeyId
}
[IO.File]::WriteAllText((Join-Path $Output 'host-evidence.json'), ($record | ConvertTo-Json -Depth 5))
$summary = [ordered]@{ sourceCommit = $commit; build = $observed.build; runs = $results; missing = $missing; os = [Environment]::OSVersion.VersionString; runtime = $observed.runtime; fileSystem = $observed.fileSystem }
[IO.File]::WriteAllText((Join-Path $Output 'summary.json'), ($summary | ConvertTo-Json -Depth 5))
foreach ($r in $results) { '{0}: passed={1} total={2} passedCount={3} failed={4} notExecuted={5}' -f ($r.names -join ','), $r.passed, $r.total, $r.passedCount, $r.failed, $r.notExecuted }
foreach ($key in $missing.Keys) { 'missing {0}: {1}' -f $key, $missing[$key] }
