using System.Text;
using System.Text.Json;
using Akka.Actor;
using HaMi.Agentic.Cli.Features.Development;

internal static partial class PersistenceBridgeProbe
{
    // Same durable pair actor and independent evidence gates, now
    // consuming the selected specialists instead of fixed assignments. The
    // controlled model/guest transports exercise one complete pair lifecycle;
    // actual Akka/SQLite/lease recovery retains both independent acceptances.
    internal static async Task SelfTestSelectionPairAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "hami-job-probe-" + Guid.NewGuid().ToString("N"));
        var store = DevelopmentJobStateRoot.OpenOrderProbeFixture(root, create: true);
        const string calculatorSource = "namespace HaMi.Agentic.Cli.Features.Development;\n"
            + "internal static class PairCalculator { internal static int Clamp(int value, int min, int max) => System.Math.Clamp(value, min, max); }\n";
        const string formatterSource = "namespace HaMi.Agentic.Cli.Features.Development;\n"
            + "internal static class PairFormatter { internal static string Format(int value, int min, int max) => "
            + "System.FormattableString.Invariant($\"{value} [{min},{max}]\"); }\n";
        using var calculatorSelector = new DevelopmentAiGenerator.ScriptedChatClient(
            """{"agentId":"fixture-calculator-boundaries","rationale":"Matches the integer boundary criteria."}""");
        using var formatterSelector = new DevelopmentAiGenerator.ScriptedChatClient(
            """{"agentId":"fixture-formatter-culture","rationale":"Matches the culture-invariant formatting objective."}""");
        using var generatorClient = new DevelopmentAiGenerator.ScriptedChatClient(JsonSerializer.Serialize(new { source = calculatorSource }));
        using var formatterClient = new DevelopmentAiGenerator.ScriptedChatClient(JsonSerializer.Serialize(new { source = formatterSource }));
        try
        {
            await CreateCalculatorRepositoryAsync(root);
            var baseline = await DevelopmentWorktreeGuard.ObserveOrderBaselineAsync(CalculatorRepository(root));
            var approval = FixtureApproval(gitBaseline: baseline, selectionBudget: true);
            var policy = approval.BudgetPolicy;
            var standard = OrderAgentCatalog.CreatePair("fixture-standard");
            var calculator = standard.Eligible(approval, "S01").Single();
            var formatter = standard.Eligible(approval, "S02").Single();
            var calculatorSpecialist = Specialist("S01", "fixture-integer-boundaries", "fixture-calculator-boundaries",
                "Synthetic specialist for integer boundary cases.");
            var formatterSpecialist = Specialist("S02", "fixture-culture", "fixture-formatter-culture",
                "Synthetic specialist for invariant culture formatting.");
            var catalog = new OrderAgentCatalog([calculator, formatter, calculatorSpecialist, formatterSpecialist]);

            OrderAgentCatalogEntry Specialist(string step, string model, string id, string specialization)
            {
                var entry = OrderAgentCatalog.CreatePair(model).Eligible(approval, step).Single();
                return entry with
                {
                    Specialization = specialization,
                    Profile = entry.Profile with
                    {
                        Identity = entry.Profile.Identity with
                        {
                            Id = id,
                            ProfileHash = DevelopmentJobState.Hash(Encoding.UTF8.GetBytes(id + ":" + model + ":" + specialization))
                        }
                    }
                };
            }

            async Task<BridgeState> ChooseAsync(OrderJournalHost host, IActorRef actor, DevelopmentJobStateStore.Lease owner,
                BridgeState current, string step, DevelopmentAiGenerator.ScriptedChatClient selector, OrderAgentIdentity expectedAgent)
            {
                var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Claim missing.");
                var intent = OrderSelectionIntent.Create(claim, approval, step, catalog, SelectionFixtureModel);
                var request = current.Ledger.Propose(claim.JobId, step, "selection", 30, DateTime.UtcNow.Ticks, null, intent.Digest());
                var admission = DevelopmentOrderAdmission.Decide(claim, current.Ledger, request, SelectionRequiredAfter(policy, step));
                var pending = await AskImportAsync(host, actor, new AdmitSelection(request, intent));
                DevelopmentOrderAdmission.RequireAcknowledged(claim, admission, pending.Ledger);
                OrderCheck.Require(pending.Ledger.Pending == request, "ORDER_SELECTION_PAIR_ACK");
                using var deadline = DevelopmentOrderDispatchDeadline.Start(pending.Ledger, request, CancellationToken.None);
                owner.ConsumeOrderSelectionDispatch(approval, catalog, pending.Ledger, request);
                var decision = await OrderAgentSelection.SelectOfflineAsync(approval, Guid.ParseExact(claim.JobId, "N"),
                    step, 1, catalog, selector, SelectionFixtureModel, deadline.Token);
                OrderCheck.Require(selector.Calls == 1 && decision.Assignment.Agent == expectedAgent,
                    "ORDER_SELECTION_PAIR_DECISION");
                var record = new OrderSelectionRecord(1, intent, request, decision, DateTime.UtcNow.Ticks);
                owner.StoreOrderSelectionRecord(approval, catalog, pending.Ledger, record);
                var selected = await AskImportAsync(host, actor, new CommitSelection(record));
                OrderCheck.Require(selected.Ledger == pending.Ledger.RecordSelection(claim, approval, catalog, record),
                    "ORDER_SELECTION_PAIR_DECISION_ACK");
                return selected;
            }

            DevelopmentOrderClaim claim;
            BridgeState acceptedCalculator;
            using (var owner = store.AcquireOrder(approval.Binding.IssueNumber))
            {
                owner.ClaimOrder(Guid.NewGuid().ToString("N"), approval);
                claim = owner.CurrentOrder ?? throw new InvalidOperationException("Claim missing.");
                using var host = await OrderJournalHost.OpenAsync(owner, first: true);
                try
                {
                    owner.StoreOrderSelectionCatalog(approval, catalog);
                    var actor = SelectionFixtureActor(host, owner, root, approval, catalog, pairExecution: true);
                    var current = await AskImportAsync(host, actor, new ReadState());
                    OrderCheck.Require(current.Stage == 0, "ORDER_SELECTION_PAIR_INITIAL");
                    current = await AskImportAsync(host, actor, new Advance(DevelopmentOrderOperationLedger.EncodeStart(
                        new(1, claim.ArchiveHash, DateTime.UtcNow.Ticks))));
                    // S02 may not be selected merely because the plan names it.
                    var premature = OrderSelectionIntent.Create(claim, approval, "S02", catalog, SelectionFixtureModel);
                    var prematureRequest = current.Ledger.Propose(claim.JobId, "S02", "selection", 30,
                        DateTime.UtcNow.Ticks, null, premature.Digest());
                    await RejectImportAsync(() => AskImportAsync(host, actor, new AdmitSelection(prematureRequest, premature)));
                    OrderCheck.Require((await AskImportAsync(host, actor, new ReadState())).Ledger == current.Ledger
                        && formatterSelector.Calls == 0, "ORDER_SELECTION_PAIR_DEPENDENCY");
                    current = await ChooseAsync(host, actor, owner, current, "S01", calculatorSelector, calculatorSpecialist.Profile.Identity);
                    var assignment = current.Ledger.S01Selection?.Decision.Assignment
                        ?? throw new InvalidOperationException("S01 selection missing.");
                    var wrong = current.Ledger.Propose(claim.JobId, "S01", "model", 30, DateTime.UtcNow.Ticks,
                        OrderOperationAgentBinding.FromAssignment(assignment with { Agent = calculator.Profile.Identity }));
                    await RejectImportAsync(() => AskImportAsync(host, actor, new AdmitPair(wrong)));
                    var modelRequest = current.Ledger.Propose(claim.JobId, "S01", "model", 30, DateTime.UtcNow.Ticks,
                        OrderOperationAgentBinding.FromAssignment(assignment));
                    var modelAdmission = DevelopmentOrderAdmission.Decide(claim, current.Ledger, modelRequest, PairRequiredAfter(1, policy));
                    current = await AskImportAsync(host, actor, new AdmitPair(modelRequest));
                    DevelopmentOrderAdmission.RequireAcknowledged(claim, modelAdmission, current.Ledger);
                    OrderCheck.Require(current.Stage == 2 && current.Ledger.Pending == modelRequest, "ORDER_SELECTION_PAIR_MODEL_ACK");
                    var generator = new DevelopmentAiGenerator(generatorClient, assignment.Agent.Model, requireNativeResponse: false);
                    var generated = await DevelopmentOrderModelDispatch.RunS01CoreAsync(owner, current.Ledger, modelRequest,
                        approval, assignment, catalog.Eligible(approval, "S01").Select(e => e.Profile).ToArray(), baseline.Calculator, generator);
                    var candidate = generated.Candidate ?? throw new InvalidOperationException("Candidate missing.");
                    OrderCheck.Require(generatorClient.Calls == 1 && generatorClient.Options?.ModelId == assignment.Agent.Model
                        && candidate.ArtifactHash == DevelopmentJobState.Hash(Encoding.UTF8.GetBytes(calculatorSource)),
                        "ORDER_SELECTION_PAIR_SELECTED_DISPATCH");
                    current = await AskImportAsync(host, actor, new Advance(DevelopmentOrderOperationLedger.EncodeCandidate(candidate)));
                    _ = await DevelopmentOrderCompletion.RecordModelAsync(owner, current.Ledger, generated.Completion, async completion =>
                    {
                        current = await AskImportAsync(host, actor, new Advance(DevelopmentOrderOperationLedger.EncodeCompletion(completion)));
                        return current.Ledger;
                    });
                    OrderCheck.Require(current.Stage == 7 && DevelopmentOrderWorkflow.Select(claim, current.Ledger) == OrderWorkflowAction.VerifyCalculator,
                        "ORDER_SELECTION_PAIR_GENERATED");
                    CreateCalculatorStage(root, owner, current.Ledger);
                    var guest = DevelopmentOrderCalculatorVerifier.ProposeGuest(owner, current.Ledger, 30, DateTime.UtcNow.Ticks);
                    string verification = Path.Combine(root, "calculator-verification");
                    Directory.CreateDirectory(verification);
                    foreach (var file in DevelopmentOrderCalculatorVerifier.Prepare(owner, current.Ledger))
                        File.WriteAllBytes(Path.Combine(verification, file.Key), file.Value);
                    DevelopmentOrderCalculatorVerifier.StoreGuestSnapshot(owner, current.Ledger, guest, verification);
                    var guestAdmission = DevelopmentOrderAdmission.Decide(claim, current.Ledger, guest, PairRequiredAfter(7, policy));
                    current = await AskImportAsync(host, actor, new AdmitPair(guest));
                    DevelopmentOrderAdmission.RequireAcknowledged(claim, guestAdmission, current.Ledger);
                    OrderCheck.Require(current.Ledger.Pending == guest, "ORDER_SELECTION_PAIR_GUEST_ACK");
                    owner.ConsumeOrderGuestDispatch(current.Ledger, guest);
                    // Same controlled guest observation as the existing Pair
                    // recovery probe. This does not execute generated code.
                    var report = new DevelopmentSandboxRunner.SandboxRunReport(5,
                        DevelopmentOrderGuestReconciliation.RunId(guest), "Demo.csproj", "run",
                        0, 0, 0, false, 1, 1, 1, 1, 1, 1, 6, true, null,
                        guest.SnapshotHash, DevelopmentOrderCalculatorVerifier.Id);
                    byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
                    var outcome = ObserveFixtureGuest(claim, guest, bytes) ?? throw new InvalidOperationException("Guest observation missing.");
                    owner.StoreOrderGuestReport(outcome, guest, bytes);
                    _ = await DevelopmentOrderCompletion.RecordGuestAsync(claim, current.Ledger, outcome, async observed =>
                    {
                        current = await AskImportAsync(host, actor, new Advance(DevelopmentOrderOperationLedger.EncodeGuestOutcome(observed)));
                        return current.Ledger;
                    });
                    OrderCheck.Require(current.Stage == 6 && current.Ledger.AcceptedS01 is null,
                        "ORDER_SELECTION_PAIR_VERIFIED_NOT_ACCEPTED");
                    acceptedCalculator = await AskImportAsync(host, actor, new AcceptCalculator());
                    OrderCheck.Require(acceptedCalculator.Stage == 8 && acceptedCalculator.Ledger.AcceptedS01?.Candidate == candidate
                        && acceptedCalculator.Ledger is { Models: 2, Guests: 1, Sequence: 3, ReservedSeconds: 90, Pending: null },
                        "ORDER_SELECTION_PAIR_S01_ACCEPTED");
                    host.Guard.RequireObserved();
                }
                finally
                {
                    await host.StopAsync();
                }
            }

            BridgeState selectedFormatter;
            using (var owner = store.AcquireOrder(approval.Binding.IssueNumber))
            {
                OrderCheck.Require(owner.CurrentOrder == claim, "ORDER_SELECTION_PAIR_REOPEN_CLAIM");
                using var host = await OrderJournalHost.OpenAsync(owner, first: false);
                try
                {
                    var actor = SelectionFixtureActor(host, owner, root, approval, catalog, pairExecution: true);
                    var recovered = await AskImportAsync(host, actor, new ReadState());
                    OrderCheck.Require(recovered == acceptedCalculator && generatorClient.Calls == 1 && calculatorSelector.Calls == 1,
                        "ORDER_SELECTION_PAIR_S01_REPLAY");
                    // The accepted predecessor must still be present, exact
                    // and independently correlated before choosing S02.
                    string stagedCalculator = Path.Combine(CalculatorStage(root), "PairCalculator.cs");
                    byte[] original = File.ReadAllBytes(stagedCalculator);
                    File.WriteAllBytes(stagedCalculator, [.. original, 0x20]);
                    try
                    {
                        var intent = OrderSelectionIntent.Create(claim, approval, "S02", catalog, SelectionFixtureModel);
                        var request = recovered.Ledger.Propose(claim.JobId, "S02", "selection", 30,
                            DateTime.UtcNow.Ticks, null, intent.Digest());
                        await RejectImportAsync(() => AskImportAsync(host, actor, new AdmitSelection(request, intent)));
                    }
                    finally
                    {
                        File.WriteAllBytes(stagedCalculator, original);
                    }
                    OrderCheck.Require((await AskImportAsync(host, actor, new ReadState())) == recovered && formatterSelector.Calls == 0,
                        "ORDER_SELECTION_PAIR_TAMPER");
                    selectedFormatter = await ChooseAsync(host, actor, owner, recovered, "S02", formatterSelector, formatterSpecialist.Profile.Identity);
                    OrderCheck.Require(selectedFormatter.Stage == 8 && selectedFormatter.Ledger.AcceptedS01 == recovered.Ledger.AcceptedS01
                        && selectedFormatter.CalculatorGuest == recovered.CalculatorGuest && selectedFormatter.CalculatorModel == recovered.CalculatorModel
                        && selectedFormatter.Ledger is { Models: 3, Guests: 1, Sequence: 4, ReservedSeconds: 120, Pending: null }
                        && DevelopmentOrderWorkflow.Select(claim, selectedFormatter.Ledger) == OrderWorkflowAction.GenerateFormatter,
                        "ORDER_SELECTION_PAIR_S02_SELECTED");
                    host.Guard.RequireObserved();
                }
                finally
                {
                    await host.StopAsync();
                }
            }

            BridgeState terminal;
            using (var owner = store.AcquireOrder(approval.Binding.IssueNumber))
            {
                using var host = await OrderJournalHost.OpenAsync(owner, first: false);
                try
                {
                    var actor = SelectionFixtureActor(host, owner, root, approval, catalog, pairExecution: true);
                    var recovered = await AskImportAsync(host, actor, new ReadState());
                    var selected = recovered.Ledger.S02Selection?.Decision.Assignment ?? throw new InvalidOperationException("S02 selection missing.");
                    var accepted = recovered.Ledger.AcceptedS01 ?? throw new InvalidOperationException("S01 acceptance missing.");
                    OrderCheck.Require(recovered == selectedFormatter && selected.Agent == formatterSpecialist.Profile.Identity
                        && owner.RequireOrderCandidate(accepted.Candidate).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(calculatorSource))
                        && calculatorSelector.Calls == 1 && generatorClient.Calls == 1 && formatterSelector.Calls == 1,
                        "ORDER_SELECTION_PAIR_HANDOVER_REPLAY");
                    var historical = recovered.SelectionCalculatorAcceptance
                        ?? throw new InvalidOperationException("Historical S01 acceptance missing.");
                    var calculatorModel = recovered.CalculatorModel ?? throw new InvalidOperationException("S01 model missing.");
                    var calculatorGuest = recovered.CalculatorGuest ?? throw new InvalidOperationException("S01 guest missing.");
                    var calculatorOutcome = calculatorGuest.LatestGuestOutcome ?? throw new InvalidOperationException("S01 outcome missing.");
                    var calculatorObserved = ObserveCalculatorFixture(owner, claim, calculatorOutcome);
                    var inputs = DevelopmentOrderFormatterVerifier.RequireInputsAfterSelection(owner, calculatorModel,
                        calculatorGuest, historical, recovered.Ledger, approval, catalog, calculatorObserved, baseline,
                        CalculatorRecoveryPair(root));
                    OrderCheck.Require(historical == acceptedCalculator.Ledger && recovered.Ledger != historical,
                        "ORDER_SELECTION_PAIR_HISTORICAL_ORIGIN");
                    RejectImport(() => DevelopmentOrderFormatterVerifier.RequireInputsAfterSelection(owner, calculatorModel,
                        calculatorGuest, historical, recovered.Ledger with { ReservedSeconds = 0 }, approval, catalog,
                        calculatorObserved, baseline, CalculatorRecoveryPair(root)));
                    var wrong = recovered.Ledger.Propose(claim.JobId, "S02", "model", 30, DateTime.UtcNow.Ticks,
                        OrderOperationAgentBinding.FromAssignment(selected with { Agent = formatter.Profile.Identity }));
                    await RejectImportAsync(() => AskImportAsync(host, actor, new AdmitFormatter(wrong)));
                    OrderCheck.Require(await AskImportAsync(host, actor, new ReadState()) == recovered && formatterClient.Calls == 0,
                        "ORDER_SELECTION_PAIR_FORMATTER_SUBSTITUTION");
                    var request = recovered.Ledger.Propose(claim.JobId, "S02", "model", 30, DateTime.UtcNow.Ticks,
                        OrderOperationAgentBinding.FromAssignment(selected));
                    var admission = DevelopmentOrderAdmission.Decide(claim, recovered.Ledger, request, PairRequiredAfter(8, policy));
                    var current = await AskImportAsync(host, actor, new AdmitFormatter(request));
                    DevelopmentOrderAdmission.RequireAcknowledged(claim, admission, current.Ledger);
                    OrderCheck.Require(current.Stage == 9 && current.FormatterInputState == recovered.Ledger
                        && current.SelectionCalculatorAcceptance == historical, "ORDER_SELECTION_PAIR_FORMATTER_ACK");
                    var generator = new DevelopmentAiGenerator(formatterClient, selected.Agent.Model, requireNativeResponse: false);
                    var generated = await DevelopmentOrderModelDispatch.RunS02CoreAsync(owner, current.Ledger, request,
                        approval, selected, catalog.Eligible(approval, "S02").Select(e => e.Profile).ToArray(), inputs, generator);
                    var candidate = generated.Candidate ?? throw new InvalidOperationException("Formatter candidate missing.");
                    OrderCheck.Require(formatterClient.Calls == 1 && formatterClient.Options?.ModelId == selected.Agent.Model
                        && owner.RequireOrderCandidate(candidate).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(formatterSource)),
                        "ORDER_SELECTION_PAIR_FORMATTER_DISPATCH");
                    current = await AskImportAsync(host, actor, new RecordFormatter(DevelopmentOrderOperationLedger.EncodeCandidate(candidate)));
                    _ = await DevelopmentOrderCompletion.RecordModelAsync(owner, current.Ledger, generated.Completion, async completion =>
                    {
                        current = await AskImportAsync(host, actor, new RecordFormatter(DevelopmentOrderOperationLedger.EncodeCompletion(completion)));
                        return current.Ledger;
                    });
                    OrderCheck.Require(current.Stage == 10 && DevelopmentOrderWorkflow.Select(claim, current.Ledger) == OrderWorkflowAction.VerifyFormatter,
                        "ORDER_SELECTION_PAIR_FORMATTER_GENERATED");
                    await RejectImportAsync(() => AskImportAsync(host, actor, new AcceptFormatter()));
                    await RejectImportAsync(() => AskImportAsync(host, actor, new AcceptOrder()));
                    string formatterStage = Path.Combine(root, "formatter-stage");
                    Directory.CreateDirectory(formatterStage);
                    File.WriteAllBytes(Path.Combine(formatterStage, "PairCalculator.cs"), owner.RequireOrderCandidate(accepted.Candidate));
                    File.WriteAllBytes(Path.Combine(formatterStage, "PairFormatter.cs"), owner.RequireOrderCandidate(candidate));
                    var formatterGuest = DevelopmentOrderFormatterVerifier.ProposeGuest(owner, recovered.Ledger, current.Ledger,
                        inputs, 30, DateTime.UtcNow.Ticks);
                    string formatterVerification = WriteSnapshot("formatter-verification",
                        DevelopmentOrderFormatterVerifier.Prepare(owner, recovered.Ledger, current.Ledger, inputs));
                    DevelopmentOrderFormatterVerifier.StoreGuestSnapshot(owner, recovered.Ledger, current.Ledger,
                        inputs, formatterGuest, formatterVerification);
                    current = await VerifyAsync(current, formatterGuest, DevelopmentOrderFormatterVerifier.Id,
                        outcome => new RecordFormatterGuest(outcome), 12);
                    // A guest report alone cannot authorize a different pair.
                    string staged = Path.Combine(formatterStage, "PairCalculator.cs");
                    byte[] original = File.ReadAllBytes(staged);
                    File.WriteAllBytes(staged, [.. original, 0x20]);
                    try { await RejectImportAsync(() => AskImportAsync(host, actor, new AcceptFormatter())); }
                    finally { File.WriteAllBytes(staged, original); }
                    OrderCheck.Require(await AskImportAsync(host, actor, new ReadState()) == current,
                        "ORDER_SELECTION_PAIR_FORMATTER_SCOPE");
                    current = await AskImportAsync(host, actor, new AcceptFormatter());
                    OrderCheck.Require(current.Stage == 13 && current.Ledger.AcceptedS02?.Candidate == candidate
                        && current.Ledger.AcceptedS01 == accepted && current.Ledger is { Models: 4, Guests: 2, Sequence: 6, ReservedSeconds: 180 },
                        "ORDER_SELECTION_PAIR_FORMATTER_ACCEPTED");
                    var history = RequirePairHistory(current, approval, catalog);
                    var observations = ObservePairFixture(owner, claim, history, root);
                    var continuation = history.SelectionContinuation ?? throw new InvalidOperationException("Selection continuation missing.");
                    RejectImport(() => DevelopmentOrderIntegrationVerifier.Prepare(owner,
                        history with { SelectionContinuation = null }, observations));
                    RejectImport(() => DevelopmentOrderIntegrationVerifier.Prepare(owner,
                        history with { SelectionContinuation = continuation with { Resumed = historical } }, observations));
                    var finalGuest = DevelopmentOrderIntegrationVerifier.ProposeGuest(owner, history, observations,
                        policy.FinalVerificationSeconds, DateTime.UtcNow.Ticks);
                    string finalVerification = WriteSnapshot("integration-verification",
                        DevelopmentOrderIntegrationVerifier.Prepare(owner, history, observations));
                    DevelopmentOrderIntegrationVerifier.StoreGuestSnapshot(owner, history, observations, finalGuest, finalVerification);
                    current = await VerifyAsync(current, finalGuest, DevelopmentOrderIntegrationVerifier.Id,
                        outcome => new RecordIntegrationGuest(outcome), 15);
                    terminal = await AskImportAsync(host, actor, new AcceptOrder());
                    OrderCheck.Require(terminal.Stage == 16 && terminal.Ledger.AcceptedOrder is not null
                        && terminal.Ledger.AcceptedS01 == accepted && terminal.Ledger.AcceptedS02 == current.Ledger.AcceptedS02
                        && terminal.Ledger is { Models: 4, Guests: 3, Sequence: 7, Pending: null }
                        && terminal.Ledger.ReservedSeconds == 180 + policy.FinalVerificationSeconds
                        && DevelopmentOrderWorkflow.Select(claim, terminal.Ledger) == OrderWorkflowAction.InspectCompletedOrder,
                        "ORDER_SELECTION_PAIR_TERMINAL");
                    owner.ValidateOrderJournalFiles();
                    host.Guard.RequireObserved();

                    string WriteSnapshot(string directory, IReadOnlyDictionary<string, byte[]> files)
                    {
                        string source = Path.Combine(root, directory);
                        Directory.CreateDirectory(source);
                        foreach (var file in files)
                            File.WriteAllBytes(Path.Combine(source, file.Key), file.Value);
                        return source;
                    }

                    async Task<BridgeState> VerifyAsync(BridgeState before, OrderOperationReservation guest, string verifier,
                        Func<OrderGuestOutcome, object> completionCommand, int expectedStage)
                    {
                        var expected = DevelopmentOrderAdmission.Decide(claim, before.Ledger, guest,
                            PairRequiredAfter(before.Stage, policy));
                        var pending = await AskImportAsync(host, actor, new AdmitPair(guest));
                        DevelopmentOrderAdmission.RequireAcknowledged(claim, expected, pending.Ledger);
                        OrderCheck.Require(pending.Ledger.Pending == guest, "ORDER_SELECTION_PAIR_GUEST_ACK");
                        owner.ConsumeOrderGuestDispatch(pending.Ledger, guest);
                        // Controlled transport report, not execution of model-generated code.
                        var report = new DevelopmentSandboxRunner.SandboxRunReport(5,
                            DevelopmentOrderGuestReconciliation.RunId(guest), "Demo.csproj", "run",
                            0, 0, 0, false, 1, 1, 1, 1, 1, 1, 6, true, null, guest.SnapshotHash, verifier);
                        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(report,
                            new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
                        var outcome = ObserveFixtureGuest(claim, guest, bytes) ?? throw new InvalidOperationException("Guest observation missing.");
                        owner.StoreOrderGuestReport(outcome, guest, bytes);
                        var recorded = pending;
                        _ = await DevelopmentOrderCompletion.RecordGuestAsync(claim, pending.Ledger, outcome, async observed =>
                        {
                            recorded = await AskImportAsync(host, actor, completionCommand(observed));
                            return recorded.Ledger;
                        });
                        OrderCheck.Require(recorded.Stage == expectedStage, "ORDER_SELECTION_PAIR_GUEST_COMPLETION");
                        return recorded;
                    }
                }
                finally
                {
                    await host.StopAsync();
                }
            }
            // Reopen the terminal journal without any model or guest dispatch.
            using (var owner = store.AcquireOrder(approval.Binding.IssueNumber))
            {
                using var host = await OrderJournalHost.OpenAsync(owner, first: false);
                try
                {
                    var actor = SelectionFixtureActor(host, owner, root, approval, catalog, pairExecution: true);
                    var recovered = await AskImportAsync(host, actor, new ReadState());
                    OrderCheck.Require(recovered == terminal && calculatorSelector.Calls == 1 && generatorClient.Calls == 1
                        && formatterSelector.Calls == 1 && formatterClient.Calls == 1, "ORDER_SELECTION_PAIR_TERMINAL_REPLAY");
                    var history = RequirePairHistory(recovered, approval, catalog);
                    var observations = ObservePairFixture(owner, claim, history, root);
                    var completed = recovered.FinalCompletion ?? throw new InvalidOperationException("FINAL history missing.");
                    var outcome = completed.LatestGuestOutcome ?? throw new InvalidOperationException("FINAL outcome missing.");
                    var acceptance = recovered.Ledger.AcceptedOrder ?? throw new InvalidOperationException("Terminal acceptance missing.");
                    var fresh = ObserveFixtureGuest(claim, outcome.Reservation, owner.RequireOrderGuestReport(outcome, outcome.Reservation));
                    OrderCheck.Require(DevelopmentOrderIntegrationVerifier.RequireCompletedGuest(owner, history,
                            observations, completed, fresh) == outcome && recovered.Ledger == completed.AcceptOrder(claim, acceptance)
                        && DevelopmentOrderCompletion.ObserveGuest(owner, recovered.Ledger, fresh) == OrderWorkflowAction.InspectCompletedOrder,
                        "ORDER_SELECTION_PAIR_TERMINAL_EVIDENCE");
                    await RejectImportAsync(() => AskImportAsync(host, actor, new AcceptOrder()));
                    RejectImport(() => owner.ConsumeOrderGuestDispatch(recovered.Ledger, outcome.Reservation));
                    OrderCheck.Require(await AskImportAsync(host, actor, new ReadState()) == terminal,
                        "ORDER_SELECTION_PAIR_TERMINAL_UNCHANGED");
                    owner.ValidateOrderJournalFiles();
                    host.Guard.RequireObserved();
                }
                finally
                {
                    await host.StopAsync();
                }
            }
            Console.WriteLine("PASS: selected specialists drive S01/S02, independent pair and FINAL evidence, terminal journal replay; 4 model operations, 3 guest operations, no live dispatch.");
        }
        finally
        {
            DeleteCalculatorFixture(root);
        }
    }
}
