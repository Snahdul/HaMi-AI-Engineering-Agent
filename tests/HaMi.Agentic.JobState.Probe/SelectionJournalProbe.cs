using Akka.Actor;
using Akka.Persistence;
using HaMi.Agentic.Cli.Features.Development;
using Microsoft.Extensions.AI;

internal static partial class PersistenceBridgeProbe
{
    private const string SelectionFixtureModel = "fixture-selector";
    private sealed record AdmitSelection(OrderOperationReservation Request, OrderSelectionIntent Intent);
    private sealed record CommitSelection(OrderSelectionRecord Record);

    private static int SelectionSeconds(DevelopmentOrderBudgetPolicy policy) => policy.StatusProfile ? 90 : 30;

    private static string SelectionModel(DevelopmentOrderBudgetPolicy policy) =>
        policy.StatusProfile ? OrderStatusAuthority.Model : SelectionFixtureModel;

    private static OrderRequiredOperation[] SelectionRequiredAfter(DevelopmentOrderBudgetPolicy policy, string step = "S01") =>
        (policy.StatusProfile, step) switch
        {
            (true, "S01") => [new("S01", "model", 90), new("S01", "guest", 420), new("S02", "model", 90),
                new("S02", "guest", 420), new("FINAL", "guest", policy.FinalVerificationSeconds)],
            (true, "S02") => [new("S02", "model", 90), new("S02", "guest", 420),
                new("FINAL", "guest", policy.FinalVerificationSeconds)],
            _ => PairSelectionRequiredAfter(policy, step)
        };

    private static OrderRequiredOperation[] PairSelectionRequiredAfter(DevelopmentOrderBudgetPolicy policy, string step) =>
        step switch
        {
            "S01" => [new("S01", "model", 30), new("S01", "guest", 30), new("S02", "model", 30),
                new("S02", "guest", 30), new("FINAL", "guest", policy.FinalVerificationSeconds)],
            "S02" => [new("S02", "model", 30), new("S02", "guest", 30), new("FINAL", "guest", policy.FinalVerificationSeconds)],
            _ => throw new InvalidOperationException("ORDER_SELECTION_FIXTURE_STEP")
        };

    // One journal and one actor. The selection-only probe and the integrated
    // calculator fixture use the same event/receipt and fresh-ACK boundary.
    private sealed partial class BridgeActor
    {
        private Func<BridgeState, string, BridgeState?>? selectionFold;
        private Action? selectionReadback;

