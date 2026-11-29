using Akka.Actor;
using Akka.Pattern;
using HaMi.Agentic.Cli.Features.Development;

internal static partial class PersistenceBridgeProbe
{
    // Bounded read-only inspection of the historical failed formatter.
    // Copy the original protected evidence under its exclusive issue lease.
    // Replay on a private copy; never adopt the old raw report as completion.
    internal static async Task<int> InspectFailedFormatterAsync(string hostRepository,
        string baselineRepository, string inspectorCommit, string jobId, bool abandon = false)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Pair acceptance inspection requires HaMi11.");

        const string historicalHost = "1cac97be4d06731a1e539bc2f5f98ccd702af126";
        const string historicalJob = "00565f56e7a24728bfe4866273a5d6ab";
        const string calculatorHash = "0BE8565E821C90C5BEB74C7CA8ED07030E38F9F8B481F0C5F85E5497FC7A6C69";
        const string formatterRun = "b302f4752039a450729920f7f9cb0948";
        const string formatterSnapshot = "E9DB7389C0FF3858A5CEE3E93CB298E5C373A6EC964EF0B39D0C67F3FC4F8195";
        const int issue = PairAcceptanceProfile.SuccessorIssueNumber;
        OrderCheck.Require(jobId == historicalJob, "ACCEPTANCE_INSPECTION_JOB");
        hostRepository = Path.GetFullPath(hostRepository);
        baselineRepository = Path.GetFullPath(baselineRepository);
        await PairAcceptanceEntry.RequireHostAsync(hostRepository, inspectorCommit);
        string workspace = DevelopmentJobStateRoot.PreparePairAcceptanceWorkspace(jobId, create: false, issue: issue);
        DevelopmentIsolatedRunner.ValidateStoragePaths(hostRepository, baselineRepository, workspace);
        var store = DevelopmentJobStateRoot.Open(hostRepository, workspace);
        using var owner = store.AcquireOrder(issue);
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Acceptance claim missing.");
        OrderCheck.Require(claim.JobId == jobId, "ACCEPTANCE_INSPECTION_CLAIM");
        var profile = PairAcceptanceProfile.Load(issue);
        profile.RequireBinding(claim.Binding);
        var archive = owner.RequireArchivedOrder();
        OrderCheck.Require(archive.EffectiveLimits == profile.Policy.Defaults, "ACCEPTANCE_ARCHIVE");
        PairAcceptanceEntry.RequireHostBinding(workspace, claim, historicalHost, create: false);
        var baseline = await DevelopmentWorktreeGuard.ObserveOrderBaselineAsync(baselineRepository, claim.Binding);
        var original = owner.ReadInterruptedPairSnapshot();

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
        OrderCheck.Require(copiedOwner.CurrentOrder == claim, "ACCEPTANCE_INSPECTION_SNAPSHOT");
        var copiedArchive = copiedOwner.RequireArchivedOrder();
        using var host = await OrderJournalHost.OpenAsync(copiedOwner, first: false);
        BridgeState current;
        try
        {
            var actor = host.System.ActorOf(Props.Create(() => new BridgeActor(claim, copiedArchive,
                copiedArchive.EffectiveLimits, profile.Policy, copiedOwner, true, false, true, workspace,
                profile, baselineRepository)), "bridge");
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
        var reservation = ledger.Pending ?? throw new InvalidOperationException("Pending formatter guest missing.");
        var accepted = ledger.AcceptedS01 ?? throw new InvalidOperationException("S01 acceptance missing.");
        var calculatorModel = current.CalculatorModel ?? throw new InvalidOperationException("Calculator model missing.");
        var calculatorGuest = current.CalculatorGuest ?? throw new InvalidOperationException("Calculator guest missing.");
        var calculatorAcceptance = current.FormatterInputState ?? throw new InvalidOperationException("Calculator acceptance history missing.");
        var formatterModel = current.FormatterModel ?? throw new InvalidOperationException("Formatter model missing.");
        var formatterCandidate = formatterModel.LatestCandidate ?? throw new InvalidOperationException("Formatter candidate missing.");
        var calculatorOutcome = calculatorGuest.LatestGuestOutcome ?? throw new InvalidOperationException("Calculator outcome missing.");
        OrderCheck.Require(current.Stage == 11 && ledger.Sequence == 4 && ledger.Models == 2 && ledger.Guests == 2
            && ledger.ReservedSeconds == 1020 && ledger.StartedUtcTicks == 639315450359186633L
            && ledger.BudgetRevision == 0 && ledger.BudgetStop is null && ledger.SoftStop is null
            && accepted == calculatorAcceptance.AcceptedS01 && accepted.Candidate.ArtifactHash == calculatorHash
            && ledger.AcceptedS02 is null && ledger.AcceptedOrder is null
            && current.FormatterGuest is null && current.FinalCompletion is null
            && reservation is { Step: "S02", Kind: "guest", ReservedSeconds: 420 }
            && reservation.OperationId == jobId + ":4" && reservation.SnapshotHash == formatterSnapshot
            && DevelopmentOrderGuestReconciliation.RunId(reservation) == formatterRun
            && ledger == formatterModel.Reserve(claim.JobId, archive.EffectiveLimits, reservation)
            && DevelopmentOrderWorkflow.Select(claim, ledger) == OrderWorkflowAction.ReconcilePending,
            "ACCEPTANCE_INSPECTION_REPLAY");

        var firstModel = DevelopmentOrderModelReconciliation.Observe(owner, calculatorModel);
        var secondModel = DevelopmentOrderModelReconciliation.Observe(owner, formatterModel);
        OrderCheck.Require(firstModel.Status == OrderModelRecoveryStatus.Generated && firstModel.Candidate == accepted.Candidate
            && secondModel.Status == OrderModelRecoveryStatus.Generated && secondModel.Candidate == formatterCandidate,
            "ACCEPTANCE_INSPECTION_MODEL_HISTORY");
        owner.RequireOrderGuestDispatch(reservation);

        // Independent, read-only S01 observation through the original
        // account's backend lock; no synthetic guest completion.
        var observed = await DevelopmentSandboxRunner.RequireProtectedGuestAsync(owner, calculatorOutcome);
        var inputs = DevelopmentOrderFormatterVerifier.RequireInputs(owner, calculatorModel, calculatorGuest,
            calculatorAcceptance, observed, baseline, CalculatorRecoveryPair(workspace));
        DevelopmentOrderFormatterVerifier.RequirePairScope(owner, accepted, formatterCandidate, baseline,
            DevelopmentOrderCalculatorVerifier.ReadStagedPair(Path.Combine(workspace, "formatter-stage")));
        DevelopmentOrderFormatterVerifier.RequireGuestSnapshot(owner, calculatorAcceptance, formatterModel, inputs,
            reservation, Path.Combine(workspace, "formatter-verification"));

        // The historical raw report is diagnostic only. Even a matching
        // report and fresh absence do not recreate a lost live observation.
        string rawPath = Path.Combine(workspace, "results", "reports", "hami-code-" + formatterRun, "report.json");
        byte[] raw = DevelopmentJobEvidence.ReadBoundedFile(rawPath, DevelopmentOrderGuestReconciliation.MaxReportBytes);
        var failure = DevelopmentOrderGuestReconciliation.ClassifyFailure(reservation, raw);
        OrderCheck.Require(failure == GuestFailureKind.ExecutionNonzero, "ACCEPTANCE_INSPECTION_DIAGNOSTIC");
        using var backend = owner.AcquireOrderSandboxBackend();
        await DevelopmentSandboxRunner.RequireRemovedAsync(formatterRun);

        var final = owner.ReadInterruptedPairSnapshot();
        OrderCheck.Require(final.Count == original.Count && original.All(file =>
            final.TryGetValue(file.Key, out byte[]? bytes) && bytes.AsSpan().SequenceEqual(file.Value)),
            "ACCEPTANCE_INSPECTION_ORIGINAL_CHANGED");
        string evidenceHash = FailedPairDisposition.HashEvidence(original);

        Console.WriteLine(FormattableString.Invariant(
            $"ACCEPTANCE_FAILED_PAIR_INSPECTED: job={jobId}; stage={current.Stage}; sequence={ledger.Sequence}; models={ledger.Models}; guests={ledger.Guests}; charged={ledger.ReservedSeconds}; action={DevelopmentOrderWorkflow.Select(claim, ledger)}; start={ledger.StartedUtcTicks}; archive={claim.ArchiveHash}; evidence={evidenceHash}; calculator={accepted.Candidate.ArtifactHash}; formatter={formatterCandidate.ArtifactHash}; journal={DevelopmentJobState.Hash(original["issue-74.order.db"])}; dispatch={DevelopmentJobState.Hash(original["issue-74.order.db.guest-dispatch-4"])}; diagnostic={DevelopmentJobState.Hash(raw)}"));
        Console.WriteLine("PASS: original protected evidence unchanged; S01 acceptance revalidated; S02 guest absent; raw report diagnostic only; no completion or dispatch.");
        if (abandon)
        {
            using var gateway = new GitHubIssueGateway();
            var authority = await gateway.ObserveOrderAsync(issue, CancellationToken.None);
            // The backend lock remains held; both guest absences are
            // independently observed again immediately before disposition.
            await DevelopmentSandboxRunner.RequireRemovedAsync(calculatorOutcome.RunId);
            await DevelopmentSandboxRunner.RequireRemovedAsync(formatterRun);
            var disposition = owner.AbandonFailedPair(ledger, inspectorCommit, evidenceHash,
                DevelopmentJobState.Hash(raw), authority);
            Console.WriteLine(FormattableString.Invariant(
                $"ACCEPTANCE_FAILED_PAIR_ABANDONED: job={disposition.JobId}; guestEffect=unconfirmed; charged={disposition.ReservedSeconds}; calculator={disposition.CalculatorHash}; approval={disposition.Approval.Id}"));
        }

        return 0;
    }
}
