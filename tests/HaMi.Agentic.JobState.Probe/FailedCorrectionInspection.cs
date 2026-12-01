using Akka.Actor;
using Akka.Pattern;
using HaMi.Agentic.Cli.Features.Development;

internal static partial class PersistenceBridgeProbe
{
    // Historical #75 only. Replay a private copy and validate protected live
    // failure evidence. No approval mutation, journal append or dispatch.
    internal static async Task<int> InspectFailedCorrectionAsync(string hostRepository,
        string baselineRepository, string inspectorCommit, string jobId, bool terminate = false)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Pair acceptance inspection requires HaMi11.");

        const int issue = FailedPairImport.CorrectionIssue;
        const string historicalJob = "2ab30716b6ee4c3295ceec7c5a95a60f";
        const string historicalHost = "43ac8012858a0f31c1c31b6cbf31bd6ec077310f";
        OrderCheck.Require(jobId == historicalJob, "ORDER_CORRECTION_INSPECTION_JOB");
        hostRepository = Path.GetFullPath(hostRepository);
        baselineRepository = Path.GetFullPath(baselineRepository);
        await PairAcceptanceEntry.RequireHostAsync(hostRepository, inspectorCommit);
        string workspace = DevelopmentJobStateRoot.PreparePairAcceptanceWorkspace(jobId, false, issue);
        DevelopmentIsolatedRunner.ValidateStoragePaths(hostRepository, baselineRepository, workspace);
        var store = DevelopmentJobStateRoot.Open(hostRepository, workspace);
        var source = store.RequireFailedPairHandover();
        using var owner = store.AcquireOrder(issue);
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Acceptance claim missing.");
        var archive = owner.RequireArchivedOrder();
        var policy = FailedPairImport.ReviewedPolicy();
        OrderCheck.Require(claim.JobId == jobId && claim.Binding.IssueId == FailedPairImport.CorrectionIssueId
            && claim.Binding.OrderHash == FailedPairImport.CorrectionPlanHash
            && archive.EffectiveLimits == policy.Defaults, "ORDER_CORRECTION_INSPECTION_CLAIM");
        PairAcceptanceEntry.RequireHostBinding(workspace, claim, historicalHost, false);
        var baseline = await DevelopmentWorktreeGuard.ObserveOrderBaselineAsync(baselineRepository, claim.Binding);
        var original = owner.ReadInterruptedCorrectionSnapshot();
        string journalHash = DevelopmentJobState.Hash(original["issue-75.order.db"]);
        string failureHash = DevelopmentJobState.Hash(original["issue-75.order.db.guest-failure-2"]);
        OrderCheck.Require(journalHash == "61F8B260C8D56E8E70C416DBE991DEDEE71E444319F93441690AB2289C149137"
            && failureHash == "1135B2AF2851633649C9E27CB16F16B485F63549BC36D0BEA9975F771059C01B",
            "ORDER_CORRECTION_INSPECTION_ORIGINAL_HASH");

        string snapshot = Path.Combine(Path.GetTempPath(), "hami-job-probe-" + Guid.NewGuid().ToString("N"));
        var snapshotStore = DevelopmentJobStateRoot.OpenOrderProbeFixture(snapshot, create: true);
        foreach (var file in original)
        {
            using var stream = DevelopmentJobStateRoot.CreateWindowsPrivateFile(
                Path.Combine(snapshot, file.Key), FileOptions.WriteThrough);
            stream.Write(file.Value);
            stream.Flush(flushToDisk: true);
        }

