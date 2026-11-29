using Akka.Actor;
using Akka.Pattern;
using HaMi.Agentic.Cli.Features.Development;

internal static partial class PersistenceBridgeProbe
{
    private static IActorRef ImportFixtureActor(OrderJournalHost host, DevelopmentJobStateStore.Lease owner,
        string root, FailedPairHandover source)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var archive = owner.RequireArchivedOrder();
        var policy = DevelopmentOrderBudgetPolicy.Parse(System.Text.Encoding.UTF8.GetBytes(archive.BudgetPolicy));
        return host.System.ActorOf(Props.Create(() => new BridgeActor(claim, archive, archive.EffectiveLimits,
            policy, owner, false, false, false, root, null, null, CancellationToken.None, source)), "bridge");
    }

    private static async Task<BridgeState> AskImportAsync(OrderJournalHost host, IActorRef actor, object command)
    {
        Task<BridgeState> pending = actor.Ask<BridgeState>(command, Deadline, CancellationToken.None);
        await host.Guard.AwaitAsync(pending);
        return await pending;
    }

    private static async Task RejectImportAsync(Func<Task<BridgeState>> action)
    {
        try
        {
            _ = await action();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            return;
        }

        throw new InvalidOperationException("Invalid import journal operation accepted.");
    }

    private static void RejectImport(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        throw new InvalidOperationException("Invalid import reducer operation accepted.");
    }

    internal static async Task<(string EvidenceHash, DevelopmentOrderOperationLedger Ledger)> RecordImportFixtureAsync(
        OrderJournalHost host, DevelopmentJobStateStore.Lease owner, string root, FailedPairHandover source)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var actor = ImportFixtureActor(host, owner, root, source);
        var empty = await AskImportAsync(host, actor, new ReadState());
        host.Guard.RequireObserved();
        OrderCheck.Require(empty.Stage == 0 && empty.Ledger == new DevelopmentOrderOperationLedger(),
            "ORDER_IMPORTED_S01_FIXTURE_EMPTY");
        var started = await AskImportAsync(host, actor, new Advance(DevelopmentOrderOperationLedger.EncodeStart(
            new(1, claim.ArchiveHash, DateTime.UtcNow.Ticks))));
        OrderCheck.Require(started.Stage == 1
            && DevelopmentOrderWorkflow.Select(claim, started.Ledger) == OrderWorkflowAction.ImportCalculator,
            "ORDER_IMPORTED_S01_FIXTURE_START");
        await RejectImportAsync(() => AskImportAsync(host, actor, new ImportCalculator(new string('A', 64),
            DateTime.UtcNow.Ticks)));
        string hash = owner.StoreImportedCalculator(source);
        // Durable evidence without its event is not an accepted predecessor.
        OrderCheck.Require(await AskImportAsync(host, actor, new ReadState()) == started,
            "ORDER_IMPORTED_S01_ORPHAN_EVIDENCE");
        long now = DateTime.UtcNow.Ticks;
        var proposal = OrderImportedS01.Observe(owner, hash, source, now);
        string evt = DevelopmentOrderOperationLedger.EncodeImportedS01(proposal);
        RejectImport(() => started.Ledger.ImportS01(claim, proposal with { SourceDisposition = new string('0', 64) }));
        RejectImport(() => started.Ledger.ImportS01(claim, proposal with { JobId = FailedPairDisposition.HistoricalJob }));
        RejectImport(() => started.Ledger.ImportS01(claim, proposal with { ObservedUtcTicks = started.Ledger.StartedUtcTicks - 1 }));
        RejectImport(() => started.Ledger.ImportS01(claim, proposal with
        {
            ObservedUtcTicks = started.Ledger.StartedUtcTicks + TimeSpan.TicksPerSecond * 1200
        }));
        await RejectImportAsync(() => AskImportAsync(host, actor, new Advance(evt)));
        await RejectImportAsync(() => AskImportAsync(host, actor, new ImportCalculator(new string('B', 64), now)));
        var accepted = await AskImportAsync(host, actor, new ImportCalculator(hash, now));
        OrderCheck.Require(accepted.Stage == 8 && accepted.Ledger == started.Ledger.ImportS01(claim, proposal)
            && accepted.Ledger.ImportedS01 == proposal, "ORDER_IMPORTED_S01_FIXTURE_ACK");
        RequireImportedState(claim, accepted.Ledger);
        await RejectImportAsync(() => AskImportAsync(host, actor, new ImportCalculator(hash, now)));
        OrderCheck.Require(await AskImportAsync(host, actor, new ReadState()) == accepted,
            "ORDER_IMPORTED_S01_DUPLICATE_STATE");
        return (hash, accepted.Ledger);
    }

    internal static async Task ReplayImportFixtureAsync(OrderJournalHost host, DevelopmentJobStateStore.Lease owner,
        string root, FailedPairHandover source, DevelopmentOrderOperationLedger expected, string evidencePath)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var actor = ImportFixtureActor(host, owner, root, source);
        var recovered = await AskImportAsync(host, actor, new ReadState());
        host.Guard.RequireObserved();
        OrderCheck.Require(recovered.Stage == 8 && recovered.Ledger == expected, "ORDER_IMPORTED_S01_REPLAY");
        RequireImportedState(claim, recovered.Ledger);
        var imported = recovered.Ledger.ImportedS01 ?? throw new InvalidOperationException("Import missing.");
        await RejectImportAsync(() => AskImportAsync(host, actor, new ImportCalculator(imported.EvidenceHash,
            DateTime.UtcNow.Ticks)));
        byte[] original = File.ReadAllBytes(evidencePath);
        File.WriteAllBytes(evidencePath, [.. original, 0x20]);
        await RejectImportAsync(() => AskImportAsync(host, actor, new ReadState()));
    }

    private static void RequireImportedState(DevelopmentOrderClaim claim, DevelopmentOrderOperationLedger ledger)
    {
        OrderCheck.Require(ledger.Sequence == 0 && ledger.Models == 0 && ledger.Guests == 0
            && ledger.ReservedSeconds == 0 && ledger.FinalReserveSeconds == 420
            && ledger.AcceptedS01 is null && ledger.LatestCandidate is null && ledger.Pending is null
            && ledger.ImportedS01 is not null
            && DevelopmentOrderWorkflow.Select(claim, ledger) == OrderWorkflowAction.GenerateFormatter,
            "ORDER_IMPORTED_S01_ZERO_EFFECTS");
        var limits = ledger.CurrentLimits ?? throw new InvalidOperationException("Order budget missing.");
        var request = ledger.Propose(claim.JobId, "S02", "model", 90, ledger.LastUtcTicks, null);
        RejectImport(() => ledger.Reserve(claim.JobId, limits, request));
    }
}