        private void ConfigureSelectionFixture(DevelopmentJobStateStore.Lease owner,
            DevelopmentOrderApproval approval, OrderAgentCatalog catalog, string root, bool pairExecution, bool statusExecution)
        {
            OrderCheck.Require(archive == DevelopmentOrderArchive.From(approval) && archive.Binding == claim.Binding
                && limits == approval.EffectiveLimits && policy.Sha256 == approval.BudgetPolicy.Sha256
                && (!policy.StatusProfile || !pairExecution) && (!statusExecution || policy.StatusProfile && !pairExecution),
                "ORDER_SELECTION_ACTOR_PROFILE");
            owner.RequireOrderSelectionCatalog(approval, catalog);

            void RequireStage(BridgeState view, string step) => OrderCheck.Require(
                step == "S01" && view.Stage == 1 || (pairExecution || statusExecution) && step == "S02" && view.Stage == 8
                    && view.Ledger.AcceptedS01 is not null, "ORDER_SELECTION_FIXTURE_STEP");

            BridgeState? FoldSelection(BridgeState previous, string evt)
            {
                if (evt.StartsWith("reserve-v4:", StringComparison.Ordinal)
                    || evt.StartsWith("budget-stop-v1:", StringComparison.Ordinal))
                {
                    var request = evt.StartsWith("reserve-v4:", StringComparison.Ordinal)
                        ? DevelopmentOrderOperationLedger.DecodeReservation(evt)
                        : DevelopmentOrderOperationLedger.DecodeBudgetStop(evt).Request;
                    if (request.Kind != "selection")
                        return null;
                    RequireStage(previous, request.Step);
                    OrderCheck.Require(request.ReservedSeconds == SelectionSeconds(policy), "ORDER_SELECTION_FIXTURE_RESERVATION");
                    var intent = owner.RequireOrderSelectionIntent(approval, catalog, request);
                    OrderCheck.Require(intent.SelectorModel == SelectionModel(policy), "ORDER_SELECTION_FIXTURE_MODEL");
                    var admission = DevelopmentOrderAdmission.Decide(claim, previous.Ledger, request,
                        SelectionRequiredAfter(policy, request.Step));
                    OrderCheck.Require(admission.Event == evt, "ORDER_SELECTION_ADMISSION_EVENT");
                    return previous with { Ledger = admission.Ledger };
                }
                if (!evt.StartsWith("selection-v1:", StringComparison.Ordinal))
                    return null;
                var record = DevelopmentOrderOperationLedger.DecodeSelection(evt);
                RequireStage(previous, record.Intent.StepId);
                owner.RequireOrderSelectionRecord(approval, catalog, record);
                return previous with { Ledger = previous.Ledger.RecordSelection(claim, approval, catalog, record) };
            }

            void RequireReadback()
            {
                OrderCheck.Require(recovered, "ORDER_SELECTION_RECOVERY_INCOMPLETE");
                owner.RequireOrderSelectionCatalog(approval, catalog);
                if (state.Ledger.Pending is { Kind: "selection" } pending)
                    owner.ValidatePendingOrderSelection(approval, catalog, pending);
                if (state.Ledger.BudgetStop is { Request.Kind: "selection" } stop)
                    _ = owner.RequireOrderSelectionIntent(approval, catalog, stop.Request);
                if (state.Ledger.S01Selection is { } calculatorSelection)
                    owner.RequireOrderSelectionRecord(approval, catalog, calculatorSelection);
                if (state.Ledger.S02Selection is { } formatterSelection)
                    owner.RequireOrderSelectionRecord(approval, catalog, formatterSelection);
                if (statusExecution && state.Stage != 0)
                    RequireStatusReadback(owner, approval, catalog, state);
                if (pairExecution && state.Ledger.AcceptedS01 is { } calculator)
                {
                    // Read the exact acceptance view, not the current ledger
                    // with later selection events. Revalidate actual S01 bytes,
                    // model/guest receipts, independent observation and scope.
                    var model = state.CalculatorModel ?? throw new InvalidOperationException("Calculator model history missing.");
                    var guest = state.CalculatorGuest ?? throw new InvalidOperationException("Calculator guest history missing.");
                    var accepted = state.SelectionCalculatorAcceptance
                        ?? throw new InvalidOperationException("Historical S01 acceptance missing.");
                    OrderCheck.Require(accepted == guest.AcceptS01(claim, calculator), "ORDER_SELECTION_PAIR_ACCEPTANCE");
                    var outcome = guest.LatestGuestOutcome ?? throw new InvalidOperationException("Calculator guest outcome missing.");
                    var observed = ObserveCalculatorFixture(owner, claim, outcome);
                    var baseline = ObserveCalculatorBaseline(root, claim.Binding);
                    var stagedPair = CalculatorRecoveryPair(root);
                    if (state.Ledger.S02Selection is not null)
                    {
                        // At later boundaries retain the exact pre-generation view,
                        // not a ledger that has consumed the formatter/final work.
                        var selected = state.FormatterInputState ?? state.OtherPairStopOrigin ?? state.Ledger;
                        _ = DevelopmentOrderFormatterVerifier.RequireInputsAfterSelection(owner, model, guest, accepted,
                            selected, approval, catalog, observed, baseline, stagedPair);
                    }
                    else
                        _ = DevelopmentOrderFormatterVerifier.RequireInputs(owner, model, guest, accepted,
                            observed, baseline, stagedPair);
                }
            }

            void Handle(Action action)
            {
                try
                {
                    RequireReadback();
                    action();
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or System.Text.Json.JsonException)
                {
                    Sender.Tell(new Status.Failure(ex));
                }
            }

            void Append(string evt)
            {
                var next = FoldSelection(state, evt) ?? throw new InvalidOperationException("ORDER_SELECTION_EVENT");
                IActorRef reply = Sender;
                Persist(evt, _ =>
                {
                    state = next;
                    // Only the fresh acknowledged reservation grants a local
                    // one-shot permit, never an event read during Recover.
                    if (evt.StartsWith("reserve-v4:", StringComparison.Ordinal)
                        && state.Ledger.Pending is { Kind: "selection" } reserved)
                        owner.AuthorizeFreshOrderSelectionDispatch(approval, catalog, state.Ledger, reserved);
                    reply.Tell(state);
                });
            }

            selectionFold = FoldSelection;
            selectionReadback = RequireReadback;
            if (!pairExecution)
            {
                BridgeState Fold(BridgeState previous, string evt)
                {
                    if (evt.StartsWith("start-v1:", StringComparison.Ordinal))
                    {
                        OrderCheck.Require(previous.Stage == 0, "ORDER_SELECTION_FIXTURE_START");
                        var start = DevelopmentOrderOperationLedger.DecodeStart(evt);
                        return previous with { Stage = 1, Ledger = previous.Ledger.Start(start, claim.ArchiveHash, limits, policy) };
                    }
                    return FoldSelection(previous, evt) ?? (statusExecution
                        ? FoldStatus(owner, approval, catalog, previous, evt)
                        : throw new InvalidOperationException("ORDER_SELECTION_EVENT"));
                }
                Recover<string>(evt => state = Fold(state, evt));
                Recover<RecoveryCompleted>(_ => recovered = true);
                if (statusExecution)
                    ConfigureStatusCommands(owner, approval, catalog, Handle, Fold);
                Command<ReadState>(_ => Handle(() => Sender.Tell(state)));
                Command<Advance>(command => Handle(() =>
                {
                    OrderCheck.Require(state.Stage == 0 && command.Event.StartsWith("start-v1:", StringComparison.Ordinal),
                        "ORDER_SELECTION_FIXTURE_START");
                    var next = Fold(state, command.Event);
                    IActorRef reply = Sender;
                    Persist(command.Event, _ =>
                    {
                        state = next;
                        reply.Tell(state);
                    });
                }));
            }
            Command<AdmitSelection>(command => Handle(() =>
            {
                RequireStage(state, command.Request.Step);
                OrderCheck.Require(command.Request.Kind == "selection" && command.Request.ReservedSeconds == SelectionSeconds(policy)
                    && command.Intent.SelectorModel == SelectionModel(policy), "ORDER_SELECTION_FIXTURE_RESERVATION");
                var admission = DevelopmentOrderAdmission.Decide(claim, state.Ledger, command.Request,
                    SelectionRequiredAfter(policy, command.Request.Step));
                owner.StoreOrderSelectionIntent(approval, catalog, command.Request, command.Intent);
                Append(admission.Event);
            }));
            Command<CommitSelection>(command => Handle(() =>
                Append(DevelopmentOrderOperationLedger.EncodeSelection(command.Record))));
        }
    }