        using var copiedOwner = snapshotStore.AcquireOrder(issue);
        OrderCheck.Require(copiedOwner.CurrentOrder == claim, "ORDER_CORRECTION_INSPECTION_SNAPSHOT");
        var copiedArchive = copiedOwner.RequireArchivedOrder();
        using var host = await OrderJournalHost.OpenAsync(copiedOwner, first: false);
        BridgeState current;
        try
        {
            var actor = host.System.ActorOf(Props.Create(() => new BridgeActor(claim, copiedArchive,
                copiedArchive.EffectiveLimits, policy, copiedOwner, false, false, false, workspace,
                null, baselineRepository, CancellationToken.None, source, baseline, true, true)), "bridge");
            Task<BridgeState> pending = actor.Ask<BridgeState>(new ReadState(), Deadline);
            await host.Guard.AwaitAsync(pending);
            current = await pending;
            host.Guard.RequireObserved();
        }
        finally
        {
            await host.StopAsync();
        }

        var ledger = current.Ledger;
        var imported = ledger.ImportedS01 ?? throw new InvalidOperationException("Import missing.");
        var reservation = ledger.Pending ?? throw new InvalidOperationException("Pending guest missing.");
        var candidate = ledger.LatestCandidate ?? throw new InvalidOperationException("Candidate missing.");
        var model = current.FormatterModel ?? throw new InvalidOperationException("Model history missing.");
        OrderCheck.Require(current.Stage == 11 && ledger.Sequence == 2 && ledger.Models == 1 && ledger.Guests == 1
            && ledger.S01Models == 0 && ledger.S01Guests == 0 && ledger.S02Models == 1 && ledger.S02Guests == 1
            && ledger.FinalGuests == 0 && ledger.ReservedSeconds == 510 && ledger.FinalReserveSeconds == 420
            && ledger.BudgetRevision == 0 && ledger.BudgetStop is null && ledger.SoftStop is null
            && ledger.AcceptedS01 is null && ledger.AcceptedS02 is null && ledger.AcceptedImportedPair is null
            && ledger.AcceptedOrder is null && current.FormatterGuest is null && current.FinalCompletion is null
            && reservation is { Step: "S02", Kind: "guest", ReservedSeconds: 420 }
            && reservation.OperationId == jobId + ":2" && candidate.OperationId == jobId + ":1"
            && candidate.ArtifactHash == FailedPairDisposition.HistoricalFormatter
            && DevelopmentOrderWorkflow.Select(claim, ledger) == OrderWorkflowAction.ReconcilePending,
            "ORDER_CORRECTION_INSPECTION_REPLAY");
        imported.RequireEvidence(owner, source);
        var context = new OrderImportedModelContext(imported, source);
        var observation = DevelopmentOrderModelReconciliation.Observe(owner, model, context);
        OrderCheck.Require(observation.Status == OrderModelRecoveryStatus.Generated && observation.Candidate == candidate,
            "ORDER_CORRECTION_INSPECTION_MODEL");

        var receipt = OrderStorageJson.Decode<OrderGuestFailureReceipt>(
            original["issue-75.order.db.guest-failure-2"], OrderGuestFailureReceipt.MaxBytes);
        var failure = receipt.Failure;
        OrderCheck.Require(failure.Reservation == reservation && failure.Kind == GuestFailureKind.ExecutionNonzero
            && failure.ReportHash == "1BC424E4E93916E0703F338A977E9E72CA8FD58EFC3E54FA1BD627EEF43BA44E",
            "ORDER_CORRECTION_INSPECTION_FAILURE");
        byte[] report = owner.RequireOrderGuestFailure(failure);
        OrderCheck.Require(report.AsSpan().SequenceEqual(copiedOwner.RequireOrderGuestFailure(failure)),
            "ORDER_CORRECTION_INSPECTION_FAILURE_BYTES");
        using var backend = owner.AcquireOrderSandboxBackend();
        await DevelopmentSandboxRunner.RequireRemovedAsync(failure.RunId);
        var final = owner.ReadInterruptedCorrectionSnapshot();
        OrderCheck.Require(final.Count == original.Count && original.All(file =>
            final.TryGetValue(file.Key, out byte[]? bytes) && bytes.AsSpan().SequenceEqual(file.Value)),
            "ORDER_CORRECTION_INSPECTION_ORIGINAL_CHANGED");

