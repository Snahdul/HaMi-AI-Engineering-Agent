using Akka.Actor;
using Akka.Pattern;
using System.ClientModel.Primitives;
using System.Net;
using System.Text.Json;
using HaMi.Agentic.Cli.Features.Development;

internal static partial class PersistenceBridgeProbe
{
    private static IActorRef ImportFixtureActor(OrderJournalHost host, DevelopmentJobStateStore.Lease owner,
        string root, FailedPairHandover source, OrderGitBaseline baseline, bool formatterDiagnostics)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var archive = owner.RequireArchivedOrder();
        var policy = DevelopmentOrderBudgetPolicy.Parse(System.Text.Encoding.UTF8.GetBytes(archive.BudgetPolicy));
        return host.System.ActorOf(Props.Create(() => new BridgeActor(claim, archive, archive.EffectiveLimits,
            policy, owner, false, false, false, root, null, null, CancellationToken.None, source, baseline,
            false, false, formatterDiagnostics)), "bridge");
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
        DevelopmentOrderApproval approval, OrderGitBaseline baseline, string baselineRepository, bool knownFailure = false,
        bool abortCorrection = false)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var actor = ImportFixtureActor(host, owner, root, source, baseline, knownFailure);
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
            ObservedUtcTicks = started.Ledger.StartedUtcTicks + TimeSpan.TicksPerSecond * approval.EffectiveLimits.Seconds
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
        var model = await RecordImportedModelAsync(host, actor, owner, accepted.Ledger, source, approval, baseline, knownFailure);
        var terminal = await RecordImportedGuestsAsync(host, actor, owner, accepted.Ledger, model, source, baseline,
            root, baselineRepository, knownFailure, approval, abortCorrection);
        return (hash, terminal);
    }

    internal static async Task ReplayImportFixtureAsync(OrderJournalHost host, DevelopmentJobStateStore.Lease owner,
        string root, FailedPairHandover source, DevelopmentOrderOperationLedger expected, string evidencePath,
        OrderGitBaseline baseline, bool knownFailure = false)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var actor = ImportFixtureActor(host, owner, root, source, baseline, knownFailure);
        var recovered = await AskImportAsync(host, actor, new ReadState());
        host.Guard.RequireObserved();
        if (expected.CurrentLimits is { } limits && FailedPairImport.IsAutonomousCorrectionBudget(limits))
        {
            OrderCheck.Require(recovered.Ledger == expected && recovered.Ledger.FirstFormatterAttempt is not null
                && recovered.Ledger.KnownFormatterFailure is not null, "ORDER_AUTONOMOUS_JOURNAL_REPLAY");
            var replayed = recovered.Ledger;
            var action = DevelopmentOrderWorkflow.Select(claim, replayed);
            if (replayed.Pending is { } pending)
            {
                OrderCheck.Require(recovered.Stage == 9 && action == OrderWorkflowAction.ReconcilePending
                    && replayed.Sequence == 3 && replayed.ReservedSeconds == 600
                    && replayed.LatestCandidate == replayed.FirstFormatterAttempt?.Candidate,
                    "ORDER_AUTONOMOUS_UNKNOWN_REPLAY");
                var context = new OrderImportedModelContext(replayed.ImportedS01
                    ?? throw new InvalidOperationException("Import missing."), source, true,
                    new OrderFormatterCorrection(replayed.FirstFormatterAttempt?.Candidate
                        ?? throw new InvalidOperationException("First candidate missing."), replayed.KnownFormatterFailure
                        ?? throw new InvalidOperationException("First failure missing.")));
                owner.RequireOrderModelDispatch(pending, imported: context);
                RejectImport(() => owner.ConsumeOrderModelDispatch(replayed, pending, context));
                await RejectImportAsync(() => AskImportAsync(host, actor, new AdmitFormatter(pending)));
                await RejectImportAsync(() => AskImportAsync(host, actor, new AcceptFormatter()));
                OrderCheck.Require(await AskImportAsync(host, actor, new ReadState()) == recovered,
                    "ORDER_AUTONOMOUS_UNKNOWN_REPLAY_UNCHANGED");
            }
            else
                OrderCheck.Require(recovered.Stage == 16 && action == OrderWorkflowAction.InspectCompletedOrder
                    && replayed.Sequence == 5 && replayed.Models == 2 && replayed.Guests == 3
                    && replayed.ReservedSeconds == 1440 && replayed.AcceptedOrder is not null,
                    "ORDER_AUTONOMOUS_TERMINAL_REPLAY");
            string receipt = host.Database + ".guest-failure-2";
            byte[] originalReceipt = File.ReadAllBytes(receipt);
            File.WriteAllBytes(receipt, [.. originalReceipt, 0x20]);
            try { await RejectImportAsync(() => AskImportAsync(host, actor, new ReadState())); }
            finally { File.WriteAllBytes(receipt, originalReceipt); }
            OrderCheck.Require(await AskImportAsync(host, actor, new ReadState()) == recovered,
                "ORDER_AUTONOMOUS_REPLAY_READBACK");
            byte[] originalImport = File.ReadAllBytes(evidencePath);
            File.WriteAllBytes(evidencePath, [.. originalImport, 0x20]);
            await RejectImportAsync(() => AskImportAsync(host, actor, new ReadState()));
            return;
        }
        if (knownFailure)
        {
            var known = recovered.Ledger.KnownFormatterFailure ?? throw new InvalidOperationException("Known failure missing.");
            OrderCheck.Require(recovered.Stage == 17 && recovered.Ledger == expected
                && DevelopmentOrderWorkflow.Select(claim, recovered.Ledger) == OrderWorkflowAction.ReviewKnownFormatterFailure,
                "ORDER_KNOWN_FAILURE_REPLAY");
            await RejectImportAsync(() => AskImportAsync(host, actor, new RecordFormatterFailure(known.Failure)));
            string receipt = host.Database + ".guest-failure-2";
            byte[] originalReceipt = File.ReadAllBytes(receipt);
            File.WriteAllBytes(receipt, [.. originalReceipt, 0x20]);
            try { await RejectImportAsync(() => AskImportAsync(host, actor, new ReadState())); }
            finally { File.WriteAllBytes(receipt, originalReceipt); }
            OrderCheck.Require(await AskImportAsync(host, actor, new ReadState()) == recovered, "ORDER_KNOWN_FAILURE_REPLAY_READBACK");
            // Match the success fixture's final tamper check. Leave only the
            // disposable import evidence invalid for the caller's readback.
            byte[] originalImport = File.ReadAllBytes(evidencePath);
            File.WriteAllBytes(evidencePath, [.. originalImport, 0x20]);
            await RejectImportAsync(() => AskImportAsync(host, actor, new ReadState()));
            return;
        }
        OrderCheck.Require(recovered.Stage == 16 && recovered.Ledger == expected, "ORDER_IMPORTED_FINAL_REPLAY");
        OrderCheck.Require(DevelopmentOrderWorkflow.Select(claim, recovered.Ledger) == OrderWorkflowAction.InspectCompletedOrder
            && recovered.Ledger.Sequence == 3 && recovered.Ledger.Models == 1 && recovered.Ledger.Guests == 2
            && recovered.Ledger.ReservedSeconds == 930 && recovered.Ledger.FinalReserveSeconds == 420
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
        FailedPairHandover source, DevelopmentOrderApproval approval, OrderGitBaseline baseline, bool knownFailure)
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
        string generated = knownFailure
            ? "namespace HaMi.Agentic.Cli.Features.Development; internal static class PairFormatter { internal static string Format(int value, int min, int max) => $\"{value} [{min},{max}]\"; }"
            : "namespace HaMi.Agentic.Cli.Features.Development; internal static class PairFormatter { internal static string Format(int value, int min, int max) => FormattableString.Invariant($\"{value} [{min},{max}]\"); }";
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
        RejectImport(() => completed.Ledger.Reserve(claim.JobId, limits, guest with { Step = "FINAL" }));
        Console.WriteLine("PASS: imported S01 exact prompt bytes, one offline S02 model, protected dispatch/candidate/completion, unchanged formatter harness.");
        return completed.Ledger;
    }

    private static async Task<DevelopmentOrderOperationLedger> RecordImportedGuestsAsync(OrderJournalHost host,
        IActorRef actor, DevelopmentJobStateStore.Lease owner, DevelopmentOrderOperationLedger origin,
        DevelopmentOrderOperationLedger model, FailedPairHandover source, OrderGitBaseline baseline,
        string root, string baselineRepository, bool knownFailure, DevelopmentOrderApproval approval, bool abortCorrection)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var context = new OrderImportedModelContext(origin.ImportedS01 ?? throw new InvalidOperationException("Import missing."),
            source, knownFailure);
        var formatterFiles = DevelopmentOrderFormatterVerifier.PrepareImported(owner, origin, model, context, baseline);
        var formatterContext = new ImportedGuestVerificationContext(origin, model, context, baseline);
        var diagnostic = knownFailure ? VerifyFormatterDiagnosticFixture() : null;
        var formatter = await RunFixtureGuestAsync(formatterContext, formatterFiles, "S02",
            DevelopmentOrderFormatterVerifier.ExpectedStdout);
        bool autonomous = FailedPairImport.IsAutonomousCorrectionBudget(approval.EffectiveLimits);
        if (knownFailure && !autonomous)
            return formatter;
        if (autonomous)
        {
            origin = formatter;
            var correction = new OrderFormatterCorrection(origin.LatestCandidate
                ?? throw new InvalidOperationException("First candidate missing."), origin.KnownFormatterFailure
                ?? throw new InvalidOperationException("First failure missing."));
            context = context with { Correction = correction };
            const string modelId = "fixture-correction";
            var agent = new OrderAgentIdentity("fixture-correction", "1",
                DevelopmentJobState.Hash("fixture-correction"u8.ToArray()), "openai", modelId,
                DevelopmentAiGenerator.ReservedConfigurationHash("S02-correction", modelId));
            OrderAgentProfile[] catalog = [new(agent, true, ["csharp"])];
            long now = DateTime.UtcNow.Ticks;
            var assignment = correction.Assignment(claim, context.Descriptor, agent, now);
            var request = origin.Propose(claim.JobId, "S02", "model", 90, now,
                OrderOperationAgentBinding.FromAssignment(assignment));
            var decision = DevelopmentOrderAdmission.Decide(claim, origin, request,
                ImportedPairVerification.RequiredAfter("S02", "model"));
            var pending = await AskImportAsync(host, actor, new AdmitFormatter(request));
            DevelopmentOrderAdmission.RequireAcknowledged(claim, decision, pending.Ledger);
            await RejectImportAsync(() => AskImportAsync(host, actor, new AdmitFormatter(request)));
            if (abortCorrection)
            {
                using var handler = new CorrectionAbortTransport();
                using var http = new HttpClient(handler);
                using var client = DevelopmentAiGenerator.CreateReservedClient("offline-fixture-key", new HttpClientPipelineTransport(http));
                bool aborted = false;
                try
                {
                    _ = await DevelopmentOrderModelDispatch.RunImportedS02CorrectionCoreAsync(owner, pending.Ledger,
                        request, approval, assignment, catalog, context, baseline.Formatter,
                        new DevelopmentAiGenerator(client, modelId));
                }
                catch (System.ClientModel.ClientResultException ex) when (ex.Status == 429) { aborted = true; }
                OrderCheck.Require(aborted && handler.Calls == 1 && await AskImportAsync(host, actor, new ReadState()) == pending,
                    "ORDER_AUTONOMOUS_ABORT_PENDING");
                owner.RequireOrderModelDispatch(request, imported: context);
                RejectImport(() => owner.ConsumeOrderModelDispatch(pending.Ledger, request, context));
                return pending.Ledger;
            }
            const string correctedSource = "namespace HaMi.Agentic.Cli.Features.Development; internal static class PairFormatter { internal static string Format(int value, int min, int max) => FormattableString.Invariant($\"{value} [{min},{max}]\"); }";
            using var fake = new DevelopmentAiGenerator.ScriptedChatClient(JsonSerializer.Serialize(new { source = correctedSource }));
            var result = await DevelopmentOrderModelDispatch.RunImportedS02CorrectionCoreAsync(owner, pending.Ledger,
                request, approval, assignment, catalog, context, baseline.Formatter,
                new DevelopmentAiGenerator(fake, modelId, requireNativeResponse: false));
            var candidate = result.Candidate ?? throw new InvalidOperationException("Correction candidate missing.");
            OrderCheck.Require(fake.Calls == 1 && candidate.ArtifactHash != correction.FailedCandidate.ArtifactHash,
                "ORDER_AUTONOMOUS_CORRECTED_SOURCE");
            var checkpointed = await AskImportAsync(host, actor, new RecordFormatter(DevelopmentOrderOperationLedger.EncodeCandidate(candidate)));
            OrderCheck.Require(checkpointed.Ledger == pending.Ledger.Checkpoint(claim, candidate), "ORDER_AUTONOMOUS_CHECKPOINT");
            var completedModel = await AskImportAsync(host, actor, new RecordFormatter(DevelopmentOrderOperationLedger.EncodeCompletion(result.Completion)));
            OrderCheck.Require(completedModel.Ledger == checkpointed.Ledger.Complete(result.Completion), "ORDER_AUTONOMOUS_MODEL_ACK");
            model = completedModel.Ledger;
            formatterFiles = DevelopmentOrderFormatterVerifier.PrepareImported(owner, origin, model, context, baseline);
            formatterContext = new ImportedGuestVerificationContext(origin, model, context, baseline);
            formatter = await RunFixtureGuestAsync(formatterContext, formatterFiles, "S02", DevelopmentOrderFormatterVerifier.ExpectedStdout);
        }
        await RejectImportAsync(() => AskImportAsync(host, actor, new AcceptOrder()));
        var accepted = await AskImportAsync(host, actor, new AcceptFormatter());
        OrderCheck.Require(accepted.Stage == 13 && accepted.Ledger.AcceptedImportedPair is not null
            && accepted.Ledger.AcceptedS01 is null && accepted.Ledger.AcceptedS02 is null
            && DevelopmentOrderWorkflow.Select(claim, accepted.Ledger) == OrderWorkflowAction.VerifyIntegration,
            "ORDER_IMPORTED_PAIR_ACK");
        await RejectImportAsync(() => AskImportAsync(host, actor, new AcceptFormatter()));
        var formatterGuest = formatter.LatestGuestOutcome ?? throw new InvalidOperationException("Guest missing.");
        var observed = ObserveFixtureGuest(claim, formatterGuest.Reservation,
            owner.RequireOrderGuestReport(formatterGuest, formatterGuest.Reservation));
        var finalFiles = ImportedPairVerification.PrepareFinal(owner, origin, model, formatter, accepted.Ledger,
            context, baseline, observed);
        OrderCheck.Require(finalFiles.Count == 4 && finalFiles["Program.cs"].AsSpan().SequenceEqual(DevelopmentOrderIntegrationVerifier.ReadProgram())
            && finalFiles["PairCalculator.cs"].AsSpan().SequenceEqual(source.CalculatorSource.Span)
            && finalFiles["PairFormatter.cs"].AsSpan().SequenceEqual(formatterFiles["PairFormatter.cs"]),
            "ORDER_IMPORTED_FINAL_HARNESS");
        RejectImport(() => ImportedPairVerification.PrepareFinal(owner, origin, model, formatter, accepted.Ledger,
            context, baseline, null));
        var finalContext = new ImportedGuestVerificationContext(origin, model, context, baseline, formatter,
            accepted.Ledger, observed);
        var completed = await RunFixtureGuestAsync(finalContext, finalFiles, "FINAL", DevelopmentOrderIntegrationVerifier.ExpectedStdout);
        var terminal = await AskImportAsync(host, actor, new AcceptOrder());
        OrderCheck.Require(terminal.Stage == 16 && terminal.Ledger.AcceptedOrder is { } final
            && terminal.Ledger == completed.AcceptOrder(claim, final)
            && DevelopmentOrderWorkflow.Select(claim, terminal.Ledger) == OrderWorkflowAction.InspectCompletedOrder,
            "ORDER_IMPORTED_FINAL_ACK");
        await RejectImportAsync(() => AskImportAsync(host, actor, new AcceptOrder()));
        Console.WriteLine("PASS: imported S02 and FINAL reserved runner with controlled transport, trusted snapshots, separate pair/terminal ACK, no external guest effects.");
        return terminal.Ledger;

        async Task<DevelopmentOrderOperationLedger> RunFixtureGuestAsync(ImportedGuestVerificationContext guestContext,
            IReadOnlyDictionary<string, byte[]> files, string step, string expectedStdout)
        {
            var before = guestContext.Before;
            var request = ImportedPairVerification.ProposeGuest(claim, before, files, step, DateTime.UtcNow.Ticks);
            var expected = DevelopmentOrderAdmission.Decide(claim, before, request,
                ImportedPairVerification.RequiredAfter(step, "guest"));
            await RejectImportAsync(() => AskImportAsync(host, actor, new AdmitPair(request)));
            owner.StoreOrderSnapshotManifest(request, DevelopmentOrderSnapshot.CaptureBytes(files, "Demo.csproj"));
            var pending = await AskImportAsync(host, actor, new AdmitPair(request));
            DevelopmentOrderAdmission.RequireAcknowledged(claim, expected, pending.Ledger);
            OrderCheck.Require(pending.Ledger.Pending == request, "ORDER_IMPORTED_GUEST_ACK");
            await RejectImportAsync(() => AskImportAsync(host, actor, step == "S02" ? (object)new AcceptFormatter() : new AcceptOrder()));
            bool failThisGuest = knownFailure && step == "S02" && before.Sequence == 1;
            string suffix = step + "-" + pending.Ledger.Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string stage = Path.Combine(root, "imported-" + suffix + "-stage");
            string results = Path.Combine(root, "imported-" + suffix + "-results");
            Directory.CreateDirectory(stage);
            Directory.CreateDirectory(results);
            foreach (var file in files)
                File.WriteAllBytes(Path.Combine(stage, file.Key), file.Value);
            string id = DevelopmentOrderGuestReconciliation.RunId(request);
            string name = "hami-code-" + id[..12];
            string absent = "error: sandbox '" + name + "' not found";
            string healthy = string.Join('\n', new[]
            {
                "Name: " + name, "Agent: shell", "Workspace: -", "Clone source: -",
                "Configured host mounts: none", "Secrets: none", "MCP mode: static",
                "MCP servers: none", "Ports: none published", "Network policy: global (local policy)",
                "Auth mode: not configured", "State: running"
            });
            string guestOutput = string.Join('\0', DevelopmentOrderSnapshot.RequireGuestRecords(stage, "Demo.csproj", request.SnapshotHash))
                + "\0" + DevelopmentOrderSnapshot.GuestEndMarker + "\0";
            bool created = false, removed = false;
            int calls = 0, executions = 0;
            Task<DevelopmentSandboxRunner.SandboxProcess> Transport(TimeSpan limit, CancellationToken token,
                string[] args, DevelopmentOrderSafetyWindow? safety)
            {
                token.ThrowIfCancellationRequested();
                OrderCheck.Require(safety is not null && limit > TimeSpan.Zero, "ORDER_IMPORTED_FIXTURE_SAFETY");
                calls++;
                DevelopmentSandboxRunner.SandboxProcess response = new(0, "", "");
                switch (args[0])
                {
                    case "inspect":
                        if (args.Contains("--json", StringComparer.Ordinal))
                            response = new(0, System.Text.Json.JsonSerializer.Serialize(new { name, id = "imported-" + step }), "");
                        else
                            response = !created || removed ? new(1, "", absent) : new(0, healthy, "");
                        break;
                    case "create": created = true; break;
                    case "rm": removed = true; break;
                    case "policy": response = new(1, "Denied: " + args[^1] + " default deny", ""); break;
                    case "exec":
                        if (args.Any(a => a.Contains("CREDENTIAL_ENV=clean", StringComparison.Ordinal)))
                            response = new(0, "CREDENTIAL_ENV=clean", "");
                        else if (args.Contains("--version", StringComparer.Ordinal))
                            response = new(0, "11.0.100", "");
                        else if (args.Contains("hami-snapshot", StringComparer.Ordinal))
                            response = new(0, guestOutput, "");
                        else if (args.Contains("run", StringComparer.Ordinal))
                        {
                            executions++;
                            response = failThisGuest
                                ? diagnostic ?? throw new InvalidOperationException("Diagnostic fixture missing.")
                                : new(0, expectedStdout + "\n", "");
                        }
                        break;
                }
                return Task.FromResult(response);
            }

            Task<ReservedGuestResult> Run() => DevelopmentSandboxRunner.RunReservedCoreAsync(
                baselineRepository, stage, results, owner, pending.Ledger, request, Transport,
                imported: guestContext);
            string program = Path.Combine(stage, "Program.cs");
            byte[] original = File.ReadAllBytes(program);
            File.WriteAllBytes(program, [.. original, 0x20]);
            try
            {
                bool rejected = false;
                try { _ = await Run(); }
                catch (InvalidOperationException) { rejected = true; }
                OrderCheck.Require(rejected && calls == 0, "ORDER_IMPORTED_FIXTURE_MUTATION");
            }
            finally
            {
                File.WriteAllBytes(program, original);
            }

            var result = await Run();
            OrderCheck.Require(created && removed && executions == 1, "ORDER_IMPORTED_FIXTURE_TRANSPORT");
            RejectImport(() => owner.ConsumeOrderGuestDispatch(pending.Ledger, request));
            if (failThisGuest)
            {
                var failure = result is GuestRunFailed failed ? failed.Failure
                    : throw new InvalidOperationException("Expected known failure.");
                var candidate = pending.Ledger.LatestCandidate ?? throw new InvalidOperationException("Candidate missing.");
                var known = OrderKnownFormatterFailure.FromProtected(owner, candidate, failure);
                OrderCheck.Require(failure.Kind == GuestFailureKind.ExecutionNonzero && known.ExitCode == 1
                    && known.Version == 2 && known.Diagnostic == OrderFormatterDiagnostic.CultureMinus
                    && known.Feedback == OrderFormatterDiagnostic.CultureFeedback
                    && DevelopmentOrderWorkflow.Select(claim, pending.Ledger) == OrderWorkflowAction.ReconcilePending
                    && !known.Encode().Contains("synthetic private diagnostic", StringComparison.Ordinal), "ORDER_KNOWN_FAILURE_FIXTURE");
                RejectImport(() => pending.Ledger.CompleteKnownFormatterFailure(claim, known with { Diagnostic = "untrusted" }));
                RejectImport(() => pending.Ledger.CompleteKnownFormatterFailure(claim, known with { Version = 1 }));
                byte[] protectedReport = owner.RequireOrderGuestFailure(failure);
                var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
                { WriteIndented = true };
                var report = System.Text.Json.JsonSerializer.Deserialize<DevelopmentSandboxRunner.SandboxRunReport>(protectedReport, options)
                    ?? throw new InvalidOperationException("Diagnostic report missing.");
                foreach (var invalid in new[]
                {
                    report with { FormatterDiagnostic = "untrusted" },
                    report with { SchemaVersion = 5 },
                    report with { TimedOut = true },
                    report with { SandboxRemovalSucceeded = false }
                })
                    OrderCheck.Require(DevelopmentOrderGuestReconciliation.ClassifyFailure(request,
                        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(invalid, options)) == GuestFailureKind.Unconfirmed,
                        "ORDER_FORMATTER_DIAGNOSTIC_REPORT_REJECT");
                RejectImport(() => pending.Ledger.CompleteKnownFormatterFailure(claim, known with { CandidateHash = new string('0', 64) }));
                RejectImport(() => pending.Ledger.CompleteKnownFormatterFailure(claim, known with { Feedback = "untrusted" }));
                await RejectImportAsync(() => AskImportAsync(host, actor, new RecordFormatterFailure(failure with { ReportHash = new string('0', 64) })));
                var knownState = await AskImportAsync(host, actor, new RecordFormatterFailure(failure));
                var ledger = knownState.Ledger;
                OrderCheck.Require(knownState.Stage == 17 && ledger == pending.Ledger.CompleteKnownFormatterFailure(claim, known)
                    && ledger.Pending is null && ledger.LastOutcome == "failed" && ledger.KnownFormatterFailure == known
                    && ledger.ReservedSeconds == 510 && ledger.FinalReserveSeconds == 420
                    && ledger.ImportedS01 == origin.ImportedS01 && ledger.LatestCandidate == candidate
                    && ledger.AcceptedImportedPair is null && ledger.AcceptedOrder is null && ledger.FinalGuests == 0
                    && DevelopmentOrderWorkflow.Select(claim, ledger) == (FailedPairImport.IsAutonomousCorrectionBudget(approval.EffectiveLimits)
                        ? OrderWorkflowAction.CorrectFormatter : OrderWorkflowAction.ReviewKnownFormatterFailure),
                    "ORDER_KNOWN_FAILURE_ACK");
                RejectImport(() => ledger.CompleteKnownFormatterFailure(claim, known));
                var limits = ledger.CurrentLimits ?? throw new InvalidOperationException("Budget missing.");
                RejectImport(() => ledger.Reserve(claim.JobId, limits, request with { OperationId = claim.JobId + ":3" }));
                await RejectImportAsync(() => AskImportAsync(host, actor, new RecordFormatterFailure(failure)));
                await RejectImportAsync(() => AskImportAsync(host, actor, new AcceptFormatter()));
                await RejectImportAsync(() => AskImportAsync(host, actor, new AcceptOrder()));
                Console.WriteLine("PASS: known S02 failure acknowledged; redacted feedback, candidate and report bound; no retry or acceptance.");
                return ledger;
            }
            var outcome = ReservedGuestResults.RequireSuccess(result);
            await RejectImportAsync(() => AskImportAsync(host, actor, step == "S02"
                ? (object)new RecordFormatterGuest(outcome with { ReportHash = new string('0', 64) })
                : new RecordIntegrationGuest(outcome with { ReportHash = new string('0', 64) })));
            var done = await AskImportAsync(host, actor, step == "S02"
                ? (object)new RecordFormatterGuest(outcome) : new RecordIntegrationGuest(outcome));
            OrderCheck.Require(done.Ledger == pending.Ledger.CompleteGuest(outcome), "ORDER_IMPORTED_GUEST_COMPLETION_ACK");
            return done.Ledger;
        }
    }

    private sealed class CorrectionAbortTransport : HttpMessageHandler
    {
        internal int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("{\"error\":{\"message\":\"offline fixture rejection\",\"type\":\"fixture_error\"}}",
                    System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    private static DevelopmentSandboxRunner.SandboxProcess VerifyFormatterDiagnosticFixture()
    {
        static DevelopmentSandboxRunner.SandboxProcess Execute(Func<int, int, int, string> format)
        {
            using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            using var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            int code = HaMi.Agentic.Verification.PairFormatterDiagnostic.Verify(format, output, error);
            return new(code, output.ToString(), error.ToString());
        }

        var failed = Execute((value, min, max) => $"{value} [{min},{max}]");
        var passed = Execute((value, min, max) => FormattableString.Invariant($"{value} [{min},{max}]"));
        var arbitrary = Execute((_, _, _) => "synthetic private diagnostic");
        OrderCheck.Require(OrderFormatterDiagnostic.Observe(failed.ExitCode, failed.Output, failed.Error)
            == OrderFormatterDiagnostic.CultureMinus && passed.ExitCode == 0
            && DevelopmentOrderFormatterVerifier.MatchesOutput(passed.Output, passed.Error)
            && arbitrary.ExitCode == 1 && arbitrary.Error.Length == 0
            && OrderFormatterDiagnostic.Observe(arbitrary.ExitCode, arbitrary.Output, arbitrary.Error) is null
            && OrderFormatterDiagnostic.Observe(0, failed.Output, failed.Error) is null
            && OrderFormatterDiagnostic.Observe(1, "unexpected", failed.Error) is null
            && OrderFormatterDiagnostic.Observe(1, "", failed.Error + "synthetic private diagnostic") is null,
            "ORDER_FORMATTER_DIAGNOSTIC_FIXTURE");
        Console.WriteLine("PASS: actual trusted formatter delegates, invariant success, culture mismatch diagnosis and redaction.");
        return failed;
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
