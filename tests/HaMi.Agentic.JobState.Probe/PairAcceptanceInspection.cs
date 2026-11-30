using Akka.Actor;
using Akka.Pattern;
using HaMi.Agentic.Cli.Features.Development;

internal static partial class PersistenceBridgeProbe
{
    // One bounded diagnostic for the historical S01 interruption. The
    // original journal is never opened by the read/write Akka provider.
    // Inspection needs no current approval or credentials. Abandonment
    // additionally requires the exact authenticated owner decision; neither
    // path has a model credential or a model/guest dispatch command.
    internal static async Task<int> InspectInterruptedPairAsync(string hostRepository,
        string baselineRepository, string inspectorCommit, string jobId, bool abandon = false)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Pair acceptance inspection requires HaMi11.");

        const string historicalHost = "fe28d64ae4af97ebe34015d28d067d357c6b1790";
        const string historicalJob = "51439e36917e4d16af025c95e53d87fe";
        OrderCheck.Require(jobId == historicalJob, "ACCEPTANCE_INSPECTION_JOB");
        hostRepository = Path.GetFullPath(hostRepository);
        baselineRepository = Path.GetFullPath(baselineRepository);
        await PairAcceptanceEntry.RequireHostAsync(hostRepository, inspectorCommit);
        string workspace = DevelopmentJobStateRoot.PreparePairAcceptanceWorkspace(jobId, create: false);
        DevelopmentIsolatedRunner.ValidateStoragePaths(hostRepository, baselineRepository, workspace);
        var store = DevelopmentJobStateRoot.Open(hostRepository, workspace);

        using var owner = store.AcquireOrder(PairAcceptanceProfile.IssueNumber);
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Acceptance claim missing.");
        OrderCheck.Require(claim.JobId == jobId, "ACCEPTANCE_INSPECTION_CLAIM");
        var archive = owner.RequireArchivedOrder();
        var profile = PairAcceptanceProfile.Load();
        profile.RequireBinding(claim.Binding);
        OrderCheck.Require(archive.EffectiveLimits == profile.Policy.Defaults, "ACCEPTANCE_ARCHIVE");
        PairAcceptanceEntry.RequireHostBinding(workspace, claim, historicalHost, create: false);
        _ = await DevelopmentWorktreeGuard.ObserveOrderBaselineAsync(baselineRepository, claim.Binding);

        string database = owner.RequireOrderJournal();
        string root = Path.GetDirectoryName(database)!;
        string[] names = ["issue-73.json", "issue-73.order-approval",
            "issue-73.order.db", "issue-73.order.db.model-dispatch-1"];
        string[] allowed = [.. names, "issue-73.lock"];

        void RequireOriginalScope() =>
            OrderCheck.Require(Directory.EnumerateFileSystemEntries(root, "issue-73.*")
                .Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal).SetEquals(allowed),
                "ACCEPTANCE_INSPECTION_SCOPE");

        RequireOriginalScope();
        var original = names.ToDictionary(name => name,
            name => DevelopmentJobEvidence.ReadBoundedFile(Path.Combine(root, name), 1024 * 1024),
            StringComparer.Ordinal);
        string journalHash = DevelopmentJobState.Hash(original["issue-73.order.db"]);
        string dispatchHash = DevelopmentJobState.Hash(original["issue-73.order.db.model-dispatch-1"]);

        // The temporary, private snapshot has a separate lock/registry.
        // Its only consumer is the existing replay actor, via ReadState.
        string snapshot = Path.Combine(Path.GetTempPath(), "hami-job-probe-" + Guid.NewGuid().ToString("N"));
        var snapshotStore = DevelopmentJobStateRoot.OpenOrderProbeFixture(snapshot, create: true);
        foreach (var file in original)
        {
            using var stream = DevelopmentJobStateRoot.CreateWindowsPrivateFile(
                Path.Combine(snapshot, file.Key), FileOptions.WriteThrough);
            stream.Write(file.Value);
            stream.Flush(flushToDisk: true);
        }

        using var copiedOwner = snapshotStore.AcquireOrder(PairAcceptanceProfile.IssueNumber);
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
        var observation = DevelopmentOrderModelReconciliation.Observe(copiedOwner, ledger);
        OrderCheck.Require(current.Stage == 2 && ledger.Sequence == 1
            && ledger.Models == 1 && ledger.Guests == 0 && ledger.ReservedSeconds == 90
            && ledger.Pending == observation.Reservation
            && observation.Status == OrderModelRecoveryStatus.PendingBlocked
            && observation.Candidate is null && observation.Completion is null
            && ledger.Pending is { Step: "S01", Kind: "model" }
            && ledger.AcceptedS01 is null && ledger.AcceptedS02 is null && ledger.AcceptedOrder is null
            && DevelopmentOrderWorkflow.Select(claim, ledger) == OrderWorkflowAction.ReconcilePending,
            "ACCEPTANCE_INSPECTION_REPLAY");
        copiedOwner.RequireOrderModelDispatch(observation.Reservation);
        owner.RequireOrderModelDispatch(observation.Reservation);
        RequireOriginalScope();
        foreach (var file in original)
            OrderCheck.Require(DevelopmentJobEvidence.ReadBoundedFile(
                Path.Combine(root, file.Key), 1024 * 1024).AsSpan().SequenceEqual(file.Value),
                "ACCEPTANCE_INSPECTION_ORIGINAL_CHANGED");

        Console.WriteLine(FormattableString.Invariant(
            $"ACCEPTANCE_INSPECTED: job={jobId}; stage={current.Stage}; sequence={ledger.Sequence}; models={ledger.Models}; guests={ledger.Guests}; charged={ledger.ReservedSeconds}; recovery={observation.Status}; action={DevelopmentOrderWorkflow.Select(claim, ledger)}; start={ledger.StartedUtcTicks}; archive={claim.ArchiveHash}; journal={journalHash}; dispatch={dispatchHash}"));
        Console.WriteLine("PASS: original claim, archive, journal and dispatch bytes unchanged; snapshot retained privately.");
        if (abandon)
        {
            // Bind the new decision to the already observed historical bytes
            // and the exact reviewed abandonment executable.
            OrderCheck.Require(journalHash == "C29904A4D9B34B5B8BFC892BD90E13FF5908B5EE9366C4B6048B66793F0A3388"
                && dispatchHash == "630724B25F5AC514ED2852214475F3DF32395A8E6BEFCF868F5DCBF41B169A7D",
                "ACCEPTANCE_ABANDONMENT_HISTORICAL_PROOF");
            using var backend = store.AcquireSandboxBackend();
            using var gateway = new GitHubIssueGateway();
            var observed = await gateway.ObserveOrderAsync(PairAcceptanceProfile.IssueNumber, CancellationToken.None);
            var disposition = owner.AbandonFirstModel(ledger, inspectorCommit, journalHash, dispatchHash, observed);
            Console.WriteLine(FormattableString.Invariant(
                $"ACCEPTANCE_ABANDONED: job={disposition.JobId}; modelEffect=unknown; charged={disposition.Reservation.ReservedSeconds}; approval={disposition.Approval.Id}"));
        }

        return 0;
    }
}