    internal static Task SelfTestSelectionJournalAsync(string repo) =>
        SelfTestSelectionJournalAsync(OrderAgentSelectionTests.CreateFixtureApproval(repo, selectionBudget: true));

    // Regular platform regression uses the same embedded reviewed fixtures
    // as the other probe cases, without depending on the process directory.
    internal static Task SelfTestSelectionJournalAsync()
    {
        using Stream plan = typeof(PersistenceBridgeProbe).Assembly.GetManifestResourceStream("HaMi.Probe.Order")
            ?? throw new InvalidOperationException("Order fixture missing.");
        using var reader = new StreamReader(plan);
        using Stream policy = typeof(PersistenceBridgeProbe).Assembly.GetManifestResourceStream("HaMi.Probe.BudgetPolicy")
            ?? throw new InvalidOperationException("Budget policy fixture missing.");
        using var bytes = new MemoryStream();
        policy.CopyTo(bytes);
        return SelfTestSelectionJournalAsync(OrderAgentSelectionTests.CreateFixtureApproval(reader.ReadToEnd(),
            bytes.ToArray(), selectionBudget: true));
    }

    private static async Task SelfTestSelectionJournalAsync(DevelopmentOrderApproval approval)
    {
        await SelectionJournalCaseAsync(approval, unique: false, incomplete: false);
        await SelectionJournalCaseAsync(approval, unique: false, incomplete: true);
        await SelectionJournalCaseAsync(approval, unique: true, incomplete: false);
        await SelectionJournalCaseAsync(approval, unique: false, incomplete: false, skipDispatch: true);
        Console.WriteLine("PASS: guarded Akka/SQLite selection journal, fresh reservation, protected catalog/dispatch/decision, replay and unknown-effect block; no live dispatch.");
    }