        Console.WriteLine(FormattableString.Invariant(
            $"CORRECTION_INSPECTED: job={jobId}; stage={current.Stage}; sequence={ledger.Sequence}; models={ledger.Models}; guests={ledger.Guests}; charged={ledger.ReservedSeconds}; finalReserve={ledger.FinalReserveSeconds}; action={DevelopmentOrderWorkflow.Select(claim, ledger)}; start={ledger.StartedUtcTicks}; archive={claim.ArchiveHash}; evidence={FailedPairDisposition.HashEvidence(original)}; journal={journalHash}; calculator={imported.CalculatorHash}; candidate={candidate.ArtifactHash}; operation={reservation.OperationId}; run={failure.RunId}; failure={failure.Kind}; receipt={failureHash}; report={failure.ReportHash}"));
        Console.WriteLine("PASS: original protected evidence unchanged; imported S01 and live S02 failure verified; guest absent; no completion or dispatch.");
        if (terminate)
        {
            using var gateway = new GitHubIssueGateway();
            var authority = await gateway.ObserveOrderAsync(issue, CancellationToken.None);
            await DevelopmentSandboxRunner.RequireRemovedAsync(failure.RunId);
            var disposition = owner.TerminateFailedCorrection(ledger, inspectorCommit, failure, authority);
            Console.WriteLine(FormattableString.Invariant(
                $"CORRECTION_TERMINATED: job={disposition.JobId}; outcome=known-failed; charged={disposition.ReservedSeconds}; approval={disposition.Approval.Id}"));
        }
        return 0;
    }

    internal static async Task<int> VerifyCorrectionRegistryAsync(string hostRepository, string hostCommit)
    {
        hostRepository = Path.GetFullPath(hostRepository);
        await PairAcceptanceEntry.RequireHostAsync(hostRepository, hostCommit);
        DevelopmentJobStateRoot.Open(hostRepository, null).RequireCorrectionRegistryIdle();
        Console.WriteLine("CORRECTION_REGISTRY_IDLE: all historical claims validated; no dispatch.");
        return 0;
    }

    // The reviewed pre-.gitattributes Windows host embedded CRLF verifier
    // assets. Reconstruct only these exact historical bytes for inspection.
    // Candidate and calculator bytes, reservations and manifests stay exact.
    private static void RestoreHistoricalCorrectionVerifierBytes(Dictionary<string, byte[]> files,
        OrderOperationReservation reservation)
    {
        OrderCheck.Require(reservation.OperationId == "2ab30716b6ee4c3295ceec7c5a95a60f:2"
            && reservation.SnapshotHash == "E9DB7389C0FF3858A5CEE3E93CB298E5C373A6EC964EF0B39D0C67F3FC4F8195",
            "ORDER_CORRECTION_INSPECTION_HISTORICAL_SNAPSHOT");
        var utf8 = new System.Text.UTF8Encoding(false, true);
        Restore("Demo.csproj", "54CCD87890EA060AFC3218434C66075AB8C9D8DF16D6697F51DF9BFDCCA8B828");
        Restore("Program.cs", "1CFA488C088B7808F2A101C37D96FC3B0768309B9B66ACECFB65E5DF2D51D8E6");
        Restore("PairFormatterVerifier.cs", "3A00B6995AAB7C8F445CF6C3D823A10BB88D26A2D90809C48856E0C1C99AA4FA");
        OrderCheck.Require(DevelopmentJobState.Hash(DevelopmentOrderSnapshot.CaptureBytes(files, "Demo.csproj"))
            == reservation.SnapshotHash, "ORDER_CORRECTION_INSPECTION_HISTORICAL_MANIFEST");

        void Restore(string name, string expectedHash)
        {
            byte[] bytes = utf8.GetBytes(utf8.GetString(files[name])
                .Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal));
            OrderCheck.Require(DevelopmentJobState.Hash(bytes) == expectedHash,
                "ORDER_CORRECTION_INSPECTION_HISTORICAL_ASSET");
            files[name] = bytes;
        }
    }
}
