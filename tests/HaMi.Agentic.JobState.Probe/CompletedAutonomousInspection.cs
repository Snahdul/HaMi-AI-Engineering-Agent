using Akka.Actor;
using Akka.Pattern;
using HaMi.Agentic.Cli.Features.Development;

internal static partial class PersistenceBridgeProbe
{
    internal static async Task<int> VerifyStatusRegistryAsync(string hostRepository, string hostCommit)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Status acceptance requires HaMi11.");
        hostRepository = Path.GetFullPath(hostRepository);
        await PairAcceptanceEntry.RequireHostAsync(hostRepository, hostCommit);
        DevelopmentJobStateRoot.Open(hostRepository, null).RequireStatusRegistryBeforeStart();
        Console.WriteLine("STATUS_REGISTRY_READY: exact historical #80 terminal evidence and predecessor dispositions validated; no claim or dispatch.");
        return 0;
    }

    // Historical #80 only. No live approval, model credential, dispatch,
    // journal append to the original, or registry release in this command.
    internal static async Task<int> InspectCompletedAutonomousAsync(string hostRepository,
        string baselineRepository, string inspectorCommit)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Historical acceptance inspection requires HaMi11.");
        const int issue = FailedPairImport.AutonomousLiveIssue;
        const string historicalJob = "61b2c43039c14d9d9c2dfcdfad6875f9";
        const string historicalHost = "3f6a2b8011eea0572d22e0d50a687c4eae77aaa1";
        hostRepository = Path.GetFullPath(hostRepository);
        baselineRepository = Path.GetFullPath(baselineRepository);
        await PairAcceptanceEntry.RequireHostAsync(hostRepository, inspectorCommit);
        string workspace = DevelopmentJobStateRoot.PreparePairAcceptanceWorkspace(historicalJob, false, issue);
        DevelopmentIsolatedRunner.ValidateStoragePaths(hostRepository, baselineRepository, workspace);
        var store = DevelopmentJobStateRoot.Open(hostRepository, workspace);
        var source = store.RequireFailedPairHandover();
        using var owner = store.AcquireOrder(issue);
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("ORDER_AUTONOMOUS_TERMINAL_CLAIM");
        var archive = owner.RequireArchivedOrder();
        var policy = FailedPairImport.ReviewedAutonomousPolicy();
        OrderCheck.Require(claim.JobId == historicalJob && FailedPairImport.IsAutonomousLiveBinding(claim.Binding)
            && claim.Binding.OwnerId == 55017501 && claim.Binding.OwnerLogin == "Snahdul"
            && claim.Binding.ApprovalCommentId == 7312023407
            && claim.Binding.PolicyHash == policy.Sha256 && archive.EffectiveLimits == policy.Defaults,
            "ORDER_AUTONOMOUS_TERMINAL_BINDING");
        PairAcceptanceEntry.RequireHostBinding(workspace, claim, historicalHost, false);
        var baseline = await DevelopmentWorktreeGuard.ObserveOrderBaselineAsync(baselineRepository, claim.Binding);
        // Hold both canonical leases during the read-only snapshot and proof.
        // The copied actor can only see the private copy's SQLite and receipts.
        using var backend = owner.AcquireOrderSandboxBackend();
        var original = owner.ReadCompletedAutonomousSnapshot();
        string digest = FailedPairDisposition.HashEvidence(original);
        string journalHash = DevelopmentJobState.Hash(original["issue-80.order.db"]);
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
        OrderCheck.Require(copiedOwner.CurrentOrder == claim, "ORDER_AUTONOMOUS_TERMINAL_SNAPSHOT");
        var copiedArchive = copiedOwner.RequireArchivedOrder();
        using var host = await OrderJournalHost.OpenAsync(copiedOwner, first: false);
        BridgeState current;
        try
        {
            var actor = host.System.ActorOf(Props.Create(() => new BridgeActor(claim, copiedArchive,
                copiedArchive.EffectiveLimits, policy, copiedOwner, false, false, false, workspace,
                null, baselineRepository, CancellationToken.None, source, baseline, true, false, true,
                null, null, false, null)), "bridge");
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
        var known = ledger.KnownFormatterFailure ?? throw new InvalidOperationException("ORDER_AUTONOMOUS_TERMINAL_FAILURE");
        var formatter = current.FormatterGuest?.LatestGuestOutcome
            ?? throw new InvalidOperationException("ORDER_AUTONOMOUS_TERMINAL_FORMATTER");
        var final = current.FinalCompletion?.LatestGuestOutcome
            ?? throw new InvalidOperationException("ORDER_AUTONOMOUS_TERMINAL_FINAL");
        var terminal = ledger.AcceptedOrder ?? throw new InvalidOperationException("ORDER_AUTONOMOUS_TERMINAL_ACCEPTANCE");
        OrderCheck.Require(current.Stage == 16 && ledger.Sequence == 5 && ledger.Models == 2 && ledger.Guests == 3
            && ledger.S01Models == 0 && ledger.S01Guests == 0 && ledger.S02Models == 2 && ledger.S02Guests == 2
            && ledger.FinalGuests == 1 && ledger.ReservedSeconds == 1440 && ledger.BudgetRevision == 0
            && ledger.Pending is null && ledger.BudgetStop is null && ledger.SoftStop is null
            && ledger.AcceptedImportedPair is not null && ledger.FirstFormatterAttempt is not null
            && ledger.CorrectionFailure is null && known.Failure.Kind == GuestFailureKind.ExecutionNonzero
            && known.Failure.Reservation.OperationId == historicalJob + ":2"
            && formatter.Reservation.OperationId == historicalJob + ":4"
            && final.Reservation.OperationId == historicalJob + ":5"
            && terminal.GuestOperationId == final.Reservation.OperationId
            && DevelopmentOrderWorkflow.Select(claim, ledger) == OrderWorkflowAction.InspectCompletedOrder,
            "ORDER_AUTONOMOUS_TERMINAL_REPLAY");
        // The replay's ReadState validates both successful reports against
        // real independent inspect observations. Also check the first failed
        // run, whose original protected failure receipt is part of the proof.
        _ = owner.RequireOrderGuestFailure(known.Failure);
        await DevelopmentSandboxRunner.RequireRemovedAsync(known.Failure.RunId);
        var after = owner.ReadCompletedAutonomousSnapshot();
        OrderCheck.Require(after.Count == original.Count && original.All(file =>
            after.TryGetValue(file.Key, out byte[]? bytes) && bytes.AsSpan().SequenceEqual(file.Value)),
            "ORDER_AUTONOMOUS_TERMINAL_ORIGINAL_CHANGED");
        string terminalHash = DevelopmentJobState.Hash(OrderStorageJson.Encode(terminal, DevelopmentOrderOperationLedger.EventMaxBytes));
        Console.WriteLine(FormattableString.Invariant(
            $"AUTONOMOUS_TERMINAL_INSPECTED: job={historicalJob}; stage={current.Stage}; sequence={ledger.Sequence}; models={ledger.Models}; guests={ledger.Guests}; charged={ledger.ReservedSeconds}; archive={claim.ArchiveHash}; evidence={digest}; journal={journalHash}; terminal={terminalHash}; files={original.Count}"));
        Console.WriteLine("PASS: original #80 bytes unchanged; terminal replay and all three guest absences verified; no dispatch or registry release.");
        return 0;
    }
}
