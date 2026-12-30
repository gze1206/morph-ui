param([string]$OnlyRecoveryMutation = '', [string]$OnlyAbortMutation = '', [string]$OnlyAdapterMutation = '', [string]$OnlyAttemptMutation = '', [string]$OnlyProbeMutation = '', [string]$OnlyRunMutation = '', [string]$OnlyPublicationMutation = '', [string]$OnlyJobMutation = '', [switch]$ListJobMutations)
$ErrorActionPreference = 'Stop'
function Invoke-MutationTest([string]$project, [string]$filter) {
    # Windows PowerShell 5.1 turns redirected native stderr into nonterminating errors.
    $ErrorActionPreference = 'Continue'
    & mise exec -- dotnet test $project --filter $filter --nologo 2>&1 | Out-String
}
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('morph-auto-init-' + [Guid]::NewGuid().ToString('N'))
$scratch = [IO.Path]::GetFullPath($scratch)
if (-not $scratch.StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()), [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid temporary path' }
try {
    $source = Join-Path $scratch 'tools/MeasurementHost'
    $jobSource = Join-Path $scratch 'tools/MeasurementHost.WindowsJob'
    $test = Join-Path $scratch 'tests/MeasurementHost.Tests'
    New-Item -ItemType Directory -Force -Path $source, $jobSource, $test | Out-Null
    Copy-Item (Join-Path $root 'tools/MeasurementHost/*.fs') $source
    Copy-Item (Join-Path $root 'tools/MeasurementHost/*.fsproj') $source
    Copy-Item (Join-Path $root 'tools/MeasurementHost.WindowsJob/*.cs') $jobSource
    Copy-Item (Join-Path $root 'tools/MeasurementHost.WindowsJob/*.csproj') $jobSource
    Copy-Item (Join-Path $root 'tests/MeasurementHost.Tests/*.fs') $test
    Copy-Item (Join-Path $root 'tests/MeasurementHost.Tests/*.fsproj') $test
    Copy-Item (Join-Path $root 'tests/MeasurementHost.Tests/auto-init-mutations.ps1') $test
    $jobMutations = @(
        @{ Name = 'job-handle-list'; Old = 'Require(Native.UpdateProcThreadAttribute(attributes, 0, Native.PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles, 3 * IntPtr.Size, IntPtr.Zero, IntPtr.Zero));'; New = '// mutation: omit handle list'; Filter = 'excludes unrelated inheritable handles'; Evidence = 'unrelated pipe write handle was inherited' }
        @{ Name = 'job-environment'; Old = 'envBlock, workingDirectory, ref startup, out child);'; New = 'IntPtr.Zero, workingDirectory, ref startup, out child);'; Filter = 'passes only supplied environment'; Evidence = 'Assert\.Contains\(\) Failure' }
        @{ Name = 'job-unassigned-termination'; Old = 'bool processTerminated = !failTerminate && Native.TerminateProcess(process.DangerousGetHandle(), 1);'; New = 'bool processTerminated = false;'; Filter = 'assignment failure terminates suspended child'; Evidence = 'unassigned suspended child remains alive' }
        @{ Name = 'job-inheritable'; Old = 'Native.GetHandleInformation(job, out uint handleFlags) && (handleFlags & 1) == 0'; New = 'Native.GetHandleInformation(job, out uint handleFlags)'; Filter = 'refuses inheritable job handle'; Evidence = 'Assert.ThrowsAny\(\) Failure' }
        @{ Name = 'job-query-error'; Old = 'if (!active.HasValue) return false;'; New = 'if (!active.HasValue) return true;'; Filter = 'cleanup requires successful empty scope query'; Evidence = 'Assert.False\(\) Failure' }
        @{ Name = 'job-active-count'; Old = 'if (active.Value == 0) return true;'; New = 'if (true) return true;'; Filter = 'cleanup requires successful empty scope query'; Evidence = 'Assert.False\(\) Failure' }
        @{ Name = 'job-release-once'; Old = 'if (released) throw new InvalidOperationException("Scope already released");'; New = '// mutation: allow repeated release'; Filter = 'windows job scope is released only once'; Evidence = 'Assert.ThrowsAny\(\) Failure' }
        @{ Name = 'job-duplicate-observation'; Old = 'internal IntPtr JobHandleForTest => job.DangerousGetHandle();'; New = 'internal IntPtr JobHandleForTest => IntPtr.Zero;'; Filter = 'windows job child can duplicate owner job handle'; Evidence = 'Job handle duplication did not occur'; OptIn = $true }
        @{ Name = 'job-retain-failure'; Old = 'if (!StopAndConfirm(job, processHandle, failTerminateForTest, failWaitForTest, failScopeForTest, failJobTerminationForTest))'; New = 'if (false)'; Filter = 'launch retains unconfirmed child for recovery'; Evidence = 'Assert.Contains\(\) Failure' }
        @{ Name = 'job-terminate-failure'; Old = 'bool processTerminated = !failTerminate && Native.TerminateProcess(process.DangerousGetHandle(), 1);'; New = 'bool processTerminated = Native.TerminateProcess(process.DangerousGetHandle(), 1);'; Filter = 'launch retains unconfirmed child for recovery'; Evidence = 'Assert.Contains\(\) Failure' }
        @{ Name = 'job-wait-confirm'; Old = 'if (wait != Native.WAIT_OBJECT_0) return false;'; New = 'if (false) return false;'; Filter = 'launch retains unconfirmed child for recovery'; Evidence = 'Assert.Contains\(\) Failure' }
        @{ Name = 'job-scope-confirm'; Old = 'if (failScope || !Native.QueryInformationJobObject(job, Native.JobObjectBasicAccountingInformation, out Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info,'; New = 'if (!Native.QueryInformationJobObject(job, Native.JobObjectBasicAccountingInformation, out Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info,'; Filter = 'launch retains unconfirmed child for recovery'; Evidence = 'Assert.Contains\(\) Failure' }
        @{ Name = 'job-block-pending'; Old = 'if (pending.Count != 0) throw new InvalidOperationException("Unconfirmed child cleanup requires recovery");'; New = 'if (false) throw new InvalidOperationException("Unconfirmed child cleanup requires recovery");'; Filter = 'launch retains unconfirmed child for recovery'; Evidence = 'Assert.Throws\(\) Failure' }
        @{ Name = 'job-retry-confirm'; Old = 'if (!StopAndConfirm(item.Job, item.Process, failTerminate, failWait, failScope, failJobTermination)) return false;'; New = 'if (false) return false;'; Filter = 'launch retains unconfirmed child for recovery'; Evidence = 'Assert.False\(\) Failure' }
        @{ Name = 'job-retry-remove'; Old = 'pending.Remove(item);'; New = '// mutation: retain completed entry'; Filter = 'launch retains unconfirmed child for recovery'; Evidence = 'Assert.DoesNotContain\(\) Failure' }
        @{ Name = 'job-stream-dispose'; File = 'CollectionAdapter.fs'; Source = 'adapter'; Old = 'if task.IsCompleted then (try stream.Dispose(); true with _ -> false) else true'; New = 'true'; Filter = 'disposes completed streams and abandons unfinished reads'; Evidence = 'Assert.Equal\(\) Failure' }
        @{ Name = 'job-stream-pending'; File = 'CollectionAdapter.fs'; Source = 'adapter'; Old = 'if task.IsCompleted then (try stream.Dispose(); true with _ -> false) else true'; New = '(try stream.Dispose(); true with _ -> false)'; Filter = 'disposes completed streams and abandons unfinished reads'; Evidence = 'Assert.Equal\(\) Failure' }
        @{ Name = 'job-stream-error'; File = 'CollectionAdapter.fs'; Source = 'adapter'; Old = 'scope = Confirmed && drained && released && disposed'; New = 'scope = Confirmed && drained && released'; Filter = 'disposes completed streams and abandons unfinished reads'; Evidence = 'Assert.Equal\(\) Failure' }
        @{ Name = 'job-selection-all'; File = 'auto-init-mutations.ps1'; Source = 'test'; Old = '$mutation.OptIn -and $selection -ne ''all'' -and $selection -ne $mutation.Name'; New = '$mutation.OptIn -and $selection -ne $mutation.Name'; Filter = 'mutation selection includes opt in for explicit all'; Evidence = 'Assert.Contains\(\) Failure' }
        @{ Name = 'job-assigned-scope-termination'; Old = 'bool jobTerminated = !failJobTermination && Native.TerminateJobObject(job, 1);'; New = 'bool jobTerminated = false;'; Filter = 'assigned descendants remain recoverable after cleanup failure'; Evidence = 'assigned Job (cleanup did not complete|termination did not end root)' }
        @{ Name = 'job-assigned-scope-verification'; Old = 'if (failScope || !Native.QueryInformationJobObject(job, Native.JobObjectBasicAccountingInformation, out Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info,'; New = 'if (!Native.QueryInformationJobObject(job, Native.JobObjectBasicAccountingInformation, out Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info,'; Filter = 'assigned descendants remain recoverable after cleanup failure'; Evidence = 'Assert.Contains\(\) Failure' }
        @{ Name = 'job-assigned-retention'; Old = 'if (!StopAndConfirm(job, processHandle, failTerminateForTest, failWaitForTest, failScopeForTest, failJobTerminationForTest))'; New = 'if (false)'; Filter = 'assigned descendants remain recoverable after cleanup failure'; Evidence = 'Assert.Contains\(\) Failure' }
        @{ Name = 'job-assigned-retry-confirm'; Old = 'if (!StopAndConfirm(item.Job, item.Process, failTerminate, failWait, failScope, failJobTermination)) return false;'; New = 'if (false) return false;'; Filter = 'assigned descendants remain recoverable after cleanup failure'; Evidence = 'unconfirmed retry released assigned Job' }
    )
    function Select-JobMutations([string]$selection) {
        foreach ($mutation in $jobMutations) {
            if ($mutation.OptIn -and $selection -ne 'all' -and $selection -ne $mutation.Name) { continue }
            if ($selection -and $selection -ne 'all' -and $selection -ne $mutation.Name) { continue }
            $mutation
        }
    }
    if ($ListJobMutations) {
        Select-JobMutations $OnlyJobMutation | ForEach-Object { Write-Output $_.Name }
        return
    }
    if ($OnlyJobMutation -or -not ($OnlyRecoveryMutation -or $OnlyAbortMutation -or $OnlyAdapterMutation -or $OnlyAttemptMutation -or $OnlyProbeMutation -or $OnlyRunMutation -or $OnlyPublicationMutation)) {
        if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
            if ($OnlyJobMutation) { throw 'Job mutations require Windows' }
            Write-Host 'Windows Job mutations skipped on this platform'
        } else {
            $matched = $false
            foreach ($mutation in (Select-JobMutations $OnlyJobMutation)) {
                if ($mutation.OptIn -and $env:CI) { throw 'The duplication observation mutation cannot run in CI' }
                $matched = $true
                $path = if ($mutation.Source -eq 'adapter') { Join-Path $source $mutation.File } elseif ($mutation.Source -eq 'test') { Join-Path $test $mutation.File } else { Join-Path $jobSource 'JobChild.cs' }
                $original = [IO.File]::ReadAllText($path)
                if (-not $original.Contains($mutation.Old)) { throw "Mutation did not match: $($mutation.Name)" }
                $previousDuplication = $env:GH164_JOB_DUPLICATION_DECISION
                try {
                    if ($mutation.OptIn) { $env:GH164_JOB_DUPLICATION_DECISION = '1' }
                    [IO.File]::WriteAllText($path, $original.Replace($mutation.Old, $mutation.New))
                    $output = Invoke-MutationTest (Join-Path $test 'MeasurementHost.Tests.fsproj') "FullyQualifiedName~$($mutation.Filter)"
                    if ($LASTEXITCODE -eq 0 -or $output -notmatch '\[FAIL\]' -or $output -notmatch $mutation.Evidence) { throw "Mutation was not rejected with expected evidence: $($mutation.Name)`n$output" }
                    Write-Host "Mutation rejected: $($mutation.Name)"
                } finally {
                    [IO.File]::WriteAllText($path, $original)
                    if ($mutation.OptIn) { $env:GH164_JOB_DUPLICATION_DECISION = $previousDuplication }
                }
            }
            if (-not $matched) { throw "Unknown Job mutation: $OnlyJobMutation" }
        }
    }
    if ($OnlyJobMutation) { return }
    $mutations = @(
        @{ File = 'FirstState.fs'; Old = 'inspection.CompleteScopes && inspection.NoPriorInstall && inspection.NoLoss && inspection.AccessHeld'; New = 'inspection.CompleteScopes && inspection.NoPriorInstall && inspection.AccessHeld'; Filter = 'automatic initialization activates once'; Evidence = 'Assert\.False\(\) Failure' },
        @{ File = 'InitialChain.fs'; Old = 'state.InitialRegistry.IsNone && state.InitialBarrier.IsNone'; New = 'state.InitialBarrier.IsNone'; Filter = 'automatic initialization activates once'; Evidence = 'Assert\.True\(\) Failure' },
        @{ File = 'FirstState.fs'; Old = 'if shared.ReservationAbandoned && shared.State.Reservation.IsSome then'; New = 'if false && shared.State.Reservation.IsSome then'; Filter = 'automatic initialization restores after abandoned reservation'; Evidence = 'stage 0 restored authority' },
        @{ File = 'FirstState.fs'; Old = 'Service(initial, saved.IsSome && initial.Reservation.IsSome)'; New = 'Service(initial, false)'; Filter = 'automatic initialization restores after abandoned reservation'; Evidence = 'stage 0 restored authority' },
        @{ File = 'FirstState.fs'; Old = 'shared.State <- { shared.State with RestoreRequired = true }'; New = '()'; Filter = 'owner abort immediately fences active anchor'; Evidence = 'Assert\.True\(\) Failure' },
        @{ File = 'FirstState.fs'; Old = 'if token.IsSome then service.ObserveOwnerStopped()'; New = 'service.ObserveOwnerStopped()'; Filter = 'loser cleanup with shared service preserves winner'; Evidence = 'Assert\.False\(\) Failure' }
    )
    foreach ($mutation in $mutations) {
        if ($OnlyRecoveryMutation -or $OnlyAbortMutation -or $OnlyAdapterMutation -or $OnlyAttemptMutation -or $OnlyProbeMutation -or $OnlyRunMutation -or $OnlyPublicationMutation) { continue }
        $path = Join-Path $source $mutation.File
        $original = [IO.File]::ReadAllText($path)
        $modified = $original.Replace($mutation.Old, $mutation.New)
        if ($modified -eq $original) { throw "Mutation did not match: $($mutation.File)" }
        try {
            [IO.File]::WriteAllText($path, $modified)
            $output = Invoke-MutationTest (Join-Path $test 'MeasurementHost.Tests.fsproj') "FullyQualifiedName~$($mutation.Filter)"
            Write-Host $output
            if ($LASTEXITCODE -eq 0 -or $output -notmatch '\[FAIL\]' -or $output -notmatch $mutation.Evidence) { throw "Mutation was not rejected by the assertion: $($mutation.File)" }
            Write-Host "Mutation rejected: $($mutation.File), $($mutation.Evidence)"
        } finally { [IO.File]::WriteAllText($path, $original) }
    }
    $recoveryMutations = @(
        @{ Name = 'cleanup-proof'; Edits = @(@{ File = 'FirstState.fs'; Old = 'evidence.DescendantsEnded && evidence.BootstrapHeld'; New = 'evidence.BootstrapHeld' }) },
        @{ Name = 'operator-authority'; Edits = @(@{ File = 'FirstState.fs'; Old = 'operatorId = "fixture-operator" && operatorId <> record.ApproverId'; New = 'operatorId <> record.ApproverId' }) },
        @{ Name = 'approval-signature'; Edits = @(@{ File = 'FirstState.fs'; Old = 'record.Signature = "" && shared.Anchor.RestorePlanApproved record &&'; New = 'shared.Anchor.RestorePlanApproved record &&' }) },
        # Remaining list item 15: the recovery needs the waited restore plan approval of the record in the trust chain.
        @{ Name = 'plan-approval'; Edits = @(@{ File = 'FirstState.fs'; Old = 'record.Signature = "" && shared.Anchor.RestorePlanApproved record &&'; New = 'record.Signature = "" &&' }) },
        @{ Name = 'plan-approval-action'; Edits = @(@{ File = 'KeyTrust.fs'; Old = 'a.Approval.Action = "restore-plan" && a.Approval.RecoveryId = recoveryId && a.Evidence.FenceId = fenceId'; New = 'a.Approval.RecoveryId = recoveryId && a.Evidence.FenceId = fenceId' }) },
        @{ Name = 'plan-approval-recovery'; Edits = @(@{ File = 'KeyTrust.fs'; Old = 'a.Approval.Action = "restore-plan" && a.Approval.RecoveryId = recoveryId && a.Evidence.FenceId = fenceId'; New = 'a.Approval.Action = "restore-plan" && a.Evidence.FenceId = fenceId' }) },
        @{ Name = 'plan-approval-fence'; Edits = @(@{ File = 'KeyTrust.fs'; Old = 'a.Approval.Action = "restore-plan" && a.Approval.RecoveryId = recoveryId && a.Evidence.FenceId = fenceId &&'; New = 'a.Approval.Action = "restore-plan" && a.Approval.RecoveryId = recoveryId &&' }) },
        @{ Name = 'plan-approval-generation'; Edits = @(@{ File = 'KeyTrust.fs'; Old = 'a.Evidence.FenceGeneration = fenceGeneration && a.Evidence.ExpiresAt'; New = 'a.Evidence.ExpiresAt' }) },
        @{ Name = 'plan-approval-subject'; Edits = @(@{ File = 'KeyTrust.fs'; Old = 'a.Evidence.SubjectHash = recordHash && not (suspect ledger a.Approval.KeyId a.Sequence))'; New = 'not (suspect ledger a.Approval.KeyId a.Sequence))' }) },
        @{ Name = 'plan-approval-suspect'; Edits = @(@{ File = 'KeyTrust.fs'; Old = 'a.Evidence.SubjectHash = recordHash && not (suspect ledger a.Approval.KeyId a.Sequence))'; New = 'a.Evidence.SubjectHash = recordHash)' }) },
        @{ Name = 'plan-approval-expiry'; Edits = @(@{ File = 'KeyTrust.fs'; Old = ' && a.Evidence.ExpiresAt = approvalExpiry.ToUnixTimeMilliseconds() &&'; New = ' &&' }) },
        @{ Name = 'plan-approval-expiry-ticks'; Edits = @(@{ File = 'KeyTrust.fs'; Old = ' && approvalExpiry.UtcTicks % TimeSpan.TicksPerMillisecond = 0L &&'; New = ' &&' }) },
        @{ Name = 'plan-approval-permanent'; Edits = @(@{ File = 'KeyTrust.fs'; Old = 'not (isNull (box ledger)) && not ledger.Permanent && approvalExpiry.UtcTicks'; New = 'not (isNull (box ledger)) && approvalExpiry.UtcTicks' }) },
        @{ Name = 'snapshot-signatures'; Edits = @(@{ File = 'FirstState.fs'; Old = 'validAttestation "fixture-service" record now evidence.ServiceSnapshot && validAttestation "fixture-observer" record now evidence.ObserverSnapshot &&'; New = 'true &&' }) },
        @{ Name = 'guard-removal'; Edits = @(@{ File = 'FirstState.fs'; Old = 'completion.GuardRemoved && completion.ParentFlushed'; New = 'completion.ParentFlushed' }, @{ File = 'AnchorProtocol.fs'; Old = 'evidence.GuardRemoved && evidence.ParentFlushed'; New = 'evidence.ParentFlushed' }) },
        @{ Name = 'history-chain'; Edits = @(@{ File = 'CleanupBarrier.fs'; Old = '&& chainValid && validHistory state saved.Records'; New = '&& chainValid' }) },
        @{ Name = 'release-proof'; Edits = @(@{ File = 'CleanupBarrier.fs'; Old = '&& validHistory state saved.Records && releaseValid'; New = '&& validHistory state saved.Records' }) },
        @{ Name = 'release-chain'; Edits = @(@{ File = 'AnchorProtocol.fs'; Old = 'Encoding.UTF8.GetBytes(recoveryReleaseHash); payload'; New = 'Encoding.UTF8.GetBytes(""); payload' }) },
        @{ Name = 'observer-revalidation'; Edits = @(@{ File = 'CleanupBarrier.fs'; Old = '&& releaseValid && observerValid'; New = '&& releaseValid' }) },
        @{ Name = 'restore-required'; Edits = @(@{ File = 'AnchorProtocol.fs'; Old = '|| restoreRequired || recoveryFence.IsSome'; New = '|| recoveryFence.IsSome' }) },
        @{ Name = 'reconstructed-anchor'; Edits = @(@{ File = 'AnchorProtocol.fs'; Old = 'let mutable localBlocked = requiresHandoff || requiresPriorHistoryValidation'; New = 'let mutable localBlocked = requiresHandoff' }) },
        @{ Name = 'release-history-guard'; Edits = @(@{ File = 'AnchorProtocol.fs'; Old = '(if not requiresPriorHistoryValidation then localBlocked <- false)'; New = 'localBlocked <- false' }) },
        @{ Name = 'restart-reblock'; Edits = @(@{ File = 'AnchorProtocol.fs'; Old = 'if hasHistory () then (requiresPriorHistoryValidation <- true; localBlocked <- true)'; New = '()' }) },
        @{ Name = 'invalidate-history-validation'; Edits = @(@{ File = 'AnchorProtocol.fs'; Old = 'requiresPriorHistoryValidation <- hasHistory (); localBlocked <- true'; New = 'localBlocked <- true' }) },
        @{ Name = 'unchanged-recovery-head'; Edits = @(@{ File = 'AnchorProtocol.fs'; Old = ' || nextRecovery = previousRecovery'; New = '' }) },
        @{ Name = 'anchor-validation-boundary'; Edits = @(@{ File = 'AnchorProtocol.fs'; Old = 'if not (RecoveryValidation.verify (snapshot ()) saved observation (unresolved ()) removalFor) then false'; New = 'if false then false' }) },
        @{ Name = 'verified-standalone-enable'; Edits = @(@{ File = 'AnchorProtocol.fs'; Old = 'if not requiresHandoff then localBlocked <- false'; New = '()' }) },
        @{ Name = 'crash-stop'; Edits = @(@{ File = 'FirstState.fs'; Old = 'not shared.Stopped && steps.Contains fault'; New = 'steps.Contains fault' }, @{ File = 'FirstState.fs'; Old = '&& not state.RecoverySuspended &&'; New = '&&' }, @{ File = 'AnchorProtocol.fs'; Old = 'let mutable recoverySuspended = saved |> Option.map (fun s -> s.RecoverySuspended || s.RecoveryFence.IsSome) |> Option.defaultValue false'; New = 'let mutable recoverySuspended = false' }, @{ File = 'AnchorProtocol.fs'; Old = 'else recoverySuspended <- true; publishStorage (); true)'; New = 'else publishStorage (); true)' }) },
        @{ Name = 'lock-scope'; Edits = @(@{ File = 'FirstState.fs'; Old = '(if evidence.NormalLockPresent then evidence.NormalLockHeld else not evidence.NormalLockHeld && (record.Scope = "host-create-lock" || record.Scope = "host-bootstrap"))'; New = 'true' }) },
        @{ Name = 'registry-chain'; Edits = @(@{ File = 'FirstState.fs'; Old = '&& RootRegistry.validRecords baseline shared.Registry &&'; New = '&&' }) },
        @{ Name = 'guard-removal-details'; Edits = @(@{ File = 'KeyTrust.fs'; Old = ' && a.Evidence.DetailHashes = details'; New = '' }) },
        @{ Name = 'guard-removal-subject'; Edits = @(@{ File = 'KeyTrust.fs'; Old = 'a.Evidence.SubjectHash = recordHash && a.Evidence.DetailHashes'; New = 'a.Evidence.DetailHashes' }) },
        @{ Name = 'guard-removal-completion-subject'; Edits = @(@{ File = 'KeyTrust.fs'; Old = 'completion.Approval.Action = "restore-completion" && completion.Evidence.SubjectHash = recordHash'; New = 'completion.Approval.Action = "restore-completion"' }) },
        @{ Name = 'guard-removal-completion-suspect'; Edits = @(@{ File = 'KeyTrust.fs'; Old = 'completion.Evidence.SubjectHash = recordHash && trusted completion ->'; New = 'completion.Evidence.SubjectHash = recordHash ->' }) },
        @{ Name = 'guard-removal-plan-suspect'; Edits = @(@{ File = 'KeyTrust.fs'; Old = 'completion.Evidence.Cites |> Option.exists trusted'; New = 'completion.Evidence.Cites |> Option.isSome' }) },
        @{ Name = 'guard-removal-release-suspect'; Edits = @(@{ File = 'KeyTrust.fs'; Old = 'r.Evidence.Cites = completion.Sequence && trusted r'; New = 'r.Evidence.Cites = completion.Sequence' }) },
        @{ Name = 'guard-removal-admits'; Edits = @(@{ File = 'KeyTrust.fs'; Old = 'if isNull (box ledger) || not (admits ledger) ||'; New = 'if isNull (box ledger) ||' }) },
        @{ Name = 'guard-removal-suspect'; Edits = @(@{ File = 'KeyTrust.fs'; Old = 'not (suspect ledger a.Approval.KeyId a.Sequence) && ledger.Done'; New = 'ledger.Done' }) },
        @{ Name = 'guard-removal-anchor'; Edits = @(@{ File = 'AnchorProtocol.fs'; Old = 'recordGeneration <> fenceGeneration || approvalHash.IsNone ||'; New = 'recordGeneration <> fenceGeneration ||' }) },
        @{ Name = 'guard-removal-identity'; Edits = @(@{ File = 'AnchorProtocol.fs'; Old = ' || not (AnchorRecord.isGuardIdentity evidence.GuardIdentity)'; New = '' }) },
        @{ Name = 'guard-removal-fixture'; Edits = @(@{ File = 'FirstState.fs'; Old = 'now < record.ApprovalExpiry && approvalHash.IsSome'; New = 'now < record.ApprovalExpiry' }) },
        @{ Name = 'guard-removal-history'; Edits = @(@{ File = 'CleanupBarrier.fs'; Old = ' || removal record e entry.Approval <> Some entry.ApprovalHash'; New = '' }) }
    )
    foreach ($mutation in $recoveryMutations) {
        if ($OnlyPublicationMutation -or $OnlyAbortMutation -or $OnlyAdapterMutation -or $OnlyAttemptMutation -or $OnlyProbeMutation -or $OnlyRunMutation -or ($OnlyRecoveryMutation -and $mutation.Name -ne $OnlyRecoveryMutation)) { continue }
        $originals = @{}
        try {
            foreach ($edit in $mutation.Edits) {
                $path = Join-Path $source $edit.File
                if (-not $originals.ContainsKey($path)) { $originals[$path] = [IO.File]::ReadAllText($path) }
                $current = [IO.File]::ReadAllText($path)
                if (-not $current.Contains($edit.Old)) { throw "Mutation did not match: $($mutation.Name)" }
                [IO.File]::WriteAllText($path, $current.Replace($edit.Old, $edit.New))
            }
            $output = Invoke-MutationTest (Join-Path $test 'MeasurementHost.Tests.fsproj') 'FullyQualifiedName~recovery'
            if ($LASTEXITCODE -eq 0 -or $output -notmatch '\[FAIL\]' -or $output -notmatch 'Assert\.') { throw "Mutation was not rejected by an assertion: $($mutation.Name)`n$output" }
            Write-Host "Mutation rejected: $($mutation.Name)"
        } finally {
            foreach ($path in $originals.Keys) { [IO.File]::WriteAllText($path, $originals[$path]) }
        }
    }
    $abortMutations = @(
        @{ Name = 'abort-operator'; Old = 'operatorId = "fixture-operator" && identity'; New = 'identity' },
        @{ Name = 'abort-host-identity'; Old = 'b.Host = record.HostId && b.Install = record.InstallId'; New = 'true' },
        @{ Name = 'abort-signature'; Old = 'record.Signature = approvalSignature record &&'; New = '' },
        @{ Name = 'abort-expiry'; Old = 'record.RequestedUtc <= now && now < record.ApprovalExpiryUtc'; New = 'true' },
        @{ Name = 'abort-schema-version'; Old = 'r.Schema = schema && '; New = '' },
        @{ Name = 'abort-approval-reference'; Old = 'isCode r.ApprovalReference && '; New = '' },
        @{ Name = 'abort-evidence-hash'; Old = 'Ok r when r.EvidenceSha256 = hex (SHA256.HashData evidence) -> Ok r'; New = 'Ok r -> Ok r' },
        @{ Name = 'abort-canonical-bytes'; Old = 'if valid r && payload r = bytes then'; New = 'if valid r then' },
        @{ Name = 'abort-no-replace'; Old = 'if published.ContainsKey record.RunId then false'; New = 'if false then false' },
        @{ Name = 'abort-stop-before-publish'; Old = 'stopped <- stopped.Add record.RunId'; New = '()' },
        @{ Name = 'abort-corrupt-restore'; Old = 'corrupt || stopped.Contains runId'; New = 'stopped.Contains runId' },
        @{ Name = 'abort-barrier-gate'; Old = 'not blocked && recovery.CanRun()'; New = 'not blocked' },
        @{ Name = 'abort-publish-lock'; Old = 'else lock gate (fun () ->'; New = 'else (fun f -> f ()) (fun () ->' },
        @{ Name = 'abort-published-block'; Old = ' || published.ContainsKey runId)'; New = ')' },
        @{ Name = 'abort-approver'; Old = 'record.ApproverId = "fixture-approver" && '; New = '' },
        @{ Name = 'abort-run-id'; Old = 'isRun r.RunId'; New = 'isText r.RunId' },
        @{ Name = 'abort-request-before-expiry'; Old = 'r.RequestedUtc < r.ApprovalExpiryUtc && '; New = '' },
        @{ Name = 'abort-size-limit'; Old = ' || bytes.Length > limit'; New = '' }
    )
    foreach ($mutation in $abortMutations) {
        if ($OnlyPublicationMutation -or $OnlyRecoveryMutation -or $OnlyAdapterMutation -or $OnlyAttemptMutation -or $OnlyProbeMutation -or $OnlyRunMutation -or ($OnlyAbortMutation -and $OnlyAbortMutation -ne 'all' -and $mutation.Name -ne $OnlyAbortMutation)) { continue }
        $path = Join-Path $source 'OperatorAbort.fs'
        $original = [IO.File]::ReadAllText($path)
        if (-not $original.Contains($mutation.Old)) { throw "Mutation did not match: $($mutation.Name)" }
        try {
            [IO.File]::WriteAllText($path, $original.Replace($mutation.Old, $mutation.New))
            $output = Invoke-MutationTest (Join-Path $test 'MeasurementHost.Tests.fsproj') 'FullyQualifiedName~OperatorAbortTests'
            if ($LASTEXITCODE -eq 0 -or $output -notmatch '\[FAIL\]' -or $output -notmatch 'Assert\.') { throw "Mutation was not rejected by an assertion: $($mutation.Name)`n$output" }
            Write-Host "Mutation rejected: $($mutation.Name)"
        } finally { [IO.File]::WriteAllText($path, $original) }
    }
    $adapterMutations = @(
        @{ Name = 'adapter-workload-allowlist'; Old = 'List.contains r.Workload ["wrappers"; "hud"; "inventory-24"; "inventory-100"]'; New = 'true' },
        @{ Name = 'adapter-warmup-upper-bound'; Old = 'r.Warmup <= 1000'; New = 'true' },
        @{ Name = 'adapter-environment-allowlist'; Old = 'allowedEnvironment |> List.choose'; New = '(allowedEnvironment @ ["NODE_OPTIONS"; "SECRET_TOKEN"]) |> List.choose' },
        @{ Name = 'adapter-stdin-marker'; Old = 'r.Playwright; "-"; group'; New = 'r.Playwright; group' },
        @{ Name = 'adapter-timeout'; Old = 'if remaining <= 0 then forced <- Some "timeout"'; New = 'if remaining <= 0 then exited <- true' },
        @{ Name = 'adapter-running-output-limit'; Old = 'if over stdout || over stderr then forced <- Some "output-limit"'; New = 'if false then forced <- Some "output-limit"' },
        @{ Name = 'adapter-exited-output-limit'; Old = '| None when over stdout || over stderr -> "output-limit"'; New = '| None when false -> "output-limit"' },
        @{ Name = 'adapter-stream-limit'; Old = 'elif buffer.Length + int64 count > int64 streamLimit then'; New = 'elif false then' },
        @{ Name = 'adapter-terminate-after-exit'; Old = 'let scope = try child.TerminateScope() with _ -> Unverified'; New = 'let scope = if forced.IsSome then (try child.TerminateScope() with _ -> Unverified) else Confirmed' },
        @{ Name = 'adapter-terminate-failure'; Old = 'try child.TerminateScope() with _ -> Unverified'; New = 'try child.TerminateScope() with _ -> Confirmed' },
        @{ Name = 'adapter-drain'; Old = 'let confirmed = scope = Confirmed && drained'; New = 'let confirmed = scope = Confirmed' },
        @{ Name = 'adapter-stdout-gate'; Old = 'if status = "ok" && confirmed then stdout.Result'; New = 'if status = "ok" then stdout.Result' },
        @{ Name = 'adapter-halt'; Old = 'if unconfirmed method result || not (afterGroup result) then halted <- true'; New = 'if not (afterGroup result) then halted <- true' },
        @{ Name = 'adapter-process-tree-exit'; Old = '| ProcessTree -> o.Status = "exit-failed")'; New = '| ProcessTree -> false)' },
        @{ Name = 'adapter-launch-exception'; Old = 'try boundary.Launch spec with _ -> IsolationLost'; New = 'try boundary.Launch spec with _ -> NotStarted SpawnError' },
        @{ Name = 'adapter-runner-error-cleanup'; Old = 'outcome group "runner-error" "unverified" None'; New = 'outcome group "runner-error" "not-started" None' },
        @{ Name = 'adapter-validate-first'; Old = 'if not (validRequest request order lookup) then Error InvalidInput'; New = 'if false then Error InvalidInput' },
        @{ Name = 'adapter-absolute-path'; Old = '&& Path.IsPathFullyQualified s'; New = '&& true' },
        @{ Name = 'adapter-timeout-range'; Old = ' && r.TimeoutMs <= 120000'; New = '' },
        @{ Name = 'adapter-poll-interval'; Old = 'exited <- child.WaitForExit(min remaining slice)'; New = 'exited <- child.WaitForExit(remaining)' },
        @{ Name = 'adapter-concurrent-read'; Old = 'let stdout, stderr = read child.Stdout, read child.Stderr'; New = 'let stdout, stderr = (let o = read child.Stdout in o, task { let! _ = o in return! read child.Stderr })' },
        @{ Name = 'adapter-group-nul'; Old = ' && List.forall (fun g -> not (String.IsNullOrEmpty g) && not (g.Contains ''\000'')) order'; New = '' },
        @{ Name = 'adapter-release-call'; Old = 'let released = try child.ReleaseScope(); true with _ -> false'; New = 'let released = true' },
        @{ Name = 'adapter-release-failure'; Old = 'child.ReleaseScope(); true with _ -> false'; New = 'child.ReleaseScope(); true with _ -> true' },
        @{ Name = 'adapter-release-confirmation'; Old = '&& drained && released'; New = '&& drained' },
        @{ Name = 'adapter-release-after-terminate'; Old = 'let scope = try child.TerminateScope() with _ -> Unverified'; New = 'let scope = (try child.ReleaseScope() with _ -> ()); (try child.TerminateScope() with _ -> Unverified)' },
        # Without the catch the monitoring failure escapes the adapter instead of ending in scope termination and release.
        @{ Name = 'adapter-monitor-catch'; Old = 'let monitored = try monitor () with _ -> false'; New = 'let monitored = monitor ()'; Evidence = 'wait failed' }
    )
    foreach ($mutation in $adapterMutations) {
        if ($OnlyPublicationMutation -or $OnlyRecoveryMutation -or $OnlyAbortMutation -or $OnlyAttemptMutation -or $OnlyProbeMutation -or $OnlyRunMutation -or ($OnlyAdapterMutation -and $OnlyAdapterMutation -ne 'all' -and $mutation.Name -ne $OnlyAdapterMutation)) { continue }
        $path = Join-Path $source 'CollectionAdapter.fs'
        $original = [IO.File]::ReadAllText($path)
        if (-not $original.Contains($mutation.Old)) { throw "Mutation did not match: $($mutation.Name)" }
        try {
            [IO.File]::WriteAllText($path, $original.Replace($mutation.Old, $mutation.New))
            $output = Invoke-MutationTest (Join-Path $test 'MeasurementHost.Tests.fsproj') 'FullyQualifiedName~CollectionAdapterTests'
            # An assertion is the default evidence; a mutation that can only fail by an exception names it.
            $evidence = if ($mutation.Evidence) { $mutation.Evidence } else { 'Assert\.' }
            if ($LASTEXITCODE -eq 0 -or $output -notmatch '\[FAIL\]' -or $output -notmatch $evidence) { throw "Mutation was not rejected with the expected evidence: $($mutation.Name)`n$output" }
            Write-Host "Mutation rejected: $($mutation.Name)"
        } finally { [IO.File]::WriteAllText($path, $original) }
    }
    $attemptMutations = @(
        @{ Name = 'attempt-barrier-gate'; File = 'FormalAttempt.fs'; Old = '| Some StructurallyResolved ->'; New = '| _ when true ->' },
        @{ Name = 'attempt-inspect-exception'; File = 'FormalAttempt.fs'; Old = 'try ledger.Inspect() with _ -> None'; New = 'try ledger.Inspect() with _ -> Some StructurallyResolved' },
        @{ Name = 'attempt-marker-durable'; File = 'FormalAttempt.fs'; Old = '<> Durable then Error MarkerUnpublished'; New = '= Failed then Error MarkerUnpublished' },
        @{ Name = 'attempt-marker-utc'; File = 'FormalAttempt.fs'; Old = 'started.UtcDateTime.ToString'; New = 'started.DateTime.ToString' },
        @{ Name = 'attempt-active-durable'; File = 'FormalAttempt.fs'; Old = 'if publish (fun () -> ledger.Publish(Active active)) = Durable then true'; New = 'if publish (fun () -> ledger.Publish(Active active)) <> Failed then true' },
        @{ Name = 'attempt-resolved-durable'; File = 'FormalAttempt.fs'; Old = 'if publish (fun () -> ledger.Publish(Resolved(token[outcome.Group], resolution))) <> Durable then'; New = 'if publish (fun () -> ledger.Publish(Resolved(token[outcome.Group], resolution))) = Failed then' },
        @{ Name = 'attempt-publish-exception'; File = 'FormalAttempt.fs'; Old = 'try action () with _ -> Uncertain'; New = 'try action () with _ -> Durable' },
        @{ Name = 'attempt-resolution-kind'; File = 'FormalAttempt.fs'; Old = 'then Resolution.NotStarted else IsolationEnded'; New = 'then IsolationEnded else IsolationEnded' },
        @{ Name = 'attempt-active-series'; File = 'FormalAttempt.fs'; Old = 'Series = request.Cache'; New = 'Series = request.RunId' },
        @{ Name = 'attempt-isolation-method'; File = 'FormalAttempt.fs'; Old = 'method |> Option.map methodName'; New = 'method |> Option.map (fun _ -> "windows-job")' },
        @{ Name = 'attempt-permutation'; File = 'FormalAttempt.fs'; Old = 'permutation request.Groups request.Attempt'; New = 'permutation request.Groups 0' },
        @{ Name = 'attempt-identity'; File = 'FormalAttempt.fs'; Old = 'isHash r.PlanId && isRun r.RunId'; New = 'isRun r.RunId' },
        @{ Name = 'attempt-run-id-limit'; File = 'FormalAttempt.fs'; Old = 'strict.GetByteCount s <= 128'; New = 'strict.GetByteCount s <= 129' },
        @{ Name = 'attempt-collection-first'; File = 'FormalAttempt.fs'; Old = 'Ok order when validRequest request.Collection order lookup && List.forall isText order'; New = 'Ok order when List.forall isText order' },
        @{ Name = 'attempt-token-text'; File = 'FormalAttempt.fs'; Old = ' || not (List.forall isText tokens)'; New = '' },
        @{ Name = 'attempt-token-distinct'; File = 'FormalAttempt.fs'; Old = ' || (Set.ofList tokens).Count <> tokens.Length'; New = '' },
        @{ Name = 'attempt-cleanup-stop'; File = 'FormalAttempt.fs'; Old = '| None -> outcomes |> List.tryFind'; New = '| None -> [] |> List.tryFind' },
        @{ Name = 'adapter-before-launch-gate'; File = 'CollectionAdapter.fs'; Old = 'elif not (beforeLaunch group) then'; New = 'elif (beforeLaunch group |> ignore; false) then' },
        @{ Name = 'adapter-after-group-gate'; File = 'CollectionAdapter.fs'; Old = ' || not (afterGroup result) then halted <- true'; New = ' || (afterGroup result |> ignore; false) then halted <- true' },
        @{ Name = 'attempt-run-id-backslash'; File = 'FormalAttempt.fs'; Old = 'not (s.Contains ''/'' || s.Contains ''\\'')'; New = 'not (s.Contains ''/'')' },
        @{ Name = 'attempt-run-id-text'; File = 'FormalAttempt.fs'; Old = 'isText s && s.StartsWith("formal-"'; New = 's.StartsWith("formal-"' },
        @{ Name = 'attempt-group-fields'; File = 'FormalAttempt.fs'; Old = 'validRequest request.Collection order lookup && List.forall isText order -> Some order'; New = 'validRequest request.Collection order lookup -> Some order' },
        @{ Name = 'attempt-environment-precheck'; File = 'FormalAttempt.fs'; Old = ' || not environmentReadable'; New = '' },
        # Without the guard an unreadable isolation method reaches the Job handle check and is refused with the wrong reason.
        @{ Name = 'attempt-isolation-precheck'; File = 'FormalAttempt.fs'; Old = 'isolation.IsNone || '; New = '' },
        # Without the catch the late environment failure escapes as an exception instead of a result.
        @{ Name = 'adapter-preparation-catch'; File = 'CollectionAdapter.fs'; Old = 'match (try Some(order |> List.map (fun group -> group, specFor request group lookup)) with _ -> None) with'; New = 'match Some(order |> List.map (fun group -> group, specFor request group lookup)) with'; Evidence = 'environment changed' },
        @{ Name = 'attempt-preparation-stop'; File = 'FormalAttempt.fs'; Old = 'Stop = Some PreparationFailed;'; New = 'Stop = None;' },
        @{ Name = 'attempt-job-handle-gate'; File = 'FormalAttempt.fs'; Old = '| Some _ when not handleContract -> Error JobHandleUnsupported'; New = '| Some _ when false -> Error JobHandleUnsupported' },
        @{ Name = 'attempt-job-handle-method'; File = 'FormalAttempt.fs'; Old = '| Some ProcessTree -> true'; New = '| Some ProcessTree -> false' },
        @{ Name = 'attempt-job-handle-exception'; File = 'FormalAttempt.fs'; Old = 'boundary.JobHandle = RunnerOnlyKillOnClose with _ -> false'; New = 'boundary.JobHandle = RunnerOnlyKillOnClose with _ -> true' },
        @{ Name = 'attempt-abort-before-start'; File = 'FormalAttempt.fs'; Old = '| Some _ when isAborted () -> Error RunAborted'; New = '| Some _ when false -> Error RunAborted' },
        @{ Name = 'attempt-abort-before-launch'; File = 'FormalAttempt.fs'; Old = 'if isAborted () then'; New = 'if false then' },
        @{ Name = 'attempt-abort-exception'; File = 'FormalAttempt.fs'; Old = 'try aborted () with _ -> true'; New = 'try aborted () with _ -> false' }
    )
    foreach ($mutation in $attemptMutations) {
        if ($OnlyPublicationMutation -or $OnlyRecoveryMutation -or $OnlyAbortMutation -or $OnlyAdapterMutation -or $OnlyProbeMutation -or $OnlyRunMutation -or ($OnlyAttemptMutation -and $OnlyAttemptMutation -ne 'all' -and $mutation.Name -ne $OnlyAttemptMutation)) { continue }
        $path = Join-Path $source $mutation.File
        $original = [IO.File]::ReadAllText($path)
        if (-not $original.Contains($mutation.Old)) { throw "Mutation did not match: $($mutation.Name)" }
        try {
            [IO.File]::WriteAllText($path, $original.Replace($mutation.Old, $mutation.New))
            $output = Invoke-MutationTest (Join-Path $test 'MeasurementHost.Tests.fsproj') 'FullyQualifiedName~FormalAttemptTests'
            # An assertion failure is the default evidence; a mutation that can only fail by an exception names it.
            $evidence = if ($mutation.Evidence) { $mutation.Evidence } else { 'Assert\.\w+\(\) Failure' }
            if ($LASTEXITCODE -eq 0 -or $output -notmatch '\[FAIL\]' -or $output -notmatch $evidence) { throw "Mutation was not rejected with the expected evidence: $($mutation.Name)`n$output" }
            Write-Host "Mutation rejected: $($mutation.Name)"
        } finally { [IO.File]::WriteAllText($path, $original) }
    }
    $probeMutations = @(
        @{ Name = 'job-parent-outer'; Old = 'if parentInAnyJob then raise'; New = 'if false then raise' },
        @{ Name = 'job-child-assignment'; Old = 'if not childInJob then raise'; New = 'if false then raise' },
        @{ Name = 'job-control-separation'; Old = 'if controlInJob then raise'; New = 'if false then raise' },
        @{ Name = 'job-control-outer'; Old = 'if controlInAnyJob then raise'; New = 'if false then raise' },
        @{ Name = 'job-descendant'; Old = 'if not descendantInJob then raise'; New = 'if false then raise' },
        @{ Name = 'publish-same-directory'; Old = 'if not sameDirectory then raise'; New = 'if false then raise'; Filter = 'publish round validation' },
        @{ Name = 'publish-sources-complete'; Old = 'if not sourcesComplete then raise'; New = 'if false then raise'; Filter = 'publish round validation' },
        @{ Name = 'publish-destination-absent'; Old = 'if not destinationAbsent then raise'; New = 'if false then raise'; Filter = 'publish round validation' },
        @{ Name = 'publish-contenders-distinct'; Old = 'if not contendersDistinct then raise'; New = 'if false then raise'; Filter = 'publish round validation' },
        @{ Name = 'lock-file-existed'; Old = 'if not fileExisted then raise'; New = 'if false then raise'; Filter = 'lock round validation' },
        @{ Name = 'lock-holder-separate'; Old = 'if not holderSeparate then raise'; New = 'if false then raise'; Filter = 'lock round validation' },
        @{ Name = 'lock-holder-reported'; Old = 'if not holderReported then raise'; New = 'if false then raise'; Filter = 'lock round validation' },
        @{ Name = 'lock-holder-alive'; Old = 'if not holderAlive then raise'; New = 'if false then raise'; Filter = 'lock round validation' }
        @{ Name = 'cleanup-failure'; Old = 'if failures.Count > 0 then raise (AggregateException(failures))'; New = '()'; Filter = 'cleanup reports failures' }
        @{ Name = 'cleanup-all-actions'; Old = 'for action in actions do'; New = 'for action in actions |> Array.truncate 1 do'; Filter = 'cleanup reports failures'; Evidence = 'Assert\.True\(\) Failure' }
        @{ Name = 'publish-guard-ci'; Old = 'windows && optedIn && not ci'; New = 'windows && optedIn'; Filter = 'experiment guard refuses'; Evidence = 'Assert\.False\(\) Failure' }
        @{ Name = 'publish-guard-opt-in'; Old = 'windows && optedIn && not ci'; New = 'windows && not ci'; Filter = 'experiment guard refuses'; Evidence = 'Assert\.False\(\) Failure' }
        @{ Name = 'publish-guard-windows'; Old = 'windows && optedIn && not ci'; New = 'optedIn && not ci'; Filter = 'experiment guard refuses'; Evidence = 'Assert\.False\(\) Failure' }
        @{ Name = 'process-close-on-failure'; Old = 'try terminate.Invoke() finally close.Invoke()'; New = 'terminate.Invoke()'; Filter = 'process cleanup closes'; Evidence = 'Assert\.True\(\) Failure' }
        @{ Name = 'process-owner-close-handle'; File = 'PublishLockExperiments.fs'; Old = 'Action(fun () -> try handle.Dispose() finally disposed <- true)'; New = 'Action(fun () -> disposed <- true)'; Filter = 'process owner closes real handle'; Evidence = 'Assert\.True\(\) Failure' }
        @{ Name = 'scope-preserve-on-failure'; Old = 'PlatformProbe.RunExperimentCleanup(actions)'; New = 'try PlatformProbe.RunExperimentCleanup(actions) with _ -> ()'; Filter = 'failed process cleanup'; Evidence = 'Assert\.Throws\(\) Failure' }
        @{ Name = 'reader-wait-after-timeout'; Old = 'try reader.GetAwaiter().GetResult()'; New = 'try ()'; Filter = 'reader timeout'; Evidence = 'Assert\.False\(\) Failure' }
        @{ Name = 'publish-source-bytes'; Old = 'expected.Length = actual.Length && Array.forall2 (=) expected actual'; New = 'expected.Length = actual.Length'; Filter = 'publish contents match'; Evidence = 'Assert\.False\(\) Failure' }
        @{ Name = 'publish-winner-bytes'; Old = 'expected[fst winners[0]] = destination'; New = 'Array.contains destination expected'; Filter = 'publish contents match'; Evidence = 'Assert\.False\(\) Failure' }
    )
    foreach ($mutation in $probeMutations) {
        if ($OnlyPublicationMutation -or $OnlyRecoveryMutation -or $OnlyAbortMutation -or $OnlyAdapterMutation -or $OnlyAttemptMutation -or $OnlyRunMutation -or ($OnlyProbeMutation -and $OnlyProbeMutation -ne 'all' -and $mutation.Name -ne $OnlyProbeMutation)) { continue }
        $path = if ($mutation.File) { Join-Path $test $mutation.File } else { Join-Path $source 'PlatformProbe.fs' }
        $filter = if ($mutation.Filter) { $mutation.Filter } else { 'job fixture validation' }
        $original = [IO.File]::ReadAllText($path)
        if (-not $original.Contains($mutation.Old)) { throw "Mutation did not match: $($mutation.Name)" }
        try {
            [IO.File]::WriteAllText($path, $original.Replace($mutation.Old, $mutation.New))
            $output = Invoke-MutationTest (Join-Path $test 'MeasurementHost.Tests.fsproj') "FullyQualifiedName~$filter"
            $evidence = if ($mutation.Evidence) { $mutation.Evidence } else { 'Assert\.Throws\(\) Failure' }
            if ($LASTEXITCODE -eq 0 -or $output -notmatch '\[FAIL\]' -or $output -notmatch $evidence) { throw "Mutation was not rejected by an assertion: $($mutation.Name)`n$output" }
            Write-Host "Mutation rejected: $($mutation.Name)"
        } finally { [IO.File]::WriteAllText($path, $original) }
    }
    $runMutations = @(
        @{ Name = 'run-stop-durable'; File = 'FormalRun.fs'; Old = 'if published = Durable then Stopped'; New = 'if published <> Failed then Stopped' },
        @{ Name = 'run-stop-exception'; File = 'FormalRun.fs'; Old = 'try stops.PublishStop bytes with _ -> Uncertain'; New = 'try stops.PublishStop bytes with _ -> Durable' },
        @{ Name = 'run-stop-clock'; File = 'FormalRun.fs'; Old = '| None -> StopUnpublished(run, reasons)'; New = '| None -> Stopped(run, reasons)' },
        @{ Name = 'run-stop-utc'; File = 'FormalPublication.fs'; Old = 't.UtcDateTime.ToString'; New = 't.DateTime.ToString' },
        @{ Name = 'run-abort-result'; File = 'FormalRun.fs'; Old = '| Some(OperatorAborted _) -> Aborted run'; New = '| Some(OperatorAborted _) -> Held run' },
        @{ Name = 'run-fault-no-stop'; File = 'FormalRun.fs'; Old = '| Some _ -> Held run'; New = '| Some _ -> Stopped(run, [ StopReason.CleanupUnconfirmed ])' },
        @{ Name = 'run-operator-intent'; File = 'FormalRun.fs'; Old = 'corrupt || state.Stopped.Contains runId || '; New = 'corrupt || ' },
        @{ Name = 'run-operator-published'; File = 'FormalRun.fs'; Old = ' || state.Published.ContainsKey runId }'; New = ' }' },
        @{ Name = 'run-operator-corrupt'; File = 'FormalRun.fs'; Old = 'corrupt || state.Stopped'; New = 'state.Stopped' },
        @{ Name = 'run-default-operator'; File = 'FormalRun.fs'; Old = 'member _.Aborted _ = true'; New = 'member _.Aborted _ = false' },
        @{ Name = 'run-default-stop-store'; File = 'FormalRun.fs'; Old = 'member _.PublishStop _ = Failed'; New = 'member _.PublishStop _ = Durable' },
        @{ Name = 'run-recover-complete-abort'; File = 'FormalRun.fs'; Old = 'if complete && operatorAbort then Error EvidenceConflict'; New = 'if false then Error EvidenceConflict' },
        @{ Name = 'run-recover-unfinished'; File = 'FormalRun.fs'; Old = '(primary.IsSome || operatorAbort)'; New = 'primary.IsSome' },
        @{ Name = 'run-recover-ended'; File = 'FormalRun.fs'; Old = 'if not reasons.IsEmpty || operatorAbort then'; New = 'if not reasons.IsEmpty then' },
        @{ Name = 'run-recover-evidence-stop'; File = 'FormalRun.fs'; Old = 'let reasons = if automatic.IsEmpty then evidence |> List.choose (fun e -> e.Stop) |> List.truncate 1 else automatic'; New = 'let reasons = automatic' },
        @{ Name = 'run-may-start-open'; File = 'FormalRun.fs'; Old = 'recovered.Ending = Open && '; New = '' },
        @{ Name = 'run-recover-allowance'; File = 'FormalRunner.fs'; Old = 'ended && not complete && i = ordered.Length - 1'; New = 'stopped.IsSome && not complete && i = ordered.Length - 1' },
        @{ Name = 'run-permit-gate'; File = 'FormalRun.fs'; Old = 'if isNull permit || not (permit.Take request) then NotPermitted'; New = 'if false then NotPermitted' },
        # Without the null check a missing permit escapes as an exception instead of NotPermitted.
        @{ Name = 'run-permit-null'; File = 'FormalRun.fs'; Old = 'if isNull permit || '; New = 'if '; Evidence = 'NullReferenceException' },
        @{ Name = 'run-permit-once'; File = 'FormalRun.fs'; Old = 'used <- true'; New = '()' },
        @{ Name = 'run-permit-plan'; File = 'FormalRun.fs'; Old = 'request.PlanId <> planId || '; New = '' },
        @{ Name = 'run-permit-run'; File = 'FormalRun.fs'; Old = 'request.RunId <> runId || '; New = '' },
        @{ Name = 'run-permit-cache'; File = 'FormalRun.fs'; Old = 'request.Cache <> cache || '; New = '' },
        @{ Name = 'run-permit-attempt'; File = 'FormalRun.fs'; Old = ' || request.Attempt <> attempt'; New = '' },
        @{ Name = 'run-recover-series'; File = 'FormalRun.fs'; Old = 'Recovered(planId, runId, cache, evidence'; New = 'Recovered(planId, runId, "cold", evidence' },
        @{ Name = 'run-permit-next'; File = 'FormalRun.fs'; Old = 'ending, attempts.Length)'; New = 'ending, 0)' },
        @{ Name = 'run-stop-recorded'; File = 'FormalRun.fs'; Old = 'elif (try stops.Recorded request.RunId with _ -> true) then StopRecorded'; New = 'elif false then StopRecorded' },
        @{ Name = 'run-stop-recorded-exception'; File = 'FormalRun.fs'; Old = 'with _ -> true) then StopRecorded'; New = 'with _ -> false) then StopRecorded' },
        @{ Name = 'run-default-stop-recorded'; File = 'FormalRun.fs'; Old = 'member _.Recorded _ = true'; New = 'member _.Recorded _ = false' },
        # Reading the isolation method again after the children ran lets a failing getter escape before the stop record.
        @{ Name = 'attempt-method-once'; File = 'FormalAttempt.fs'; Old = 'unconfirmed method.Value o'; New = 'unconfirmed boundary.Method o'; Evidence = 'method changed' }
    )
    foreach ($mutation in $runMutations) {
        if ($OnlyPublicationMutation -or $OnlyRecoveryMutation -or $OnlyAbortMutation -or $OnlyAdapterMutation -or $OnlyAttemptMutation -or $OnlyProbeMutation -or ($OnlyRunMutation -and $OnlyRunMutation -ne 'all' -and $mutation.Name -ne $OnlyRunMutation)) { continue }
        $path = Join-Path $source $mutation.File
        $original = [IO.File]::ReadAllText($path)
        if (-not $original.Contains($mutation.Old)) { throw "Mutation did not match: $($mutation.Name)" }
        try {
            [IO.File]::WriteAllText($path, $original.Replace($mutation.Old, $mutation.New))
            $output = Invoke-MutationTest (Join-Path $test 'MeasurementHost.Tests.fsproj') 'FullyQualifiedName~FormalRunTests'
            # A result of the wrong shape is reported by the tests' unexpected-result assertion; a mutation that can only
            # fail by an exception names it.
            $evidence = if ($mutation.Evidence) { $mutation.Evidence } else { 'Assert\.\w+\(\) Failure|unexpected result: ' }
            if ($LASTEXITCODE -eq 0 -or $output -notmatch '\[FAIL\]' -or $output -notmatch $evidence) { throw "Mutation was not rejected with the expected evidence: $($mutation.Name)`n$output" }
            Write-Host "Mutation rejected: $($mutation.Name)"
        } finally { [IO.File]::WriteAllText($path, $original) }
    }
    # Publication (platform unit 5, third part): collector normalization, attempt files, the privacy check of raw streams,
    # stop records with both reasons, and the publication order. Run with -OnlyPublicationMutation all or a name.
    # Remaining list item 11: the closing tests fail with their own Assert.True and Assert.False messages, which xUnit prints
    # without the "Assert.True() Failure" line, so the evidence lists the wording of those messages. No alternative matches
    # a test name, so a failure in another place of the same test does not count.
    $closeEvidence = 'Assert\.\w+\(\) Failure|unexpected result: |was accepted|did not close|closed again|registered a root|read the chain|was used again|closed the generation|store closed|closed after|closed while|read after a failed close|marker closed|write closed|did not register|registered again'
    $publicationMutations = @(
        # 6b-2 shared helpers and key registration. "prefix-all" selects every mutation whose name starts with prefix.
        @{ Name = 'anchor-shared-version'; File = 'AnchorRecord.fs'; After = 'let internal canonical'; Old = 'writer.WriteNumber("version", 1)'; New = 'writer.WriteNumber("version", 2)' }
        @{ Name = 'anchor-shared-utf8'; File = 'AnchorRecord.fs'; After = 'let internal canonical'; Old = 'UTF8Encoding(false, true)'; New = 'UTF8Encoding(false, false)' }
        @{ Name = 'anchor-shared-size'; File = 'AnchorRecord.fs'; After = 'let private decodeWith'; Old = ' || bytes.Length > 65536'; New = '' }
        @{ Name = 'anchor-shared-canonical'; File = 'AnchorRecord.fs'; After = 'let private decodeWith'; Old = 'Some value when encodeBack value = bytes'; New = 'Some value' }
        @{ Name = 'anchor-shared-key'; File = 'AnchorRecord.fs'; After = 'let private verifyDecoded'; Old = 'Some value when signer value = keyId'; New = 'Some value' }
        @{ Name = 'anchor-shared-length'; File = 'AnchorRecord.fs'; After = 'let internal verifySignature'; Old = 'signature.Length = 64'; New = 'signature.Length = 63' }
        @{ Name = 'anchor-shared-curve'; File = 'AnchorRecord.fs'; After = 'let internal verifySignature'; Old = 'key.ExportParameters(false).Curve.Oid.Value = "1.2.840.10045.3.1.7"'; New = 'true' }
        @{ Name = 'anchor-shared-low-s'; File = 'AnchorRecord.fs'; After = 'let internal verifySignature'; Old = '&& isLowS signature'; New = '' }
        @{ Name = 'anchor-shared-signature'; File = 'AnchorRecord.fs'; After = 'let internal verifySignature'; Old = 'key.VerifyData(signingInput bytes, signature, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation)'; New = 'true' }
        @{ Name = 'anchor-shared-domain'; File = 'AnchorRecord.fs'; After = 'let internal verifySignature'; Old = 'key.VerifyData(signingInput bytes, signature'; New = 'key.VerifyData(bytes, signature' }
        @{ Name = 'anchor-shared-hash-length'; File = 'AnchorRecord.fs'; After = 'let private isSha256'; Old = 'value.Length = 64 && '; New = '' }
        @{ Name = 'anchor-shared-hash-alphabet'; File = 'AnchorRecord.fs'; After = 'let private isSha256'; Old = ' && isLowerHex value'; New = '' }
        @{ Name = 'anchor-keyreg-kind'; File = 'AnchorRecord.fs'; Old = 'canonical "key-registration"'; New = 'canonical "key-revocation"' }
        @{ Name = 'anchor-keyreg-registered-empty'; File = 'AnchorRecord.fs'; Old = 'present r.RegisteredKeyId && present r.KeyId'; New = 'present r.KeyId' }
        @{ Name = 'anchor-keyreg-signer-empty'; File = 'AnchorRecord.fs'; Old = 'present r.RegisteredKeyId && present r.KeyId'; New = 'present r.RegisteredKeyId' }
        @{ Name = 'anchor-keyreg-role'; File = 'AnchorRecord.fs'; Old = 'not (keyRoles.Contains r.Role)'; New = 'false' }
        @{ Name = 'anchor-keyreg-point'; File = 'AnchorRecord.fs'; Old = 'not (isP256Point r.PublicKey)'; New = 'false' }
        @{ Name = 'anchor-keyreg-point-prefix'; File = 'AnchorRecord.fs'; After = 'let private isP256Point'; Old = 'value.StartsWith("04", StringComparison.Ordinal)'; New = 'true' }
        @{ Name = 'anchor-keyreg-point-alphabet'; File = 'AnchorRecord.fs'; After = 'let private isP256Point'; Old = ' && isLowerHex value'; New = '' }
        @{ Name = 'anchor-keyreg-point-curve'; File = 'AnchorRecord.fs'; After = 'let private isP256Point'; Old = 'with _ -> false)'; New = 'with _ -> true)' }
        @{ Name = 'anchor-keyreg-sequence'; File = 'AnchorRecord.fs'; Old = 'elif r.Sequence < 0L || not (isSha256 r.PreviousHash) then None'; New = 'elif not (isSha256 r.PreviousHash) then None' }
        @{ Name = 'anchor-keyreg-previous-hash'; File = 'AnchorRecord.fs'; Old = 'elif r.Sequence < 0L || not (isSha256 r.PreviousHash) then None'; New = 'elif r.Sequence < 0L then None' }
        @{ Name = 'anchor-keyreg-signer'; File = 'AnchorRecord.fs'; Old = '(fun (r: KeyRegistration) -> r.KeyId)'; New = '(fun (r: KeyRegistration) -> r.RegisteredKeyId)' }
        @{ Name = 'anchor-keyrev-kind'; File = 'AnchorRecord.fs'; Old = 'canonical "key-revocation"'; New = 'canonical "key-registration"' }
        @{ Name = 'anchor-keyrev-revoked-empty'; File = 'AnchorRecord.fs'; Old = 'not (present r.RevokedKeyId) || '; New = '' }
        @{ Name = 'anchor-keyrev-signer-empty'; File = 'AnchorRecord.fs'; After = 'let decodeKeyRevocation'; Old = ' || not (present r.KeyId)'; New = '' }
        @{ Name = 'anchor-keyrev-reason'; File = 'AnchorRecord.fs'; Old = 'not (revocationReasons.Contains r.Reason)'; New = 'false' }
        @{ Name = 'anchor-keyrev-sequence'; File = 'AnchorRecord.fs'; After = 'let decodeKeyRevocation'; Old = 'elif r.Sequence < 0L then None'; New = '' }
        @{ Name = 'anchor-keyrev-previous-hash'; File = 'AnchorRecord.fs'; After = 'let decodeKeyRevocation'; Old = 'elif not (isSha256 r.PreviousHash) then None'; New = '' }
        @{ Name = 'anchor-keyrev-signer'; File = 'AnchorRecord.fs'; Old = '(fun (r: KeyRevocation) -> r.KeyId)'; New = '(fun (r: KeyRevocation) -> r.RevokedKeyId)' }
        @{ Name = 'anchor-receipt-kind'; File = 'AnchorRecord.fs'; Old = 'canonical "plan-receipt"'; New = 'canonical "plan-approval"' }
        @{ Name = 'anchor-receipt-action'; File = 'AnchorRecord.fs'; After = 'let decodePlanReceipt'; Old = 'not (approvalActions.Contains r.Action)'; New = 'false' }
        @{ Name = 'anchor-receipt-recovery-empty'; File = 'AnchorRecord.fs'; After = 'let decodePlanReceipt'; Old = 'not (present r.RecoveryId) || '; New = '' }
        @{ Name = 'anchor-receipt-signer-empty'; File = 'AnchorRecord.fs'; After = 'let decodePlanReceipt'; Old = ' || not (present r.KeyId)'; New = '' }
        @{ Name = 'anchor-receipt-plan-hash'; File = 'AnchorRecord.fs'; After = 'let decodePlanReceipt'; Old = 'not (isSha256 r.PlanHash) || '; New = '' }
        @{ Name = 'anchor-receipt-previous-hash'; File = 'AnchorRecord.fs'; After = 'let decodePlanReceipt'; Old = ' || not (isSha256 r.PreviousHash)'; New = '' }
        @{ Name = 'anchor-receipt-sequence'; File = 'AnchorRecord.fs'; After = 'let decodePlanReceipt'; Old = 'r.Sequence < 0L || '; New = '' }
        @{ Name = 'anchor-receipt-time'; File = 'AnchorRecord.fs'; After = 'let decodePlanReceipt'; Old = ' || r.ObservedAt < 0L'; New = '' }
        @{ Name = 'anchor-receipt-signer'; File = 'AnchorRecord.fs'; Old = '(fun (r: PlanReceipt) -> r.KeyId)'; New = '(fun (r: PlanReceipt) -> r.RecoveryId)' }
        @{ Name = 'anchor-approval-kind'; File = 'AnchorRecord.fs'; Old = 'canonical "plan-approval"'; New = 'canonical "plan-receipt"' }
        @{ Name = 'anchor-approval-action'; File = 'AnchorRecord.fs'; After = 'let decodePlanApproval'; Old = 'not (approvalActions.Contains a.Action)'; New = 'false' }
        @{ Name = 'anchor-approval-recovery-empty'; File = 'AnchorRecord.fs'; After = 'let decodePlanApproval'; Old = 'not (present a.RecoveryId) || '; New = '' }
        @{ Name = 'anchor-approval-signer-empty'; File = 'AnchorRecord.fs'; After = 'let decodePlanApproval'; Old = ' || not (present a.KeyId)'; New = '' }
        @{ Name = 'anchor-approval-plan-hash'; File = 'AnchorRecord.fs'; After = 'let decodePlanApproval'; Old = 'not (isSha256 a.PlanHash) || '; New = '' }
        @{ Name = 'anchor-approval-receipt-hash'; File = 'AnchorRecord.fs'; After = 'let decodePlanApproval'; Old = ' || not (isSha256 a.ReceiptHash)'; New = '' }
        @{ Name = 'anchor-approval-sequence'; File = 'AnchorRecord.fs'; After = 'let decodePlanApproval'; Old = 'elif a.ReceiptSequence < 0L then None'; New = '' }
        @{ Name = 'anchor-approval-signer'; File = 'AnchorRecord.fs'; Old = '(fun (a: PlanApproval) -> a.KeyId)'; New = '(fun (a: PlanApproval) -> a.RecoveryId)' }
        @{ Name = 'anchor-state-kind'; File = 'AnchorRecord.fs'; Old = 'canonical "anchor-state"'; New = 'canonical "checkpoint"' }
        @{ Name = 'anchor-state-host-empty'; File = 'AnchorRecord.fs'; After = 'let decodeAnchorState'; Old = 'not (present s.HostId) || '; New = '' }
        @{ Name = 'anchor-state-install-empty'; File = 'AnchorRecord.fs'; After = 'let decodeAnchorState'; Old = 'not (present s.InstallId) || '; New = '' }
        @{ Name = 'anchor-state-signer-empty'; File = 'AnchorRecord.fs'; After = 'let decodeAnchorState'; Old = ' || not (present s.KeyId)'; New = '' }
        @{ Name = 'anchor-state-generation'; File = 'AnchorRecord.fs'; After = 'let decodeAnchorState'; Old = 's.Generation < 0L || '; New = '' }
        @{ Name = 'anchor-state-sequence'; File = 'AnchorRecord.fs'; After = 'let decodeAnchorState'; Old = ' || s.Sequence < 0L'; New = '' }
        @{ Name = 'anchor-state-hash'; File = 'AnchorRecord.fs'; After = 'let decodeAnchorState'; Old = 'elif not (isSha256 s.Hash) then None'; New = '' }
        @{ Name = 'anchor-state-signer'; File = 'AnchorRecord.fs'; Old = '(fun (s: AnchorState) -> s.KeyId)'; New = '(fun (s: AnchorState) -> s.HostId)' }
        # AnchorProtocol fixture records: canonical bytes, per-role test keys and the single lowercase signature form.
        @{ Name = 'anchor-protocol-response-kind'; File = 'AnchorProtocol.fs'; Old = 'canonical "anchor-response"'; New = 'canonical "anchor-receipt"' }
        @{ Name = 'anchor-protocol-receipt-kind'; File = 'AnchorProtocol.fs'; Old = 'canonical "anchor-receipt"'; New = 'canonical "anchor-response"' }
        @{ Name = 'anchor-protocol-evidence-kind'; File = 'AnchorProtocol.fs'; Old = 'canonical "completion-evidence"'; New = 'canonical "anchor-receipt"' }
        @{ Name = 'anchor-protocol-authorization-kind'; File = 'AnchorProtocol.fs'; Old = 'canonical "recovery-authorization"'; New = 'canonical "anchor-receipt"' }
        @{ Name = 'anchor-protocol-response-hash'; File = 'AnchorProtocol.fs'; Old = 'let private responseHash (r: Request) = digest (responseBytes r)'; New = 'let private responseHash (r: Request) = digest (Encoding.UTF8.GetBytes r.Id)' }
        @{ Name = 'anchor-protocol-receipt-hash'; File = 'AnchorProtocol.fs'; Old = 'let private receiptHash (r: Receipt) = digest (AnchorRecord.signingInput (receiptEnvelopeBytes r))'; New = 'let private receiptHash (r: Receipt) = digest (Encoding.UTF8.GetBytes r.OperationId)' }
        @{ Name = 'anchor-protocol-receipt-hash-signature'; File = 'AnchorProtocol.fs'; Old = 'let private receiptHash (r: Receipt) = digest (AnchorRecord.signingInput (receiptEnvelopeBytes r))'; New = 'let private receiptHash (r: Receipt) = digest (receiptBytes r)' }
        @{ Name = 'anchor-protocol-receipt-hash-domain'; File = 'AnchorProtocol.fs'; Old = 'digest (AnchorRecord.signingInput (receiptEnvelopeBytes r))'; New = 'digest (receiptEnvelopeBytes r)' }
        @{ Name = 'anchor-protocol-receipt-envelope-signature'; File = 'AnchorProtocol.fs'; Old = '; "signature", AnchorRecord.Text r.Signature ]'; New = ' ]' }
        @{ Name = 'anchor-protocol-receipt-envelope-kind'; File = 'AnchorProtocol.fs'; Old = 'canonical "anchor-receipt-envelope"'; New = 'canonical "anchor-receipt"' }
        @{ Name = 'anchor-protocol-lowercase'; File = 'AnchorProtocol.fs'; Old = 'signature = signature.ToLowerInvariant() && '; New = '' }
        @{ Name = 'anchor-protocol-receipt-verify'; File = 'AnchorProtocol.fs'; Old = 'let private receiptSigned (r: Receipt) = signedBy runnerKey receiptBytes r r.Signature'; New = 'let private receiptSigned (r: Receipt) = not (isNull r.Signature)' }
        @{ Name = 'anchor-protocol-evidence-verify'; File = 'AnchorProtocol.fs'; Old = 'let private evidenceSigned (e: Evidence) = signedBy observerKey evidenceBytes e e.Signature'; New = 'let private evidenceSigned (e: Evidence) = not (isNull e.Signature)' }
        @{ Name = 'anchor-protocol-authorization-verify'; File = 'AnchorProtocol.fs'; Old = 'let private authorizationSigned (a: RecoveryAuthorization) = signedBy approverKey authorizationBytes a a.Signature'; New = 'let private authorizationSigned (a: RecoveryAuthorization) = not (isNull a.Signature)' }
        @{ Name = 'anchor-protocol-evidence-binding'; File = 'AnchorProtocol.fs'; Old = 'evidence.ReceiptHash = digest &&'; New = 'true &&' }
        @{ Name = 'anchor-protocol-consumption-guard'; File = 'AnchorProtocol.fs'; Old = '|> Option.filter (fun ledger -> ledger.Consumption |> Option.forall (fun c -> String.Equals(c.Proof.GuardIdentity, evidence.GuardIdentity, StringComparison.Ordinal)))'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|release was|restored history' }
        @{ Name = 'anchor-protocol-consumption-absent'; File = 'AnchorProtocol.fs'; Old = 'ledger.Consumption |> Option.forall'; New = 'ledger.Consumption |> Option.exists'; Evidence = 'Assert\.\w+\(\) Failure|release was|restored history' }
        @{ Name = 'anchor-checkpoint-kind'; File = 'AnchorRecord.fs'; Old = 'writer.WriteString("kind", "checkpoint")'; New = 'writer.WriteString("kind", "decision")' }
        @{ Name = 'anchor-checkpoint-version'; File = 'AnchorRecord.fs'; Old = 'writer.WriteNumber("version", 1)'; New = 'writer.WriteNumber("version", 2)' }
        @{ Name = 'anchor-checkpoint-empty'; File = 'AnchorRecord.fs'; Old = 'String.IsNullOrWhiteSpace checkpoint.KeyId'; New = 'false' }
        @{ Name = 'anchor-checkpoint-sequence'; File = 'AnchorRecord.fs'; Old = 'checkpoint.Sequence < 0L'; New = 'false' }
        @{ Name = 'anchor-checkpoint-hash'; File = 'AnchorRecord.fs'; Old = 'isNull checkpoint.Hash || checkpoint.Hash.Length <> 64 || not (checkpoint.Hash |> Seq.forall (fun c -> (c >= ''0'' && c <= ''9'') || (c >= ''a'' && c <= ''f'')))'; New = 'false' }
        @{ Name = 'anchor-checkpoint-canonical'; File = 'AnchorRecord.fs'; Old = 'encodeCheckpoint checkpoint <> bytes'; New = 'false' }
        @{ Name = 'anchor-checkpoint-size'; File = 'AnchorRecord.fs'; Old = 'isNull bytes || (bytes.Length > 65536)'; New = 'isNull bytes' }
        @{ Name = 'anchor-checkpoint-utf8'; File = 'AnchorRecord.fs'; Old = 'UTF8Encoding(false, true)'; New = 'UTF8Encoding(false, false)' }
        @{ Name = 'anchor-checkpoint-key'; File = 'AnchorRecord.fs'; Old = 'checkpoint.KeyId = keyId'; New = 'true' }
        @{ Name = 'anchor-checkpoint-length'; File = 'AnchorRecord.fs'; Old = '(signature.Length = 64)'; New = '(signature.Length = 63)' }
        @{ Name = 'anchor-checkpoint-curve'; File = 'AnchorRecord.fs'; Old = '(key.ExportParameters(false).Curve.Oid.Value = "1.2.840.10045.3.1.7")'; New = 'true' }
        @{ Name = 'anchor-checkpoint-low-s'; File = 'AnchorRecord.fs'; Old = '(isLowS signature)'; New = 'true' }
        @{ Name = 'anchor-checkpoint-signature'; File = 'AnchorRecord.fs'; Old = '(key.VerifyData(signingInput bytes, signature, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation))'; New = 'true' }
        @{ Name = 'anchor-checkpoint-domain'; File = 'AnchorRecord.fs'; Old = '(key.VerifyData(signingInput bytes, signature,'; New = '(key.VerifyData(bytes, signature,' }
        @{ Name = 'anchor-proof-kind'; File = 'AnchorRecord.fs'; Old = 'writer.WriteString("kind", "storage-proof")'; New = 'writer.WriteString("kind", "checkpoint")' }
        @{ Name = 'anchor-proof-canonical'; File = 'AnchorRecord.fs'; Old = 'encodeStorageProof proof <> bytes'; New = 'false' }
        @{ Name = 'anchor-proof-key'; File = 'AnchorRecord.fs'; Old = 'proof.KeyId = keyId'; New = 'true' }
        # Storage-proof checks repeat text from the decision and checkpoint paths, so After limits a mutation to the first match after that text.
        @{ Name = 'anchor-proof-sequence'; File = 'AnchorRecord.fs'; Old = 'proof.Sequence < 0L || '; New = '' }
        @{ Name = 'anchor-proof-decision-sequence'; File = 'AnchorRecord.fs'; Old = ' || proof.DecisionSequence < 0L'; New = '' }
        @{ Name = 'anchor-proof-generation'; File = 'AnchorRecord.fs'; Old = ' || proof.ServiceGeneration < 0L'; New = '' }
        @{ Name = 'anchor-proof-empty'; File = 'AnchorRecord.fs'; Old = '[proof.HostId; proof.OperationId; proof.KeyId] |> List.exists String.IsNullOrWhiteSpace'; New = 'false' }
        @{ Name = 'anchor-proof-empty-host'; File = 'AnchorRecord.fs'; Old = '[proof.HostId; proof.OperationId; proof.KeyId]'; New = '[proof.OperationId; proof.KeyId]' }
        @{ Name = 'anchor-proof-empty-operation'; File = 'AnchorRecord.fs'; Old = '[proof.HostId; proof.OperationId; proof.KeyId]'; New = '[proof.HostId; proof.KeyId]' }
        @{ Name = 'anchor-proof-receipt-hash'; File = 'AnchorRecord.fs'; Old = '[proof.ReceiptHash; proof.PreviousHash; proof.PreviousProofHash]'; New = '[proof.PreviousHash; proof.PreviousProofHash]' }
        @{ Name = 'anchor-proof-previous-hash'; File = 'AnchorRecord.fs'; Old = '[proof.ReceiptHash; proof.PreviousHash; proof.PreviousProofHash]'; New = '[proof.ReceiptHash; proof.PreviousProofHash]' }
        @{ Name = 'anchor-proof-previous-proof-hash'; File = 'AnchorRecord.fs'; Old = '[proof.ReceiptHash; proof.PreviousHash; proof.PreviousProofHash]'; New = '[proof.ReceiptHash; proof.PreviousHash]' }
        @{ Name = 'anchor-proof-hash-length'; File = 'AnchorRecord.fs'; Old = 'hash.Length = 64 && '; New = '' }
        @{ Name = 'anchor-proof-hash-alphabet'; File = 'AnchorRecord.fs'; Old = ' && (hash |> Seq.forall (fun c -> (c >= ''0'' && c <= ''9'') || (c >= ''a'' && c <= ''f'')))'; New = '' }
        @{ Name = 'anchor-proof-size'; File = 'AnchorRecord.fs'; After = 'let decodeStorageProof'; Old = 'isNull bytes || bytes.Length > 65536'; New = 'isNull bytes' }
        @{ Name = 'anchor-crash-coupled-history-tail'; File = 'AnchorServiceCrashExperiments.fs'; TestFile = $true; OptIn = $true; Old = 'Some entry -> yield entry | None -> () ]'; New = 'Some entry when phase <> "after-copy" || entry.Record.OperationId <> "op2" -> yield entry | _ -> () ]'; Evidence = 'Assert\.Equal\(\) Failure' }
        @{ Name = 'anchor-crash-coupled-history'; File = 'AnchorServiceCrashExperiments.fs'; TestFile = $true; OptIn = $true; Old = 'let firstDecision = signer.ReadDecision(3L)'; New = 'let firstDecision: DecisionEntry option = None'; Evidence = 'Assert\.Equal\(\) Failure' }
        @{ Name = 'anchor-crash-write-generation'; File = 'AnchorServiceCrashExperiments.fs'; TestFile = $true; OptIn = $true; Old = 'writeGeneration value'; New = '()'; Evidence = 'initial service failed|generation log record is missing' }
        @{ Name = 'anchor-crash-write-decision'; File = 'AnchorServiceCrashExperiments.fs'; TestFile = $true; OptIn = $true; Old = 'writeDecision value'; New = '()'; Evidence = 'CAS did not resume|Assert\.Equal\(\) Failure' }
        @{ Name = 'anchor-crash-restore-fence'; File = 'AnchorServiceCrashExperiments.fs'; TestFile = $true; OptIn = $true; Old = 'Fenced = basedOn <> previous'; New = 'Fenced = false'; Evidence = 'restart failed at after-log' }
        @{ Name = 'anchor-crash-ci-guard'; File = 'AnchorServiceCrashExperiments.fs'; TestFile = $true; Old = 'ShouldRunPublishLockExperiment(isWindows, enabled, ci)'; New = 'ShouldRunPublishLockExperiment(isWindows, enabled, false)' }
        @{ Name = 'anchor-crash-cleanup'; File = 'AnchorServiceCrashExperiments.fs'; TestFile = $true; Old = 'if cleanable then Directory.Delete(root, true)'; New = 'if false then Directory.Delete(root, true)' }
        @{ Name = 'host-transport-host-revocation'; File = 'HostTransport.fs'; Old = 'authenticateServer (client.GetStream()) certificate policy timeout.Token'; New = 'authenticateServer (client.GetStream()) certificate { policy with RevocationClear = fun _ -> true } timeout.Token' }
        @{ Name = 'host-transport-lookup-config-host'; File = 'HostTransport.fs'; After = 'let exchange (mode: string) (request: CasRequest)'; Old = 'request.Expected.HostId <> hostId || '; New = '' }
        @{ Name = 'host-transport-lookup-config-install'; File = 'HostTransport.fs'; After = 'let exchange (mode: string) (request: CasRequest)'; Old = 'request.Expected.InstallId <> installId || '; New = '' }
        @{ Name = 'host-transport-lookup-next-host'; File = 'HostTransport.fs'; After = 'let exchange (mode: string) (request: CasRequest)'; Old = 'request.Next.HostId <> hostId || '; New = '' }
        @{ Name = 'host-transport-lookup-next-install'; File = 'HostTransport.fs'; After = 'let exchange (mode: string) (request: CasRequest)'; Old = ' || request.Next.InstallId <> installId'; New = '' }
        @{ Name = 'host-read-host'; File = 'HostTransport.fs'; After = '| Some query, _ ->'; Old = 'query.HostId <> identity.HostId || '; New = '' }
        @{ Name = 'host-read-install'; File = 'HostTransport.fs'; After = '| Some query, _ ->'; Old = 'query.InstallId <> identity.InstallId || '; New = '' }
        @{ Name = 'host-read-certificate'; File = 'HostTransport.fs'; After = '| Some query, _ ->'; Old = 'digest peer.RawData <> identity.CertificateHash || '; New = '' }
        @{ Name = 'host-read-signature'; File = 'HostTransport.fs'; After = '| Some query, _ ->'; Old = 'not (verifySignature hostKey (readQueryBytes query) query.Signature)'; New = 'false' }
        @{ Name = 'host-read-current-head'; File = 'AnchorService.fs'; After = 'member _.Read() = lock gate'; Old = 'when generationLog.HeadForGeneration(serviceGeneration) = Some expected'; New = 'when true' }
        @{ Name = 'observer-signer-restart-history-binding'; File = 'AnchorService.fs'; After = 'member _.Start(generationId: int64)'; Old = ' && bound head entries'; New = '' }
        @{ Name = 'observer-signer-restart-history-entries'; File = 'AnchorService.fs'; After = 'let bound (head: LogHead)'; Old = 'Seq.forall (fun sequence -> matches local sequence (presence.DecisionAt(sequence, generationId))) { 0L .. head.Sequence } &&'; New = '' }
        @{ Name = 'observer-signer-restart-history-unavailable'; File = 'AnchorService.fs'; After = 'let matches (local: Map<int64, DecisionEntry>)'; Old = '| DecisionAbsent, None -> true'; New = '| (DecisionAbsent | DecisionUnavailable), None -> true' }
        @{ Name = 'host-read-reply-nonce'; File = 'HostTransport.fs'; After = 'let read () = task'; Old = 'reply.Nonce = nonce && '; New = '' }
        @{ Name = 'host-read-reply-generation'; File = 'HostTransport.fs'; After = 'let read () = task'; Old = 'reply.Generation = generation && '; New = '' }
        @{ Name = 'host-read-reply-signature'; File = 'HostTransport.fs'; After = 'let read () = task'; Old = 'verifySignature responseKey (readReplyBytes reply) reply.Signature'; New = 'true' }
        @{ Name = 'host-read-reply-state'; File = 'HostTransport.fs'; After = 'let read () = task'; Old = 'when state.HostId = hostId && state.InstallId = installId'; New = 'when true' }
        @{ Name = 'host-transport-service-revocation'; File = 'HostTransport.fs'; Old = 'authenticateClient (socket.GetStream()) host certificate policy timeout.Token'; New = 'authenticateClient (socket.GetStream()) host certificate { policy with RevocationClear = fun _ -> true } timeout.Token' }
        @{ Name = 'host-transport-query-canonical'; File = 'HostTransport.fs'; Old = ' && encodeQuery query = bytes'; New = '' }
        @{ Name = 'host-transport-request-auth'; File = 'HostTransport.fs'; Old = 'not (verify identity peer query.Request)'; New = 'false' }
        @{ Name = 'host-transport-envelope-signature'; File = 'HostTransport.fs'; Old = 'not (verifySignature hostKey (querySignatureBytes query) query.EnvelopeSignature)'; New = 'false' }
        @{ Name = 'host-transport-response-id'; File = 'HostTransport.fs'; Old = 'reply.OperationId = request.OperationId && '; New = '' }
        @{ Name = 'host-transport-response-hash'; File = 'HostTransport.fs'; Old = 'reply.RequestHash = signed.RequestHash && '; New = '' }
        @{ Name = 'host-transport-response-nonce'; File = 'HostTransport.fs'; Old = 'reply.Nonce = nonce && '; New = '' }
        @{ Name = 'host-transport-response-generation'; File = 'HostTransport.fs'; Old = 'reply.Generation = generation && '; New = '' }
        @{ Name = 'host-transport-response-key'; File = 'HostTransport.fs'; Old = 'reply.KeyId = responseKeyId && '; New = '' }
        @{ Name = 'host-transport-response-signature'; File = 'HostTransport.fs'; Old = 'verifySignature responseKey (replyBytes reply) reply.Signature'; New = 'true' }
        @{ Name = 'signer-transport-ipv4'; File = 'SignerTransport.fs'; Old = 'b[0] = 10uy ||'; New = 'true ||' }
        @{ Name = 'signer-transport-ipv6'; File = 'SignerTransport.fs'; Old = '(ip.GetAddressBytes()[0] &&& 0xfeuy) = 0xfcuy'; New = 'true' }
        @{ Name = 'signer-transport-canonical'; File = 'SignerTransport.fs'; Old = 'signature.Length = 64 && encodeRequest record signature = bytes'; New = 'signature.Length = 64' }
        @{ Name = 'signer-transport-response-signature'; File = 'SignerTransport.fs'; Old = 'when verifyAppendReceipt observerKey observerKeyId record signed receipt'; New = 'when true' }
        @{ Name = 'signer-transport-client-revocation'; File = 'SignerTransport.fs'; After = 'let internal serveOnce'; Old = 'authenticateServer (client.GetStream()) certificate policy timeout.Token'; New = 'authenticateServer (client.GetStream()) certificate { policy with RevocationClear = fun _ -> true } timeout.Token' }
        @{ Name = 'signer-transport-server-revocation'; File = 'SignerTransport.fs'; After = 'let internal append'; Old = 'authenticateClient (client.GetStream()) host certificate policy timeout.Token'; New = 'authenticateClient (client.GetStream()) host certificate { policy with RevocationClear = fun _ -> true } timeout.Token' }
        @{ Name = 'signer-transport-receipt-request-canonical'; File = 'SignerTransport.fs'; Old = 'submission.Length = 64 && encodeReceiptRequest receipt signature submission = bytes then'; New = 'submission.Length = 64 then' }
        @{ Name = 'signer-transport-receipt-request-cas'; File = 'SignerTransport.fs'; Old = 'if (decodeCasReceipt receipt).IsSome && signature.Length = 64'; New = 'if signature.Length = 64' }
        @{ Name = 'signer-transport-receipt-entry-receipt'; File = 'SignerTransport.fs'; Old = 'entry.Receipt = receipt && '; New = '' }
        @{ Name = 'signer-transport-receipt-entry-signature'; File = 'SignerTransport.fs'; Old = 'entry.ReceiptSignature = signature && '; New = '' }
        @{ Name = 'signer-transport-receipt-entry-submission'; File = 'SignerTransport.fs'; Old = 'entry.ServiceSignature = submission &&'; New = 'true &&' }
        @{ Name = 'signer-transport-receipt-entry-head'; File = 'SignerTransport.fs'; Old = 'entry.Head.Sequence = entry.Previous.Sequence + 1L &&'; New = 'true &&' }
        @{ Name = 'signer-transport-receipt-proof-sequence'; File = 'SignerTransport.fs'; Old = 'entry.Proof.Sequence = entry.Head.Sequence && '; New = '' }
        @{ Name = 'signer-transport-receipt-proof-previous'; File = 'SignerTransport.fs'; Old = 'entry.Proof.PreviousHash = entry.Previous.Hash &&'; New = 'true &&' }
        @{ Name = 'signer-transport-receipt-proof-hash'; File = 'SignerTransport.fs'; Old = 'entry.Proof.ReceiptHash = receiptEnvelopeHash receipt signature && '; New = '' }
        @{ Name = 'signer-transport-receipt-entry-previous'; File = 'SignerTransport.fs'; Old = ' && entry.Previous = previous && validHead entry.Head &&'; New = ' && validHead entry.Head &&' }
        @{ Name = 'signer-transport-receipt-entry-valid-head'; File = 'SignerTransport.fs'; Old = 'entry.Previous = previous && validHead entry.Head &&'; New = 'entry.Previous = previous &&' }
        @{ Name = 'signer-transport-receipt-entry-overflow'; Equivalent = $true; File = 'SignerTransport.fs'; Old = 'entry.Previous.Sequence < Int64.MaxValue && entry.Head.Sequence'; New = 'entry.Head.Sequence' }
        @{ Name = 'signer-transport-receipt-proof-host'; File = 'SignerTransport.fs'; Old = 'entry.Proof.HostId = cas.HostId && '; New = '' }
        @{ Name = 'signer-transport-receipt-proof-operation'; File = 'SignerTransport.fs'; Old = 'entry.Proof.OperationId = cas.OperationId && '; New = '' }
        @{ Name = 'signer-transport-receipt-proof-decision'; File = 'SignerTransport.fs'; Old = 'entry.Proof.DecisionSequence = cas.DecisionSequence &&'; New = 'true &&' }
        @{ Name = 'signer-transport-receipt-proof-generation'; File = 'SignerTransport.fs'; Old = 'entry.Proof.ServiceGeneration = cas.ServiceGeneration && '; New = '' }
        @{ Name = 'signer-transport-receipt-proof-previous-proof'; File = 'SignerTransport.fs'; Old = ' && entry.Proof.PreviousProofHash = previousProofHash &&'; New = ' &&' }
        @{ Name = 'signer-transport-receipt-response-canonical'; File = 'SignerTransport.fs'; Old = 'if encodeReceiptResponse entry = bytes then Some entry else None'; New = 'Some entry' }
        @{ Name = 'signer-transport-receipt-proof-key-id'; Equivalent = $true; File = 'SignerTransport.fs'; Old = ' && entry.Proof.KeyId = observerKeyId &&'; New = ' &&' }
        @{ Name = 'signer-transport-receipt-proof-signature'; File = 'SignerTransport.fs'; Old = 'verifyStorageProofForKey observerKeyId observerKey (encodeStorageProof entry.Proof) entry.ProofSignature'; New = 'true' }
        @{ Name = 'signer-transport-receipt-client-revocation'; File = 'SignerTransport.fs'; After = 'let internal serveReceiptOnce'; Old = 'authenticateServer (client.GetStream()) certificate policy timeout.Token'; New = 'authenticateServer (client.GetStream()) certificate { policy with RevocationClear = fun _ -> true } timeout.Token' }
        @{ Name = 'signer-transport-receipt-server-revocation'; File = 'SignerTransport.fs'; After = 'let internal submitReceipt'; Old = 'authenticateClient (client.GetStream()) host certificate policy timeout.Token'; New = 'authenticateClient (client.GetStream()) host certificate { policy with RevocationClear = fun _ -> true } timeout.Token' }
        @{ Name = 'signer-transport-receipt-signer-result'; File = 'SignerTransport.fs'; Old = '| Some entry -> return! send stream (encodeReceiptResponse entry) timeout.Token'; New = '| Some entry -> return! send stream (encodeReceiptResponse { entry with Head = entry.Previous }) timeout.Token' }
        @{ Name = 'anchor-store-contract-read'; File = 'FormalLock.fs'; After = 'interface IAnchorStore with'; Old = 'member _.Read() = raise (NotSupportedException("anchor storage is unavailable"))'; New = 'member _.Read() = None' }
        @{ Name = 'anchor-store-contract-decide'; File = 'FormalLock.fs'; After = 'interface IAnchorStore with'; Old = 'member _.Decide(_) = raise (NotSupportedException("anchor storage is unavailable"))'; New = 'member _.Decide(_) = None' }
        @{ Name = 'anchor-store-contract-lookup'; File = 'FormalLock.fs'; After = 'interface IAnchorStore with'; Old = 'member _.Lookup(_) = raise (NotSupportedException("anchor storage is unavailable"))'; New = 'member _.Lookup(_) = MeasurementHost.AnchorService.ReplayUnavailable' }
        @{ Name = 'observer-signer-generation-exhausted'; File = 'ObserverSigner.fs'; After = 'let generationRead'; Old = '| Some saved when verify saved -> rememberAndFence saved None'; New = '| Some saved when verify saved -> ()' }
        @{ Name = 'observer-signer-read-advance'; File = 'ObserverSigner.fs'; After = 'let read action'; Old = '| Some prior when advance saved prior ->'; New = '| Some prior when true ->' }
        @{ Name = 'observer-signer-read-current'; File = 'ObserverSigner.fs'; After = 'let read action'; Old = ' && confirmed.Record.Sequence = head.Sequence && confirmed.Record.Hash = head.Hash'; New = '' }
        @{ Name = 'observer-signer-generation-current-head'; File = 'ObserverSigner.fs'; After = 'let generationRead'; Old = ' && confirmed.Record.Sequence = head.Sequence && confirmed.Record.Hash = head.Hash'; New = '' }
        @{ Name = 'observer-signer-generation-advance'; File = 'ObserverSigner.fs'; After = 'let generationRead'; Old = 'if not (advance saved prior) then None else'; New = 'if false then None else' }
        @{ Name = 'anchor-completion-record-prepared-hash'; File = 'AnchorRecord.fs'; Old = 'elif not (isSha256 r.RequestHash) then None'; New = 'elif false then None' }
        @{ Name = 'anchor-completion-record-request-hash-field'; File = 'AnchorRecord.fs'; Old = '"operationId", Text operationId; "expected", Text expected'; New = '"expected", Text expected' }
        @{ Name = 'anchor-completion-record-receipt-decision'; File = 'AnchorRecord.fs'; Old = 'elif r.Decision <> "applied" && r.Decision <> "not-applied" then None'; New = 'elif false then None' }
        @{ Name = 'anchor-completion-record-receipt-signature-hash'; File = 'AnchorRecord.fs'; Old = 'Array.append (signingInput bytes) signature |> sha256Hex'; New = 'signingInput bytes |> sha256Hex' }
        @{ Name = 'anchor-completion-record-completion-position'; File = 'AnchorRecord.fs'; Old = 'elif r.Sequence <= 0L || r.ServiceGeneration <= 0L then None'; New = 'elif false then None' }
        @{ Name = 'anchor-completion-record-resolution-order'; File = 'AnchorRecord.fs'; Old = ' || not ordered then None'; New = ' then None' }
        @{ Name = 'anchor-completion-record-resolution-heads'; File = 'AnchorRecord.fs'; Old = 'elif r.PreparedSequence < 0L || r.LogSequence < 0L || not (isSha256 r.PreparedHash && isSha256 r.LogHash) then None'; New = 'elif false then None' }
        @{ Name = 'anchor-completion-record-resolution-empty'; File = 'AnchorRecord.fs'; Old = 'r.ResolvedOperationIds.IsEmpty || '; New = '' }
        @{ Name = 'observer-signer-receipt-process'; File = 'ObserverSigner.fs'; Old = 'request.RunnerProcess = receipt.RunnerProcess &&'; New = '' }
        @{ Name = 'observer-signer-decision-request-hash'; File = 'ObserverSigner.fs'; Old = 'request.RequestHash = casRequestHash'; New = 'true || request.RequestHash = casRequestHash' }
        @{ Name = 'observer-signer-decision-unprepared'; File = 'ObserverSigner.fs'; After = 'let preparedFor'; Old = '| None -> false'; New = '| None -> true' }
        @{ Name = 'observer-signer-receipt-submission'; File = 'ObserverSigner.fs'; Old = 'verifySignature serviceKey (encodeReceiptSubmission'; New = 'true || verifySignature serviceKey (encodeReceiptSubmission' }
        @{ Name = 'observer-signer-receipt-fenced'; File = 'ObserverSigner.fs'; Old = 'if not (completionReady ()) || snapshot.Gate.Fenced || not snapshot.Registered'; New = 'if not (completionReady ()) || not snapshot.Registered' }
        @{ Name = 'observer-signer-completion-fenced'; File = 'ObserverSigner.fs'; Old = 'snapshot.Registered && not snapshot.Gate.Fenced &&'; New = 'snapshot.Registered &&' }
        @{ Name = 'observer-signer-prepared-duplicate'; File = 'ObserverSigner.fs'; Old = 'not (known.ContainsKey record.OperationId) &&'; New = '' }
        @{ Name = 'observer-signer-resolution-settled'; File = 'ObserverSigner.fs'; Old = 'unresolved |> Set.forall (fun id -> settled snapshot id record.LogSequence)'; New = 'true' }
        @{ Name = 'observer-signer-resolution-position'; File = 'ObserverSigner.fs'; Old = 'record.Sequence = chain.Sequence + 1L && record.PreviousHash = chain.Hash &&'; New = '' }
        @{ Name = 'observer-signer-resolution-current-log'; File = 'ObserverSigner.fs'; Old = 'before.Head.Sequence = record.LogSequence && before.Head.Hash = record.LogHash &&'; New = '' }
        @{ Name = 'observer-signer-resolution-current-prepared'; File = 'ObserverSigner.fs'; Old = 'Some view -> view.PreparedHead.Sequence = record.PreparedSequence && view.PreparedHead.Hash = record.PreparedHash | None -> false) ->'; New = 'Some view -> true | None -> false) ->' }
        @{ Name = 'observer-signer-resolution-cited-log'; File = 'ObserverSigner.fs'; Old = 'snapshot.Heads.TryFind record.LogSequence = Some record.LogHash &&'; New = '' }
        @{ Name = 'observer-signer-resolution-cited-prepared'; File = 'ObserverSigner.fs'; Old = 'Some view when view.PreparedHeads.TryFind record.PreparedSequence = Some record.PreparedHash ->'; New = 'Some view ->' }
        @{ Name = 'observer-signer-resolution-receipt'; File = 'ObserverSigner.fs'; Old = '| Some proof when not (resolved.Contains proof.OperationId) ->'; New = '| Some proof ->' }
        @{ Name = 'observer-signer-resolution-completion'; File = 'ObserverSigner.fs'; Old = 'completionAccepted before record signature && not (resolved.Contains record.OperationId)'; New = 'completionAccepted before record signature' }
        @{ Name = 'observer-signer-resolution-later-entries'; File = 'ObserverSigner.fs'; Old = 'if valid && ended && clean then'; New = 'if valid && ended then' }
        @{ Name = 'observer-signer-receipt-decision-hash'; File = 'ObserverSigner.fs'; Old = 'decision.Head.Hash = receipt.DecisionHash &&'; New = '' }
        @{ Name = 'observer-signer-receipt-previous-proof'; File = 'ObserverSigner.fs'; Old = 'PreviousProofHash = snapshot.LastProof'; New = 'PreviousProofHash = noPreviousProof' }
        @{ Name = 'observer-signer-receipt-duplicate'; File = 'ObserverSigner.fs'; Old = 'not (snapshot.Proofs.ContainsKey receipt.OperationId) &&'; New = '' }
        @{ Name = 'observer-signer-receipt-runner-signature'; File = 'ObserverSigner.fs'; Old = 'receipt.HostId = hostId && verifyCasReceiptForKey runnerKeyId runnerKey bytes signature'; New = 'receipt.HostId = hostId' }
        @{ Name = 'observer-signer-completion-proof-hash'; File = 'ObserverSigner.fs'; Old = 'storageProofHash proof = record.ProofHash'; New = 'true' }
        @{ Name = 'observer-signer-completion-generation'; File = 'ObserverSigner.fs'; Old = 'snapshot.Gate.Generation = Some record.ServiceGeneration && record.HostId'; New = 'record.HostId' }
        @{ Name = 'observer-signer-completion-duplicate'; File = 'ObserverSigner.fs'; Old = 'not (snapshot.Completed.Contains record.OperationId) &&'; New = '' }
        @{ Name = 'observer-signer-resolution-set'; File = 'ObserverSigner.fs'; Old = 'Set.ofList record.ResolvedOperationIds = unresolved'; New = 'Set.isSubset (Set.ofList record.ResolvedOperationIds) unresolved' }
        @{ Name = 'key-trust-clock-backward'; File = 'KeyTrust.fs'; Old = 'elif signerNow < previous then None'; New = 'elif false then None' }
        @{ Name = 'key-trust-clock-skew'; File = 'KeyTrust.fs'; Old = 'elif abs (signerNow - serverNow) > SkewMilliseconds then None'; New = 'elif false then None' }
        @{ Name = 'key-trust-wait-margin'; File = 'KeyTrust.fs'; Old = 'then approvedAt - receivedAt >= RequiredGap else true'; New = 'then approvedAt - receivedAt >= WaitMilliseconds else true' }
        @{ Name = 'key-trust-wait-release'; File = 'KeyTrust.fs'; Old = 'if action = "restore-plan" || action = "fence-release" then'; New = 'if action = "restore-plan" then' }
        @{ Name = 'key-trust-registered-before'; File = 'KeyTrust.fs'; Old = 'key.Role = role && key.RegisteredAt < sequence &&'; New = 'key.Role = role &&' }
        @{ Name = 'key-trust-revoked-after'; File = 'KeyTrust.fs'; Old = 'key.RegisteredAt < sequence && (match key.RevokedAt with Some at -> sequence < at | None -> true)'; New = 'key.RegisteredAt < sequence' }
        @{ Name = 'observer-signer-trust-through'; File = 'KeyTrust.fs'; Old = 'key.RegisteredAt <= through && (match key.RevokedAt with Some at -> through < at | None -> true)'; New = 'key.RegisteredAt <= through' }
        @{ Name = 'key-trust-root-authority'; File = 'KeyTrust.fs'; Old = 'then byRoot r.KeyId bytes signature else byApprover r.KeyId bytes signature'; New = 'then (byRoot r.KeyId bytes signature || byApprover r.KeyId bytes signature) else byApprover r.KeyId bytes signature' }
        @{ Name = 'key-trust-root-role'; File = 'KeyTrust.fs'; Old = 'r.Role <> "recovery-root" && fresh && authority'; New = 'fresh && authority' }
        @{ Name = 'key-trust-two-roles'; File = 'KeyTrust.fs'; Old = 'not (ledger.Keys |> Map.exists (fun _ key -> key.PublicKey = r.PublicKey))'; New = 'true' }
        @{ Name = 'key-trust-revoke-authority'; File = 'KeyTrust.fs'; Old = '(r.KeyId = ledger.RootKeyId || not (key.Role = "approver" || key.Role = "installer"))'; New = 'true' }
        @{ Name = 'key-trust-root-rotation'; File = 'KeyTrust.fs'; Old = 'if r.Reason = "rotation" then None else Some { advanced with Permanent'; New = 'if false then None else Some { advanced with Permanent' }
        @{ Name = 'key-trust-root-permanent'; File = 'KeyTrust.fs'; Old = 'Some { advanced with Permanent = true; Revocations = advanced.Revocations.Add sequence }'; New = 'Some { advanced with Revocations = advanced.Revocations.Add sequence }' }
        @{ Name = 'key-trust-revocation-fence'; File = 'KeyTrust.fs'; Old = 'let fences = if r.Reason = "rotation" then advanced.OpenFences else advanced.OpenFences.Add(revocationFence sequence, sequence)'; New = 'let fences = advanced.OpenFences' }
        @{ Name = 'key-trust-suspect-range'; File = 'KeyTrust.fs'; Old = 'let suspects = if r.Reason = "compromise" then advanced.Suspect.Add(r.RevokedKeyId, verifiedThrough) else advanced.Suspect'; New = 'let suspects = advanced.Suspect' }
        @{ Name = 'key-trust-cited-recovery'; File = 'KeyTrust.fs'; Old = 'a.Approval.Action = action && a.Approval.RecoveryId = e.RecoveryId &&'; New = 'a.Approval.Action = action &&' }
        @{ Name = 'key-trust-cited-suspect'; File = 'KeyTrust.fs'; Old = 'a.Evidence.FenceGeneration = e.FenceGeneration && not (suspect ledger a.Approval.KeyId a.Sequence) -> Some a'; New = 'a.Evidence.FenceGeneration = e.FenceGeneration -> Some a' }
        @{ Name = 'key-trust-completion-scope'; File = 'KeyTrust.fs'; Old = 'Set.isSubset (Set.ofList e.OperationIds) (Set.ofList plan.Evidence.OperationIds)'; New = 'true' }
        @{ Name = 'key-trust-guard-release'; File = 'KeyTrust.fs'; Old = '(cited ledger e "restore-completion").IsSome && ledger.Done.Contains(e.RecoveryId, "fence-release")'; New = '(cited ledger e "restore-completion").IsSome' }
        @{ Name = 'key-trust-receipt-predecessor'; File = 'KeyTrust.fs'; Old = 'not (ledger.Done.Contains(e.RecoveryId, e.Action)) && predecessorReady ledger e ->'; New = 'not (ledger.Done.Contains(e.RecoveryId, e.Action)) ->' }
        @{ Name = 'key-trust-plan-expiry'; File = 'KeyTrust.fs'; Old = '| "restore-plan" -> observedAt < e.ExpiresAt'; New = '| "restore-plan" -> true' }
        @{ Name = 'key-trust-release-log'; File = 'KeyTrust.fs'; Old = 'completion.Log = log && '; New = '' }
        @{ Name = 'key-trust-release-revocation'; File = 'KeyTrust.fs'; Old = ' && not (ledger.Revocations |> Set.exists (fun at -> at > completion.Sequence && at < sequence))'; New = '' }
        @{ Name = 'key-trust-release-closes'; File = 'KeyTrust.fs'; Old = 'let fences = if a.Action = "fence-release" then advanced.OpenFences.Remove received.Evidence.FenceId else advanced.OpenFences'; New = 'let fences = advanced.OpenFences' }
        @{ Name = 'key-trust-approval-plan-hash'; File = 'KeyTrust.fs'; Old = 'received.Receipt.PlanHash = a.PlanHash &&'; New = '' }
        @{ Name = 'key-trust-approval-once'; File = 'KeyTrust.fs'; Old = 'not (ledger.Done.Contains(a.RecoveryId, a.Action)) && byApprover a.KeyId bytes signature'; New = 'byApprover a.KeyId bytes signature' }
        @{ Name = 'key-trust-evidence-cites'; File = 'KeyTrust.fs'; Old = 'elif (plan && e.Cites <> 0L) || (not plan && e.Cites <= 0L) then None'; New = 'elif false then None' }
        @{ Name = 'key-trust-checkpoint-contains'; File = 'KeyTrust.fs'; Old = 'heads.TryFind saved.Head.Sequence = Some saved.Head.Hash -> Some (Some saved)'; New = 'true -> Some (Some saved)' }
        @{ Name = 'key-trust-checkpoint-absent'; File = 'KeyTrust.fs'; Old = '| CheckpointAbsent when heads.Count = 1 && heads.ContainsKey 0L -> Some None'; New = '| CheckpointAbsent -> Some None' }
        @{ Name = 'key-trust-checkpoint-signature'; File = 'KeyTrust.fs'; Old = 'verifyChainCheckpointForKey observerKeyId observerKey (encodeChainCheckpoint saved.Head) saved.Signature &&'; New = '' }
        @{ Name = 'key-trust-checkpoint-chain'; File = 'KeyTrust.fs'; Old = 'saved.Head.Chain = chain &&'; New = '' }
        @{ Name = 'key-trust-checkpoint-advance'; File = 'KeyTrust.fs'; Old = '| Some after when after.Head = next && advanceChain checkpoints observerKey observerKeyId "trust" saved next -> Some after'; New = '| Some after when after.Head = next -> Some after' }
        @{ Name = 'key-trust-replay-log'; File = 'KeyTrust.fs'; Old = '(match event with Approved (_, _, log) -> containsLog log | _ -> true)'; New = 'true' }
        @{ Name = 'observer-signer-trust-key'; File = 'ObserverSigner.fs'; Old = 'verifyTrustedThrough ledger record.KeyId "approver" trustHead.Sequence (encodeProcessResolution record) signature &&'; New = '' }
        @{ Name = 'observer-signer-trust-plan'; File = 'ObserverSigner.fs'; Old = 'plan.Evidence.OperationIds = record.ResolvedOperationIds && '; New = '' }
        @{ Name = 'observer-signer-trust-suspect'; File = 'ObserverSigner.fs'; Old = '(not writing || not (suspect ledger plan.Approval.KeyId plan.Sequence))'; New = 'true' }
        @{ Name = 'observer-signer-trust-suspect-replay'; File = 'ObserverSigner.fs'; Old = 'resolutionAccepted false snapshot ledger'; New = 'resolutionAccepted true snapshot ledger' }
        @{ Name = 'observer-signer-resolution-checkpoint'; File = 'ObserverSigner.fs'; Old = 'protectedBy chainCheckpoints observerKey observerKeyId "resolution" heads |> Option.map (fun saved -> chain, resolved, saved, ledger, records, (heads, List.rev checkedAt))'; New = 'Some(chain, resolved, None, ledger, records, (heads, List.rev checkedAt))' }
        @{ Name = 'observer-signer-resolution-advance'; File = 'ObserverSigner.fs'; Old = 'when after = written -> advanceChain chainCheckpoints observerKey observerKeyId "resolution" saved written'; New = 'when after = written -> true' }
        @{ Name = 'observer-signer-writer-lock'; File = 'ObserverSigner.fs'; Old = 'if isNull (box store) then refused else store.Exclusive(action, refused))'; New = 'if isNull (box store) then refused else action ())' }
        @{ Name = 'observer-signer-dir-lock'; File = 'ObserverDirectory.fs'; Old = 'FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)'; New = 'FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite)' }
        @{ Name = 'key-trust-revocation-signed'; File = 'KeyTrust.fs'; Old = 'let bytes = encodeTrustRevocation r verifiedThrough'; New = 'let bytes = encodeKeyRevocation r' }
        @{ Name = 'key-trust-completion-subject'; File = 'KeyTrust.fs'; Old = 'plan.Evidence.SubjectHash = e.SubjectHash && '; New = '' }
        @{ Name = 'key-trust-rotation-register'; File = 'KeyTrust.fs'; Old = '| Registered (r, _) -> not (isNull (box r)) && r.Role = "host"'; New = '| Registered (r, _) -> false' }
        @{ Name = 'key-trust-rotation-reason'; File = 'KeyTrust.fs'; Old = 'r.Reason = "rotation" && (ledger.Keys.TryFind r.RevokedKeyId'; New = '(ledger.Keys.TryFind r.RevokedKeyId' }
        @{ Name = 'key-trust-rotation-role'; File = 'KeyTrust.fs'; Old = '|> Option.exists (fun key -> key.Role = "host"))'; New = '|> Option.isSome)' }
        @{ Name = 'key-trust-admits-fence'; File = 'KeyTrust.fs'; Old = 'let admits (ledger: Ledger) = not ledger.Permanent && ledger.OpenFences.IsEmpty'; New = 'let admits (ledger: Ledger) = not ledger.Permanent' }
        @{ Name = 'key-trust-admits-permanent'; File = 'KeyTrust.fs'; Old = 'let admits (ledger: Ledger) = not ledger.Permanent && ledger.OpenFences.IsEmpty'; New = 'let admits (ledger: Ledger) = ledger.OpenFences.IsEmpty' }
        @{ Name = 'observer-signer-trust-permanent'; File = 'ObserverSigner.fs'; Old = '| Some ledger when not ledger.Permanent && ledger.Heads'; New = '| Some ledger when ledger.Heads' }
        @{ Name = 'observer-signer-trust-separated-record'; File = 'ObserverSigner.fs'; Old = 'separated ledger record.KeyId &&'; New = '' }
        @{ Name = 'observer-signer-trust-separated-plan'; File = 'ObserverSigner.fs'; Old = ' && separated ledger plan.Approval.KeyId &&'; New = ' &&' }
        @{ Name = 'observer-signer-trust-subject'; File = 'ObserverSigner.fs'; Old = '(restorePlansFor ledger (resolutionHash record) trustHead.Sequence'; New = '(ledger.Approvals |> Map.toSeq |> Seq.map snd' }
        @{ Name = 'observer-signer-trust-expiry'; File = 'ObserverSigner.fs'; Old = ' && observedAt < plan.Evidence.ExpiresAt'; New = '' }
        @{ Name = 'observer-signer-trust-approved-before'; File = 'ObserverSigner.fs'; Old = 'plan.ObservedAt <= observedAt && '; New = '' }
        @{ Name = 'observer-signer-trust-config-host'; File = 'ObserverSigner.fs'; Old = 'trust.HostId = initial.HostId && '; New = '' }
        @{ Name = 'observer-signer-trust-config-install'; File = 'ObserverSigner.fs'; Old = 'trust.InstallId = initial.InstallId && '; New = '' }
        @{ Name = 'observer-signer-trust-config-observer-key'; File = 'ObserverSigner.fs'; Old = 'trust.ObserverPublicKey = publicKeyHex observerKey && '; New = '' }
        @{ Name = 'observer-signer-trust-config-observer'; File = 'ObserverSigner.fs'; Old = 'trust.ObserverKeyId = observerKeyId &&'; New = 'true &&' }
        @{ Name = 'observer-signer-trust-config-store'; File = 'ObserverSigner.fs'; Old = 'obj.ReferenceEquals(trust.Checkpoints, chainCheckpoints)'; New = 'true' }
        @{ Name = 'observer-signer-admitted'; File = 'ObserverSigner.fs'; Old = 'preparedFor before.Prepared record && admitted before && bootstrapAllowed before record ->'; New = 'preparedFor before.Prepared record && bootstrapAllowed before record ->' }
        @{ Name = 'observer-signer-rotation-decision-fence'; File = 'ObserverSigner.fs'; Old = 'not snapshot.Gate.Fenced && ledger.OpenFences.IsEmpty &&'; New = 'ledger.OpenFences.IsEmpty &&' }
        @{ Name = 'observer-signer-rotation-revocation-fence'; File = 'ObserverSigner.fs'; Old = 'not snapshot.Gate.Fenced && ledger.OpenFences.IsEmpty &&'; New = 'not snapshot.Gate.Fenced &&' }
        @{ Name = 'observer-signer-rotation-unresolved'; File = 'ObserverSigner.fs'; Old = 'Some view -> view.Order |> List.forall resolved.Contains'; New = 'Some view -> true' }
        @{ Name = 'observer-signer-register-separated'; File = 'ObserverSigner.fs'; Old = 'not ((record.Role = "approver" || record.Role = "installer") && List.contains record.PublicKey (signerKeys ())) &&'; New = '' }
        @{ Name = 'observer-signer-approve-separated'; File = 'ObserverSigner.fs'; Old = '(trust.Read(containsOf snapshot) |> Option.exists (fun ledger -> separated ledger approval.KeyId)) &&'; New = '' }
        @{ Name = 'observer-signer-completion-entry'; File = 'ObserverSigner.fs'; Old = 'when records.TryFind e.SubjectHash = Some e.OperationIds ->'; New = '->' }
        @{ Name = 'observer-signer-prepared-host'; File = 'ObserverSigner.fs'; Old = 'record.HostId = hostId && record.InstallId = installId &&'; New = '' }
        @{ Name = 'observer-signer-service-local-save'; File = 'AnchorService.fs'; Old = 'if not (receipts.Save(receipt.OperationId, bytes, signature)) then None else'; New = 'if (receipts.Save(receipt.OperationId, bytes, signature) |> ignore; false) then None else' }
        @{ Name = 'observer-signer-service-decision-binding'; File = 'AnchorService.fs'; Old = 'decision.Head.Hash = receipt.DecisionHash && decision.Record.Decision'; New = 'decision.Record.Decision' }
        @{ Name = 'observer-signer-service-submission'; File = 'AnchorService.fs'; Old = 'stored.ServiceSignature = submission && '; New = '' }
        @{ Name = 'observer-signer-service-restart-receipts'; File = 'AnchorService.fs'; Old = '(stored |> List.forall (fun entry -> completionLog.ReadReceipt(entry.Head.Sequence) = Some entry))'; New = 'true' }
        @{ Name = 'observer-signer-service-restart-completions'; File = 'AnchorService.fs'; Old = '(done'' |> List.forall (fun entry -> completionLog.ReadCompletion(entry.Head.Sequence) = Some entry))'; New = 'true' }
        @{ Name = 'anchor-service-authenticated-log'; File = 'AnchorService.fs'; After = 'let bound (head: LogHead)'; Old = '| _ -> false' + [Environment]::NewLine + '                // Receipt and completion entries'; New = '| _ -> true' + [Environment]::NewLine + '                // Receipt and completion entries' }
        @{ Name = 'observer-signer-current-generation'; File = 'AnchorService.fs'; Old = '(match log with | :? IGenerationDecisionLog as current -> current.IsCurrentGeneration(serviceGeneration) | _ -> false)'; New = 'true' }
        @{ Name = 'observer-signer-generation-decision'; File = 'ObserverSigner.fs'; After = 'member _.GenerationDecision'; Old = ' && state.Gate.Generation = Some generation'; New = '' }
        @{ Name = 'observer-signer-append-receipt-positive-sequence'; File = 'ObserverSigner.fs'; Old = 'record.Sequence <= 0L || '; New = '' }
        @{ Name = 'observer-signer-append-receipt-operation'; File = 'ObserverSigner.fs'; Old = 'receipt.OperationId <> record.OperationId || '; New = '' }
        @{ Name = 'observer-signer-append-receipt-generation'; File = 'ObserverSigner.fs'; Old = 'receipt.Generation <> record.ServiceGeneration || '; New = '' }
        @{ Name = 'observer-signer-append-receipt-sequence'; File = 'ObserverSigner.fs'; Old = 'receipt.Head.Sequence <> record.Sequence ||'; New = 'false ||' }
        @{ Name = 'observer-signer-append-receipt-hash'; File = 'ObserverSigner.fs'; Old = 'receipt.RecordHash <> decisionEnvelopeHash record signature'; New = 'false' }
        @{ Name = 'observer-signer-append-receipt-signature'; File = 'ObserverSigner.fs'; Old = 'verifySignature observerKey (appendReceiptBytes receipt) receipt.Signature'; New = 'true' }
        @{ Name = 'observer-signer-append-receipt-key'; File = 'ObserverSigner.fs'; Old = 'receipt.ObserverKeyId <> observerKeyId ||'; New = 'false ||' }
        @{ Name = 'observer-signer-revocation-separate-key'; File = 'ObserverSigner.fs'; Old = 'revocationKey.ExportSubjectPublicKeyInfo() <> serviceKey.ExportSubjectPublicKeyInfo()'; New = 'true' }
        @{ Name = 'observer-signer-revocation-separate-id'; File = 'ObserverSigner.fs'; Old = 'revocationKeyId <> serviceKeyId'; New = 'true' }
        @{ Name = 'observer-signer-revocation-guard-write'; File = 'ObserverSigner.fs'; Old = 'write (fun () -> if signer.Revoke(record, signature) then signer.Head() else None) id |> Option.isSome'; New = 'signer.Revoke(record, signature)' }
        @{ Name = 'observer-signer-revocation-replay-signature'; File = 'ObserverSigner.fs'; After = 'match decodeKeyRevocation bytes with'; Old = 'verifyKeyRevocationForKey revocationKeyId revocationKey bytes signature'; New = 'true' }
        @{ Name = 'observer-signer-revocation-write-signature'; File = 'ObserverSigner.fs'; After = 'member _.Revoke(record: KeyRevocation'; Old = 'not (verifyKeyRevocationForKey revocationKeyId revocationKey bytes signature)'; New = 'false' }
        @{ Name = 'observer-signer-revocation-allowlist'; File = 'ObserverSigner.fs'; After = 'member _.RevocationState'; Old = ' || not (revocableKeys.Contains id)'; New = '' }
        @{ Name = 'observer-signer-revocation-clear'; File = 'ObserverSigner.fs'; After = 'member _.RevocationState'; Old = 'not (snapshot.Revoked.Contains id)'; New = 'true' }
        @{ Name = 'observer-signer-revocation-checkpoint'; File = 'ObserverSigner.fs'; After = 'let generationRead'; Old = 'if not (advance saved prior) then None else'; New = 'if false then None else' }
        @{ Name = 'observer-signer-revocation-current'; File = 'ObserverSigner.fs'; After = 'let generationRead'; Old = ' && confirmed.Record.Sequence = head.Sequence && confirmed.Record.Hash = head.Hash'; New = '' }
        @{ Name = 'observer-signer-replay-lookup-id'; File = 'AnchorService.fs'; After = 'member _.Lookup(request: CasRequest)'; Old = 'entry.Record.OperationId = request.OperationId'; New = 'true' }
        @{ Name = 'observer-signer-replay-lookup-log'; File = 'AnchorService.fs'; After = 'member _.Lookup(request: CasRequest)'; Old = '| Some confirmed when confirmed = entry ->'; New = '| _ ->' }
        @{ Name = 'observer-signer-replay-lookup-next'; File = 'AnchorService.fs'; After = 'member _.Lookup(request: CasRequest)'; Old = ' || entry.Record.Requested <> encoded request.Next'; New = '' }
        @{ Name = 'observer-signer-replay-lookup-expected'; File = 'AnchorService.fs'; After = 'member _.Lookup(request: CasRequest)'; Old = 'entry.Record.Expected <> encoded request.Expected || '; New = '' }
        @{ Name = 'observer-signer-replay-lookup-active'; File = 'AnchorService.fs'; After = 'member _.Lookup(request: CasRequest)'; Old = 'not active || '; New = '' }
        @{ Name = 'anchor-request-certificate'; File = 'AuthenticatedAnchorRequest.fs'; Old = 'digest certificate.RawData <> identity.CertificateHash || '; New = '' }
        @{ Name = 'anchor-request-host'; File = 'AuthenticatedAnchorRequest.fs'; Old = 'request.HostId <> identity.HostId || '; New = '' }
        @{ Name = 'anchor-request-install'; File = 'AuthenticatedAnchorRequest.fs'; Old = 'request.InstallId <> identity.InstallId || '; New = '' }
        @{ Name = 'anchor-request-key-id'; File = 'AuthenticatedAnchorRequest.fs'; Old = 'request.KeyId <> identity.KeyId ||'; New = 'false ||' }
        @{ Name = 'anchor-request-generation'; File = 'AuthenticatedAnchorRequest.fs'; Old = 'request.ServiceGeneration <> identity.ServiceGeneration'; New = 'false' }
        @{ Name = 'anchor-request-next-host'; File = 'AuthenticatedAnchorRequest.fs'; Old = 'request.Next.HostId <> identity.HostId || '; New = '' }
        @{ Name = 'anchor-request-state'; File = 'AuthenticatedAnchorRequest.fs'; Old = 'decodeAnchorState (encodeAnchorState request.Next) <> Some request.Next'; New = 'false' }
        @{ Name = 'anchor-request-key-pin'; File = 'AuthenticatedAnchorRequest.fs'; Old = 'digest (certificate.PublicKey.ExportSubjectPublicKeyInfo()) <> identity.PublicKeyHash'; New = 'false' }
        @{ Name = 'anchor-request-payload'; File = 'AuthenticatedAnchorRequest.fs'; Old = 'digest (payloadBytes request) <> request.RequestHash'; New = 'false' }
        @{ Name = 'anchor-request-signature'; File = 'AuthenticatedAnchorRequest.fs'; Old = 'verifySignature key (signingBytes request) request.Signature'; New = 'true' }
        @{ Name = 'anchor-auth-tls-server-check'; File = 'AnchorAuthentication.fs'; After = 'let authenticateServer'; Old = 'callback policy'; New = 'RemoteCertificateValidationCallback(fun _ _ _ _ -> true)' }
        @{ Name = 'anchor-auth-tls-client-check'; File = 'AnchorAuthentication.fs'; After = 'let authenticateClient'; Old = 'callback policy'; New = 'RemoteCertificateValidationCallback(fun _ _ _ _ -> true)' }
        @{ Name = 'anchor-auth-tls-client-required'; File = 'AnchorAuthentication.fs'; Old = 'options.ClientCertificateRequired <- true'; New = 'options.ClientCertificateRequired <- false' }
        @{ Name = 'anchor-auth-tls-host'; File = 'AnchorAuthentication.fs'; Old = 'options.TargetHost <- targetHost'; New = 'options.TargetHost <- "localhost"' }
        @{ Name = 'anchor-auth-pin'; File = 'AnchorAuthentication.fs'; Old = 'fingerprint <> policy.KeyHash'; New = 'false' }
        @{ Name = 'anchor-auth-ca'; File = 'AnchorAuthentication.fs'; Old = 'if isCa || fingerprint <> policy.KeyHash'; New = 'if fingerprint <> policy.KeyHash' }
        @{ Name = 'anchor-auth-chain-depth'; File = 'AnchorAuthentication.fs'; Old = ' && chain.ChainElements.Count > 1'; New = '' }
        @{ Name = 'anchor-auth-chain'; File = 'AnchorAuthentication.fs'; Old = 'chain.Build(certificate) &&'; New = 'true &&' }
        @{ Name = 'anchor-auth-eku'; File = 'AnchorAuthentication.fs'; Old = 'chain.ChainPolicy.ApplicationPolicy.Add(Oid(policy.Eku)) |> ignore'; New = '()' }
        @{ Name = 'anchor-auth-revocation'; File = 'AnchorAuthentication.fs'; Old = 'policy.RevocationClear certificate'; New = 'true' }
        @{ Name = 'anchor-auth-name'; File = 'AnchorAuthentication.fs'; Old = '(errors <> SslPolicyErrors.None && errors <> SslPolicyErrors.RemoteCertificateChainErrors)'; New = 'false' }
        @{ Name = 'observer-signer-observation-missing'; File = 'ObserverSigner.fs'; After = 'else rememberAndFence saved (Some required); false'; Old = '| _ -> rememberAndFence saved (Some required); false'; New = '| _ -> blocked <- true; false' }
        @{ Name = 'observer-signer-unconfirmed-write'; File = 'ObserverSigner.fs'; Old = '| None -> rememberAndFence saved None; None'; New = '| None -> None' }
        @{ Name = 'observer-signer-fence-checkpoint'; File = 'ObserverSigner.fs'; Old = 'checkpoints.Advance(previous, fenced) |> ignore'; New = '()' }
        @{ Name = 'observer-signer-observation-exception'; File = 'ObserverSigner.fs'; Old = 'with _ -> rememberAndFence saved (Some required); false'; New = 'with _ -> blocked <- true; false' }
        @{ Name = 'observer-signer-review-preserve'; File = 'ObserverSigner.fs'; Old = 'checkpoints.Advance(saved, latest) |> ignore'; New = '()' }
        @{ Name = 'observer-signer-review-current-before'; File = 'ObserverSigner.fs'; Old = '| Some (actual, true) when observed = actual -> Some saved'; New = '| Some (actual, true) -> Some saved' }
        @{ Name = 'observer-signer-checkpoint-prior'; File = 'ObserverSigner.fs'; Old = 'signer.HeadContaining [ prior ]'; New = 'signer.HeadContaining []' }
        @{ Name = 'observer-signer-review-current-after'; File = 'ObserverSigner.fs'; Old = 'if observed <> actual || current.Record.Sequence < required.Sequence || not (signer.ContainsHead(required)) ||'; New = 'if not (signer.ContainsHead(required)) ||' }
        @{ Name = 'observer-signer-checkpoint-ancestor'; File = 'ObserverSigner.fs'; Old = 'read () |> Option.exists (fun state -> state.Heads.TryFind(head.Sequence) = Some head.Hash)'; New = 'true'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |was contained|was not contained' }
        @{ Name = 'observer-signer-checkpoint-signature'; File = 'ObserverSigner.fs'; Old = 'Some saved, Some current when verify saved && verify current ->'; New = 'Some saved, Some current when verify current ->' }
        @{ Name = 'observer-signer-checkpoint-write'; File = 'ObserverSigner.fs'; Old = 'elif checkpoints.Advance(saved, current) then'; New = 'elif false then' }
        @{ Name = 'observer-signer-conflict-own'; File = 'AnchorService.fs'; Old = 'other.Record.OperationId <> request.OperationId &&'; New = 'true &&' }
        @{ Name = 'observer-signer-conflict-limit'; File = 'AnchorService.fs'; Old = 'try attempt 3 with _ -> active <- false; None)'; New = 'try attempt 4 with _ -> active <- false; None)' }
        @{ Name = 'observer-signer-conflict-replay'; File = 'AnchorService.fs'; Old = 'current <- next'; New = '()' }
        @{ Name = 'observer-signer-binding-registration'; File = 'AnchorService.fs'; Old = 'Some confirmed when confirmed = registered -> registrationCopy.AppendRegistration(registered)'; New = 'Some confirmed when confirmed = registered -> true' }
        @{ Name = 'observer-signer-binding-confirm'; File = 'AnchorService.fs'; Old = 'Some confirmed when confirmed = registered -> registrationCopy.AppendRegistration(registered)'; New = 'Some confirmed when confirmed = registered -> false' }
        @{ Name = 'observer-signer-fence'; File = 'ObserverSigner.fs'; Old = 'snapshot <- { snapshot with Head = newHead; Gate = ObserverGate.fence snapshot.Gate; LastRegistration = None; FencedAt = Some newHead.Sequence }'; New = 'snapshot <- { snapshot with Head = newHead; LastRegistration = None; FencedAt = Some newHead.Sequence }' }
        @{ Name = 'observer-signer-observer-signature'; File = 'ObserverSigner.fs'; Old = 'if not (verifySignature observerKey body signature) then valid <- false else'; New = 'if false then valid <- false else' }
        @{ Name = 'observer-signer-key-fingerprint'; File = 'ObserverSigner.fs'; Old = ' || publicKeyHash <> fingerprint ()'; New = '' }
        @{ Name = 'observer-signer-registered'; File = 'ObserverSigner.fs'; Old = ' && before.Registered && ObserverGate.canDecide'; New = ' && ObserverGate.canDecide' }
        @{ Name = 'observer-signer-checkpoint'; File = 'ObserverSigner.fs'; Old = 'Hash = snapshot.Head.Hash; KeyId = observerKeyId'; New = 'Hash = String.replicate 64 "0"; KeyId = observerKeyId' }
        @{ Name = 'observer-gate-reused-stale'; File = 'ObserverGate.fs'; Old = 'elif actual <> basedOn then Some ({ state with Fenced = true }, true)'; New = "elif state.UsedGenerations.Contains number then None`r`n    elif actual <> basedOn then Some ({ state with Fenced = true }, true)"; Evidence = 'stale reused generation must create a fence' }
        @{ Name = 'observer-gate-mismatch'; File = 'ObserverGate.fs'; Old = 'elif actual <> basedOn then Some ({ state with Fenced = true }, true)'; New = 'elif false then Some ({ state with Fenced = true }, true)' }
        @{ Name = 'observer-gate-generation'; File = 'ObserverGate.fs'; Old = 'state.Generation = Some generation'; New = 'true' }
        @{ Name = 'observer-gate-seal'; File = 'ObserverGate.fs'; Old = 'not (state.Sealed.Contains operationId)'; New = 'true' }
        @{ Name = 'observer-gate-fence'; File = 'ObserverGate.fs'; Old = 'not state.Fenced && state.Generation'; New = 'true && state.Generation' }
        @{ Name = 'observer-replay-prior-operations'; File = 'ObserverReplay.fs'; Old = 'Set.intersect previous.Operations result.Operations |> Set.isEmpty'; New = 'true' }
        @{ Name = 'observer-replay-signature'; File = 'ObserverReplay.fs'; Old = 'let signatureValid = verifyForKey keyId key bytes entry.Signature'; New = 'let signatureValid = true' }
        @{ Name = 'observer-replay-generation'; File = 'ObserverReplay.fs'; Old = 'record.ServiceGeneration <> generation'; New = 'false' }
        @{ Name = 'observer-replay-duplicate'; File = 'ObserverReplay.fs'; Old = 'operations.Contains record.OperationId'; New = 'false' }
        @{ Name = 'observer-replay-decision'; File = 'ObserverReplay.fs'; Old = 'match calculateAnchorDecision state expected requested, record.Decision with'; New = 'match Some Applied, record.Decision with'; Evidence = 'Assert\.True\(\) Failure' }
        @{ Name = 'observer-dir-exclusive'; File = 'ObserverDirectory.fs'; Old = 'if not (Native.create directory) then false'; New = 'if false then false' }
        @{ Name = 'observer-dir-checksum'; File = 'ObserverDirectory.fs'; Old = 'CryptographicOperations.FixedTimeEquals(SHA256.HashData value, bytes[bytes.Length-32..])'; New = 'true' }
        @{ Name = 'anchor-service-cas-replay-signature'; File = 'AnchorService.fs'; Old = 'AnchorRecord.verifyForKey keyId key (AnchorRecord.encode record) entry.Signature'; New = 'true' }
        @{ Name = 'anchor-service-cas-generation'; File = 'AnchorService.fs'; Old = 'not (generation.Start(generationId))'; New = '(generation.Start(generationId) |> ignore; false)' }
        @{ Name = 'anchor-service-cas-log-confirm'; File = 'AnchorService.fs'; Old = 'match log.Read(accepted.Head.Sequence) with'; New = 'match Some accepted with' }
        @{ Name = 'anchor-service-cas-record'; File = 'AnchorService.fs'; Old = 'accepted.Record = record'; New = 'true' }
        @{ Name = 'anchor-service-cas-signature'; File = 'AnchorService.fs'; Old = 'accepted.Signature = signature'; New = 'true' }
        @{ Name = 'anchor-service-cas-duplicate'; File = 'AnchorService.fs'; Old = '(history |> List.exists (fun entry -> entry.Record.OperationId = request.OperationId))'; New = 'false' }
        @{ Name = 'anchor-service-cas-decision'; File = 'AnchorService.fs'; Old = '(if decision = Applied then "applied" else "not-applied")'; New = '"applied"' }
        @{ Name = 'anchor-copy-decision-generation'; File = 'FileAnchorCopy.fs'; Old = 'view.Generation = Some entry.Record.ServiceGeneration'; New = 'true' }
        @{ Name = 'anchor-copy-decision-duplicate'; File = 'FileAnchorCopy.fs'; Old = 'not (view.Decisions |> List.exists (fun prior -> prior.Record.OperationId = entry.Record.OperationId))'; New = 'true' }
        @{ Name = 'anchor-copy-decision-checksum'; File = 'FileAnchorCopy.fs'; After = 'let private decodeDecision'; Old = 'not (CryptographicOperations.FixedTimeEquals(SHA256.HashData value, checksum))'; New = 'false'; Old2 = 'encodeDecision entry <> bytes'; New2 = 'decisionBody entry <> value' }
        @{ Name = 'anchor-copy-uncertain'; File = 'FileAnchorCopy.fs'; Old = 'publish directory (name entry.Head.Sequence) (encode entry) <> Durable'; New = 'publish directory (name entry.Head.Sequence) (encode entry) = Failed' }
        @{ Name = 'anchor-copy-fence'; File = 'FileAnchorCopy.fs'; Old = '| Some view when not view.Fenced -> Some view.Head'; New = '| Some view -> Some view.Head' }
        @{ Name = 'anchor-copy-readback'; File = 'FileAnchorCopy.fs'; Old = 'after.Last = Some entry'; New = 'true'; Old2 = 'fun after -> after.LastDecision = Some entry'; New2 = 'fun _ -> true' }
        @{ Name = 'anchor-copy-blocked'; File = 'FileAnchorCopy.fs'; Old = '| _ -> blocked <- true; None)'; New = '| _ -> None)' }
        @{ Name = 'anchor-copy-based'; File = 'FileAnchorCopy.fs'; Old = 'entry.BasedOn = head'; New = 'true' }
        @{ Name = 'anchor-copy-name'; File = 'FileAnchorCopy.fs'; Old = 'Path.GetFileName(path) = name head.Sequence'; New = 'true' }
        @{ Name = 'anchor-copy-checksum'; File = 'FileAnchorCopy.fs'; Old = 'not (CryptographicOperations.FixedTimeEquals(SHA256.HashData value, checksum))'; New = 'false'; Old2 = 'encode entry <> bytes'; New2 = 'body entry <> value' }
        @{ Name = 'anchor-service-start-confirm'; File = 'AnchorService.fs'; Old = 'match log.Read(entry.Head.Sequence) with'; New = 'match Some entry with' }
        @{ Name = 'anchor-service-start-confirm-equality'; File = 'AnchorService.fs'; Old = 'when confirmed = entry'; New = 'when true' }
        @{ Name = 'anchor-service-start-append'; File = 'AnchorService.fs'; Old = 'let stored = copy.Append(entry)'; New = 'let stored = true' }
        @{ Name = 'anchor-service-start-fence'; File = 'AnchorService.fs'; Old = 'if not stored || entry.Fenced then false'; New = 'if not stored then false' }
        @{ Name = 'anchor-service-start-predecessor'; File = 'AnchorService.fs'; Old = 'entry.Previous = basedOn'; New = 'true' }
        @{ Name = 'anchor-service-start-generation'; File = 'AnchorService.fs'; Old = 'entry.Generation = generation'; New = 'true' }
        @{ Name = 'anchor-service-start-based'; File = 'AnchorService.fs'; Old = 'entry.BasedOn = basedOn'; New = 'true' }
        @{ Name = 'anchor-service-start-sequence'; File = 'AnchorService.fs'; Old = 'entry.Head.Sequence = entry.Previous.Sequence + 1L'; New = 'true' }
        @{ Name = 'anchor-service-state-key-expected'; File = 'AnchorService.fs'; Old = ' || current.KeyId <> expected.KeyId'; New = '' }
        @{ Name = 'anchor-service-state-key-next'; File = 'AnchorService.fs'; Old = ' || next.KeyId <> expected.KeyId'; New = '' }
        @{ Name = 'anchor-service-state-generation'; File = 'AnchorService.fs'; Old = 'current.Generation <> expected.Generation || '; New = '' }
        @{ Name = 'anchor-service-state-sequence'; File = 'AnchorService.fs'; Old = 'current.Sequence <> expected.Sequence || '; New = '' }
        @{ Name = 'anchor-service-state-hash'; File = 'AnchorService.fs'; Old = 'current.Hash <> expected.Hash'; New = 'false' }
        @{ Name = 'anchor-service-state-next'; File = 'AnchorService.fs'; Old = 'next.Sequence = expected.Sequence + 1L'; New = 'true' }
        @{ Name = 'anchor-service-state-next-generation'; File = 'AnchorService.fs'; Old = 'next.Generation <> expected.Generation || '; New = '' }
        @{ Name = 'anchor-service-state-next-host'; File = 'AnchorService.fs'; Old = ' || next.HostId <> current.HostId'; New = '' }
        @{ Name = 'anchor-service-state-validation'; File = 'AnchorService.fs'; Old = 'if not (valid current && valid expected && valid next) then None'; New = 'if false then None' }
        @{ Name = 'anchor-service-current'; File = 'AnchorService.fs'; Old = 'current = request.Expected'; New = 'true' }
        @{ Name = 'anchor-service-next'; File = 'AnchorService.fs'; Old = 'request.Next = request.Expected + 1'; New = 'true' }
        @{ Name = 'anchor-service-id'; File = 'AnchorService.fs'; Old = 'String.IsNullOrWhiteSpace request.Id || '; New = '' }
        @{ Name = 'anchor-service-hash'; File = 'AnchorService.fs'; Old = ' || String.IsNullOrWhiteSpace request.Hash'; New = '' }
        @{ Name = 'anchor-proof-utf8'; File = 'AnchorRecord.fs'; After = 'let encodeStorageProof'; Old = 'UTF8Encoding(false, true)'; New = 'UTF8Encoding(false, false)' }
        @{ Name = 'anchor-proof-version'; File = 'AnchorRecord.fs'; After = 'let encodeStorageProof'; Old = 'writer.WriteNumber("version", 1)'; New = 'writer.WriteNumber("version", 2)' }
        @{ Name = 'anchor-proof-length'; File = 'AnchorRecord.fs'; After = 'let verifyStorageProofForKey'; Old = 'signature.Length = 64'; New = 'signature.Length = 63' }
        @{ Name = 'anchor-proof-curve'; File = 'AnchorRecord.fs'; After = 'let verifyStorageProofForKey'; Old = 'key.ExportParameters(false).Curve.Oid.Value = "1.2.840.10045.3.1.7"'; New = 'true' }
        @{ Name = 'anchor-proof-low-s'; File = 'AnchorRecord.fs'; After = 'let verifyStorageProofForKey'; Old = '&& isLowS signature'; New = '' }
        @{ Name = 'anchor-proof-signature'; File = 'AnchorRecord.fs'; After = 'let verifyStorageProofForKey'; Old = 'key.VerifyData(signingInput bytes, signature, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation)'; New = 'true' }
        @{ Name = 'anchor-proof-domain'; File = 'AnchorRecord.fs'; After = 'let verifyStorageProofForKey'; Old = 'key.VerifyData(signingInput bytes, signature'; New = 'key.VerifyData(bytes, signature' }
        @{ Name = 'anchor-empty'; File = 'AnchorRecord.fs'; Old = 'List.exists String.IsNullOrWhiteSpace'; New = 'List.exists (fun _ -> false)' }
        @{ Name = 'anchor-size'; File = 'AnchorRecord.fs'; Old = 'isNull bytes || bytes.Length > 65536'; New = 'isNull bytes' }
        @{ Name = 'anchor-utf8'; File = 'AnchorRecord.fs'; Old = 'UTF8Encoding(false, true)'; New = 'UTF8Encoding(false, false)' }
        @{ Name = 'anchor-decision'; File = 'AnchorRecord.fs'; Old = 'record.Decision <> "applied" && record.Decision <> "not-applied"'; New = 'false' }
        @{ Name = 'anchor-sequence'; File = 'AnchorRecord.fs'; Old = 'record.Sequence < 0L || record.ServiceGeneration < 0L'; New = 'false' }
        @{ Name = 'anchor-hash'; File = 'AnchorRecord.fs'; Old = 'record.PreviousHash.Length <> 64 || not (record.PreviousHash |> Seq.forall (fun c -> (c >= ''0'' && c <= ''9'') || (c >= ''a'' && c <= ''f'')))'; New = 'false' }
        @{ Name = 'anchor-canonical'; File = 'AnchorRecord.fs'; Old = 'encode record <> bytes'; New = 'false' }
        @{ Name = 'anchor-key-id'; File = 'AnchorRecord.fs'; Old = 'record.KeyId = keyId'; New = 'true' }
        @{ Name = 'anchor-signature'; File = 'AnchorRecord.fs'; Old = 'key.VerifyData(signingInput bytes, signature, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation)'; New = 'true' }
        @{ Name = 'anchor-domain'; File = 'AnchorRecord.fs'; Old = 'key.VerifyData(signingInput bytes, signature'; New = 'key.VerifyData(bytes, signature' }
        @{ Name = 'anchor-domain-prefix'; File = 'AnchorRecord.fs'; Old = 'let signingDomain = "morph-ui.gh-164.anchor-record.v1\000"'; New = 'let signingDomain = "morph-ui.gh-164.anchor-checkpoint.v1\000"' }
        @{ Name = 'anchor-kind'; File = 'AnchorRecord.fs'; Old = 'writer.WriteString("kind", DecisionKind)'; New = '()' }
        @{ Name = 'anchor-low-s'; File = 'AnchorRecord.fs'; Old = '&& isLowS signature'; New = '' }
        @{ Name = 'anchor-sign-low-s'; File = 'AnchorRecord.fs'; Old = 'if isLowS signature then signature'; New = 'if true then signature' }
        @{ Name = 'anchor-half-order'; File = 'AnchorRecord.fs'; Old = 'scalar signature[32..] <= halfOrder'; New = 'scalar signature[32..] <= order' }
        @{ Name = 'anchor-default'; File = 'AnchorRecord.fs'; Old = 'let refusing (_: byte array) (_: byte array) = false'; New = 'let refusing (_: byte array) (_: byte array) = true' }
        @{ Name = 'fixed-hash-alphabet'; File = 'FixedInputChecks.fs'; Old = '(s |> Seq.forall (fun c -> c >= ''0'' && c <= ''9'' || c >= ''a'' && c <= ''f''))'; New = 'true' }
        @{ Name = 'fixed-hash-length'; File = 'FixedInputChecks.fs'; Old = 's.Length = 64'; New = 'true' }
        @{ Name = 'fixed-windows-case'; File = 'FixedInputChecks.fs'; Old = 'if OperatingSystem.IsWindows() then StringComparer.OrdinalIgnoreCase else StringComparer.Ordinal'; New = 'StringComparer.Ordinal' }
        @{ Name = 'fixed-link'; File = 'FixedInputChecks.fs'; Old = '(File.GetAttributes(current) &&& FileAttributes.ReparsePoint) <> enum<FileAttributes> 0'; New = 'false' }
        @{ Name = 'fixed-isolation'; File = 'FixedInputChecks.fs'; Old = 'member _.IsolationAfter() = "unverified"'; New = 'member _.IsolationAfter() = "unchanged"' }
        @{ Name = 'fixed-source-head'; File = 'FixedInputChecks.fs'; Old = 'head = commit && not hidden && status.Length = 0'; New = 'true && not hidden && status.Length = 0' }
        @{ Name = 'fixed-source-hidden'; File = 'FixedInputChecks.fs'; Old = 'head = commit && not hidden && status.Length = 0'; New = 'head = commit && true && status.Length = 0' }
        @{ Name = 'fixed-source-status'; File = 'FixedInputChecks.fs'; Old = 'head = commit && not hidden && status.Length = 0'; New = 'head = commit && not hidden && true' }
        @{ Name = 'fixed-source-check'; File = 'FixedInputChecks.fs'; Old = 'if sourceClean checkedRoot commit then "clean" else "dirty"'; New = '"clean"' }
        @{ Name = 'fixed-input-check'; File = 'FixedInputChecks.fs'; Old = 'if checkFiles inputPaths then "unchanged" else "changed"'; New = '"unchanged"' }
        @{ Name = 'fixed-external-check'; File = 'FixedInputChecks.fs'; Old = 'if checkFiles externalPaths && (treePaths |> Array.forall (fun (path, hash) -> treeManifest path = Some hash)) then "unchanged" else "changed"'; New = '"unchanged"' }
        @{ Name = 'fixed-hash-comparison'; File = 'FixedInputChecks.fs'; Old = 'actual = expected'; New = 'true' }
        @{ Name = 'fixed-read-error'; File = 'FixedInputChecks.fs'; Old = 'with _ -> false)'; New = 'with _ -> true)' }
        @{ Name = 'fixed-root'; File = 'FixedInputChecks.fs'; Old = 'not (Path.IsPathFullyQualified root)'; New = 'false' }
        @{ Name = 'fixed-commit'; File = 'FixedInputChecks.fs'; Old = 'if not isCommit || isNull inputs'; New = 'if false || isNull inputs' }
        @{ Name = 'fixed-input-empty'; File = 'FixedInputChecks.fs'; Old = 'inputs.Length = 0'; New = 'false' }
        @{ Name = 'fixed-external-empty'; File = 'FixedInputChecks.fs'; Old = 'external.Length = 0'; New = 'false' }
        @{ Name = 'fixed-input-hash'; File = 'FixedInputChecks.fs'; Old = ')) || not (hashText hash) then'; New = ')) || false then' }
        @{ Name = 'fixed-input-parts'; File = 'FixedInputChecks.fs'; Old = '(path.Split(''/'') |> Array.exists (fun part -> part = "" || part = "." || part = ".."))'; New = 'false' }
        @{ Name = 'fixed-input-separators'; File = 'FixedInputChecks.fs'; Old = 'path.Contains(''\\'') || path.Contains('':'') || path.Contains(''\000'')'; New = 'false' }
        @{ Name = 'fixed-external-absolute'; File = 'FixedInputChecks.fs'; Old = 'not (Path.IsPathFullyQualified path)'; New = 'false' }
        @{ Name = 'fixed-external-hash'; File = 'FixedInputChecks.fs'; Old = '|| not (hashText hash) then invalidArg "external"'; New = '|| false then invalidArg "external"' }
        @{ Name = 'fixed-duplicate'; File = 'FixedInputChecks.fs'; Old = 'if not (unique.Add path) then'; New = 'if (unique.Add path |> ignore; false) then' }
        @{ Name = 'fixed-tree-format'; File = 'FixedInputChecks.fs'; Old = 'StringBuilder("gh164-fixed-tree-v1\n")'; New = 'StringBuilder("")'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-tree-size'; File = 'FixedInputChecks.fs'; Old = 'sprintf "%s %d %s" (hex digest) stream.Length relative'; New = 'sprintf "%s %s" (hex digest) relative'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-tree-directories'; File = 'FixedInputChecks.fs'; Old = 'lines.Add(relative, "- - " + relative)'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-tree-recurse'; File = 'FixedInputChecks.fs'; Old = 'walk entry.FullName relative'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-tree-order'; File = 'FixedInputChecks.fs'; Old = 'lines |> Seq.sortWith (fun (a, _) (b, _) -> String.CompareOrdinal(a, b))'; New = 'lines'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-tree-entry-link'; File = 'FixedInputChecks.fs'; Old = 'then raise (IOException "Linked entry")'; New = 'then ()'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-tree-ancestor-link'; File = 'FixedInputChecks.fs'; Old = 'if isLink current then raise (IOException "Linked path")'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-tree-empty'; File = 'FixedInputChecks.fs'; Old = 'if lines.Count = 0 then None else'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-tree-check'; File = 'FixedInputChecks.fs'; Old = ' && (treePaths |> Array.forall (fun (path, hash) -> treeManifest path = Some hash))'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-tree-nested'; File = 'FixedInputChecks.fs'; Old = ' || inside a b'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-tree-duplicate'; File = 'FixedInputChecks.fs'; Old = 'String.Equals(a, b, comparison) || inside a b'; New = 'inside a b'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-absent'; File = 'FixedInputChecks.fs'; Old = 'Seq.append files absent'; New = 'files'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-tree-inside'; File = 'FixedInputChecks.fs'; Old = 'String.Equals(root, p, comparison) || under root p'; New = 'String.Equals(root, p, comparison)'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-ancestor'; File = 'FixedInputChecks.fs'; Old = '(pinned @ roots) |> List.exists (fun declared -> under p declared) ||'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-temp-prefix'; File = 'FixedInputChecks.fs'; Old = 'first.StartsWith("playwright_chromiumdev_profile-", StringComparison.Ordinal) || '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-temp-any'; File = 'FixedInputChecks.fs'; Old = 'first.StartsWith("playwright_chromiumdev_profile-", StringComparison.Ordinal) || first.StartsWith("playwright-artifacts-", StringComparison.Ordinal)'; New = 'true'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-boundary'; File = 'FixedInputChecks.fs'; Old = '(Path.EndsInDirectorySeparator parent || child[parent.Length] = Path.DirectorySeparatorChar || child[parent.Length] = Path.AltDirectorySeparatorChar)'; New = 'true'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-scheme'; File = 'FixedInputChecks.fs'; Old = 'then failwith "other URL scheme"'; New = 'then Some (kind, value)'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-builtin'; File = 'FixedInputChecks.fs'; Old = 'value.StartsWith("node:", StringComparison.Ordinal) || '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-relative'; File = 'FixedInputChecks.fs'; Old = 'else Some (kind, Path.GetFullPath(Path.Combine(workingDirectory, value)))'; New = 'else Some (kind, value)'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-malformed'; File = 'FixedInputChecks.fs'; Old = 'if tab <= 0 || tab = line.Length - 1 then failwith "malformed trace line"'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-tree-utf8-strict'; File = 'FixedInputChecks.fs'; Old = 'Text.UTF8Encoding(false, true)'; New = 'Text.UTF8Encoding(false, false)'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-tree-share'; File = 'FixedInputChecks.fs'; After = 'let treeManifest'; Old = 'FileAccess.Read, FileShare.Read)'; New = 'FileAccess.Read, FileShare.ReadWrite)'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-tree-hidden'; File = 'FixedInputChecks.fs'; Old = '.EnumerateFileSystemInfos()'; New = '.EnumerateFileSystemInfos("*", EnumerationOptions())'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-frame-nonce'; File = 'FixedInputChecks.fs'; Old = 'String.IsNullOrEmpty nonce || '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-frame-start'; File = 'FixedInputChecks.fs'; Old = 'lines[0] <> "start\t" + nonce || '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-frame-end'; File = 'FixedInputChecks.fs'; Old = ' || lines[lines.Length - 1] <> "end\t" + nonce'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-frame-inner'; File = 'FixedInputChecks.fs'; Old = 'kind = "start" || kind = "end"'; New = 'false'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-frame-strip'; File = 'FixedInputChecks.fs'; Old = 'lines[1 .. lines.Length - 2]'; New = 'lines'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-builtin-kind'; File = 'FixedInputChecks.fs'; Old = '(kind = "cjs" || kind = "esm") && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-drive'; File = 'FixedInputChecks.fs'; Old = '"^[A-Za-z][A-Za-z0-9+.-]*:"'; New = '"^[A-Za-z][A-Za-z0-9+.-]+:"'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-stream'; File = 'FixedInputChecks.fs'; Old = 'p.IndexOf('':'', Path.GetPathRoot(p).Length) >= 0'; New = 'false'; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'fixed-trace-temp-kind'; File = 'FixedInputChecks.fs'; Old = 'removalKinds.Contains kind && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was covered|did not change|was accepted|was read|has no manifest' }
        @{ Name = 'pub-target-group'; File = 'FormalPublication.fs'; Old = 'textIs group (member'' "group" data) &&'; New = 'true &&' },
        @{ Name = 'pub-target-metrics'; File = 'FormalPublication.fs'; Old = '(match values with Some v -> v.ValueKind = JsonValueKind.Object | None -> false)'; New = 'values.IsSome' },
        @{ Name = 'pub-last-key'; File = 'FormalPublication.fs'; Old = '|> Seq.tryLast'; New = '|> Seq.tryHead' },
        @{ Name = 'pub-warmup'; File = 'FormalPublication.fs'; Old = 'Some n -> n = float target.Warmup'; New = 'Some _ -> true' },
        @{ Name = 'pub-source-clean'; File = 'FormalPublication.fs'; Old = ' && isTrue (member'' "sourceClean" data)'; New = '' },
        @{ Name = 'pub-browser'; File = 'FormalPublication.fs'; Old = 'textIs f.Browser (member'' "browser" data)'; New = 'true' },
        @{ Name = 'pub-replay'; File = 'FormalPublication.fs'; Old = 'Replay = isTrue (member'' "replayPass" data)'; New = 'Replay = true' },
        @{ Name = 'pub-frame'; File = 'FormalPublication.fs'; Old = 'if hashPattern.IsMatch s then Some s else None'; New = 'Some s' },
        @{ Name = 'pub-metric-range'; File = 'FormalPublication.fs'; Old = 'Double.IsFinite n && n >= 0.0'; New = 'Double.IsFinite n' },
        @{ Name = 'pub-parse-confirmed'; File = 'FormalPublication.fs'; Old = 'if o.Status = "ok" && not (unconfirmedProcess method proc) then'; New = 'if o.Status = "ok" then' },
        @{ Name = 'pub-build-validate'; File = 'FormalPublication.fs'; Old = 'match validate plan sampleBytes evidenceBytes with'; New = 'match Ok { Validity = (if valid then Valid else Invalid ProcessFailed); Stop = None; Consistent = true } with' },
        @{ Name = 'pub-scan-unfinished'; File = 'FormalPublication.fs'; Old = '| Unfinished -> [ Hold ]'; New = '| Unfinished -> []' },
        @{ Name = 'pub-scan-stderr'; File = 'FormalPublication.fs'; Old = '[ inspectRaw home user stdout; inspectRaw home user stderr ]'; New = '[ inspectRaw home user stdout ]' },
        @{ Name = 'pub-scan-private'; File = 'FormalPublication.fs'; Old = 'elif List.contains Private results then Private'; New = 'elif false then Private' },
        @{ Name = 'pub-raw-check'; File = 'FormalPublication.fs'; Old = 'if unreadable bytes then Hold else inspectPublic'; New = 'if false then Hold else inspectPublic' },
        @{ Name = 'pub-raw-nul'; File = 'FormalPublication.fs'; Old = 'Array.contains 0uy bytes ||'; New = 'false ||' },
        @{ Name = 'pub-raw-bom'; File = 'FormalPublication.fs'; Old = '(bytes.Length >= 3 && bytes[0] = 0xEFuy && bytes[1] = 0xBBuy && bytes[2] = 0xBFuy)'; New = 'false' },
        @{ Name = 'pub-identity-scan'; File = 'FormalPublication.fs'; Old = 'let check bytes = try inspectPublic home user bytes = Public with _ -> false'; New = 'let check (_: byte array) = true' },
        @{ Name = 'pub-identity-raw'; File = 'FormalPublication.fs'; Old = 'not (isNull text) && check (Encoding.UTF8.GetBytes text)'; New = 'not (isNull text)' },
        @{ Name = 'pub-identity-json'; File = 'FormalPublication.fs'; Old = '&& check (json (fun writer -> writer.WriteStartArray(); writer.WriteStringValue text; writer.WriteEndArray())))'; New = ')' },
        @{ Name = 'pub-scan-hold-first'; File = 'FormalPublication.fs'; Old = 'if List.contains Hold results then Hold'; New = 'if false then Hold' },
        @{ Name = 'pub-stop-both'; File = 'FormalPublication.fs'; Old = 'if privateFound then PrivateEvidence'; New = 'if privateFound && not cleanup then PrivateEvidence' },
        @{ Name = 'pub-stop-cleanup-first'; File = 'FormalPublication.fs'; Old = 'elif fixedChanged then FixedInputChanged'; New = 'if fixedChanged then FixedInputChanged' },
        @{ Name = 'pub-canonical'; File = 'FormalPublication.fs'; Old = '| [ StopReason.CleanupUnconfirmed; PrivateEvidence ] | [ FixedInputChanged; PrivateEvidence ] -> true'; New = '| [ _; _ ] -> true' },
        @{ Name = 'pub-v3-schema'; File = 'FormalPublication.fs'; Old = 'if reasons.Length = 1 then stopSchemaV1 else stopSchemaV3'; New = 'stopSchemaV1' },
        @{ Name = 'pub-parse-roundtrip'; File = 'FormalPublication.fs'; Old = 'canonicalReasons reasons && stopRecordBytes planId runId reasons stopped = bytes'; New = 'canonicalReasons reasons' },
        @{ Name = 'pub-run-unchecked'; File = 'FormalRun.fs'; Old = 'if privacy = Hold then Withheld(run, OutputUnchecked) else'; New = 'if false then Withheld(run, OutputUnchecked) else' },
        @{ Name = 'pub-run-both'; File = 'FormalRun.fs'; Old = 'publishStop (stopReasons true false privateFound)'; New = 'publishStop (stopReasons true false false)' },
        @{ Name = 'pub-run-fixed-failure'; File = 'FormalRun.fs'; Old = 'with _ -> Error()) with'; New = 'with _ -> Ok None) with' },
        @{ Name = 'pub-run-private-stop'; File = 'FormalRun.fs'; Old = 'if fixedChanged || privateFound then'; New = 'if fixedChanged then' },
        @{ Name = 'pub-run-isolation-vocabulary'; File = 'FormalRun.fs'; Old = '| "unchanged" | "changed" as value -> value'; New = '| value -> value' },
        @{ Name = 'pub-run-file-scan'; File = 'FormalRun.fs'; Old = '| results when List.contains Private results -> publishStop [ PrivateEvidence ]'; New = '| results when false -> publishStop [ PrivateEvidence ]' },
        @{ Name = 'pub-run-samples-durable'; File = 'FormalRun.fs'; Old = 'sampleBytes)) <> Durable then ResultUnpublished run'; New = 'sampleBytes)) = Failed then ResultUnpublished run' },
        @{ Name = 'pub-run-evidence-durable'; File = 'FormalRun.fs'; Old = 'evidenceBytes)) <> Durable then ResultUnpublished run'; New = 'evidenceBytes)) = Failed then ResultUnpublished run' },
        @{ Name = 'pub-recover-canonical'; File = 'FormalRun.fs'; Old = 'elif not automatic.IsEmpty && not (canonicalReasons automatic) then Error EvidenceConflict'; New = 'elif false then Error EvidenceConflict' },
        @{ Name = 'pub-recover-primary'; File = 'FormalRun.fs'; Old = 'let primary = List.tryHead automatic'; New = 'let primary = List.tryLast automatic' },
        @{ Name = 'pub-identity-gate'; File = 'FormalRun.fs'; Old = 'elif not (try identityPublic'; New = 'elif false && not (try identityPublic' },
        @{ Name = 'pub-identity-run'; File = 'FormalRun.fs'; Old = '[ request.PlanId; request.RunId; request.Cache ] @'; New = '[ request.PlanId; request.Cache ] @' },
        @{ Name = 'pub-identity-groups'; File = 'FormalRun.fs'; Old = '@ request.Groups @ publisher.Metrics)'; New = '@ publisher.Metrics)' },
        @{ Name = 'pub-identity-metrics'; File = 'FormalRun.fs'; Old = '@ request.Groups @ publisher.Metrics)'; New = '@ request.Groups)' },
        @{ Name = 'pub-stop-scan'; File = 'FormalRun.fs'; Old = '| Some bytes when (try inspectPublic publisher.Home publisher.User bytes with _ -> Hold) <> Public ->'; New = '| Some bytes when false ->' },
        @{ Name = 'pub-halted-recheck'; File = 'FormalRun.fs'; Old = 'if privacy = Public && (match run.Stop with Some(PrivacyHalted _) -> true | _ -> false) then'; New = 'if false then' },
        @{ Name = 'pub-halted-finish'; File = 'FormalRun.fs'; Old = '| None | Some(Stop.CleanupUnconfirmed _) | Some(PrivacyHalted _) -> finish'; New = '| None | Some(Stop.CleanupUnconfirmed _) -> finish' },
        @{ Name = 'pub-group-check'; File = 'FormalRun.fs'; Old = 'let groupPublic outcome = scanStreams publisher.Home publisher.User [ outcome ] = Public'; New = 'let groupPublic (_: Outcome) = true' },
        @{ Name = 'pub-attempt-group-halt'; File = 'FormalAttempt.fs'; Old = 'elif not (try groupPublic outcome with _ -> false) then'; New = 'elif false then' },
        @{ Name = 'pub-run-publish-order'; File = 'FormalRun.fs'; Old = 'publish (fun () -> publisher.Results.PublishSamples(request.Cache, request.Attempt, sampleBytes))'; New = 'publish (fun () -> publisher.Results.PublishEvidence(request.Cache, request.Attempt, evidenceBytes) |> ignore; publisher.Results.PublishSamples(request.Cache, request.Attempt, sampleBytes))' },
        @{ Name = 'pub-adapter-stderr'; File = 'CollectionAdapter.fs'; Old = '| Some out, Some err -> Complete(out, err)'; New = '| Some out, _ -> Complete(out, [||])' },
        @{ Name = 'pub-adapter-raw'; File = 'CollectionAdapter.fs'; Old = 'with Streams = raw }'; New = 'with Streams = NoStreams }' },
        @{ Name = 'pub-evidence-private-cleanup'; File = 'FormalEvidence.fs'; Old = 'elif List.contains Private results then Private'; New = 'elif List.contains Private results then (if cleanupUnconfirmed then Hold else Private)' }
        @{ Name = 'store-run-id'; File = 'FileAttemptStore.fs'; Old = 'validRun runId &&'; New = 'true &&' }
        @{ Name = 'store-run-prefix'; File = 'FileAttemptStore.fs'; Old = 'runId.StartsWith("formal-", StringComparison.Ordinal)'; New = 'true' }
        @{ Name = 'store-run-null'; File = 'FileAttemptStore.fs'; Old = 'not (String.IsNullOrWhiteSpace runId)'; New = 'true'; Evidence = 'Assert\.Null\(\) Failure' }
        @{ Name = 'store-run-length'; File = 'FileAttemptStore.fs'; Old = 'runId.Length <= 128'; New = 'true' }
        @{ Name = 'store-run-colon'; File = 'FileAttemptStore.fs'; Old = "runId.Contains(':') || "; New = '' }
        @{ Name = 'store-run-backslash'; File = 'FileAttemptStore.fs'; Old = "runId.Contains('\\') || "; New = '' }
        @{ Name = 'store-run-slash'; File = 'FileAttemptStore.fs'; Old = " || runId.Contains('/')"; New = '' }
        @{ Name = 'store-blocked'; File = 'FileAttemptStore.fs'; Old = 'not blocked &&'; New = 'true &&' }
        @{ Name = 'store-pending'; File = 'FileAttemptStore.fs'; Old = '(Directory.EnumerateFileSystemEntries(dir, ".pending-*") |> Seq.isEmpty)'; New = 'true' }
        @{ Name = 'store-directory'; File = 'FileAttemptStore.fs'; Old = 'Directory.Exists(dir) &&'; New = 'true ||' }
        @{ Name = 'store-attempt-cache'; File = 'FileAttemptStore.fs'; Old = '(cache = "cold" || cache = "warm")'; New = 'true' }
        @{ Name = 'store-attempt-low'; File = 'FileAttemptStore.fs'; Old = 'attempt >= 0 &&'; New = 'true &&' }
        @{ Name = 'store-attempt-high'; File = 'FileAttemptStore.fs'; Old = 'attempt <= 9999'; New = 'true' }
        @{ Name = 'store-root'; File = 'FileAttemptStore.fs'; Old = 'String.IsNullOrWhiteSpace root || not (validAttempt cache number)'; New = 'not (validAttempt cache number)'; Evidence = 'Assert\.Null\(\) Failure' }
        @{ Name = 'store-identity'; File = 'FileAttemptStore.fs'; Old = 'requested <> runId ||'; New = 'false ||' }
        @{ Name = 'store-fence'; File = 'FileAttemptStore.fs'; Old = 'if result <> Durable then blocked <- true'; New = '()' }
        @{ Name = 'store-write-ready'; File = 'FileAttemptStore.fs'; Old = 'if not (ready ()) then Failed'; New = 'if false then Failed' }
        @{ Name = 'store-stop-ready'; File = 'FileAttemptStore.fs'; Old = 'requested <> runId || not (ready ())'; New = 'requested <> runId' }
        @{ Name = 'store-publish-exception'; File = 'FileAttemptStore.fs'; Old = 'try publish directory name bytes with _ -> Uncertain'; New = 'try publish directory name bytes with _ -> Failed' }
        @{ Name = 'store-stop-exists'; File = 'FileAttemptStore.fs'; Old = 'String.Equals(Path.GetFileName(path), "run.stopped.json", StringComparison.OrdinalIgnoreCase)'; New = 'false' }
        @{ Name = 'store-stop-case'; File = 'FileAttemptStore.fs'; Old = 'StringComparison.OrdinalIgnoreCase'; New = 'StringComparison.Ordinal' }
        @{ Name = 'barrier-name'; File = 'FileBarrierLedger.fs'; Old = 'if Path.GetFileName(path) <> name record.Sequence then'; New = 'if false then' }
        @{ Name = 'barrier-uncertain'; File = 'FileBarrierLedger.fs'; Old = '| _ -> blocked <- true; Uncertain'; New = '| _ -> blocked <- true; Durable' }
        @{ Name = 'barrier-resolved-without-active'; File = 'CleanupBarrier.fs'; Old = '| _, Resolved(token, _) when active.Contains token ->'; New = '| _, Resolved(token, _) ->' }
        @{ Name = 'barrier-duplicate-token'; File = 'CleanupBarrier.fs'; Old = '| _, Active item when not (seen.Contains item.Token) ->'; New = '| _, Active item ->' }
        @{ Name = 'barrier-sequence'; File = 'CleanupBarrier.fs'; Old = 'record.Sequence <> int64 index || '; New = '' }
        @{ Name = 'barrier-previous-hash'; File = 'CleanupBarrier.fs'; Old = 'record.PreviousHash <> previous || '; New = '' }
        @{ Name = 'barrier-anchor-head'; File = 'CleanupBarrier.fs'; Old = ' || a.Hash <> previous'; New = '' }
        @{ Name = 'barrier-prepare'; File = 'FileBarrierLedger.fs'; Old = 'if not (anchor.Prepare(operation)) then blocked <- true; Uncertain'; New = 'if not (anchor.Prepare(operation)) then blocked <- true; Durable' }
        @{ Name = 'barrier-confirm'; File = 'FileBarrierLedger.fs'; Old = '| Durable when anchor.Confirm(operation) ->'; New = '| Durable when (anchor.Confirm(operation) |> ignore; true) ->' }
        @{ Name = 'barrier-restart-fence'; File = 'FileBarrierLedger.fs'; Old = '| Some view when not view.HasOperations || view.Owner = Some generation ->'; New = '| Some view when true ->' }
        @{ Name = 'barrier-active-attempts-plan'; File = 'FileBarrierLedger.fs'; Old = 'a.PlanId = planId && '; New = '' }
        @{ Name = 'barrier-active-attempts-run'; File = 'FileBarrierLedger.fs'; Old = 'a.RunId = runId && '; New = '' }
        @{ Name = 'barrier-active-attempts-series'; File = 'FileBarrierLedger.fs'; Old = '&& a.Series = series '; New = '' }
        @{ Name = 'barrier-close-read-bound'; File = 'FileBarrierLedger.fs'; Old = 'if total > 16384 then failwith "file too large"'; New = 'if false then failwith "file too large"' }
        @{ Name = 'barrier-close-marker-name'; File = 'FileBarrierLedger.fs'; Old = '| true, id -> fileName = prefix + id.ToString("N")'; New = '| true, id -> true'; Evidence = $closeEvidence }
        @{ Name = 'barrier-close-earlier-content'; File = 'FileBarrierLedger.fs'; After = 'elif generationMarker ".barrier-generation-" fileName then'; Old = 'if readSmall path <> [| 1uy |] then failwith "invalid generation marker"'; New = '()'; Evidence = $closeEvidence }
        @{ Name = 'barrier-close-orphan'; File = 'FileBarrierLedger.fs'; Old = 'if not (previous.Contains marker) then failwith "closing file without marker"'; New = '()'; Evidence = $closeEvidence }
        @{ Name = 'barrier-close-head'; File = 'FileBarrierLedger.fs'; Old = ' when records |> List.exists (fun r -> closingBytes "barrier" (marker.Substring(".barrier-generation-".Length)) r.Sequence (recordHash r) = text)'; New = ''; Evidence = $closeEvidence }
        @{ Name = 'barrier-close-open'; File = 'FileBarrierLedger.fs'; Old = '| _ -> failwith "open or damaged generation"'; New = '| _ -> ()'; Evidence = $closeEvidence }
        @{ Name = 'barrier-close-generation'; File = 'FileBarrierLedger.fs'; Old = 'closingBytes "barrier" (marker.Substring(".barrier-generation-".Length)) r.Sequence'; New = 'closingBytes "barrier" ((Encoding.ASCII.GetString text).Split('' '')[2]) r.Sequence'; Evidence = $closeEvidence }
        @{ Name = 'barrier-close-format'; File = 'FileBarrierLedger.fs'; Old = 'sprintf "gh164-generation-closed-v1 %s %s %d %s\n" kind generation sequence hash'; New = 'sprintf "gh164-generation-closed-v1 %s %s %d %s" kind generation sequence hash'; Evidence = $closeEvidence }
        @{ Name = 'barrier-close-blocked'; File = 'FileBarrierLedger.fs'; After = 'member _.Close()'; Old = 'if blocked then false'; New = 'if false then false'; Evidence = $closeEvidence }
        @{ Name = 'barrier-close-unmarked'; File = 'FileBarrierLedger.fs'; After = 'member _.Close()'; Old = 'elif not marked then'; New = 'elif false then'; Evidence = $closeEvidence }
        @{ Name = 'barrier-close-read'; File = 'FileBarrierLedger.fs'; After = 'let current = read ()'; Old = '| _ -> false'; New = '| _ -> true'; Evidence = $closeEvidence }
        @{ Name = 'barrier-close-after'; File = 'FileBarrierLedger.fs'; After = 'let current = read ()'; Old = 'blocked <- true'; New = '()'; Evidence = $closeEvidence }
        @{ Name = 'barrier-close-publish'; File = 'FileBarrierLedger.fs'; Old = 'publish directory closedName (closingBytes "barrier" (generation.ToString("N")) state.Sequence state.Hash) = Durable'; New = 'true'; Evidence = $closeEvidence }
        @{ Name = 'registry-owner'; File = 'FileRootRegistry.fs'; Old = '(not view.HasOperations || view.Owner = Some generation)'; New = 'true' }
        @{ Name = 'registry-process-restart'; File = 'FileRootRegistry.fs'; Old = 'static let processGeneration = Guid.NewGuid()'; New = 'static let processGeneration = Guid.Parse("11111111-1111-1111-1111-111111111111")'; Evidence = 'RESULT accepted' }
        @{ Name = 'registry-crash-test-head'; File = 'FileRootRegistryTests.fs'; TestFile = $true; OptIn = $true; Old = 'saved = { op.Expected with Pending = true } && '; New = ''; Evidence = 'registry exited at before-confirm: System.Exception: registration failed' }
        @{ Name = 'registry-crash-test-owner'; File = 'FileRootRegistryTests.fs'; TestFile = $true; OptIn = $true; Old = 'owner = op.Generation && '; New = ''; Evidence = 'registry exited at before-confirm: System.Exception: registration failed' }
        @{ Name = 'registry-crash-test-operation'; File = 'FileRootRegistryTests.fs'; TestFile = $true; OptIn = $true; Old = 'prepared = op"'; New = 'true"'; Evidence = 'registry exited at before-confirm: System.Exception: registration failed' }
        @{ Name = 'registry-owner-consistency'; File = 'FileRootRegistry.fs'; Old = 'view.HasOperations = view.Owner.IsSome && '; New = '' }
        @{ Name = 'registry-marker-presence'; File = 'FileRootRegistry.fs'; Old = 'if markers.Length <> (if view.HasOperations then 1 else 0) then'; New = 'if false then'; Evidence = 'missing' }
        @{ Name = 'registry-marker-content'; File = 'FileRootRegistry.fs'; Old = 'if markers.Length = 1 && (FileInfo(markers[0]).Length <> 1L || File.ReadAllBytes(markers[0]) <> [| 1uy |]) then'; New = 'if false then'; Evidence = 'changed' }
        @{ Name = 'registry-entry-count'; File = 'FileRootRegistry.fs'; Old = 'if int64 (entries.Length - markers.Length - earlier.Length - closings.Length) <> head.Sequence + 1L then'; New = 'if false then'; Evidence = 'pending' }
        @{ Name = 'registry-initial-record'; File = 'FileRootRegistry.fs'; Old = 'if FileInfo(genesisPath).Length <> int64 genesisBytes.Length || File.ReadAllBytes(genesisPath) <> genesisBytes then'; New = 'if false then'; Evidence = 'genesis' }
        @{ Name = 'registry-previous-hash'; File = 'FileRootRegistry.fs'; Old = 'record.PreviousHash <> previous || '; New = '' }
        @{ Name = 'registry-anchor-head'; File = 'FileRootRegistry.fs'; Old = 'head.Hash = previous && identitiesMatch'; New = 'identitiesMatch'; Evidence = 'head' }
        @{ Name = 'registry-identity'; File = 'FileRootRegistry.fs'; Old = 'observation.Identity = root.Identity && observation.Ancestors = root.Ancestors'; New = 'true' }
        @{ Name = 'registry-windows-share'; File = 'FileRootRegistry.fs'; Old = 'openDirectory(current, 0x80000000u, 1u'; New = 'openDirectory(current, 0x80u, 3u' }
        @{ Name = 'registry-shortname'; File = 'FileRootRegistry.fs'; Old = ' && String.Equals(buffer.ToString().TrimEnd(''\\''), path.TrimEnd(''\\''), StringComparison.OrdinalIgnoreCase)'; New = '' }
        @{ Name = 'registry-real-publisher'; File = 'FileRootRegistry.fs'; Old = 'Store(directory, anchor, observeWindows, MeasurementHost.FilePublication.Publish, repositoryRoot = repositoryRoot, protectContents = protection)'; New = 'Store(directory, anchor, observeWindows, (fun _ _ _ -> Failed), repositoryRoot = repositoryRoot, protectContents = protection)' }
        @{ Name = 'registry-content-protection'; File = 'FileRootRegistry.fs'; Old = 'match protectContents full with'; New = 'match Some { new IDisposable with member _.Dispose() = () } with' }
        @{ Name = 'registry-null-protection'; File = 'FileRootRegistry.fs'; Old = '| Some protection when not (isNull protection) ->'; New = '| Some protection ->' }
        @{ Name = 'registry-overlap'; File = 'FileRootRegistry.fs'; Old = ' || (roots |> List.exists (overlaps root))'; New = '' }
        @{ Name = 'registry-identifiers'; File = 'FileRootRegistry.fs'; Old = 'textValid root.Plan && textValid root.Run && '; New = '' }
        @{ Name = 'registry-empty-root'; File = 'FileRootRegistry.fs'; Old = ' || not (Directory.EnumerateFileSystemEntries(full) |> Seq.isEmpty)'; New = '' }
        @{ Name = 'registry-path-escape'; File = 'FileRootRegistry.fs'; Old = 'not (path.Split([| ''/''; ''\\'' |]) |> Array.exists (fun part -> part = ".." || (part <> "." && (part.EndsWith(".") || part.EndsWith(" ")))))'; New = 'true' }
        @{ Name = 'registry-path-ambiguous'; File = 'FileRootRegistry.fs'; Old = ' || (part <> "." && (part.EndsWith(".") || part.EndsWith(" ")))'; New = ''; Old2 = "not (longSpellingMatches (absolute.Replace('/', '\\')))"; New2 = 'false' }
        @{ Name = 'registry-relative-root'; File = 'FileRootRegistry.fs'; Old = 'Path.GetFullPath(path, repositoryRoot.Value)'; New = 'Path.GetFullPath(path)' }
        @{ Name = 'registry-use-identity'; File = 'FileRootRegistry.fs'; Old = 'root.Plan = plan && root.Run = run && '; New = '' }
        @{ Name = 'registry-prepare'; File = 'FileRootRegistry.fs'; Old = 'elif not (anchor.Prepare(operation)) then block(); false'; New = 'elif (anchor.Prepare(operation) |> ignore; false) then block(); false' }
        @{ Name = 'registry-confirm'; File = 'FileRootRegistry.fs'; Old = 'elif not (anchor.Confirm(operation)) then block(); false'; New = 'elif (anchor.Confirm(operation) |> ignore; false) then block(); false' }
        @{ Name = 'registry-readback'; File = 'FileRootRegistry.fs'; Old = '| None -> block(); false'; New = '| None -> block(); true' }
        @{ Name = 'registry-uncertain'; File = 'FileRootRegistry.fs'; Old = 'elif publish directory (name next.Sequence) bytes <> Durable then'; New = 'elif publish directory (name next.Sequence) bytes = Failed then' }
        @{ Name = 'registry-close-earlier-content'; File = 'FileRootRegistry.fs'; Old = 'if FileInfo(marker).Length <> 1L || File.ReadAllBytes(marker) <> [| 1uy |] then failwith "invalid marker"'; New = '()'; Evidence = $closeEvidence }
        @{ Name = 'registry-close-orphan'; File = 'FileRootRegistry.fs'; Old = 'if not (File.Exists(closing.Substring(0, closing.Length - ".closed".Length))) then failwith "closing file without marker"'; New = '()'; Evidence = $closeEvidence }
        @{ Name = 'registry-close-open'; File = 'FileRootRegistry.fs'; Old = 'if not (File.Exists(marker + ".closed")) then failwith "open generation"'; New = '()'; Evidence = $closeEvidence }
        @{ Name = 'registry-close-head'; File = 'FileRootRegistry.fs'; Old = 'if not (heads |> Seq.exists (fun (sequence, value) -> MeasurementHost.FileBarrierLedger.closingBytes "registry" closingGeneration sequence value = text)) then failwith "damaged closing file"'; New = '()'; Evidence = $closeEvidence }
        @{ Name = 'registry-close-generation'; File = 'FileRootRegistry.fs'; Old = 'closingBytes "registry" closingGeneration sequence value'; New = 'closingBytes "registry" ((System.Text.Encoding.ASCII.GetString text).Split('' '')[2]) sequence value'; Evidence = $closeEvidence }
        @{ Name = 'registry-close-blocked'; File = 'FileRootRegistry.fs'; After = 'member _.Close()'; Old = 'if blocked || failedDirectories.ContainsKey directoryKey then false'; New = 'if false then false'; Evidence = $closeEvidence }
        @{ Name = 'registry-close-unmarked'; File = 'FileRootRegistry.fs'; After = 'member _.Close()'; Old = 'elif not marked then'; New = 'elif false then'; Evidence = $closeEvidence }
        @{ Name = 'registry-close-read'; File = 'FileRootRegistry.fs'; After = 'member _.Close()'; Old = '| _ -> block(); false'; New = '| _ -> true'; Evidence = $closeEvidence }
        @{ Name = 'registry-close-after'; File = 'FileRootRegistry.fs'; After = 'let closed = publish'; Old = 'blocked <- true'; New = '()'; Evidence = $closeEvidence }
        @{ Name = 'registry-close-publish'; File = 'FileRootRegistry.fs'; Old = 'let closed = publish directory closedName'; New = 'let closed = true || publish directory closedName'; Evidence = $closeEvidence }
        @{ Name = 'store-intent-directory'; File = 'FilePublication.fs'; Old = 'if not (syncDirectory directory) then Failed'; New = 'if false then Failed' }
        @{ Name = 'store-payload-directory'; File = 'FilePublication.fs'; Old = 'elif not (syncDirectory directory) then Uncertain'; New = 'elif false then Uncertain' }
        # Unit 13 offline audit. Every name starts with anchor-audit- so the AnchorAuditTests filter runs it.
        @{ Name = 'anchor-audit-checkpoint-missing'; File = 'AnchorAudit.fs'; Old = 'if input.Checkpoints.IsEmpty then "checkpoint-missing"'; New = 'if false then "checkpoint-missing"' }
        @{ Name = 'anchor-audit-checkpoint-signature'; File = 'AnchorAudit.fs'; Old = 'not (verifyCheckpointForKey keys.ObserverKeyId keys.Observer (encodeCheckpoint saved.Record) saved.Signature) then "checkpoint-signature"'; New = 'false then "checkpoint-signature"' }
        @{ Name = 'anchor-audit-checkpoint-contained'; File = 'AnchorAudit.fs'; Old = 'elif not (contains view.Heads { Sequence = saved.Record.Sequence; Hash = saved.Record.Hash }) then "checkpoint-not-contained"'; New = 'elif false then "checkpoint-not-contained"' }
        @{ Name = 'anchor-audit-chain-signature'; File = 'AnchorAudit.fs'; Old = 'if not (chainCheckpointValid keys saved) || saved.Head.KeyId <> keys.ObserverKeyId then "chain-checkpoint-signature"'; New = 'if false then "chain-checkpoint-signature"' }
        @{ Name = 'anchor-audit-chain-contained'; File = 'AnchorAudit.fs'; Old = 'if not (contains heads { Sequence = saved.Head.Sequence; Hash = saved.Head.Hash }) then "chain-checkpoint-not-contained"'; New = 'if false then "chain-checkpoint-not-contained"' }
        @{ Name = 'anchor-audit-chain-longest'; File = 'AnchorAudit.fs'; Old = 'List.sortByDescending (fun c -> c.Head.Sequence)'; New = 'List.sortBy (fun c -> c.Head.Sequence)' }
        @{ Name = 'anchor-audit-anchor-signature'; File = 'AnchorAudit.fs'; Old = 'verifyAnchorStateForKey keys.ServiceKeyId keys.Service input.ServiceAnchor input.ServiceAnchorSignature && '; New = '' }
        @{ Name = 'anchor-audit-anchor-value'; File = 'AnchorAudit.fs'; Old = ' && anchor = view.Anchor -> ()'; New = ' -> ()' }
        @{ Name = 'anchor-audit-host-binding'; File = 'AnchorAudit.fs'; Old = 'not (try binding.Binds(view.Anchor, host) with _ -> false)'; New = 'false' }
        @{ Name = 'anchor-audit-host-id'; File = 'AnchorAudit.fs'; Old = 'host.HostId <> input.Initial.HostId || '; New = '' }
        @{ Name = 'anchor-audit-default-binding'; File = 'AnchorAudit.fs'; Old = 'member _.Binds(_, _) = false'; New = 'member _.Binds(_, _) = true' }
        @{ Name = 'anchor-audit-input-distinct'; File = 'AnchorAudit.fs'; Old = '([ copy.DecisionLog; copy.Prepared; copy.Resolutions; copy.Trust ] |> List.distinct |> List.length) <> 4'; New = 'false' }
        @{ Name = 'anchor-audit-rotation-filter'; File = 'AnchorAudit.fs'; Old = '|> List.filter (fun step -> rotatesHostKey step.Before step.Event)'; New = '|> List.filter (fun _ -> false)' }
        @{ Name = 'anchor-audit-rotation-uncited'; File = 'AnchorAudit.fs'; Old = '| None -> [ "host-rotation-uncited" ]'; New = '| None -> []' }
        @{ Name = 'anchor-audit-rotation-revocation-fence'; File = 'AnchorAudit.fs'; Old = 'if not step.Before.OpenFences.IsEmpty then'; New = 'if false then' }
        @{ Name = 'anchor-audit-rotation-decision-fence'; File = 'AnchorAudit.fs'; Old = ' || (view.FencedAt |> Option.exists (fun at -> at <= cited.Log.Sequence))'; New = '' }
        @{ Name = 'anchor-audit-rotation-prepared'; File = 'AnchorAudit.fs'; Old = 'if not (contains view.PreparedHeads cited.Prepared) then "host-rotation-prepared"'; New = 'if false then "host-rotation-prepared"' }
        @{ Name = 'anchor-audit-rotation-unresolved'; File = 'AnchorAudit.fs'; Old = 'at <= cited.Prepared.Sequence && not (resolvedBefore.Contains id)'; New = 'false' }
        @{ Name = 'anchor-audit-rotation-before'; File = 'AnchorAudit.fs'; Old = 'List.filter (fun (at, _) -> at < step.Sequence)'; New = 'List.filter (fun _ -> true)' }
        @{ Name = 'anchor-audit-trust-skew'; File = 'KeyTrust.fs'; Old = 'serverAt >= 0L && abs (observedAt - serverAt) <= SkewMilliseconds'; New = 'true' }
        @{ Name = 'anchor-audit-trust-skew-replay'; File = 'KeyTrust.fs'; Old = 'cited event = entry && withinSkew observedAt serverAt &&'; New = 'cited event = entry &&' }
        @{ Name = 'anchor-audit-trust-cited-log'; File = 'KeyTrust.fs'; Old = '(cited |> Option.forall (fun c -> containsLog c.Log)) ->'; New = 'true ->' }
        @{ Name = 'anchor-audit-trust-write-cited'; File = 'KeyTrust.fs'; Old = 'when cited |> Option.forall (fun c -> not (isNull (box c)) && containsLog c.Log) ->'; New = '->' }
        @{ Name = 'anchor-audit-resolution-skew'; File = 'ObserverSigner.fs'; Old = 'bytes signature = entry && withinSkew observedAt serverAt &&'; New = 'bytes signature = entry &&' }
        @{ Name = 'anchor-audit-signer-cites'; File = 'ObserverSigner.fs'; Old = 'prepared.Mark(view.PreparedHead, ledger.Head.Sequence + 1L, ledger.Head.Hash) |> Option.map (fun marker -> Some { Log = snapshot.Head; Prepared = marker })'; New = 'Some None' }
        @{ Name = 'anchor-audit-signer-marks'; File = 'ObserverSigner.fs'; Old = 'prepared.Mark(view.PreparedHead, ledger.Head.Sequence + 1L, ledger.Head.Hash) |> Option.map (fun marker -> Some { Log = snapshot.Head; Prepared = marker })'; New = 'Some (Some { Log = snapshot.Head; Prepared = view.PreparedHead })' }
        @{ Name = 'anchor-audit-rotation-stale'; File = 'AnchorAudit.fs'; Old = 'elif view.PreparedMarkers.TryFind cited.Prepared.Sequence <> Some (step.Sequence, step.Before.Head.Hash) then'; New = 'elif false then' }
        @{ Name = 'anchor-audit-host-install'; File = 'AnchorAudit.fs'; Old = 'host.InstallId <> input.Initial.InstallId ||'; New = '' }
        @{ Name = 'anchor-audit-host-null'; File = 'AnchorAudit.fs'; Old = 'isNull (box host.Registry) || isNull (box host.Barrier) || '; New = '' }
        @{ Name = 'anchor-audit-fenced-generation'; File = 'ObserverSigner.fs'; Old = 'FencedAt = (if fenced then Some newHead.Sequence else snapshot.FencedAt) }'; New = 'FencedAt = snapshot.FencedAt }' }
        @{ Name = 'anchor-audit-fenced-entry'; File = 'ObserverSigner.fs'; Old = 'LastRegistration = None; FencedAt = Some newHead.Sequence }'; New = 'LastRegistration = None }' }
        # Unit 14: the real initial chain and automatic initialization.
        @{ Name = 'auto-init-consumed-expiry'; File = 'KeyTrust.fs'; Old = 'p.IssuedAt <= observedAt && observedAt + SkewMilliseconds < p.ExpiresAt && '; New = '' }
        @{ Name = 'auto-init-consumed-token'; File = 'KeyTrust.fs'; Old = 'present token && token <> r.Token && '; New = 'present token && ' }
        @{ Name = 'auto-init-proof-lifetime'; File = 'AnchorRecord.fs'; Old = ' || p.ExpiresAt - p.IssuedAt > ProofLifetimeMilliseconds then None'; New = ' then None' }
        @{ Name = 'auto-init-bootstrap-consumer'; File = 'ObserverSigner.fs'; Old = 'ledger.Consumption |> Option.exists (fun c -> c.RunnerToken = record.OperationId) && ledger.BootstrapCompleted.IsNone && activeGenesis next'; New = 'activeGenesis next' }
        @{ Name = 'auto-init-bootstrap-genesis'; File = 'ObserverSigner.fs'; Old = 'ledger.BootstrapCompleted.IsNone && activeGenesis next'; New = 'ledger.BootstrapCompleted.IsNone' }
        @{ Name = 'auto-init-still-virgin'; File = 'ObserverSigner.fs'; Old = 'virgin && snapshot.Anchor = initial && snapshot.Gate.Decided.IsEmpty'; New = 'virgin' }
        @{ Name = 'auto-init-audit-token'; File = 'AnchorAudit.fs'; Old = 'if r.OperationId <> consumption.RunnerToken then "bootstrap-token"'; New = 'if false then "bootstrap-token"' }
        @{ Name = 'auto-init-completion-hash'; File = 'KeyTrust.fs'; Old = 'anchorHash = active.Hash && guard = c.Proof.GuardIdentity ->'; New = 'guard = c.Proof.GuardIdentity ->' }
        @{ Name = 'auto-init-completion-guard'; File = 'KeyTrust.fs'; Old = 'anchorHash = active.Hash && guard = c.Proof.GuardIdentity ->'; New = 'anchorHash = active.Hash ->' }
        @{ Name = 'auto-init-expiry-margin'; File = 'KeyTrust.fs'; Old = 'observedAt + SkewMilliseconds < p.ExpiresAt'; New = 'observedAt < p.ExpiresAt' }
        @{ Name = 'auto-init-guard-identity'; File = 'AutoInitialization.fs'; Old = 'elif proof.GuardIdentity <> d.Guard.Value.IdentityText then Refused "guard-identity"'; New = 'elif false then Refused "guard-identity"' }
        @{ Name = 'auto-init-reservation-guard'; File = 'AutoInitialization.fs'; Old = 'elif not (File.Exists(Path.Combine(d.Directory, BootstrapGuard.FileName))) then RestoreRequired "reservation-without-guard"'; New = 'elif false then RestoreRequired "reservation-without-guard"' }
        @{ Name = 'auto-init-local-complete'; File = 'AutoInitialization.fs'; Old = '&& localComplete d then Refused'; New = '&& localPresent d then Refused' }
        @{ Name = 'auto-init-installer-prefix'; File = 'InstallerTool.fs'; Old = ' || not (keyId.StartsWith(TestKeyPrefix, StringComparison.Ordinal))'; New = '' }
        @{ Name = 'auto-init-installer-flag'; File = 'InstallerTool.fs'; Old = ' && Environment.GetEnvironmentVariable("GH164_INSTALLER_TEST_SIGNING") = "1"'; New = '' }
        @{ Name = 'auto-init-guard-share'; File = 'BootstrapGuard.fs'; Old = 'GenericRead ||| GenericWrite ||| Delete, 0u, 0n, CreateNew'; New = 'GenericRead ||| GenericWrite ||| Delete, 7u, 0n, CreateNew' }
        @{ Name = 'auto-init-guard-create-new'; File = 'BootstrapGuard.fs'; Old = 'Delete, 0u, 0n, CreateNew, OpenReparsePoint'; New = 'Delete, 0u, 0n, 4u, OpenReparsePoint' }
        @{ Name = 'auto-init-consumption-restore'; File = 'AutoInitialization.fs'; Old = 'if ledger.Consumption.IsSome then'; New = 'if false then' }
        @{ Name = 'auto-init-local-present'; File = 'AutoInitialization.fs'; Old = 'elif localPresent d then RestoreRequired "local-state-present"'; New = 'elif false then RestoreRequired "local-state-present"' }
        @{ Name = 'auto-init-guard-match'; File = 'AutoInitialization.fs'; Old = 'elif not (d.Guard |> Option.exists (fun guard -> guard.Matches())) then Refused "guard"'; New = 'elif d.Guard.IsNone then Refused "guard"' }
        @{ Name = 'auto-init-guard-removal'; File = 'AutoInitialization.fs'; Old = 'if removal <> BootstrapGuard.Confirmed then stop "guard-removal"'; New = 'if false then stop "guard-removal"' }
        @{ Name = 'auto-init-audit-incomplete'; File = 'AnchorAudit.fs'; Old = '| Some _ when view.Ledger.BootstrapCompleted.IsNone -> "bootstrap-incomplete"'; New = '| Some _ when false -> "bootstrap-incomplete"' }
        @{ Name = 'host-transport-reply-mode'; File = 'HostTransport.fs'; Old = 'reply.Mode = mode && '; New = '' }
        @{ Name = 'store-intent-cleanup'; File = 'FilePublication.fs'; Old = 'File.Delete(intent)'; New = '()' }
        # Item 192, remaining list item 9, decision 1: the host settings file and its hash in the host evidence record.
        @{ Name = 'host-settings-max'; File = 'HostSettings.fs'; Old = 'if isNull bytes || bytes.Length > MaxBytes then None'; New = 'if isNull bytes then None' }
        @{ Name = 'host-settings-strict'; File = 'HostSettings.fs'; Old = 'UTF8Encoding(false, true)'; New = 'UTF8Encoding(false, false)' }
        @{ Name = 'host-settings-key-count'; File = 'HostSettings.fs'; Old = 'if properties.Length <> keys.Length then None else'; New = '' }
        @{ Name = 'host-settings-schema'; File = 'HostSettings.fs'; Old = 'if text "schema" <> Schema then None'; New = 'if false then None' }
        @{ Name = 'host-settings-local-management'; File = 'HostSettings.fs'; Old = 'elif not (localPath settings.ManagementDirectory && localPath settings.HostEvidence) then None'; New = 'elif not (localPath settings.HostEvidence) then None' }
        @{ Name = 'host-settings-local-evidence'; File = 'HostSettings.fs'; Old = 'elif not (localPath settings.ManagementDirectory && localPath settings.HostEvidence) then None'; New = 'elif not (localPath settings.ManagementDirectory) then None' }
        @{ Name = 'host-settings-evidence-inside'; File = 'HostSettings.fs'; Old = 'elif inside settings.ManagementDirectory settings.HostEvidence then None'; New = 'elif false then None' }
        @{ Name = 'host-settings-version-service'; File = 'HostSettings.fs'; Old = 'elif not (version.IsMatch settings.ServiceVersion && version.IsMatch settings.ObserverVersion) then None'; New = 'elif not (version.IsMatch settings.ObserverVersion) then None' }
        @{ Name = 'host-settings-version-observer'; File = 'HostSettings.fs'; Old = 'elif not (version.IsMatch settings.ServiceVersion && version.IsMatch settings.ObserverVersion) then None'; New = 'elif not (version.IsMatch settings.ServiceVersion) then None' }
        @{ Name = 'host-settings-version-length'; File = 'HostSettings.fs'; Old = '[A-Za-z0-9._+-]{0,127}'; New = '[A-Za-z0-9._+-]{0,128}' }
        @{ Name = 'host-settings-version-first'; File = 'HostSettings.fs'; Old = '@"\A[A-Za-z0-9][A-Za-z0-9._+-]{0,127}\z"'; New = '@"\A[A-Za-z0-9._+-]{1,128}\z"' }
        @{ Name = 'host-settings-path-length'; File = 'HostSettings.fs'; Old = 'value.Length < 260'; New = 'value.Length < 261' }
        @{ Name = 'host-settings-path-drive'; File = 'HostSettings.fs'; Old = 'Char.IsAsciiLetter value[0] && '; New = '' }
        @{ Name = 'host-settings-path-colon'; File = 'HostSettings.fs'; Old = "value[1] = ':' && "; New = '' }
        @{ Name = 'host-settings-path-separator'; File = 'HostSettings.fs'; Old = " && value[2] = '\\'"; New = '' }
        @{ Name = 'host-settings-name-end'; File = 'HostSettings.fs'; Old = '|?*. ]\z"'; New = '|?*]\z"' }
        @{ Name = 'host-settings-name-chars'; File = 'HostSettings.fs'; Old = 'CONOUT\$) *(?:\.|\z))[^\x00-\x1f<>:""/\\|?*]*'; New = 'CONOUT\$) *(?:\.|\z)).*' }
        @{ Name = 'host-settings-inside-equal'; File = 'HostSettings.fs'; Old = 'String.Equals(path, directory, StringComparison.OrdinalIgnoreCase) ||'; New = '' }
        @{ Name = 'host-settings-inside-case'; File = 'HostSettings.fs'; Old = 'path.StartsWith(directory.TrimEnd(''\\'') + "\\", StringComparison.OrdinalIgnoreCase)'; New = 'path.StartsWith(directory.TrimEnd(''\\'') + "\\", StringComparison.Ordinal)' }
        @{ Name = 'host-settings-inside-separator'; File = 'HostSettings.fs'; Old = 'path.StartsWith(directory.TrimEnd(''\\'') + "\\",'; New = 'path.StartsWith(directory,' }
        @{ Name = 'host-settings-read-hash'; File = 'FormalLock.fs'; Old = 'MeasurementHost.HostSettings.hash bytes)'; New = 'MeasurementHost.HostSettings.hash [||])' }
        @{ Name = 'host-settings-source-observe'; File = 'FormalLock.fs'; Old = 'member _.Observe() = observeSettings trusted settingsPath'; New = 'member _.Observe() = observeSettings trusted settingsPath |> Option.map (fun o -> { o with HostSettings = MeasurementHost.HostSettings.hash [||] })'; Evidence = 'Assert\.\w+\(\) Failure|host evidence does not qualify this host' }
        @{ Name = 'host-settings-command-trusted'; File = 'HostQualificationTool.fs'; Old = 'commandWith MeasurementHost.WindowsAclVerification.administratorSids name args'; New = 'commandWith (MeasurementHost.WindowsAclVerification.administratorSids |> Set.add (System.Security.Principal.WindowsIdentity.GetCurrent().User.Value)) name args' }
        @{ Name = 'host-settings-command-json'; File = 'HostQualificationTool.fs'; Old = '"hostSettings", o.HostSettings; '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|KeyNotFoundException' }
        @{ Name = 'host-settings-canonical'; File = 'HostQualificationTool.fs'; Old = 'HostSettings = text root "hostSettings"'; New = 'HostSettings = String.replicate 64 "0"' }
        @{ Name = 'host-settings-record-hash'; File = 'AnchorRecord.fs'; Old = 'elif not (isSha256 r.HostSettings) then None'; New = 'elif false then None' }
        @{ Name = 'host-settings-record-field'; File = 'AnchorRecord.fs'; Old = '"hostSettings", Text r.HostSettings; '; New = '' }
        @{ Name = 'host-settings-scope'; File = 'AnchorRecord.fs'; Old = 'let HostScopeVersion = "gh164-host-scope-v2"'; New = 'let HostScopeVersion = "gh164-host-scope-v1"' }
        @{ Name = 'host-settings-observe-hash'; File = 'HostQualification.fs'; Old = "elif isNull settings || settings.Length <> 64 || not (settings |> Seq.forall (fun c -> Char.IsAsciiDigit c || (c >= 'a' && c <= 'f'))) then None else"; New = 'else' }
        @{ Name = 'host-settings-observe-field'; File = 'HostQualification.fs'; Old = 'HostSettings = settings; Build = assemblyBuild ()'; New = 'HostSettings = String.replicate 64 "0"; Build = assemblyBuild ()' }
        # Review of #318: the management directory judged by file identity, reserved device names and the explicit BOM check.
        @{ Name = 'host-settings-read-outside-settings'; File = 'FormalLock.fs'; Old = '| Some management when outside management path && outside management s.HostEvidence &&'; New = '| Some management when outside management s.HostEvidence &&' }
        @{ Name = 'host-settings-read-outside-evidence'; File = 'FormalLock.fs'; Old = '| Some management when outside management path && outside management s.HostEvidence &&'; New = '| Some management when outside management path &&' }
        # Delta review of #318: the record file side of the identity comparison, kept only by holding its ancestors.
        @{ Name = 'host-settings-read-evidence-identity'; File = 'FormalLock.fs'; Old = '| Some management when outside management path && outside management s.HostEvidence &&'; New = '| Some management when outside management path && (match MeasurementHost.WindowsPathObservation.holdAncestors s.HostEvidence with Some held -> (held :> IDisposable).Dispose(); true | None -> false) &&' }
        @{ Name = 'host-settings-read-identity'; File = 'FormalLock.fs'; Old = '            | Some identity -> identity <> directory'; New = '            | Some identity -> true' }
        # A directory whose handle gives no file identity is not made by these tests; NTFS gives every directory one.
        @{ Name = 'host-settings-read-no-identity'; File = 'FormalLock.fs'; Old = '            | None -> false)'; New = '            | None -> true)'; Equivalent = $true }
        @{ Name = 'host-settings-read-hold'; File = 'FormalLock.fs'; Old = '            | None -> false)
    | None -> false'; New = '            | None -> false)
    | None -> true' }
        @{ Name = 'host-settings-device-names'; File = 'HostSettings.fs'; Old = '@"\A(?!(?i:CON|PRN|AUX|NUL|COM[0-9\u00B9\u00B2\u00B3]|LPT[0-9\u00B9\u00B2\u00B3]|CONIN\$|CONOUT\$) *(?:\.|\z))'; New = '@"\A' }
        @{ Name = 'host-settings-device-case'; File = 'HostSettings.fs'; Old = '(?!(?i:CON|'; New = '(?!(?:CON|' }
        @{ Name = 'host-settings-device-extension'; File = 'HostSettings.fs'; Old = 'CONOUT\$) *(?:\.|\z))'; New = 'CONOUT\$)\z)' }
        @{ Name = 'host-settings-device-prefix'; File = 'HostSettings.fs'; Old = 'CONOUT\$) *(?:\.|\z))'; New = 'CONOUT\$))' }
        # The JSON reader refuses the U+FEFF a byte order mark decodes to, so no test tells this check apart.
        @{ Name = 'host-settings-bom'; File = 'HostSettings.fs'; Old = 'elif bytes.Length >= 3 && bytes[0] = 0xEFuy && bytes[1] = 0xBBuy && bytes[2] = 0xBFuy then None else'; New = 'else'; Equivalent = $true }
        # Item 192 decision 2: the host key rules over a fake store. The Windows store adapter is searched only for an unused thumbprint.
        @{ Name = 'host-settings-thumbprint'; File = 'HostSettings.fs'; Old = 'elif not (MeasurementHost.HostKey.thumbprint settings.HostKeyThumbprint) then None'; New = 'elif false then None' }
        # Decision 3: the service and observer endpoints.
        @{ Name = 'host-settings-address'; File = 'HostSettings.fs'; Old = 'elif not (privateAddress settings.Service.Address) then None'; New = 'elif false then None' }
        @{ Name = 'host-settings-address-canonical'; File = 'HostSettings.fs'; Old = 'Net.IPAddress.TryParse(value, &parsed) && parsed.ToString() = value &&'; New = 'Net.IPAddress.TryParse(value, &parsed) &&' }
        @{ Name = 'host-settings-address-10'; File = 'HostSettings.fs'; Old = 'bytes[0] = 10uy || '; New = '' }
        @{ Name = 'host-settings-address-172'; File = 'HostSettings.fs'; Old = '(bytes[1] &&& 0xF0uy) = 16uy'; New = 'bytes[1] >= 16uy' }
        @{ Name = 'host-settings-address-192'; File = 'HostSettings.fs'; Old = 'bytes[0] = 192uy && bytes[1] = 168uy'; New = 'bytes[0] = 192uy' }
        @{ Name = 'host-settings-address-ula'; File = 'HostSettings.fs'; Old = '(bytes[0] &&& 0xFEuy) = 0xFCuy'; New = 'bytes[0] = 0xFDuy' }
        @{ Name = 'host-settings-address-v6'; File = 'HostSettings.fs'; Old = 'parsed.ScopeId = 0L && (bytes[0] &&& 0xFEuy) = 0xFCuy'; New = 'parsed.ScopeId = 0L' }
        @{ Name = 'host-settings-address-scope'; File = 'HostSettings.fs'; Old = 'parsed.ScopeId = 0L && '; New = '' }
        @{ Name = 'host-settings-port'; File = 'HostSettings.fs'; Old = '|| not (portText.IsMatch port) ||'; New = '||' }
        @{ Name = 'host-settings-port-max'; File = 'HostSettings.fs'; Old = ') > 65535 then None'; New = ') > 99999 then None' }
        @{ Name = 'host-settings-port-value'; File = 'HostSettings.fs'; Old = 'Service = { settings.Service with Port = Int32.Parse('; New = 'Service = { settings.Service with Port = 1 + Int32.Parse(' }
        @{ Name = 'host-settings-server-name'; File = 'HostSettings.fs'; Old = 'elif not (serverName settings.Service.ServerName) then None'; New = 'elif false then None' }
        @{ Name = 'host-settings-server-length'; File = 'HostSettings.fs'; Old = 'value.Length <= 253 && hostName.IsMatch value'; New = 'hostName.IsMatch value' }
        @{ Name = 'host-settings-server-label'; File = 'HostSettings.fs'; Old = '[a-z0-9-]{0,61}'; New = '[a-z0-9-]{0,62}' }
        @{ Name = 'host-settings-server-case'; File = 'HostSettings.fs'; Old = '(?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.'; New = '(?:[a-z0-9-]{0,61}[a-z0-9])?(?i:\.' }
        @{ Name = 'host-settings-server-ip'; File = 'HostSettings.fs'; Old = '&& not (Net.IPAddress.TryParse(value, &parsed)) &&'; New = '&&' }
        @{ Name = 'host-settings-server-digits'; File = 'HostSettings.fs'; Old = 'not (value.Substring(value.LastIndexOf ''.'' + 1) |> Seq.forall Char.IsAsciiDigit)'; New = 'true' }
        @{ Name = 'host-settings-hash-form'; File = 'HostSettings.fs'; Old = 'List.forall (fun h -> not (isNull h) && sha256Text.IsMatch h)'; New = 'List.forall (fun h -> not (isNull h))' }
        @{ Name = 'host-settings-hash-service-ca'; File = 'HostSettings.fs'; Old = '[ settings.Service.CaSha256; settings.Service.KeySha256;'; New = '[ settings.Service.KeySha256;' }
        @{ Name = 'host-settings-hash-service-key'; File = 'HostSettings.fs'; Old = 'settings.Service.CaSha256; settings.Service.KeySha256; settings.Observer.ReadCaSha256 ]'; New = 'settings.Service.CaSha256; settings.Observer.ReadCaSha256 ]' }
        @{ Name = 'host-settings-hash-observer'; File = 'HostSettings.fs'; Old = 'settings.Service.KeySha256; settings.Observer.ReadCaSha256 ]'; New = 'settings.Service.KeySha256 ]' }
        @{ Name = 'host-settings-hash-mapping'; File = 'HostSettings.fs'; Old = 'CaSha256 = text "serviceCaSha256"'; New = 'CaSha256 = text "serviceKeySha256"' }
        @{ Name = 'host-settings-url'; File = 'HostSettings.fs'; Old = 'elif not (readUrl settings.Observer.ReadUrl) then None'; New = 'elif false then None' }
        @{ Name = 'host-settings-url-blank'; File = 'HostSettings.fs'; Old = 'not (String.IsNullOrWhiteSpace value) && value = value.Trim() &&'; New = 'value = value.Trim() &&' }
        @{ Name = 'host-settings-url-trim'; File = 'HostSettings.fs'; Old = 'value = value.Trim() && value.Length <= MaxUrlLength'; New = 'value.Length <= MaxUrlLength' }
        @{ Name = 'host-settings-url-length'; File = 'HostSettings.fs'; Old = 'value.Length <= MaxUrlLength && '; New = '' }
        @{ Name = 'host-settings-url-control'; File = 'HostSettings.fs'; Old = ' && not (value |> Seq.exists Char.IsControl)'; New = '' }
        @{ Name = 'host-settings-local-source'; File = 'HostSettings.fs'; Old = '[ local.SourceRoot; local.OutputRoot ] @ executables |> List.forall localPath'; New = '[ local.OutputRoot ] @ executables |> List.forall localPath' }
        @{ Name = 'host-settings-local-output'; File = 'HostSettings.fs'; Old = '[ local.SourceRoot; local.OutputRoot ] @ executables |> List.forall localPath'; New = '[ local.SourceRoot ] @ executables |> List.forall localPath' }
        @{ Name = 'host-settings-local-executables'; File = 'HostSettings.fs'; Old = '[ local.SourceRoot; local.OutputRoot ] @ executables |> List.forall localPath'; New = '[ local.SourceRoot; local.OutputRoot ] |> List.forall localPath' }
        @{ Name = 'host-settings-local-node'; File = 'HostSettings.fs'; Old = 'let executables = [ local.Node; '; New = 'let executables = [ ' }
        @{ Name = 'host-settings-local-collector'; File = 'HostSettings.fs'; Old = 'local.Collector; local.Browser;'; New = 'local.Browser;' }
        @{ Name = 'host-settings-local-browser'; File = 'HostSettings.fs'; Old = 'local.Collector; local.Browser; local.BrowserDll;'; New = 'local.Collector; local.BrowserDll;' }
        @{ Name = 'host-settings-local-browser-dll'; File = 'HostSettings.fs'; Old = 'local.BrowserDll; local.Playwright ]'; New = 'local.Playwright ]' }
        @{ Name = 'host-settings-local-playwright'; File = 'HostSettings.fs'; Old = 'local.BrowserDll; local.Playwright ]'; New = 'local.BrowserDll ]' }
        @{ Name = 'host-settings-local-mapping'; File = 'HostSettings.fs'; Old = 'Browser = text "browserPath"'; New = 'Browser = text "browserDllPath"' }
        @{ Name = 'host-settings-apart-output-management'; File = 'HostSettings.fs'; Old = 'not (apart local.OutputRoot settings.ManagementDirectory && '; New = 'not (' }
        @{ Name = 'host-settings-apart-source-management'; File = 'HostSettings.fs'; Old = '&& apart local.SourceRoot settings.ManagementDirectory && '; New = '&& ' }
        @{ Name = 'host-settings-apart-source-output'; File = 'HostSettings.fs'; Old = ' && apart local.SourceRoot local.OutputRoot) then None'; New = ') then None' }
        @{ Name = 'host-settings-apart-inner'; File = 'HostSettings.fs'; Old = 'not (inside a b) && not (inside b a)'; New = 'not (inside a b)' }
        @{ Name = 'host-settings-apart-outer'; File = 'HostSettings.fs'; Old = 'not (inside a b) && not (inside b a)'; New = 'not (inside b a)' }
        @{ Name = 'host-settings-evidence-output'; File = 'HostSettings.fs'; Old = 'elif not (apart local.OutputRoot settings.HostEvidence) then None'; New = 'elif false then None' }
        @{ Name = 'host-settings-executable-output'; File = 'HostSettings.fs'; Old = 'not (apart local.OutputRoot path) || '; New = '' }
        @{ Name = 'host-settings-executable-management'; File = 'HostSettings.fs'; Old = ' || not (apart settings.ManagementDirectory path) ||'; New = ' ||' }
        @{ Name = 'host-settings-executable-source'; File = 'HostSettings.fs'; Old = ' || inside path local.SourceRoot) then None'; New = ') then None' }
        @{ Name = 'host-settings-path-hidden'; File = 'HostSettings.fs'; Old = 'not (value.EnumerateRunes() |> Seq.exists hidden) &&'; New = '' }
        @{ Name = 'host-settings-hidden-format'; File = 'HostSettings.fs'; Old = '| Globalization.UnicodeCategory.Format | '; New = '| ' }
        @{ Name = 'host-settings-hidden-separator'; File = 'HostSettings.fs'; Old = ' | Globalization.UnicodeCategory.LineSeparator | Globalization.UnicodeCategory.ParagraphSeparator'; New = '' }
        @{ Name = 'host-settings-hidden-control'; File = 'HostSettings.fs'; Old = '    Text.Rune.IsControl r ||'; New = '    false ||' }
        @{ Name = 'host-settings-name-trailing-space'; File = 'HostSettings.fs'; Old = ' && not (Char.IsWhiteSpace n[n.Length - 1])'; New = '' }
        @{ Name = 'host-settings-read-output'; File = 'FormalLock.fs'; Old = 'not (MeasurementHost.HostSettings.inside s.Local.OutputRoot (Path.GetFullPath path))'; New = 'true' }
        @{ Name = 'host-settings-id-output-management'; File = 'FormalLock.fs'; Old = 'management <> output && management <> source'; New = 'management <> source' }
        @{ Name = 'host-settings-id-source-management'; File = 'FormalLock.fs'; Old = 'management <> output && management <> source && output <> source'; New = 'management <> output && output <> source' }
        @{ Name = 'host-settings-id-output-source'; File = 'FormalLock.fs'; Old = 'management <> source && output <> source &&'; New = 'management <> source &&' }
        @{ Name = 'host-settings-id-management-in-output'; File = 'FormalLock.fs'; Old = 'outside output s.ManagementDirectory && '; New = '' }
        @{ Name = 'host-settings-id-output-in-management'; File = 'FormalLock.fs'; Old = '&& outside management local.OutputRoot &&'; New = '&&' }
        @{ Name = 'host-settings-id-source-in-output'; File = 'FormalLock.fs'; Old = 'outside output local.SourceRoot && '; New = '' }
        @{ Name = 'host-settings-id-output-in-source'; File = 'FormalLock.fs'; Old = '&& outside source local.OutputRoot &&'; New = '&&' }
        @{ Name = 'host-settings-id-source-in-management'; File = 'FormalLock.fs'; Old = 'outside management local.SourceRoot && '; New = '' }
        @{ Name = 'host-settings-id-management-in-source'; File = 'FormalLock.fs'; Old = '&& outside source s.ManagementDirectory &&'; New = '&&' }
        @{ Name = 'host-settings-id-settings-in-output'; File = 'FormalLock.fs'; Old = 'outside output settingsPath && '; New = '' }
        @{ Name = 'host-settings-id-record-in-output'; File = 'FormalLock.fs'; Old = '&& outside output s.HostEvidence &&'; New = '&&' }
        @{ Name = 'host-settings-id-executable-output'; File = 'FormalLock.fs'; Old = 'List.forall (fun path -> outside output path && outside management path)'; New = 'List.forall (fun path -> outside management path)' }
        @{ Name = 'host-settings-id-executable-management'; File = 'FormalLock.fs'; Old = 'List.forall (fun path -> outside output path && outside management path)'; New = 'List.forall (fun path -> outside output path)' }
        @{ Name = 'host-settings-hidden-fillers'; File = 'HostSettings.fs'; Old = ' || List.contains r.Value [ 0x115F; 0x1160; 0x3164; 0xFFA0; 0x2800 ]'; New = '' }
        @{ Name = 'host-settings-id-named'; File = 'FormalLock.fs'; Old = '|> List.forall named) &&'; New = '|> List.forall (fun _ -> true)) &&' }
        @{ Name = 'host-settings-id-named-dirs'; File = 'FormalLock.fs'; Old = '([ s.ManagementDirectory; local.OutputRoot; local.SourceRoot ] @'; New = '([] @' }
        @{ Name = 'host-settings-id-named-files'; File = 'FormalLock.fs'; Old = '|> List.map Path.GetDirectoryName)'; New = '|> List.map Path.GetDirectoryName |> List.filter (fun _ -> false))' }
        @{ Name = 'host-settings-id-named-case'; File = 'FormalLock.fs'; Old = 'String.Equals(final.TrimEnd(''\\''), path.TrimEnd(''\\''), StringComparison.OrdinalIgnoreCase)'; New = 'String.Equals(final.TrimEnd(''\\''), path.TrimEnd(''\\''), StringComparison.Ordinal)' }
        @{ Name = 'host-settings-id-named-final'; File = 'FormalLock.fs'; Old = '| Some final -> String.Equals('; New = '| Some final -> true || String.Equals(' }
        @{ Name = 'host-key-thumbprint-case'; File = 'HostKey.fs'; Old = '@"\A[0-9A-F]{40}\z"'; New = '@"\A[0-9A-Fa-f]{40}\z"' }
        @{ Name = 'host-key-thumbprint-length'; File = 'HostKey.fs'; Old = '@"\A[0-9A-F]{40}\z"'; New = '@"\A[0-9A-F]{39,41}\z"' }
        @{ Name = 'host-key-count'; File = 'HostKey.fs'; Old = '| [ facts ] when'; New = '| facts :: _ when' }
        @{ Name = 'host-key-thumbprint-match'; File = 'HostKey.fs'; Old = 'certificate.Thumbprint = value && '; New = '' }
        @{ Name = 'host-key-private'; File = 'HostKey.fs'; Old = 'certificate.HasPrivateKey &&'; New = '' }
        @{ Name = 'host-key-curve'; File = 'HostKey.fs'; Old = 'key.ExportParameters(false).Curve.Oid.Value = p256'; New = 'true' }
        @{ Name = 'host-key-p256'; File = 'HostKey.fs'; Old = 'p256Key certificate &&'; New = '' }
        @{ Name = 'host-key-usage'; File = 'HostKey.fs'; Old = 'oid.Value = ClientAuthentication'; New = 'true' }
        @{ Name = 'host-key-algorithm'; File = 'HostKey.fs'; Old = 'facts.AlgorithmGroup = "ECDSA" &&'; New = '' }
        @{ Name = 'host-key-size'; File = 'HostKey.fs'; Old = 'facts.KeySize = 256 && '; New = '' }
        @{ Name = 'host-key-export'; File = 'HostKey.fs'; Old = 'facts.ExportPolicy = 0 && '; New = '' }
        @{ Name = 'host-key-access'; File = 'HostKey.fs'; Old = 'accessFits runner facts && '; New = '' }
        @{ Name = 'host-key-provider'; File = 'HostKey.fs'; Old = 'accessFits runner facts && providerFits store facts &&'; New = 'accessFits runner facts &&' }
        @{ Name = 'host-key-software'; File = 'HostKey.fs'; Old = 'store.TpmP256() = Some false'; New = 'store.TpmP256() <> Some true' }
        @{ Name = 'host-key-tpm'; File = 'HostKey.fs'; Old = 'facts.Provider = TpmProvider || '; New = '' }
        @{ Name = 'host-key-hash'; File = 'HostKey.fs'; Old = 'PublicKeyHash = publicKeyHash facts.Certificate'; New = 'PublicKeyHash = ""' }
        @{ Name = 'host-key-runner'; File = 'HostKey.fs'; Old = 'not (String.IsNullOrEmpty runner) &&'; New = 'true &&' }
        @{ Name = 'host-key-owner'; File = 'HostKey.fs'; Old = 'administrators.Contains facts.Owner && '; New = '' }
        @{ Name = 'host-key-dacl'; File = 'HostKey.fs'; Old = 'facts.DaclPresent && '; New = '' }
        @{ Name = 'host-key-kind'; File = 'HostKey.fs'; Old = '(a.Kind = 0uy || a.Kind = 1uy) &&'; New = '' }
        @{ Name = 'host-key-deny'; File = 'HostKey.fs'; Old = '(a.Kind = 1uy || (a.Flags'; New = '((a.Flags' }
        @{ Name = 'host-key-inherit-only'; File = 'HostKey.fs'; Old = '(a.Flags &&& 0x08uy) <> 0uy || '; New = '' }
        @{ Name = 'host-key-administrator-entry'; File = 'HostKey.fs'; Old = 'administrators.Contains a.Sid || '; New = '' }
        @{ Name = 'host-key-runner-entry'; File = 'HostKey.fs'; Old = 'a.Sid = runner && '; New = '' }
        @{ Name = 'host-key-administrators'; File = 'HostKey.fs'; Old = 'set [ "S-1-5-32-544"; "S-1-5-18" ]'; New = 'set [ "S-1-5-32-544" ]' }
        @{ Name = 'host-key-public-match'; File = 'HostKey.fs'; Old = 'facts.Key.ExportSubjectPublicKeyInfo() = facts.Certificate.PublicKey.ExportSubjectPublicKeyInfo() ->'; New = 'true ->' }
        @{ Name = 'host-key-runner-rights'; File = 'HostKey.fs'; Old = '(a.Mask &&& ~~~runnerRights) = 0u'; New = 'true' }
        @{ Name = 'host-key-rights-extra'; File = 'HostKey.fs'; Old = '0x1u ||| 0x8u ||| 0x20u ||| 0x80u'; New = '0x1u ||| 0x8u ||| 0x20u ||| 0x80u ||| 0x200u' }
        @{ Name = 'host-key-rights-missing'; File = 'HostKey.fs'; Old = '0x1u ||| 0x8u ||| 0x20u ||| 0x80u'; New = '0x1u ||| 0x8u ||| 0x20u' }
        @{ Name = 'host-key-valid-before'; File = 'HostKey.fs'; Old = 'certificate.NotBefore.ToUniversalTime() <= now && '; New = '' }
        @{ Name = 'host-key-valid-after'; File = 'HostKey.fs'; Old = 'now <= certificate.NotAfter.ToUniversalTime() && '; New = '' }
        @{ Name = 'host-key-key-usage'; File = 'HostKey.fs'; Old = 'usage.KeyUsages.HasFlag X509KeyUsageFlags.DigitalSignature'; New = 'true' }
        @{ Name = 'host-key-key-usage-absent'; File = 'HostKey.fs'; Old = '     | None -> true)'; New = '     | None -> false)' }
        @{ Name = 'host-key-open-current'; File = 'HostKey.fs'; Old = 'current <> runner || '; New = '' }
        @{ Name = 'host-key-open-runner'; File = 'HostKey.fs'; Old = 'String.IsNullOrEmpty runner || current <> runner'; New = 'current <> runner' }
        @{ Name = 'host-key-release'; File = 'HostKey.fs'; Old = '                | _ -> release facts'; New = '                | _ -> ()' }
        @{ Name = 'host-key-release-kept'; File = 'HostKey.fs'; Old = '| Some key when not (isNull (box facts)) && Object.ReferenceEquals(facts.Key, key.Key) && Object.ReferenceEquals(facts.Certificate, key.Certificate) -> ()'; New = '| Some key when false -> ()' }
        @{ Name = 'host-key-dispose'; File = 'HostKey.fs'; Old = '            this.Key.Dispose()
            this.Certificate.Dispose()'; New = '            this.Certificate.Dispose()' }
        @{ Name = 'host-key-tpm-open'; File = 'HostKey.fs'; Old = 'if opened <> 0 then (if missing.Contains opened || opened = 0xC0000225 then Some false else None)'; New = 'if opened <> 0 then Some false' }
        @{ Name = 'host-key-tpm-not-found'; File = 'HostKey.fs'; Old = 'missing.Contains opened || opened = 0xC0000225'; New = 'missing.Contains opened' }
        @{ Name = 'host-key-tpm-not-found-algorithm'; File = 'HostKey.fs'; Old = 'elif missing.Contains algorithm then Some false'; New = 'elif missing.Contains algorithm || algorithm = 0xC0000225 then Some false' }
        @{ Name = 'host-key-machine-current'; File = 'HostKey.fs'; Old = 'openWith store DateTime.UtcNow identity.User.Value runner value'; New = 'openWith store DateTime.UtcNow runner runner value' }
        @{ Name = 'host-key-tpm-missing'; File = 'HostKey.fs'; Old = 'set [ 0x80090013; 0x8009001E; 0x80090035; 0x8028400F ]'; New = 'set [ 0x80090013; 0x8009001E; 0x80090035 ]' }
        @{ Name = 'host-key-tpm-success'; File = 'HostKey.fs'; Old = 'elif algorithm = 0 then Some true'; New = 'elif algorithm = 0 then Some false' }
        @{ Name = 'host-key-tpm-bad-algorithm'; File = 'HostKey.fs'; Old = 'algorithm = 0x80090029 || algorithm = 0x80090008'; New = 'algorithm = 0x80090029' }
        @{ Name = 'host-key-tpm-algorithm-missing'; File = 'HostKey.fs'; Old = 'elif missing.Contains algorithm then Some false'; New = 'elif false then Some false' }
        @{ Name = 'host-key-tpm-unknown'; File = 'HostKey.fs'; Old = 'elif missing.Contains algorithm then Some false'; New = 'elif true then Some false' }
        @{ Name = 'host-key-descriptor-kind'; File = 'HostKey.fs'; Old = 'Kind = byte common.AceType; Mask = uint32 common.AccessMask; Flags = byte common.AceFlags'; New = 'Kind = byte common.AceFlags; Mask = uint32 common.AccessMask; Flags = byte common.AceType' }
        @{ Name = 'host-key-descriptor-null-dacl'; File = 'HostKey.fs'; Old = 'not (isNull descriptor.DiscretionaryAcl), aces'; New = 'true, aces' }
        @{ Name = 'host-key-descriptor-other'; File = 'HostKey.fs'; Old = '| _ -> yield { Sid = ""; Kind = 255uy'; New = '| _ -> yield { Sid = ""; Kind = 0uy' }
        @{ Name = 'host-key-descriptor-owner'; File = 'HostKey.fs'; Old = '(if isNull descriptor.Owner then "" else descriptor.Owner.Value)'; New = '""' }
        # Unit 15: host evidence records and the formal lock.
        @{ Name = 'host-qual-flags-passed'; File = 'AnchorRecord.fs'; Old = 'List.filter (fun i -> i.Passed && isSha256 i.Hash)'; New = 'List.filter (fun i -> isSha256 i.Hash)' }
        @{ Name = 'host-qual-flags-hash'; File = 'AnchorRecord.fs'; Old = 'List.filter (fun i -> i.Passed && isSha256 i.Hash)'; New = 'List.filter (fun i -> i.Passed)' }
        @{ Name = 'host-qual-flags-all'; File = 'AnchorRecord.fs'; Old = 'required |> List.forall passed.Contains'; New = 'required |> List.exists passed.Contains' }
        @{ Name = 'host-qual-scope'; File = 'AnchorRecord.fs'; Old = 'if r.ScopeVersion <> HostScopeVersion then None'; New = 'if false then None' }
        @{ Name = 'host-qual-known'; File = 'AnchorRecord.fs'; Old = 'elif not (List.forall known.Contains names && '; New = 'elif not (' }
        @{ Name = 'host-qual-ordered'; File = 'AnchorRecord.fs'; Old = ' && ordered names && '; New = ' && ' }
        @{ Name = 'host-qual-item-hash'; File = 'AnchorRecord.fs'; Old = ' && r.Evidence |> List.forall (fun i -> isSha256 i.Hash)) then None'; New = ') then None' }
        @{ Name = 'host-qual-claimed'; File = 'AnchorRecord.fs'; Old = 'elif r.Verified <> hostFlags r.Evidence then None'; New = 'elif false then None' }
        @{ Name = 'host-qual-trust-signature'; File = 'KeyTrust.fs'; Old = 'admits ledger && byApprover a.KeyId bytes signature then'; New = 'admits ledger then' }
        @{ Name = 'host-qual-trust-host'; File = 'KeyTrust.fs'; Old = 'a.HostId = ledger.HostId && a.InstallId = ledger.InstallId && admits ledger && byApprover'; New = 'a.InstallId = ledger.InstallId && admits ledger && byApprover' }
        @{ Name = 'host-qual-trust-install'; File = 'KeyTrust.fs'; Old = 'a.HostId = ledger.HostId && a.InstallId = ledger.InstallId && admits ledger && byApprover'; New = 'a.HostId = ledger.HostId && admits ledger && byApprover' }
        @{ Name = 'host-qual-trust-fence'; File = 'KeyTrust.fs'; Old = 'a.InstallId = ledger.InstallId && admits ledger && byApprover'; New = 'a.InstallId = ledger.InstallId && byApprover' }
        @{ Name = 'host-qual-trust-decode'; File = 'KeyTrust.fs'; Old = 'if decodeHostQualificationApproval bytes = Some a && a.HostId'; New = 'if a.HostId' }
        @{ Name = 'host-qual-approval-hash'; File = 'AnchorRecord.fs'; Old = 'if not (isSha256 a.EvidenceHash) || a.ScopeVersion'; New = 'if a.ScopeVersion' }
        @{ Name = 'host-qual-approval-scope'; File = 'AnchorRecord.fs'; Old = 'a.EvidenceHash) || a.ScopeVersion <> HostScopeVersion then None'; New = 'a.EvidenceHash) then None' }
        @{ Name = 'host-qual-admits'; File = 'HostQualification.fs'; Old = 'admits ledger && r.Verified = allFlags'; New = 'r.Verified = allFlags' }
        @{ Name = 'host-qual-all-flags'; File = 'HostQualification.fs'; Old = 'admits ledger && r.Verified = allFlags &&'; New = 'admits ledger &&' }
        @{ Name = 'host-qual-recorded'; File = 'HostQualification.fs'; Old = 'ledger.Qualifications.TryFind(hostEvidenceHash r) |> Option.exists (fun (_, keyId) -> keyId = r.KeyId) &&'; New = '' }
        @{ Name = 'host-qual-approval-key'; File = 'HostQualification.fs'; Old = 'Option.exists (fun (_, keyId) -> keyId = r.KeyId)'; New = 'Option.isSome' }
        @{ Name = 'host-qual-approver'; File = 'HostQualification.fs'; Old = 'verifyTrustedThrough ledger r.KeyId "approver" ledger.Head.Sequence bytes signature &&'; New = '' }
        @{ Name = 'host-qual-head'; File = 'HostQualification.fs'; Old = 'r.KeyId "approver" ledger.Head.Sequence bytes'; New = 'r.KeyId "approver" (fst ledger.Qualifications[hostEvidenceHash r]) bytes' }
        @{ Name = 'host-qual-observed'; File = 'HostQualification.fs'; Old = 'observationOf r = observed'; New = 'true' }
        @{ Name = 'host-qual-commit'; File = 'AnchorRecord.fs'; Old = 'elif not (isGitCommit r.SourceCommit && isSha256 r.Build'; New = 'elif not (isSha256 r.Build' }
        @{ Name = 'host-qual-build'; File = 'AnchorRecord.fs'; Old = 'isGitCommit r.SourceCommit && isSha256 r.Build && r.Evidence'; New = 'isGitCommit r.SourceCommit && r.Evidence' }
        @{ Name = 'host-qual-run'; File = 'AnchorRecord.fs'; Old = ' && r.Evidence |> List.forall (fun i -> isRunId i.Run)) then None'; New = ') then None' }
        @{ Name = 'host-qual-run-form'; File = 'AnchorRecord.fs'; Old = 'parsed.ToString("D") = value'; New = 'true' }
        @{ Name = 'host-qual-observe-build'; File = 'HostQualification.fs'; Old = 'Build = assemblyBuild () }'; New = 'Build = "" }' }
        @{ Name = 'host-qual-precheck'; File = 'FormalLock.fs'; Old = 'if isNull (box source) || not (qualifiedBy source ()) then raise'; New = 'if isNull (box source) then raise' }
        @{ Name = 'host-qual-recheck'; File = 'FormalLock.fs'; Old = '        if not (qualifiedBy source ()) then raise (NotSupportedException("host evidence does not qualify this host"))'; New = '' }
        @{ Name = 'host-qual-exception'; File = 'FormalLock.fs'; After = 'let private qualifiedBy'; Old = '    with _ -> false'; New = '    with _ -> reraise ()' }
        @{ Name = 'host-qual-sign-prefix'; File = 'HostQualificationTool.fs'; Old = ' || not (keyId.StartsWith(TestKeyPrefix, StringComparison.Ordinal))'; New = '' }
        @{ Name = 'host-qual-sign-env'; File = 'HostQualificationTool.fs'; Old = ' when Environment.GetEnvironmentVariable("GH164_HOST_EVIDENCE_TEST_SIGNING") = "1" ->'; New = ' ->' }
        @{ Name = 'host-qual-release'; File = 'FormalLock.fs'; Old = 'held.Dispose()'; New = '()'; After = 'let acquireFormal'; Evidence = 'a refusal left the OS lock held' }
        # Remaining list item 13: the signing tool checks every item against a TRX file beside the record.
        @{ Name = 'host-qual-trx-sign'; File = 'HostQualificationTool.fs'; Old = '| Some r when resultsMatch results r && '; New = '| Some r when ' }
        @{ Name = 'host-qual-trx-hash'; File = 'HostQualificationTool.fs'; Old = 'match byHash.TryFind item.Hash with'; New = 'match byHash |> Map.tryPick (fun _ t -> if t.Run = item.Run then Some t else None) with' }
        @{ Name = 'host-qual-trx-run'; File = 'HostQualificationTool.fs'; Old = '                t.Run = item.Run &&'; New = '                true &&' }
        @{ Name = 'host-qual-trx-passed'; File = 'HostQualificationTool.fs'; Old = '(not item.Passed || (t.Passed > 0 && '; New = '(not item.Passed || (' }
        @{ Name = 'host-qual-trx-failed'; File = 'HostQualificationTool.fs'; Old = 't.Passed > 0 && t.Failed = 0 && '; New = 't.Passed > 0 && ' }
        @{ Name = 'host-qual-trx-error'; File = 'HostQualificationTool.fs'; Old = ' && t.Error = 0'; New = '' }
        @{ Name = 'host-qual-trx-timeout'; File = 'HostQualificationTool.fs'; Old = ' && t.Timeout = 0'; New = '' }
        @{ Name = 'host-qual-trx-aborted'; File = 'HostQualificationTool.fs'; Old = ' && t.Aborted = 0 &&'; New = ' &&' }
        @{ Name = 'host-qual-trx-unreadable'; File = 'HostQualificationTool.fs'; Old = 'read |> Array.forall (fun (_, result) -> result.IsSome) &&'; New = '' }
        @{ Name = 'host-qual-trx-directory-reparse'; File = 'HostQualificationTool.fs'; Old = 'if directory.Attributes.HasFlag(FileAttributes.ReparsePoint) then false else'; New = '' }
        @{ Name = 'host-qual-trx-dtd'; File = 'HostQualificationTool.fs'; Old = 'DtdProcessing = Xml.DtdProcessing.Prohibit'; New = 'DtdProcessing = Xml.DtdProcessing.Ignore' }
        @{ Name = 'host-qual-trx-root'; File = 'HostQualificationTool.fs'; Old = 'root.LocalName <> "TestRun" || '; New = '' }
        @{ Name = 'host-qual-trx-namespace'; File = 'HostQualificationTool.fs'; Old = ' || root.NamespaceURI <> TrxNamespace'; New = '' }
        @{ Name = 'host-qual-trx-run-form'; File = 'HostQualificationTool.fs'; Old = ' || parsed.ToString("D") <> run'; New = '' }
        @{ Name = 'host-qual-trx-required'; File = 'HostQualificationTool.fs'; Old = 'if value = "" && not required then Some 0'; New = 'if value = "" then Some 0' }
        # Review of #309: a passed experiment item ran every test of its TRX file; a unit pass record may leave opt-in experiments not executed.
        @{ Name = 'host-qual-trx-experiment-not-executed'; File = 'HostQualificationTool.fs'; Old = 't.NotExecuted = 0 && t.Passed = t.Total'; New = 't.Passed = t.Total' }
        @{ Name = 'host-qual-trx-experiment-total'; File = 'HostQualificationTool.fs'; Old = 't.NotExecuted = 0 && t.Passed = t.Total'; New = 't.NotExecuted = 0' }
        @{ Name = 'host-qual-trx-unit-record'; File = 'HostQualificationTool.fs'; Old = '(unitRecord item.Name || ('; New = '((' }
        # Remaining list item 14: the host evidence file is an administrator-owned local setting and no directory on its path or the management directory's path is a reparse point.
        @{ Name = 'host-acl-owner'; File = 'WindowsAclVerification.fs'; Old = 'trusted.Contains owner && snapshot.Present &&'; New = 'snapshot.Present &&' }
        @{ Name = 'host-acl-present'; File = 'WindowsAclVerification.fs'; Old = 'trusted.Contains owner && snapshot.Present &&'; New = 'trusted.Contains owner &&' }
        @{ Name = 'host-acl-kind'; File = 'WindowsAclVerification.fs'; Old = '(a.Kind = 0uy || a.Kind = 1uy) && validSid a.Sid &&'; New = 'validSid a.Sid &&' }
        @{ Name = 'host-acl-sid'; File = 'WindowsAclVerification.fs'; Old = '(a.Kind = 0uy || a.Kind = 1uy) && validSid a.Sid &&'; New = '(a.Kind = 0uy || a.Kind = 1uy) &&' }
        @{ Name = 'host-acl-deny'; File = 'WindowsAclVerification.fs'; Old = '(a.Kind = 1uy || (a.Flags &&& 0x08uy)'; New = '((a.Flags &&& 0x08uy)' }
        @{ Name = 'host-acl-inherit-only'; File = 'WindowsAclVerification.fs'; Old = ' || (a.Flags &&& 0x08uy) <> 0uy'; New = '' }
        @{ Name = 'host-acl-write-mask'; File = 'WindowsAclVerification.fs'; Old = ' || (a.Mask &&& writeRights) = 0u'; New = '' }
        @{ Name = 'host-acl-trusted-writer'; File = 'WindowsAclVerification.fs'; Old = ' || trusted.Contains a.Sid))'; New = '))' }
        @{ Name = 'host-acl-right-delete-child'; File = 'WindowsAclVerification.fs'; Old = '0x10u ||| 0x40u ||| 0x100u'; New = '0x10u ||| 0x100u'; Evidence = 'was accepted|owner was not read|Assert\.\w+\(\) Failure' }
        @{ Name = 'host-acl-right-write-dac'; File = 'WindowsAclVerification.fs'; Old = '0x10000u ||| 0x40000u ||| 0x80000u'; New = '0x10000u ||| 0x80000u'; Evidence = 'was accepted|owner was not read|Assert\.\w+\(\) Failure' }
        @{ Name = 'host-acl-sids'; File = 'WindowsAclVerification.fs'; Old = 'set [ "S-1-5-32-544"; "S-1-5-18" ]'; New = 'set [ "S-1-5-32-544"; "S-1-5-18"; "S-1-1-0" ]' }
        @{ Name = 'host-acl-read-owner'; File = 'WindowsAclVerification.fs'; Old = 'readDescriptor handle 5u'; New = 'readDescriptor handle 4u'; Evidence = 'was accepted|owner was not read|Assert\.\w+\(\) Failure' }
        # The public constructor must not trust the current user; the trusted-owner override is internal and for tests.
        @{ Name = 'host-acl-public-trusted'; File = 'FormalLock.fs'; Old = 'FileQualificationSource(settingsPath, trust, MeasurementHost.WindowsAclVerification.administratorSids)'; New = 'FileQualificationSource(settingsPath, trust, MeasurementHost.WindowsAclVerification.administratorSids |> Set.add (System.Security.Principal.WindowsIdentity.GetCurrent().User.Value))' }
        # Review of #309: only the administrator constructor is public.
        @{ Name = 'host-acl-primary-internal'; File = 'FormalLock.fs'; Old = 'type FileQualificationSource internal ('; New = 'type FileQualificationSource (' }
        # A directory or a reparse point at the record path: opening a directory without backup semantics already fails, and a
        # file symbolic link needs a privilege or developer mode to create, so no test tells this check apart.
        @{ Name = 'host-acl-file-reparse'; File = 'FormalLock.fs'; Old = '| Some flags when flags &&& 0x10u = 0u && flags &&& 0x400u = 0u && owned held.Parent'; New = '| Some _ when owned held.Parent'; Equivalent = $true }
        @{ Name = 'host-acl-file-parent'; File = 'FormalLock.fs'; Old = ' && owned held.Parent && owned handle ->'; New = ' && owned handle ->' }
        @{ Name = 'host-acl-file-self'; File = 'FormalLock.fs'; Old = ' && owned held.Parent && owned handle ->'; New = ' && owned held.Parent ->' }
        @{ Name = 'host-acl-hold-reparse'; File = 'WindowsPathObservation.fs'; Old = '| Some flags when flags &&& 0x10u <> 0u && flags &&& 0x400u = 0u -> ()'; New = '| Some _ -> ()' }
        @{ Name = 'host-acl-hold-share'; File = 'WindowsPathObservation.fs'; Old = 'createFile(p, 0x00020081u, 3u,'; New = 'createFile(p, 0x00020081u, 7u,'; Evidence = 'was renamed|Assert\.\w+\(\) Failure' }
        @{ Name = 'host-acl-hold-list'; File = 'WindowsPathObservation.fs'; Old = 'createFile(p, 0x00020081u, 3u,'; New = 'createFile(p, 0x00020080u, 3u,'; Evidence = 'was renamed|Assert\.\w+\(\) Failure' }
        @{ Name = 'host-acl-observe-ancestors'; File = 'HostQualification.fs'; Old = 'match WindowsPathObservation.holdAncestors full with'; New = 'match Some (new WindowsPathObservation.HeldAncestors([])) with' }
        @{ Name = 'protected-boundary-guard-path'; File = 'ProtectedAnchorBoundary.fs'; Old = '             | Some held -> held.Matches() && observed.ManagementPath = held.IdentityText'; New = '             | Some held -> held.Matches()'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-guard-pending'; File = 'ProtectedAnchorBoundary.fs'; Old = 'not (File.Exists pending) && not (Directory.Exists pending)'; New = 'true'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-guard-share'; File = 'ProtectedAnchorBoundary.fs'; Old = 'ListDirectory ||| ReadAttributes, ShareReadWrite,'; New = 'ListDirectory ||| ReadAttributes, ShareAll,'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-guard-list'; File = 'ProtectedAnchorBoundary.fs'; Old = 'ListDirectory ||| ReadAttributes, ShareReadWrite,'; New = 'ReadAttributes, ShareReadWrite,'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-verify'; File = 'ProtectedAnchorBoundary.fs'; Old = 'let verify () = require (qualifiedAt d.Qualification guard)'; New = 'let verify () = ()'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-read'; File = 'ProtectedAnchorBoundary.fs'; Old = 'require (d.Anchor.Read() = Some request.Expected)'; New = 'require true'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-final-read'; File = 'ProtectedAnchorBoundary.fs'; Old = 'require (d.Anchor.Read() = Some request.Next)'; New = 'require true'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-prepare'; File = 'ProtectedAnchorBoundary.fs'; Old = 'require (d.Prepare request)'; New = 'd.Prepare request |> ignore'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-not-applied'; File = 'ProtectedAnchorBoundary.fs'; Old = 'require (d.Anchor.Decide request = Some Applied)'; New = 'require ((d.Anchor.Decide request).IsSome)'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-decision-signature'; File = 'ProtectedAnchorBoundary.fs'; Old = 'withPoint peers.ServicePublicKey (fun key -> verifyForKey peers.ServiceKeyId key (encode r) entry.Signature)'; New = 'true'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-completion-signature'; File = 'ProtectedAnchorBoundary.fs'; Old = 'withPoint peers.ServicePublicKey (fun key -> verifyCompletionForKey peers.ServiceKeyId key (encodeCompletion c) entry.CompletionSignature)'; New = 'true'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-proof-signature'; File = 'ProtectedAnchorBoundary.fs'; Old = 'withPoint peers.ObserverPublicKey (fun key -> verifyStorageProofForKey peers.ObserverKeyId key (encodeStorageProof p) stored.ProofSignature)'; New = 'true'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        # Remaining item 9 (unit 2b): the boundary checks the service and observer with public points from the trust chain.
        @{ Name = 'protected-boundary-decision-point'; File = 'ProtectedAnchorBoundary.fs'; Old = 'withPoint peers.ServicePublicKey (fun key -> verifyForKey'; New = 'withPoint peers.ObserverPublicKey (fun key -> verifyForKey'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-completion-point'; File = 'ProtectedAnchorBoundary.fs'; Old = 'withPoint peers.ServicePublicKey (fun key -> verifyCompletionForKey'; New = 'withPoint peers.ObserverPublicKey (fun key -> verifyCompletionForKey'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-proof-point'; File = 'ProtectedAnchorBoundary.fs'; Old = 'withPoint peers.ObserverPublicKey (fun key -> verifyStorageProofForKey'; New = 'withPoint peers.ServicePublicKey (fun key -> verifyStorageProofForKey'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'peer-keys-role'; File = 'ProtectedAnchorBoundary.fs'; Old = 'MeasurementHost.KeyTrust.keyValidThrough ledger serviceKeyId "service" ledger.Head.Sequence &&'; New = 'true &&' }
        @{ Name = 'peer-keys-observer-id'; File = 'ProtectedAnchorBoundary.fs'; Old = 'serviceKeyId <> ledger.ObserverKeyId && key.PublicKey'; New = 'key.PublicKey' }
        @{ Name = 'peer-keys-observer-point'; File = 'ProtectedAnchorBoundary.fs'; Old = 'key.PublicKey <> ledger.ObserverKey && point'; New = 'point' }
        @{ Name = 'peer-keys-service-point'; File = 'ProtectedAnchorBoundary.fs'; Old = '&& point key.PublicKey && point ledger.ObserverKey ->'; New = '&& point ledger.ObserverKey ->' }
        @{ Name = 'peer-keys-genesis-point'; File = 'ProtectedAnchorBoundary.fs'; Old = '&& point key.PublicKey && point ledger.ObserverKey ->'; New = '&& point key.PublicKey ->' }
        @{ Name = 'peer-keys-service-present'; File = 'ProtectedAnchorBoundary.fs'; Old = ' || not (present serviceKeyId) ||'; New = ' ||' }
        @{ Name = 'peer-keys-observer-present'; File = 'ProtectedAnchorBoundary.fs'; Old = ' || not (present ledger.ObserverKeyId) then None else'; New = ' then None else' }
        @{ Name = 'peer-keys-observer-value'; File = 'ProtectedAnchorBoundary.fs'; Old = 'Observer = ledger.ObserverKeyId; ObserverPoint = ledger.ObserverKey }'; New = 'Observer = ledger.ObserverKeyId; ObserverPoint = key.PublicKey }' }
        @{ Name = 'peer-keys-service-value'; File = 'ProtectedAnchorBoundary.fs'; Old = 'Some { Service = serviceKeyId; ServicePoint = key.PublicKey;'; New = 'Some { Service = serviceKeyId; ServicePoint = ledger.ObserverKey;' }
        @{ Name = 'protected-boundary-identity-expected'; File = 'ProtectedAnchorBoundary.fs'; Old = 'request.Expected.HostId = keys.HostId && request.Expected.InstallId = keys.InstallId &&'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-identity-next'; File = 'ProtectedAnchorBoundary.fs'; Old = 'request.Next.HostId = keys.HostId && request.Next.InstallId = keys.InstallId)'; New = 'true)'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-release'; File = 'ProtectedAnchorBoundary.fs'; Old = 'try held.Dispose() with _ -> releaseFailed <- true'; New = '()'; After = 'type FormalBoundary'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-sticky'; File = 'ProtectedAnchorBoundary.fs'; Old = 'if blocked || releaseFailed || result.IsNone then'; New = 'if blocked || releaseFailed then'; After = 'type FormalBoundary'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-decision-operation'; File = 'ProtectedAnchorBoundary.fs'; Old = 'r.OperationId = request.OperationId && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-decision-host'; File = 'ProtectedAnchorBoundary.fs'; Old = 'r.HostId = keys.HostId && r.InstallId'; New = 'r.InstallId'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-decision-install'; File = 'ProtectedAnchorBoundary.fs'; Old = 'r.InstallId = keys.InstallId &&'; New = 'true &&'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-decision-applied'; File = 'ProtectedAnchorBoundary.fs'; Old = 'r.Decision = "applied" && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-decision-expected'; File = 'ProtectedAnchorBoundary.fs'; Old = 'r.Expected = stateText request.Expected && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-decision-requested'; File = 'ProtectedAnchorBoundary.fs'; Old = 'r.Requested = stateText request.Next &&'; New = 'true &&'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-completion-operation'; File = 'ProtectedAnchorBoundary.fs'; Old = 'c.OperationId = decision.Record.OperationId && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-completion-host'; File = 'ProtectedAnchorBoundary.fs'; Old = 'c.HostId = keys.HostId && c.KeyId'; New = 'c.KeyId'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-completion-generation'; File = 'ProtectedAnchorBoundary.fs'; Old = 'c.ServiceGeneration = decision.Record.ServiceGeneration && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-proof-head'; File = 'ProtectedAnchorBoundary.fs'; Old = 'stored.Head = completion.Previous && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-proof-receipt'; File = 'ProtectedAnchorBoundary.fs'; Old = 'stored.Receipt = bytes && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-proof-receipt-signature'; File = 'ProtectedAnchorBoundary.fs'; Old = 'stored.ReceiptSignature = signature && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-proof-host'; File = 'ProtectedAnchorBoundary.fs'; Old = 'p.HostId = keys.HostId && p.OperationId'; New = 'p.OperationId'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-proof-operation'; File = 'ProtectedAnchorBoundary.fs'; Old = 'p.OperationId = decision.Record.OperationId && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-proof-receipt-hash'; File = 'ProtectedAnchorBoundary.fs'; Old = 'p.ReceiptHash = receiptEnvelopeHash bytes signature &&'; New = 'true &&'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-proof-decision-sequence'; File = 'ProtectedAnchorBoundary.fs'; Old = 'p.DecisionSequence = decision.Head.Sequence &&'; New = 'true &&'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-proof-generation'; File = 'ProtectedAnchorBoundary.fs'; Old = 'p.ServiceGeneration = decision.Record.ServiceGeneration && p.KeyId'; New = 'p.KeyId'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-verify-read'; File = 'ProtectedAnchorBoundary.fs'; After = 'require (d.Anchor.Read() = Some request.Expected)'; Old = 'verify ()'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-verify-prepare'; File = 'ProtectedAnchorBoundary.fs'; After = 'require (d.Prepare request)'; Old = 'verify ()'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-verify-decide'; File = 'ProtectedAnchorBoundary.fs'; After = 'require (d.Anchor.Decide request = Some Applied)'; Old = 'verify ()'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-verify-decision'; File = 'ProtectedAnchorBoundary.fs'; After = 'let decision = decision.Value'; Old = 'verify ()'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-verify-complete'; File = 'ProtectedAnchorBoundary.fs'; After = 'let completion = completion.Value'; Old = 'verify ()'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-verify-proof'; File = 'ProtectedAnchorBoundary.fs'; After = 'proofOf keys decision bytes signature completion entry))'; Old = 'verify ()'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-verify-final'; File = 'ProtectedAnchorBoundary.fs'; After = 'require (d.Anchor.Read() = Some request.Next)'; Old = 'verify ()'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-process-start'; Equivalent = $true; File = 'ProtectedAnchorBoundary.fs'; Old = 'if blocked || directoryFailed blockKeys then'; New = 'if blocked then'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-process-require'; File = 'ProtectedAnchorBoundary.fs'; Old = 'if blocked || directoryFailed blockKeys || not condition'; New = 'if blocked || not condition'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-process-fail'; File = 'ProtectedAnchorBoundary.fs'; After = 'result <- Some Applied'; Old = 'failDirectory blockKeys'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-process-key'; File = 'ProtectedAnchorBoundary.fs'; Old = 'else Path.TrimEndingDirectorySeparator(Path.GetFullPath directory)'; New = 'else directory'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-process-path-identity'; File = 'ProtectedAnchorBoundary.fs'; Old = '@ Option.toList (pathIdentityKey directory)'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-process-guard-identity'; File = 'ProtectedAnchorBoundary.fs'; Old = 'guard |> Option.iter (fun held -> blockKeys <- blockKeys @ [ identityKey held.IdentityText ])'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-resolved-key'; File = 'ProtectedAnchorBoundary.fs'; Old = 'Option.toList (resolvedKey directory) @ '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-resolved-unc'; File = 'ProtectedAnchorBoundary.fs'; Old = 'then path <- @"\\" + path.Substring 8'; New = 'then ()'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-resolved-share'; File = 'ProtectedAnchorBoundary.fs'; Old = 'path <- string parts[1].[0] + @":\" + String.Join(@"\", parts |> Array.skip 2)'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-resolved-final'; File = 'ProtectedAnchorBoundary.fs'; Old = 'MeasurementHost.WindowsPathObservation.finalPath handle'; New = 'Some existing'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-resolved-missing'; File = 'ProtectedAnchorBoundary.fs'; Old = 'List.fold (fun p part -> Path.Combine(p, part)) resolved missing'; New = 'resolved'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|left the lock held' }
        @{ Name = 'protected-boundary-resolved-required'; File = 'ProtectedAnchorBoundary.fs'; Old = 'require (resolved blockKeys)'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|was opened|read the qualification|left the lock held' }
        @{ Name = 'protected-boundary-resolved-session'; File = 'ProtectedAnchorBoundary.fs'; Old = ' || not (resolved start)'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|was not refused|called a dependency|was opened|read the qualification|left the lock held' }
        @{ Name = 'formal-command-enabled'; File = 'FormalCommand.fs'; Old = 'lookup EnableVariable = "1"'; New = 'true'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-ci'; File = 'FormalCommand.fs'; Old = 'ciVariables |> List.forall (fun name -> String.IsNullOrEmpty(lookup name))'; New = 'true'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-ci-github'; File = 'FormalCommand.fs'; Old = '[ "CI"; "GITHUB_ACTIONS"; "TF_BUILD" ]'; New = '[ "CI"; "TF_BUILD" ]'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-input-peers'; File = 'FormalCommand.fs'; Old = 'isNull (box d.Runner) || isNull (box d.Peers) ||'; New = 'isNull (box d.Runner) ||' }
        @{ Name = 'formal-command-disabled-first'; File = 'FormalCommand.fs'; Old = 'if isNull (box config) || not (enabled config.Lookup) then Disabled else'; New = 'if isNull (box config) then Disabled else'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-anchor'; File = 'FormalCommand.fs'; Old = 'if not (bindsHostChainHeads state hostId installId registry.Sequence registry.Hash barrier.Sequence barrier.Hash) then Refused "anchor" else'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-barrier'; File = 'FormalCommand.fs'; Old = '| Some StructurallyResolved ->'; New = '| _ when true ->'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-registry'; File = 'FormalCommand.fs'; Old = 'elif not (try roots.Register(request.PlanId, request.RunId, config.RunRoot) with _ -> false) then Refused "registry"'; New = 'elif false then Refused "registry"'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-samples-check'; File = 'FormalCommand.fs'; Old = 'member _.PublishSamples(cache, number, bytes) = if check () then (store :> IResultStore).PublishSamples(cache, number, bytes) else Failed'; New = 'member _.PublishSamples(cache, number, bytes) = (store :> IResultStore).PublishSamples(cache, number, bytes)'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-evidence-check'; File = 'FormalCommand.fs'; Old = 'member _.PublishEvidence(cache, number, bytes) = if check () then (store :> IResultStore).PublishEvidence(cache, number, bytes) else Failed'; New = 'member _.PublishEvidence(cache, number, bytes) = (store :> IResultStore).PublishEvidence(cache, number, bytes)'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-stop-check'; File = 'FormalCommand.fs'; Old = 'member _.PublishStop bytes = if check () then (store :> IStopStore).PublishStop bytes else Failed'; New = 'member _.PublishStop bytes = (store :> IStopStore).PublishStop bytes'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-operator-source'; File = 'FormalCommand.fs'; Old = 'config.Operator.Aborted runId || not (check ())'; New = 'not (check ())'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-operator-check'; File = 'FormalCommand.fs'; Old = 'config.Operator.Aborted runId || not (check ())'; New = 'config.Operator.Aborted runId'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-ended'; File = 'FormalCommand.fs'; Old = 'if lost || not (check ()) then QualificationLost'; New = 'if lost then QualificationLost'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-chains-anchor'; File = 'FormalCommand.fs'; Old = 'not blocked && (try anchor.Read() = Some state with _ -> false) &&'; New = 'not blocked &&'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-chains-pending'; File = 'FormalCommand.fs'; Old = 'pending.IsNone && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-chains-owner'; File = 'FormalCommand.fs'; Old = '(owner.IsNone || owner = Some generation) && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-chains-confirm'; File = 'FormalCommand.fs'; Old = 'if bound () && pending = Some operation.Id && barrierOwner'; New = 'if bound () && barrierOwner'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-chains-sequence'; File = 'FormalCommand.fs'; Old = 'record.Sequence = barrierHead.Sequence + 1L && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-chains-previous'; File = 'FormalCommand.fs'; Old = '&& record.PreviousHash = barrierHead.Hash'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-chains-expected'; File = 'FormalCommand.fs'; Old = 'operation.Expected = barrierView () && not (isNull (box record)) &&'; New = 'not (isNull (box record)) &&'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-session-source'; File = 'ProtectedAnchorBoundary.fs'; Old = 'obj.ReferenceEquals(s.Qualification, d.Qualification) && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-session-directory'; File = 'ProtectedAnchorBoundary.fs'; Old = 'directoryKey s.Directory = key && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-session-release'; File = 'ProtectedAnchorBoundary.fs'; Old = '                held <- null'; New = '                ()'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-session-failed'; File = 'ProtectedAnchorBoundary.fs'; Old = 'not closed && not (directoryFailed keys) && qualifiedAt qualification (Some guard)'; New = 'not closed && qualifiedAt qualification (Some guard)'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-session-closed'; Equivalent = $true; File = 'ProtectedAnchorBoundary.fs'; Old = 'not closed && not (directoryFailed keys) && qualifiedAt qualification (Some guard)'; New = 'not (directoryFailed keys) && qualifiedAt qualification (Some guard)'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-ci-tf'; File = 'FormalCommand.fs'; Old = '[ "CI"; "GITHUB_ACTIONS"; "TF_BUILD" ]'; New = '[ "CI"; "GITHUB_ACTIONS" ]'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-home'; File = 'FormalCommand.fs'; Old = 'not (valid config.Home && valid config.User) ||'; New = 'not (valid config.User) ||'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-user'; File = 'FormalCommand.fs'; Old = 'not (valid config.Home && valid config.User) ||'; New = 'not (valid config.Home) ||'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-chains-fail'; File = 'FormalCommand.fs'; Old = 'boundary.Fail()'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-boundary-fail'; File = 'ProtectedAnchorBoundary.fs'; Old = '| Some s -> s.Fail()'; New = '| Some _ -> ()'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-exception-fail'; File = 'FormalCommand.fs'; Old = 'session.Fail()'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-exception-outcome'; File = 'FormalCommand.fs'; Old = 'QualificationLost(List.rev sofar)'; New = 'Ran(List.rev sofar)'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        # Unit 18: a request the attempt or the run directory store would refuse is refused before the run root is registered.
        @{ Name = 'formal-command-request-order'; File = 'FormalCommand.fs'; Old = '(requestOrder config.Lookup request).IsSome && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-request-store'; File = 'FormalCommand.fs'; Old = ' && MeasurementHost.FileAttemptStore.validRun request.RunId'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-request-identity'; File = 'FormalCommand.fs'; Old = 'not (try MeasurementHost.FormalPublication.identityPublic config.Home config.User ([ request.PlanId; request.RunId; request.Cache ] @ request.Groups @ config.Metrics) with _ -> false) ||'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'formal-command-request-series'; File = 'FormalCommand.fs'; Old = 'not (try decide config.Series.Target config.Series.Maximum config.Series.Limit [] None = Ok StartNext with _ -> false))'; New = 'false)'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |session did not open' }
        @{ Name = 'run-record-plan-hash'; File = 'FormalRunRecord.fs'; Old = 'hash.IsMatch record.PlanId && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-run-id'; File = 'FormalRunRecord.fs'; Old = 'run.IsMatch record.RunId && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-blob-hash'; File = 'FormalRunRecord.fs'; Old = 'r.BlobSha256 = record.PlanId &&'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-blob-url'; File = 'FormalRunRecord.fs'; Old = 'blob.IsMatch r.BlobUrl && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-comment-url'; File = 'FormalRunRecord.fs'; Old = 'comment.IsMatch r.CommentUrl &&'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-start-exact'; File = 'FormalRunRecord.fs'; Old = 'exactUtc record.StartedUtc && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-comment-exact'; File = 'FormalRunRecord.fs'; Old = 'exactUtc r.CommentCreatedUtc && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-order'; File = 'FormalRunRecord.fs'; Old = 'r.CommentCreatedUtc < record.StartedUtc'; New = 'true'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-utc-kind'; File = 'FormalRunRecord.fs'; Old = 'value.Kind = DateTimeKind.Utc && '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-milliseconds'; File = 'FormalRunRecord.fs'; Old = ' && value.Ticks % TimeSpan.TicksPerMillisecond = 0L'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-null'; File = 'FormalRunRecord.fs'; Old = 'not (isNull record.PlanId || isNull record.RunId || isNull r.BlobUrl || isNull r.BlobSha256 || isNull r.CommentUrl) &&'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-canonical'; File = 'FormalRunRecord.fs'; Old = '| Some canonical when canonical = data -> Some record'; New = '| Some _ -> Some record'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-cap-bytes'; File = 'FormalRunRecord.fs'; Old = 'if text.Length > MaxBytes then None else '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        # parse rebuilds the bytes and compares them, so the cap in bytes refuses the same inputs; the early check only avoids decoding a large input.
        @{ Name = 'run-record-cap-parse'; File = 'FormalRunRecord.fs'; Equivalent = $true; Old = 'if isNull data || data.Length > MaxBytes then None else'; New = 'if isNull data then None else'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-blob-end'; File = 'FormalRunRecord.fs'; Old = '[A-Za-z0-9_-][A-Za-z0-9._-]*\.json\z"'; New = '[A-Za-z0-9_-][A-Za-z0-9._-]*\.json$"'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-blob-repository'; File = 'FormalRunRecord.fs'; Old = 'gze1206/morph-ui/blob/'; New = 'gze1206/morph-ui[^/]*/blob/'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-blob-case'; File = 'FormalRunRecord.fs'; Old = '\.json\z", RegexOptions.CultureInvariant)'; New = '\.json\z", RegexOptions.CultureInvariant ||| RegexOptions.IgnoreCase)'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-blob-segment'; File = 'FormalRunRecord.fs'; Old = '/(?:[A-Za-z0-9_-][A-Za-z0-9._-]*/)*'; New = '/(?:[A-Za-z0-9._%-]*/)*'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-comment-end'; File = 'FormalRunRecord.fs'; Old = '#issuecomment-[1-9][0-9]*\z"'; New = '#issuecomment-[1-9][0-9]*$"'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-comment-repository'; File = 'FormalRunRecord.fs'; Old = 'gze1206/morph-ui/pull/'; New = 'gze1206/morph-ui[^/]*/pull/'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-record-comment-pull'; File = 'FormalRunRecord.fs'; Old = 'pull/[1-9][0-9]*#'; New = 'pull/[0-9]+#'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-json-registered'; File = 'FormalCommand.fs'; Old = '(recordNow ()).IsNone then'; New = 'false then'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-json-skip'; File = 'FormalCommand.fs'; Old = '| Some bytes -> check () && (try publish'; New = '| Some bytes -> true || check () && (try publish'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-json-check'; File = 'FormalCommand.fs'; Old = '| Some bytes -> check () && (try publish'; New = '| Some bytes -> (try publish'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-json-durable'; File = 'FormalCommand.fs'; Old = 'MeasurementHost.FormalRunRecord.FileName bytes = Durable with _ -> false)'; New = 'MeasurementHost.FormalRunRecord.FileName bytes <> Failed with _ -> false)'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-json-catch'; File = 'FormalCommand.fs'; Old = '(try publish config.RunRoot MeasurementHost.FormalRunRecord.FileName bytes = Durable with _ -> false)'; New = '(publish config.RunRoot MeasurementHost.FormalRunRecord.FileName bytes = Durable)'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-json-record'; File = 'FormalCommand.fs'; After = 'MeasurementHost.FormalRunRecord.FileName bytes = Durable with _ -> false)'; Old = '| None -> false'; New = '| None -> true'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-json-fail'; File = 'FormalCommand.fs'; After = 'if not published then'; Old = 'session.Fail()'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-json-truncate'; File = 'FormalCommand.fs'; Old = 'StartedUtc = DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, now.Kind)'; New = 'StartedUtc = now'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'run-json-clock'; File = 'FormalCommand.fs'; Old = 'let now = config.Clock()'; New = 'let now = DateTime.UtcNow'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'plan-config-strict'; File = 'Program.fs'; After = 'let internal formalRunPlan'; Old = 'UTF8Encoding(false, true)'; New = 'UTF8Encoding(false, false)'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'plan-config-validate'; File = 'Program.fs'; After = 'let internal formalRunPlan'; Old = 'validateFsharpFormalPlan root'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'plan-config-run-id'; File = 'Program.fs'; Old = 'if not (items (field formal "runs") "ids" |> List.exists (fun id -> id.GetString() = runId)) then None else'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'plan-config-series-one'; File = 'FormalCommand.fs'; Old = '| [ series ] ->'; New = '| series :: _ ->'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'plan-config-isolation'; File = 'FormalCommand.fs'; Old = 'member _.IsolationAfter() = isolation.IsolationAfter()'; New = 'member _.IsolationAfter() = "unverified"'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'plan-config-fixed'; File = 'FormalCommand.fs'; Old = 'member _.FixedAfter() = fixedChecks.FixedAfter()'; New = 'member _.FixedAfter() = isolation.FixedAfter()'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'plan-config-external-collector'; File = 'FormalCommand.fs'; Old = 'local.Collector, plan.CollectorSha256; '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'plan-config-external-node'; File = 'FormalCommand.fs'; Old = 'local.Node, plan.NodeSha256; '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'plan-config-external-playwright'; File = 'FormalCommand.fs'; Old = 'local.Playwright, plan.PlaywrightSha256; '; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'plan-config-external-browser'; File = 'FormalCommand.fs'; Old = '; local.Browser, plan.BrowserSha256'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'plan-config-target-fixed'; File = 'FormalCommand.fs'; Old = 'Fixed = Some { SourceCommit = plan.Commit; Browser = plan.BrowserVersion }'; New = 'Fixed = None'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'plan-config-limit'; File = 'FormalCommand.fs'; Old = 'Limit = local.Limit }'; New = 'Limit = 1 }'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'plan-config-approved-platform'; File = 'Program.fs'; Old = 'platformOf "browser" = platform &&'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'plan-config-approved-validate'; File = 'Program.fs'; After = 'let internal formalApproved'; Old = 'validateFsharpFormalPlan plan.RootElement'; New = '()'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'plan-config-approved-series'; File = 'Program.fs'; Old = 'seriesApproved mappingDocument.RootElement plan.RootElement planId platform hostSha256 browserSha256'; New = 'true'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |unexpected restart: |was accepted|was approved|was refused|was valid|was not read|run root holds|does not hold|was not published|unexpected exception|was registered' }
        @{ Name = 'formal-command-abort-before'; File = 'FormalCommand.fs'; Old = 'if (try config.Operator.Aborted request.RunId with _ -> true) then Refused "aborted" else'; New = ''; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: ' }
        @{ Name = 'formal-command-abort-failing'; File = 'FormalCommand.fs'; Old = 'if (try config.Operator.Aborted request.RunId with _ -> true) then'; New = 'if (try config.Operator.Aborted request.RunId with _ -> false) then'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: ' }
        @{ Name = 'formal-command-close-registry'; File = 'FormalCommand.fs'; Old = '(try roots.Close() with _ -> false) && '; New = ''; Evidence = $closeEvidence }
        @{ Name = 'formal-command-close-barrier'; File = 'FormalCommand.fs'; Old = ' && (try barrierStore.Close() with _ -> false)'; New = ''; Evidence = $closeEvidence }
        @{ Name = 'formal-command-unclosed'; File = 'FormalCommand.fs'; Old = 'Unclosed(List.rev results)'; New = 'Ran(List.rev results)'; Evidence = $closeEvidence }
        @{ Name = 'formal-command-unclosed-fail'; File = 'FormalCommand.fs'; After = 'if not unpublished && (try roots.Close()'; Old = 'session.Fail()'; New = '()'; Evidence = $closeEvidence }
        @{ Name = 'formal-command-unpublished-close'; File = 'FormalCommand.fs'; Old = 'let unpublished = match results with ResultUnpublished _ :: _ -> true | _ -> false'; New = 'let unpublished = false'; Evidence = $closeEvidence }
        # Remaining list item 10: the resume entry and its run root reader.
        @{ Name = 'formal-command-resume-input'; File = 'FormalCommand.fs'; Old = 'if not (inputValid config) then Refused "input" else'; New = 'if false then Refused "input" else' }
        @{ Name = 'formal-command-resume-abort-source'; File = 'FormalCommand.fs'; Old = 'let aborted = try config.Operator.Aborted request.RunId with _ -> true'; New = 'let aborted = false' }
        @{ Name = 'formal-command-resume-abort-unknown'; File = 'FormalCommand.fs'; Old = 'let aborted = try config.Operator.Aborted request.RunId with _ -> true'; New = 'let aborted = try config.Operator.Aborted request.RunId with _ -> false' }
        @{ Name = 'formal-command-resume-protection'; File = 'FormalCommand.fs'; After = 'match config.Protection config.RunRoot with'; Old = '| _ -> false)'; New = '| _ -> read <- readRun config; true)' }
        @{ Name = 'formal-command-resume-session'; File = 'FormalCommand.fs'; After = 'let registered ='; Old = 'if not (session.Check()) then Refused "qualification"'; New = 'if false then Refused "qualification"' }
        @{ Name = 'formal-command-resume-registered'; File = 'FormalCommand.fs'; Old = 'elif not registered then Refused "registry"'; New = 'elif false then Refused "registry"' }
        @{ Name = 'formal-command-resume-start'; File = 'FormalCommand.fs'; Old = '| Ok recovered when (mayStart config.Series.Target config.Series.Maximum config.Series.Limit recovered).IsSome ->'; New = '| Ok recovered ->' }
        @{ Name = 'formal-command-resume-stop-reasons'; File = 'FormalCommand.fs'; Old = 'attempts automatic aborted false false false'; New = 'attempts [] aborted false false false' }
        @{ Name = 'formal-command-resume-unreadable'; File = 'FormalCommand.fs'; Old = '| _ -> Refused "resume")'; New = '| _ -> runAttempts publish config session chains barrierStore roots [])' }
        @{ Name = 'formal-command-resume-anchored-extra'; File = 'FormalCommand.fs'; Old = '| Some(attempts, automatic) when anchored = Some(attempts |> List.map fst |> Set.ofList) ->'; New = '| Some(attempts, automatic) when anchored |> Option.exists (fun a -> Set.isSubset a (attempts |> List.map fst |> Set.ofList)) ->' }
        @{ Name = 'formal-command-read-bound'; File = 'FormalCommand.fs'; Old = 'if total > limit then failwith "unreadable file"'; New = '()' }
        @{ Name = 'formal-command-resume-anchored'; File = 'FormalCommand.fs'; Old = '| Some(attempts, automatic) when anchored = Some(attempts |> List.map fst |> Set.ofList) ->'; New = '| Some(attempts, automatic) ->' }
        @{ Name = 'formal-command-resume-root-entries'; File = 'FormalCommand.fs'; Old = 'if entries <> allowed && entries <> Array.sort (Array.append allowed [| stopName |]) then None else'; New = 'if false then None else' }
        @{ Name = 'formal-command-resume-series-reparse'; File = 'FormalCommand.fs'; Old = '(File.GetAttributes(path) &&& (FileAttributes.Directory ||| FileAttributes.ReparsePoint)) <> FileAttributes.Directory'; New = '(File.GetAttributes(path) &&& FileAttributes.Directory) <> FileAttributes.Directory' }
        @{ Name = 'formal-command-resume-run-record'; File = 'FormalCommand.fs'; Old = '| Some r when r.PlanId = request.PlanId && r.RunId = request.RunId && r.Registration = registration ->'; New = '| Some r ->' }
        @{ Name = 'formal-command-resume-stop-damaged'; File = 'FormalCommand.fs'; After = 'parseStopRecord'; Old = '| _ -> None'; New = '| _ -> Some []' }
        @{ Name = 'formal-command-resume-other-series'; File = 'FormalCommand.fs'; Old = 'not (Directory.GetFileSystemEntries(other) |> Array.isEmpty) || '; New = '' }
        @{ Name = 'formal-command-resume-unknown-file'; File = 'FormalCommand.fs'; Old = 'files |> Array.exists (fun (_, parsed) -> parsed.IsNone)'; New = 'false' }
        @{ Name = 'formal-command-resume-canonical-number'; File = 'FormalCommand.fs'; Old = 'string value = number'; New = 'true' }
        @{ Name = 'formal-command-resume-marker'; File = 'FormalCommand.fs'; Old = 'markerBytes { request with Attempt = number } started = bytes)'; New = 'true)' }
        @{ Name = 'formal-command-resume-evidence-public'; File = 'FormalCommand.fs'; Old = '| Ok value when publicBytes sampleBytes && publicBytes evidenceBytes -> Some value'; New = '| Ok value -> Some value' }
        @{ Name = 'formal-command-authenticate-run-catch'; File = 'FormalCommand.fs'; After = 'let internal executeWith'; Old = 'match (try config.Authenticate() with _ -> None) with'; New = 'match config.Authenticate() with'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |HttpRequestException' }
        @{ Name = 'formal-command-authenticate-run-none'; File = 'FormalCommand.fs'; After = 'let internal executeWith'; Old = '| None -> Refused "input"'; New = '| None -> Refused "registry"' }
        @{ Name = 'formal-command-authenticate-run-once'; File = 'FormalCommand.fs'; Old = 'RunId = request.RunId; Registration = registration'; New = 'RunId = request.RunId; Registration = (match config.Authenticate() with Some r -> r | None -> registration)' }
        @{ Name = 'formal-command-authenticate-run-record'; File = 'FormalCommand.fs'; Old = 'RunId = request.RunId; Registration = registration'; New = 'RunId = request.RunId; Registration = { registration with CommentCreatedUtc = registration.CommentCreatedUtc.AddSeconds(-1.0) }' }
        @{ Name = 'formal-command-authenticate-resume-catch'; File = 'FormalCommand.fs'; After = 'let internal resumeWith'; Old = 'match (try config.Authenticate() with _ -> None) with'; New = 'match config.Authenticate() with'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |HttpRequestException' }
        @{ Name = 'formal-command-authenticate-resume-none'; File = 'FormalCommand.fs'; After = 'let internal resumeWith'; Old = '| None -> Refused "input"'; New = '| None -> Refused "resume"' }
        @{ Name = 'formal-command-authenticate-resume-once'; File = 'FormalCommand.fs'; Old = 'read <- readRun config registration'; New = 'read <- (config.Authenticate() |> ignore; readRun config registration)' }
        @{ Name = 'formal-command-resume-registration'; File = 'FormalCommand.fs'; Old = ' && r.Registration = registration ->'; New = ' ->' }
        @{ Name = 'plan-config-authenticate'; File = 'FormalCommand.fs'; Old = 'Authenticate = authenticate }'; New = 'Authenticate = injected.Authenticate }'; Evidence = 'Assert\.\w+\(\) Failure|unexpected result: |was accepted' }
        @{ Name = 'formal-registration-validator'; File = 'Program.fs'; Old = 'registrationWith validateFsharpFormalPlan lookup'; New = 'registrationWith validateFsharpPilotPlan lookup' }
        @{ Name = 'formal-registration-limit'; File = 'Program.fs'; After = 'let private formalRegistrationWith'; Old = 'if bytes.Length > rawLimit then None else'; New = '' }
        @{ Name = 'formal-registration-depth'; Equivalent = $true; File = 'Program.fs'; After = 'let private formalRegistrationWith'; Old = 'checkDepth input.RootElement'; New = '()' }
        @{ Name = 'formal-registration-blob-sha'; File = 'Program.fs'; Old = 'BlobSha256 = text "planId"'; New = 'BlobSha256 = text "planUrl"' }
        @{ Name = 'formal-registration-copy'; File = 'Program.fs'; After = 'let internal formalRegistrationOver'; Old = 'let bytes = if isNull bytes then null else Array.copy bytes'; New = '' }
        @{ Name = 'formal-registration-redirect'; File = 'Program.fs'; After = 'let internal githubRegistrationHandler'; Old = 'HttpClientHandler(AllowAutoRedirect = false, UseCookies = false)'; New = 'HttpClientHandler(AllowAutoRedirect = true, UseCookies = false)' }
        @{ Name = 'formal-registration-cookies'; File = 'Program.fs'; After = 'let internal githubRegistrationHandler'; Old = 'HttpClientHandler(AllowAutoRedirect = false, UseCookies = false)'; New = 'HttpClientHandler(AllowAutoRedirect = false, UseCookies = true)' }
        @{ Name = 'formal-registration-timeout'; File = 'Program.fs'; Old = 'let internal githubRegistrationTimeoutMs = 30000'; New = 'let internal githubRegistrationTimeoutMs = 100000' }
        @{ Name = 'formal-cli-enabled-first'; File = 'Program.fs'; Old = 'if isNull (box host) || not (MeasurementHost.FormalCommand.enabled host.Lookup) then Some failure else'; New = 'if isNull (box host) then Some failure else' }
        @{ Name = 'formal-cli-args-lower'; File = 'Program.fs'; Old = 'value >= 1 && value <= 10000'; New = 'value >= 0 && value <= 10000' }
        @{ Name = 'formal-cli-args-upper'; File = 'Program.fs'; Old = 'value >= 1 && value <= 10000'; New = 'value >= 1 && value <= 100000' }
        @{ Name = 'formal-cli-args-canonical'; File = 'Program.fs'; Old = 'value <= 10000 && string value = text'; New = 'value <= 10000' }
        @{ Name = 'formal-cli-args-limit-used'; File = 'Program.fs'; Old = 'Option.map (fun n -> plan, freeze, start, run, Some n)'; New = 'Option.map (fun n -> plan, freeze, start, run, None)' }
        @{ Name = 'formal-cli-default-limit'; File = 'Program.fs'; Old = 'Limit = defaultArg limit series.MaxAttempts'; New = 'Limit = defaultArg limit 1' }
        @{ Name = 'formal-cli-series-one'; File = 'Program.fs'; Old = 'plan.Series.Length = 1 && '; New = '' }
        @{ Name = 'formal-cli-room'; File = 'Program.fs'; Old = 'runRoot.Length + formalRunNameRoom < 260'; New = 'runRoot.Length + formalRunNameRoom <= 260' }
        @{ Name = 'formal-cli-room-check'; File = 'Program.fs'; Old = ' && runRoot.Length + formalRunNameRoom < 260'; New = '' }
        @{ Name = 'formal-cli-room-value'; File = 'Program.fs'; Old = 'let internal formalRunNameRoom = 54'; New = 'let internal formalRunNameRoom = 53' }
        @{ Name = 'formal-cli-hold'; File = 'Program.fs'; After = 'match host.Hold settingsPath settings with'; Old = '| None -> Some failure'; New = '| None -> None' }
        @{ Name = 'formal-cli-apart'; File = 'Program.fs'; Old = 'if not (host.Apart settingsPath settings) then Some failure else'; New = '' }
        @{ Name = 'formal-cli-approved'; File = 'Program.fs'; Old = 'if not (host.Approved bytes plan settings.Local.BrowserDll) then Some failure else'; New = '' }
        @{ Name = 'formal-cli-approved-dll'; File = 'Program.fs'; Old = 'host.Approved bytes plan settings.Local.BrowserDll'; New = 'host.Approved bytes plan settings.Local.Browser' }
        @{ Name = 'formal-cli-code-approval'; File = 'Program.fs'; Old = 'failure <- "unapproved-implementation"'; New = 'failure <- "invalid-input"' }
        @{ Name = 'formal-cli-registration'; File = 'Program.fs'; Old = 'if (authenticate ()).IsNone then Some failure else'; New = '' }
        @{ Name = 'formal-cli-code-registration'; File = 'Program.fs'; Old = 'failure <- "registration-failed"'; New = 'failure <- "unapproved-implementation"' }
        @{ Name = 'formal-cli-fixed'; File = 'Program.fs'; Old = 'if not (host.FixedBefore plan local) then Some failure else'; New = '' }
        @{ Name = 'formal-cli-code-provenance'; File = 'Program.fs'; Old = 'failure <- "provenance-failed"'; New = 'failure <- "registration-failed"' }
        @{ Name = 'formal-cli-plan-config'; File = 'Program.fs'; After = 'match MeasurementHost.FormalCommand.planConfig'; Old = '| None -> Some failure'; New = '| None -> None' }
        @{ Name = 'formal-cli-code-resume'; File = 'Program.fs'; Old = 'if resume then failure <- "evidence-conflict"'; New = 'if resume then ()' }
        @{ Name = 'formal-cli-resume-exists'; File = 'Program.fs'; Old = 'if resume && not (Directory.Exists runRoot) then Some failure else'; New = '' }
        @{ Name = 'formal-cli-create-root'; File = 'Program.fs'; Old = 'if not resume then Directory.CreateDirectory runRoot |> ignore'; New = '' }
        @{ Name = 'formal-cli-hold-root'; File = 'Program.fs'; After = 'match host.HoldRoot runRoot with'; Old = '| None -> Some failure'; New = '| None -> None' }
        @{ Name = 'formal-cli-dispatch'; File = 'Program.fs'; Old = '(if resume then host.Resume else host.Execute) config'; New = 'host.Execute config' }
        @{ Name = 'formal-cli-lookup'; File = 'Program.fs'; Old = 'defaultConfig runRoot request with Lookup = host.Lookup }'; New = 'defaultConfig runRoot request with Lookup = Environment.GetEnvironmentVariable }' }
        @{ Name = 'formal-cli-catch'; File = 'Program.fs'; After = 'let internal formalCommandWith'; Old = '    with _ -> Some failure'; New = '    with _ -> None' }
        @{ Name = 'formal-cli-exit-disabled'; File = 'Program.fs'; Old = '| MeasurementHost.FormalCommand.Outcome.Disabled -> Some "invalid-input"'; New = '| MeasurementHost.FormalCommand.Outcome.Disabled -> None' }
        @{ Name = 'formal-cli-exit-input'; File = 'Program.fs'; Old = '| "input" -> Some "invalid-input"'; New = '| "input" -> Some "evidence-conflict"' }
        @{ Name = 'formal-cli-exit-aborted'; File = 'Program.fs'; Old = '| "registry" | "aborted" -> Some "provenance-failed"'; New = '| "registry" -> Some "provenance-failed"' }
        @{ Name = 'formal-cli-exit-barrier'; File = 'Program.fs'; Old = '| "barrier" -> Some "cleanup-unconfirmed"'; New = '| "barrier" -> Some "evidence-conflict"' }
        @{ Name = 'formal-cli-exit-empty'; File = 'Program.fs'; After = 'let internal formalExit'; Old = '| None -> Some "evidence-conflict"'; New = '| None -> None' }
        @{ Name = 'formal-cli-exit-last'; File = 'Program.fs'; Old = '| Some last -> formalAttemptCode last'; New = '| Some last -> None' }
        @{ Name = 'formal-cli-exit-unclosed'; File = 'Program.fs'; Old = '| MeasurementHost.FormalCommand.Outcome.Unclosed _ -> Some "evidence-conflict"'; New = '| MeasurementHost.FormalCommand.Outcome.Unclosed _ -> None' }
        @{ Name = 'formal-cli-attempt-stop-cleanup'; File = 'Program.fs'; Old = 'if List.contains FormalRunner.StopReason.CleanupUnconfirmed reasons then'; New = 'if false then' }
        @{ Name = 'formal-cli-attempt-stop-fixed'; File = 'Program.fs'; Old = 'elif List.contains FormalRunner.StopReason.FixedInputChanged reasons then'; New = 'elif false then' }
        @{ Name = 'formal-cli-attempt-held'; File = 'Program.fs'; Old = 'Some(if cleanup attempt then "cleanup-unconfirmed" else "evidence-conflict")'; New = 'Some "evidence-conflict"' }
        @{ Name = 'formal-cli-attempt-held-stop'; File = 'Program.fs'; Old = '| Some(MeasurementHost.FormalAttempt.Stop.CleanupUnconfirmed _) -> true'; New = '| Some _ -> true' }
        @{ Name = 'formal-cli-attempt-timeout'; File = 'Program.fs'; Old = 'o.Status = "timeout"'; New = 'o.Status = "time-out"' }
        @{ Name = 'formal-cli-attempt-after'; File = 'Program.fs'; Old = 'Withholding.AfterCheckFailed) -> Some "provenance-failed"'; New = 'Withholding.AfterCheckFailed) -> Some "evidence-conflict"' }
        @{ Name = 'formal-cli-attempt-job'; File = 'Program.fs'; Old = ' | MeasurementHost.FormalAttempt.Refusal.JobHandleUnsupported) ->'; New = ') ->'; Old2 = 'Refused MeasurementHost.FormalAttempt.Refusal.MarkerUnpublished'; New2 = 'Refused(MeasurementHost.FormalAttempt.Refusal.MarkerUnpublished | MeasurementHost.FormalAttempt.Refusal.JobHandleUnsupported)' }
        @{ Name = 'formal-cli-attempt-run-aborted'; File = 'Program.fs'; After = 'let private formalAttemptCode'; Old = 'AttemptResult.Refused MeasurementHost.FormalAttempt.Refusal.RunAborted'; New = 'AttemptResult.Aborted _'; Old2 = 'MeasurementHost.FormalRun.AttemptResult.StopUnpublished _'; New2 = 'MeasurementHost.FormalRun.AttemptResult.Refused MeasurementHost.FormalAttempt.Refusal.RunAborted | MeasurementHost.FormalRun.AttemptResult.StopUnpublished _' }
        @{ Name = 'formal-cli-attempt-aborted'; File = 'Program.fs'; Old = '| MeasurementHost.FormalRun.AttemptResult.Aborted _ -> Some "provenance-failed"'; New = '| MeasurementHost.FormalRun.AttemptResult.Aborted _ -> Some "evidence-conflict"' }
        @{ Name = 'formal-cli-attempt-invalid'; File = 'Program.fs'; Old = 'Refusal.InvalidRequest -> Some "invalid-input"'; New = 'Refusal.InvalidRequest -> Some "evidence-conflict"' }
        @{ Name = 'formal-cli-hold-directories'; File = 'Program.fs'; Old = '[ s.ManagementDirectory; local.OutputRoot; local.SourceRoot ]'; New = '[ s.ManagementDirectory; local.SourceRoot ]' }
        @{ Name = 'formal-cli-hold-settings'; File = 'Program.fs'; Old = 'formalHoldAll [ settingsPath; s.HostEvidence;'; New = 'formalHoldAll [ s.HostEvidence;' }
        @{ Name = 'formal-cli-hold-evidence'; File = 'Program.fs'; Old = 'formalHoldAll [ settingsPath; s.HostEvidence;'; New = 'formalHoldAll [ settingsPath;' }
        @{ Name = 'formal-cli-hold-missing'; Evidence = 'Assert\.\w+\(\) Failure|a missing run root was held|a missing directory was held'; File = 'Program.fs'; After = 'let private formalHoldAll'; Old = '| None -> false)'; New = '| None -> true)' }
        @{ Name = 'formal-cli-hold-root-path'; File = 'Program.fs'; Old = 'formalHoldAll [ Path.Combine(runRoot, MeasurementHost.FormalRunRecord.FileName) ]'; New = 'formalHoldAll [ runRoot ]' }
        @{ Name = 'formal-cli-fixed-before'; File = 'Program.fs'; Old = 'checks.FixedAfter() = Some { Source = "clean"; Inputs = "unchanged"; External = "unchanged" }'; New = 'true' }
        @{ Name = 'formal-cli-run-id'; File = 'Program.fs'; Old = ' && MeasurementHost.HostSettings.localName runId'; New = '' }
        @{ Name = 'formal-cli-second-auth'; File = 'Program.fs'; Old = 'if unregistered.Value then Some "registration-failed" else formalExit outcome'; New = 'formalExit outcome' }
        @{ Name = 'formal-cli-auth-tracked'; File = 'Program.fs'; Old = 'unregistered.Value <- true'; New = '()' }
        @{ Name = 'formal-cli-auth-catch'; File = 'Program.fs'; Old = 'match (try source () with _ -> None) with'; New = 'match source () with' }
        @{ Name = 'formal-cli-approved-source'; File = 'Program.fs'; Old = 'warmSourceChecked checkout input.RootElement (Some check) false |> ignore'; New = 'check (File.ReadAllText(Path.Combine(checkout, "tools", "measurement-host-approvals.json")))'; Evidence = 'Assert\.\w+\(\) Failure|approved|did not approve' }
        @{ Name = 'formal-cli-approved-host'; File = 'Program.fs'; Old = 'let host = sha (readBounded hostFile rawLimit)'; New = 'let host = sha (readBounded browserDll rawLimit)'; Evidence = 'Assert\.\w+\(\) Failure|approved|did not approve' }
        @{ Name = 'formal-cli-approved-browser'; File = 'Program.fs'; Old = 'let browser = sha (MeasurementHost.FormalCommand.readBounded rawLimit browserDll)'; New = 'let browser = sha (MeasurementHost.FormalCommand.readBounded rawLimit hostFile)'; Evidence = 'Assert\.\w+\(\) Failure|approved|did not approve' }
        @{ Name = 'formal-cli-hold-node'; File = 'Program.fs'; Old = 's.HostEvidence; local.Node; local.Collector;'; New = 's.HostEvidence; local.Collector;' }
        @{ Name = 'formal-cli-hold-collector'; File = 'Program.fs'; Old = 'local.Node; local.Collector; local.Browser; local.BrowserDll'; New = 'local.Node; local.Browser; local.BrowserDll' }
        @{ Name = 'formal-cli-hold-browser'; File = 'Program.fs'; Old = 'local.Collector; local.Browser; local.BrowserDll; local.Playwright ]'; New = 'local.Collector; local.BrowserDll; local.Playwright ]' }
        @{ Name = 'formal-cli-hold-browser-dll'; File = 'Program.fs'; Old = 'local.Browser; local.BrowserDll; local.Playwright ]'; New = 'local.Browser; local.Playwright ]' }
        @{ Name = 'formal-cli-hold-playwright'; File = 'Program.fs'; Old = 'local.Browser; local.BrowserDll; local.Playwright ]'; New = 'local.Browser; local.BrowserDll ]' }
        @{ Name = 'formal-command-call-limit'; File = 'FormalCommand.fs'; Old = '(max 0 (config.Series.Limit - results.Length))'; New = 'config.Series.Limit' }
    )
    foreach ($mutation in $publicationMutations) {
        if (($mutation.Name -eq 'registry-process-restart' -or $mutation.OptIn) -and $OnlyPublicationMutation -ne $mutation.Name) { continue }
        if ($OnlyRecoveryMutation -or $OnlyAbortMutation -or $OnlyAdapterMutation -or $OnlyAttemptMutation -or $OnlyProbeMutation -or $OnlyRunMutation -or ($OnlyPublicationMutation -and $OnlyPublicationMutation -ne 'all' -and $mutation.Name -ne $OnlyPublicationMutation -and -not ($OnlyPublicationMutation -like '*-all' -and $mutation.Name -like ($OnlyPublicationMutation.Substring(0, $OnlyPublicationMutation.Length - 3) + '*')))) { continue }
        # A recorded equivalent mutation runs only when named, and is expected to survive there.
        if ($mutation.Equivalent -and $OnlyPublicationMutation -ne $mutation.Name) { continue }
        if ($mutation.OptIn -and $mutation.Name -like 'anchor-crash-coupled-*') {
            if ($env:GH164_COUPLED_CRASH_EXPERIMENT -ne '1' -or $env:CI -or [Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'The coupled crash mutation requires Windows, explicit GH164_COUPLED_CRASH_EXPERIMENT=1 and a non-CI host' }
        } elseif ($mutation.OptIn -and $mutation.Name -like 'anchor-crash-*') {
            if ($env:GH164_ANCHOR_CRASH_EXPERIMENT -ne '1' -or $env:CI -or [Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'The anchor crash mutation requires Windows, explicit GH164_ANCHOR_CRASH_EXPERIMENT=1 and a non-CI host' }
        } elseif (($mutation.Name -eq 'registry-process-restart' -or $mutation.OptIn) -and ($env:GH164_REGISTRY_CRASH_EXPERIMENT -ne '1' -or $env:CI)) { throw 'The registry process restart mutation requires Windows, explicit GH164_REGISTRY_CRASH_EXPERIMENT=1 and a non-CI host' }
        $path = Join-Path $(if ($mutation.TestFile) { $test } else { $source }) $mutation.File
        $original = [IO.File]::ReadAllText($path)
        $start = if ($mutation.After) { $original.IndexOf($mutation.After, [StringComparison]::Ordinal) } else { 0 }
        $at = if ($start -lt 0) { -1 } else { $original.IndexOf($mutation.Old, $start, [StringComparison]::Ordinal) }
        if ($at -lt 0) { throw "Mutation did not match: $($mutation.Name)" }
        try {
            $modified = if ($mutation.After) { $original.Substring(0, $at) + $mutation.New + $original.Substring($at + $mutation.Old.Length) } else { $original.Replace($mutation.Old, $mutation.New) }
            if ($mutation.Old2) {
                if (-not $modified.Contains($mutation.Old2)) { throw "Secondary mutation did not match: $($mutation.Name)" }
                $modified = $modified.Replace($mutation.Old2, $mutation.New2)
            }
            [IO.File]::WriteAllText($path, $modified)
            $filter = if ($mutation.Name -like 'run-json-*') { 'FullyQualifiedName~run.json|FullyQualifiedName~plan config runs' } elseif ($mutation.Name -like 'run-record-*') { 'FullyQualifiedName~FormalRunRecordTests' } elseif ($mutation.Name -like 'plan-config-*') { 'FullyQualifiedName~FormalPlanConfigTests' } elseif ($mutation.Name -like 'formal-cli-*') { 'FullyQualifiedName~FormalCliTests' } elseif ($mutation.Name -like 'formal-command-*') { 'FullyQualifiedName~FormalCommandTests' } elseif ($mutation.Name -like 'formal-registration-*') { 'FullyQualifiedName~FormalRegistrationTests' } elseif ($mutation.Name -like 'anchor-crash-coupled-*') { 'FullyQualifiedName~coupled service and observer survive injected termination' } elseif ($mutation.Name -eq 'observer-replay-decision') { 'FullyQualifiedName~observer replay accepts signed not applied' } elseif ($mutation.Name -like 'peer-keys-*') { 'FullyQualifiedName~peer keys' } elseif ($mutation.Name -like 'protected-boundary-*') { 'FullyQualifiedName~ProtectedAnchorBoundary' } elseif ($mutation.Name -like 'host-acl-*') { 'FullyQualifiedName~WindowsAclVerificationTests|FullyQualifiedName~WindowsPathObservationTests|FullyQualifiedName~HostQualificationTests' } elseif ($mutation.Name -like 'host-key-*') { 'FullyQualifiedName~HostKeyTests|FullyQualifiedName~HostSettingsTests' } elseif ($mutation.Name -like 'host-settings-*') { 'FullyQualifiedName~HostSettingsTests|FullyQualifiedName~HostQualificationTests' } elseif ($mutation.Name -like 'host-qual-*') { 'FullyQualifiedName~HostQualificationTests|FullyQualifiedName~LockTests|FullyQualifiedName~KeyTrustTests' } elseif ($mutation.Name -like 'host-transport-*' -or $mutation.Name -like 'host-read-*') { 'FullyQualifiedName~HostTransportTests' } elseif ($mutation.Name -like 'signer-transport-*') { 'FullyQualifiedName~SignerTransportTests' } elseif ($mutation.Name -like 'observer-signer-*') { 'FullyQualifiedName~ObserverSignerTests' } elseif ($mutation.Name -like 'observer-gate-*') { 'FullyQualifiedName~ObserverGateTests' } elseif ($mutation.Name -like 'observer-replay-*') { 'FullyQualifiedName~ObserverReplayTests' } elseif ($mutation.Name -like 'observer-dir-*') { 'FullyQualifiedName~ObserverDirectoryTests' } elseif ($mutation.Name -like 'anchor-crash-*') { 'FullyQualifiedName~AnchorServiceCrashExperiments' } elseif ($mutation.Name -like 'anchor-store-contract-*') { 'FullyQualifiedName~anchor store contract carries complete state|FullyQualifiedName~anchor store refuses access' } elseif ($mutation.Name -like 'anchor-auth-*') { 'FullyQualifiedName~AnchorAuthenticationTests' } elseif ($mutation.Name -like 'anchor-request-*') { 'FullyQualifiedName~AuthenticatedAnchorRequestTests' } elseif ($mutation.Name -like 'anchor-service-cas-*') { 'FullyQualifiedName~FileAnchorCopyTests' } elseif ($mutation.Name -like 'anchor-copy-*') { 'FullyQualifiedName~FileAnchorCopyTests' } elseif ($mutation.Name -like 'anchor-service-state-key-*') { 'FullyQualifiedName~AnchorServiceTests|FullyQualifiedName~FileAnchorCopyTests' } elseif ($mutation.Name -like 'anchor-service-*') { 'FullyQualifiedName~AnchorServiceTests' } elseif ($mutation.Name -like 'anchor-protocol-*') { 'FullyQualifiedName~MeasurementHost.Anchor|FullyQualifiedName~ProtectedAnchorBoundaryTests' } elseif ($mutation.Name -like 'anchor-checkpoint-*') { 'FullyQualifiedName~checkpoint' } elseif ($mutation.Name -like 'anchor-proof-*') { 'FullyQualifiedName~storage proof' } elseif ($mutation.Name -like 'anchor-audit-*') { 'FullyQualifiedName~AnchorAuditTests' } elseif ($mutation.Name -like 'anchor-*') { 'FullyQualifiedName~AnchorRecordTests' } elseif ($mutation.Name -like 'auto-init-*') { 'FullyQualifiedName~AutoInitializationTests' } elseif ($mutation.Name -like 'key-trust-*') { 'FullyQualifiedName~KeyTrustTests' } elseif ($mutation.Name -like 'fixed-*') { 'FullyQualifiedName~FixedInputChecksTests' } elseif ($mutation.Name -like 'registry-*') { 'FullyQualifiedName~FileRootRegistryTests' } elseif ($mutation.Name -like 'barrier-*') { 'FullyQualifiedName~FileBarrierLedgerTests' } elseif ($mutation.Name -like 'store-*') { 'FullyQualifiedName~FilePublicationTests' } else { 'FullyQualifiedName~FormalPublicationTests|FullyQualifiedName~CollectionAdapterTests' }
            $output = Invoke-MutationTest (Join-Path $test 'MeasurementHost.Tests.fsproj') $filter
            if ($mutation.Name -eq 'registry-process-restart') { Write-Host $output }
            if ($mutation.Equivalent) {
                if ($LASTEXITCODE -ne 0) { throw "Recorded equivalent mutation was rejected; remove its Equivalent mark: $($mutation.Name)`n$output" }
                Write-Host "Mutation survives as a recorded equivalent: $($mutation.Name)"
                continue
            }
            $evidence = if ($mutation.Evidence) { $mutation.Evidence } elseif ($mutation.Name -like 'anchor-*') { 'Assert\.\w+\(\) Failure|unexpected result: |signing must produce the low-S form' } else { 'Assert\.\w+\(\) Failure|unexpected result: ' }
            if ($LASTEXITCODE -eq 0 -or $output -notmatch '\[FAIL\]' -or $output -notmatch $evidence) { throw "Mutation was not rejected with the expected evidence: $($mutation.Name)`n$output" }
            Write-Host "Mutation rejected: $($mutation.Name)"
        } finally { [IO.File]::WriteAllText($path, $original) }
    }
} finally {
    if (Test-Path -LiteralPath $scratch) { Remove-Item -LiteralPath $scratch -Recurse -Force }
}
exit 0