    private static async Task SelectionJournalCaseAsync(DevelopmentOrderApproval approval, bool unique, bool incomplete, bool skipDispatch = false)
    {
        bool unknown = incomplete || skipDispatch;
        int expectedCalls = unique || skipDispatch ? 0 : 1;
        var policy = approval.BudgetPolicy;
        OrderAgentCatalog catalog;
        string answer;
        if (policy.StatusProfile)
        {
            OrderCheck.Require(!unique, "ORDER_STATUS_TEST_SELECTION");
            catalog = OrderAgentCatalog.CreateStatus(OrderStatusAuthority.Model);
            answer = """{"agentId":"status-projection-boundary","rationale":"Matches the reviewed reservation boundary objective."}""";
        }
        else
        {
            var standard = OrderAgentCatalog.CreatePair("fixture-standard");
            var calculator = standard.Eligible(approval, "S01").Single();
            var alternate = OrderAgentCatalog.CreatePair("fixture-integer-boundaries").Eligible(approval, "S01").Single();
            alternate = alternate with
            {
                Specialization = "Synthetic integer boundary specialist.",
                Profile = alternate.Profile with
                {
                    Identity = alternate.Profile.Identity with { Id = "fixture-boundaries", ProfileHash = new string('B', 64) }
                }
            };
            var formatter = standard.Eligible(approval, "S02").Single();
            catalog = unique ? new OrderAgentCatalog([calculator, formatter]) : new OrderAgentCatalog([calculator, alternate, formatter]);
            answer = """{"agentId":"fixture-boundaries","rationale":"Matches the reviewed integer boundary objective."}""";
        }
        string root = Path.Combine(Path.GetTempPath(), "hami-job-probe-" + Guid.NewGuid().ToString("N"));
        var store = DevelopmentJobStateRoot.OpenOrderProbeFixture(root, create: true);
        using var fake = new DevelopmentAiGenerator.ScriptedChatClient(answer,
            incomplete ? ChatFinishReason.Length : ChatFinishReason.Stop);
        try
        {
            DevelopmentOrderClaim claim;
            DevelopmentOrderOperationLedger expected;
            OrderOperationReservation? reservation = null;
            string journal;
            using (var owner = store.AcquireOrder(approval.Binding.IssueNumber))
            {
                owner.ClaimOrder(Guid.NewGuid().ToString("N"), approval);
                claim = owner.CurrentOrder ?? throw new InvalidOperationException("Claim missing.");
                using var host = await OrderJournalHost.OpenAsync(owner, first: true);
                journal = host.Database;
                try
                {
                    if (policy.StatusProfile)
                    {
                        RejectImport(() => owner.StoreOrderSelectionCatalog(approval, OrderAgentCatalog.CreateStatus("fixture-wrong-model")));
                        RejectImport(() => OrderSelectionIntent.Create(claim, approval, "S01", catalog, "fixture-wrong-model"));
                    }
                    owner.StoreOrderSelectionCatalog(approval, catalog);
                    var actor = SelectionFixtureActor(host, owner, root, approval, catalog);
                    var empty = await AskImportAsync(host, actor, new ReadState());
                    OrderCheck.Require(empty.Stage == 0 && empty.Ledger == new DevelopmentOrderOperationLedger(),
                        "ORDER_SELECTION_JOURNAL_EMPTY");
                    var started = await AskImportAsync(host, actor, new Advance(DevelopmentOrderOperationLedger.EncodeStart(
                        new(1, claim.ArchiveHash, DateTime.UtcNow.Ticks))));
                    var intent = OrderSelectionIntent.Create(claim, approval, "S01", catalog, SelectionModel(policy));
                    var pending = started.Ledger;
                    OrderAgentSelectionDecision? chosen = null;
                    if (unique)
                    {
                        chosen = await OrderAgentSelection.SelectOfflineAsync(approval, Guid.ParseExact(claim.JobId, "N"),
                            "S01", 1, catalog, fake, SelectionModel(policy), CancellationToken.None);
                    }
                    else
                    {
                        reservation = pending.Propose(claim.JobId, "S01", "selection", SelectionSeconds(policy), DateTime.UtcNow.Ticks, null, intent.Digest());
                        var admission = DevelopmentOrderAdmission.Decide(claim, pending, reservation, SelectionRequiredAfter(policy));
                        var ack = await AskImportAsync(host, actor, new AdmitSelection(reservation, intent));
                        DevelopmentOrderAdmission.RequireAcknowledged(claim, admission, ack.Ledger);
                        pending = ack.Ledger;
                        OrderCheck.Require(pending.Pending == reservation, "ORDER_SELECTION_JOURNAL_ACK");
                        var reserved = reservation;
                        if (!skipDispatch)
                        {
                            using var deadline = DevelopmentOrderDispatchDeadline.Start(pending, reserved, CancellationToken.None);
                            owner.ConsumeOrderSelectionDispatch(approval, catalog, pending, reserved);
                            try
                            {
                                chosen = await OrderAgentSelection.SelectOfflineAsync(approval, Guid.ParseExact(claim.JobId, "N"),
                                    "S01", 1, catalog, fake, SelectionModel(policy), deadline.Token);
                            }
                            catch (InvalidOperationException ex) when (incomplete && ex.Message == "ORDER_MODEL_RESPONSE_INCOMPLETE")
                            {
                                // Dispatched but not completed: no decision receipt, no retry.
                            }
                            RejectImport(() => owner.ConsumeOrderSelectionDispatch(approval, catalog, pending, reserved));
                        }
                        await RejectImportAsync(() => AskImportAsync(host, actor, new AdmitSelection(reserved, intent)));
                    }
                    OrderCheck.Require(fake.Calls == expectedCalls && (chosen is null) == unknown,
                        "ORDER_SELECTION_JOURNAL_CALLS");
                    if (chosen is not null)
                    {
                        var record = new OrderSelectionRecord(1, intent, reservation, chosen, DateTime.UtcNow.Ticks);
                        await RejectImportAsync(() => AskImportAsync(host, actor, new CommitSelection(record)));
                        owner.StoreOrderSelectionRecord(approval, catalog, pending, record);
                        // Durable receipt alone is not a journalled decision.
                        OrderCheck.Require((await AskImportAsync(host, actor, new ReadState())).Ledger == pending,
                            "ORDER_SELECTION_ORPHAN_RECORD");
                        var accepted = await AskImportAsync(host, actor, new CommitSelection(record));
                        expected = pending.RecordSelection(claim, approval, catalog, record);
                        if (policy.StatusProfile)
                            OrderCheck.Require(record.Decision.Assignment.Agent.Id == OrderStatusSpecialists.BoundaryId
                                && record.Intent.SelectorConfigurationHash == OrderAgentSelection.ConfigurationHash(
                                    catalog.Eligible(approval, "S01"), OrderStatusAuthority.Model), "ORDER_STATUS_SELECTION_RECEIPT");
                        OrderCheck.Require(accepted.Ledger == expected, "ORDER_SELECTION_JOURNAL_DECISION_ACK");
                        await RejectImportAsync(() => AskImportAsync(host, actor, new CommitSelection(record)));
                    }
                    else
                        expected = pending;
                    host.Guard.RequireObserved();
                }
                finally
                {
                    await host.StopAsync();
                }
            }

            using (var owner = store.AcquireOrder(approval.Binding.IssueNumber))
            {
                OrderCheck.Require(owner.CurrentOrder == claim, "ORDER_SELECTION_REOPEN_CLAIM");
                using var host = await OrderJournalHost.OpenAsync(owner, first: false);
                try
                {
                    var actor = SelectionFixtureActor(host, owner, root, approval, catalog);
                    var recovered = await AskImportAsync(host, actor, new ReadState());
                    host.Guard.RequireObserved();
                    OrderCheck.Require(recovered.Ledger == expected && recovered.Ledger.Models == (unique ? 0 : 1)
                        && recovered.Ledger.ReservedSeconds == (unique ? 0 : SelectionSeconds(policy)) && recovered.Ledger.Guests == 0
                        && recovered.Ledger.LatestCandidate is null
                        && DevelopmentOrderWorkflow.Select(claim, recovered.Ledger) == (unknown
                            ? OrderWorkflowAction.ReconcilePending : OrderWorkflowAction.GenerateCalculator),
                        "ORDER_SELECTION_JOURNAL_REPLAY");
                    if (reservation is { } reserved)
                    {
                        var intent = owner.RequireOrderSelectionIntent(approval, catalog, reserved);
                        if (skipDispatch)
                            OrderCheck.Require(!File.Exists(journal + ".selection-dispatch-1"), "ORDER_SELECTION_PRE_DISPATCH_RECEIPT");
                        else
                            owner.RequireOrderSelectionDispatch(approval, catalog, reserved);
                        if (unknown)
                            RejectImport(() => owner.ConsumeOrderSelectionDispatch(approval, catalog, recovered.Ledger, reserved));
                        await RejectImportAsync(() => AskImportAsync(host, actor, new AdmitSelection(reserved, intent)));
                    }
                    await TamperAsync(journal + ".selection-catalog");
                    await TamperAsync(skipDispatch ? journal + ".selection-intent-1"
                        : incomplete ? journal + ".selection-dispatch-1" : journal + ".selection-S01");
                    OrderCheck.Require((await AskImportAsync(host, actor, new ReadState())).Ledger == expected
                        && fake.Calls == expectedCalls, "ORDER_SELECTION_JOURNAL_UNCHANGED");

                    async Task TamperAsync(string path)
                    {
                        byte[] bytes = File.ReadAllBytes(path);
                        File.WriteAllBytes(path, [.. bytes, 0x20]);
                        try { await RejectImportAsync(() => AskImportAsync(host, actor, new ReadState())); }
                        finally { File.WriteAllBytes(path, bytes); }
                    }
                }
                finally
                {
                    await host.StopAsync();
                }
            }
            Console.WriteLine("PASS: selection journal " + (unique ? "unique" : skipDispatch ? "pre-dispatch pending" : incomplete ? "unknown" : "charged") + " reopened without effects.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // #83 profile exercised in a disposable probe root with synthetic owner
    // observation. No network/credentials or real provider composition.
    internal static async Task SelfTestStatusSelectionJournalAsync(string repo)
    {
        string plan = File.ReadAllText(Path.Combine(repo, "samples/DevelopmentOrder/execution-status-order.fixture.json"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        byte[] body = System.Text.Encoding.UTF8.GetBytes("```hami-order-json\n" + plan + "```\n");
        var order = DevelopmentOrder.ParseStatusIssueBody(body);
        string commit = order.Document.GetProperty("baseCommit").GetString()!;
        var authority = await OrderStatusAuthority.InspectAsync(repo, commit, order.Sha256, CancellationToken.None);
        var now = DateTimeOffset.UtcNow;
        var marker = new OrderCommentObservation(1, OrderStatusAuthority.OwnerId, OrderStatusAuthority.OwnerLogin,
            $"HaMi-Order-Approval: v1 1 {order.Sha256} {commit}", now.AddMinutes(-1), now.AddMinutes(-1));
        var observation = new OrderIssueObservation(GitHubIssueGateway.Repository, OrderStatusAuthority.IssueId,
            OrderStatusContract.Issue, OrderStatusContract.Title, OrderStatusAuthority.OwnerId, OrderStatusAuthority.OwnerLogin,
            true, true, body, now, true, [marker]);
        var approval = DevelopmentOrderApproval.ObserveStatus(observation, authority);
        await SelectionJournalCaseAsync(approval, unique: false, incomplete: false);
        await SelectionJournalCaseAsync(approval, unique: false, incomplete: false, skipDispatch: true);
        Console.WriteLine("PASS: #83 catalog-bound selection in guarded Akka/SQLite, shared budget and exact replay; pending cannot redispatch; no live dispatch.");
    }

    private static IActorRef SelectionFixtureActor(OrderJournalHost host, DevelopmentJobStateStore.Lease owner,
        string root, DevelopmentOrderApproval approval, OrderAgentCatalog catalog, bool pairExecution = false, bool statusExecution = false,
        OrderStatusContinuationGrant? continuationGrant = null)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Claim missing.");
        var archive = owner.RequireArchivedOrder();
        return host.System.ActorOf(Props.Create(() => new BridgeActor(claim, archive, archive.EffectiveLimits,
            approval.BudgetPolicy, owner, pairExecution, false, pairExecution, root, null, null, CancellationToken.None,
            null, null, false, false, false, approval, catalog, statusExecution, null, continuationGrant)), "bridge");
    }
}
