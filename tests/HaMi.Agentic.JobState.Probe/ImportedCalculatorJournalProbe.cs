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
        OrderJournalHost host, DevelopmentJobStateStore.Lease owner, string root, FailedPairHandover source,
        DevelopmentOrderApproval approval, OrderGitBaseline baseline)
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
        var model = await RecordImportedModelAsync(host, actor, owner, accepted.Ledger, source, approval, baseline);
        return (hash, model);
    }

    internal static async Task ReplayImportFixtureAsync(OrderJournalHost host, DevelopmentJobStateStore.Lease owner,
        string root, FailedPairHandover source, DevelopmentOrderOperationLedger expected, string evidencePath)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var actor = ImportFixtureActor(host, owner, root, source);
        var recovered = await AskImportAsync(host, actor, new ReadState());
        host.Guard.RequireObserved();
        OrderCheck.Require(recovered.Stage == 10 && recovered.Ledger == expected, "ORDER_IMPORTED_S02_REPLAY");
        OrderCheck.Require(DevelopmentOrderWorkflow.Select(claim, recovered.Ledger) == OrderWorkflowAction.VerifyFormatter
            && recovered.Ledger.Sequence == 1 && recovered.Ledger.Models == 1 && recovered.Ledger.Guests == 0
            && recovered.Ledger.ReservedSeconds == 90 && recovered.Ledger.FinalReserveSeconds == 420
            && recovered.Ledger.S01Models == 0 && recovered.Ledger.S01Guests == 0,
            "ORDER_IMPORTED_S02_REPLAY_COUNTS");
        var imported = recovered.Ledger.ImportedS01 ?? throw new InvalidOperationException("Import missing.");
        await RejectImportAsync(() => AskImportAsync(host, actor, new ImportCalculator(imported.EvidenceHash,
            DateTime.UtcNow.Ticks)));
        byte[] original = File.ReadAllBytes(evidencePath);
        File.WriteAllBytes(evidencePath, [.. original, 0x20]);
        await RejectImportAsync(() => AskImportAsync(host, actor, new ReadState()));
    }

    private static async Task<DevelopmentOrderOperationLedger> RecordImportedModelAsync(OrderJournalHost host,
        IActorRef actor, DevelopmentJobStateStore.Lease owner, DevelopmentOrderOperationLedger origin,
        FailedPairHandover source, DevelopmentOrderApproval approval, OrderGitBaseline baseline)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var descriptor = origin.ImportedS01 ?? throw new InvalidOperationException("Import missing.");
        var context = new OrderImportedModelContext(descriptor, source);
        baseline.RequireBinding(claim.Binding);
        const string model = "gpt-5.4-mini";
        var agent = new OrderAgentIdentity("fixture-s02", "1", DevelopmentJobState.Hash("fixture-s02"u8.ToArray()),
            "openai", model, DevelopmentAiGenerator.ReservedConfigurationHash("S02", model));
        OrderAgentProfile[] catalog = [new(agent, true, ["csharp"])];
        var assignment = new OrderAssignment(claim.Binding, Guid.ParseExact(claim.JobId, "N"), "S02", 1,
            agent, "Offline import model fixture", DateTimeOffset.UtcNow);
        var request = origin.Propose(claim.JobId, "S02", "model", 90, DateTime.UtcNow.Ticks,
            OrderOperationAgentBinding.FromAssignment(assignment));
        var limits = origin.CurrentLimits ?? throw new InvalidOperationException("Order budget missing.");
        RejectImport(() => (origin with { ImportedS01 = null }).Reserve(claim.JobId, limits, request));
        RejectImport(() => origin.Reserve(claim.JobId, limits, request with { Step = "S01" }));
        RejectImport(() => origin.Reserve(claim.JobId, limits, request with { ReservedSeconds = 91 }));
        var admitted = DevelopmentOrderAdmission.Decide(claim, origin, request,
            [new("S02", "guest", 420), new("FINAL", "guest", 420)]);
        var pending = await AskImportAsync(host, actor, new AdmitFormatter(request));
        DevelopmentOrderAdmission.RequireAcknowledged(claim, admitted, pending.Ledger);
        OrderCheck.Require(pending.Ledger.Pending == request && pending.Stage == 9, "ORDER_IMPORTED_S02_ACK");
        OrderCheck.Require(DevelopmentOrderModelReconciliation.Observe(owner, pending.Ledger, context).Status
            == OrderModelRecoveryStatus.PendingBlocked, "ORDER_IMPORTED_S02_UNKNOWN");
        await RejectImportAsync(() => AskImportAsync(host, actor, new AdmitFormatter(request)));

        int calls = 0;
        const string generated = "namespace HaMi.Agentic.Cli.Features.Development; internal static class PairFormatter { internal static string Format(int value, int min, int max) => FormattableString.Invariant($\"{value} [{min},{max}]\"); }";
        Task<string> Generate(string formatter, string calculator, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            OrderCheck.Require(System.Text.Encoding.UTF8.GetBytes(formatter).AsSpan().SequenceEqual(baseline.Formatter)
                && System.Text.Encoding.UTF8.GetBytes(calculator).AsSpan().SequenceEqual(source.CalculatorSource.Span),
                "ORDER_IMPORTED_S02_PROMPT_BYTES");
            calls++;
            return Task.FromResult(generated);
        }

        var result = await DevelopmentOrderModelDispatch.RunImportedS02CoreAsync(owner, pending.Ledger, request,
            approval, assignment, catalog, context, baseline.Formatter, Generate);
        var candidate = result.Candidate ?? throw new InvalidOperationException("S02 candidate missing.");
        OrderCheck.Require(calls == 1 && candidate.InputHash == OrderCandidateCheckpoint.FormatterInputHash(claim, descriptor),
            "ORDER_IMPORTED_S02_MODEL_BYTES");
        RejectImport(() => owner.ConsumeOrderModelDispatch(pending.Ledger, request, context));
        RejectImport(() => owner.RequireOrderModelDispatch(request));
        RejectImport(() => candidate.RequireFormatterInput(claim, descriptor with { EvidenceHash = new string('A', 64) }));
        var checkpointed = await AskImportAsync(host, actor, new RecordFormatter(DevelopmentOrderOperationLedger.EncodeCandidate(candidate)));
        OrderCheck.Require(checkpointed.Ledger == pending.Ledger.Checkpoint(claim, candidate),
            "ORDER_IMPORTED_S02_CANDIDATE_ACK");
        var completed = await AskImportAsync(host, actor, new RecordFormatter(
            DevelopmentOrderOperationLedger.EncodeCompletion(result.Completion)));
        OrderCheck.Require(completed.Ledger == checkpointed.Ledger.Complete(result.Completion)
            && completed.Stage == 10 && DevelopmentOrderWorkflow.Select(claim, completed.Ledger) == OrderWorkflowAction.VerifyFormatter,
            "ORDER_IMPORTED_S02_COMPLETION_ACK");
        var files = DevelopmentOrderFormatterVerifier.PrepareImported(owner, origin, completed.Ledger, context, baseline);
        OrderCheck.Require(files.Count == 5 && files["PairCalculator.cs"].AsSpan().SequenceEqual(source.CalculatorSource.Span)
            && files["PairFormatter.cs"].AsSpan().SequenceEqual(System.Text.Encoding.UTF8.GetBytes(generated))
            && files["Program.cs"].AsSpan().SequenceEqual(DevelopmentOrderFormatterVerifier.ReadAsset("Program"))
            && files["PairFormatterVerifier.cs"].AsSpan().SequenceEqual(DevelopmentOrderFormatterVerifier.ReadAsset("Checks")),
            "ORDER_IMPORTED_S02_HARNESS");
        var changed = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [DevelopmentAgentContract.PairFirst] = new byte[390],
            [DevelopmentAgentContract.PairSecond] = files["PairFormatter.cs"]
        };
        RejectImport(() => DevelopmentOrderFormatterVerifier.RequireImportedPairScope(owner, context, candidate, baseline, changed));
        var guest = completed.Ledger.Propose(claim.JobId, "S02", "guest", 420, DateTime.UtcNow.Ticks, null,
            DevelopmentJobState.Hash(DevelopmentOrderSnapshot.CaptureBytes(files, "Demo.csproj")));
        RejectImport(() => completed.Ledger.Reserve(claim.JobId, limits, guest));
        Console.WriteLine("PASS: imported S01 exact prompt bytes, one offline S02 model, protected dispatch/candidate/completion, unchanged formatter harness; guest still blocked.");
        return completed.Ledger;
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
