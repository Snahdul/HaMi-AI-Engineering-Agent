namespace HaMi.Agentic.Cli.Features.Development;

// Pure event/reducer tests; synthetic observations do not constitute provider
// effects, protected receipts or an Akka persistence/recovery test.
internal static class OrderSelectionLedgerTests
{
    internal static void SelfTest(string repo)
    {
        var approval = OrderAgentSelectionTests.CreateFixtureApproval(repo, selectionBudget: true);
        var legacy = OrderAgentSelectionTests.CreateFixtureApproval(repo);
        var policy = approval.BudgetPolicy;
        var limits = approval.EffectiveLimits;
        string job = new('a', 32);
        string hash = new('B', 64);
        long now = approval.ObservedAt.AddSeconds(1).UtcTicks;
        string archiveHash = DevelopmentJobState.Hash(DevelopmentOrderArchive.From(approval).Serialize());
        var claim = DevelopmentOrderClaim.Create(job, approval.Binding, archiveHash);
        var start = new OrderExecutionStart(1, archiveHash, now);
        var initial = new DevelopmentOrderOperationLedger().Start(start, archiveHash, limits, policy);
        OrderCheck.Require(initial.AgentSelectionEnabled && !legacy.BudgetPolicy.AgentSelectionEnabled
            && limits == legacy.EffectiveLimits && policy.Sha256 != legacy.BudgetPolicy.Sha256,
            "ORDER_SELECTION_TEST_POLICY");

        var standard = OrderAgentCatalog.CreatePair("fixture-standard");
        var calculator = standard.Eligible(approval, "S01").Single();
        var formatter = standard.Eligible(approval, "S02").Single();
        var alternate = OrderAgentCatalog.CreatePair("fixture-integer-boundaries").Eligible(approval, "S01").Single();
        alternate = alternate with
        {
            Specialization = "Synthetic integer boundary specialist.",
            Profile = alternate.Profile with
            {
                Identity = alternate.Profile.Identity with { Id = "fixture-boundaries", ProfileHash = hash }
            }
        };
        var catalog = new OrderAgentCatalog([calculator, alternate, formatter]);
        var intent = OrderSelectionIntent.Create(claim, approval, "S01", catalog, "fixture-selector");
        OrderCheck.Require(intent.SelectorModel == "fixture-selector" && OrderCheck.Hash(intent.SelectorConfigurationHash),
            "ORDER_SELECTION_TEST_INTENT");
        var request = initial.Propose(job, "S01", "selection", 30, now, null, intent.Digest());
        OrderRequiredOperation[] rest = [new("S01", "model", 30), new("S01", "guest", 30),
            new("S02", "model", 30), new("S02", "guest", 30), new("FINAL", "guest", policy.FinalVerificationSeconds)];
        var old = new DevelopmentOrderOperationLedger().Start(start, archiveHash, legacy.EffectiveLimits, legacy.BudgetPolicy);
        Reject(() => old.Reserve(job, legacy.EffectiveLimits, request));
        Reject(() => initial.Reserve(job, limits, request with { Step = "S02" }));
        Reject(() => initial.Reserve(job, limits, request with { SnapshotHash = null }));
        Reject(() => initial.Reserve(job, limits, request with { ReservedSeconds = limits.Seconds }));
        var small = limits with { S01Models = 1 };
        var narrow = new DevelopmentOrderOperationLedger().Start(start, archiveHash, small, policy);
        OrderCheck.Require(narrow.BudgetDenial(job, small, request) == "count", "ORDER_SELECTION_TEST_LAST_MODEL_SLOT");

        var admission = DevelopmentOrderAdmission.Decide(claim, initial, request, rest);
        var pending = admission.Ledger;
        OrderCheck.Require(pending.Sequence == 1 && pending.Models == 1 && pending.S01Models == 1
            && pending.Guests == 0 && pending.ReservedSeconds == 30 && pending.Pending == request
            && DevelopmentOrderWorkflow.Select(claim, pending) == OrderWorkflowAction.ReconcilePending,
            "ORDER_SELECTION_TEST_RESERVATION");
        DevelopmentOrderAdmission.RequireAcknowledged(claim, admission, pending);
        Reject(() => pending.Reserve(job, limits, pending.Propose(job, "S01", "selection", 30, now, null, intent.Digest())));
        Reject(() => pending.Complete(new(2, request.OperationId, hash, "succeeded", now)));
        Reject(() => pending.Checkpoint(claim, new(1, archiveHash, request.OperationId, "S01",
            DevelopmentAgentContract.PairFirst, claim.Binding.CalculatorBaselineHash, claim.Binding.CalculatorBaselineHash,
            1, hash, "Generated", now)));
        OrderCheck.Require(pending.DispatchAllowance(limits, request.OperationId, now) == TimeSpan.FromSeconds(30),
            "ORDER_SELECTION_TEST_DEADLINE");
        Reject(() => pending.DispatchAllowance(limits, request.OperationId, now + 30 * TimeSpan.TicksPerSecond));

        var assignment = new OrderAssignment(claim.Binding, Guid.ParseExact(job, "N"), "S01", 1,
            alternate.Profile.Identity, "Matches the reviewed integer boundary objective.", new DateTimeOffset(now, TimeSpan.Zero));
        var decision = new OrderAgentSelectionDecision(catalog.Sha256, assignment, intent.SelectorModel, intent.SelectorConfigurationHash);
        var record = new OrderSelectionRecord(1, intent, request, decision, now);
        Reject(() => pending.RecordSelection(claim, approval, standard, record));
        Reject(() => pending.RecordSelection(claim, approval, catalog, record with { Reservation = null }));
        Reject(() => pending.RecordSelection(claim, approval, catalog, record with { Intent = intent with { CatalogHash = hash } }));
        Reject(() => pending.RecordSelection(claim, approval, catalog, record with
        {
            Decision = decision with { SelectorConfigurationHash = hash }
        }));
        Reject(() => pending.RecordSelection(claim, approval, catalog, record with
        {
            Decision = decision with { Assignment = assignment with { Agent = formatter.Profile.Identity } }
        }));
        string evt = DevelopmentOrderOperationLedger.EncodeSelection(record);
        var chosen = pending.RecordSelection(claim, approval, catalog, DevelopmentOrderOperationLedger.DecodeSelection(evt));
        var replay = initial.Reserve(job, limits, DevelopmentOrderOperationLedger.DecodeReservation(admission.Event))
            .RecordSelection(claim, approval, catalog, DevelopmentOrderOperationLedger.DecodeSelection(evt));
        OrderCheck.Require(chosen == replay && chosen.Pending is null && chosen.S01Selection == record
            && chosen.Sequence == 1 && chosen.Models == 1 && chosen.ReservedSeconds == 30
            && chosen.LatestCandidate is null && chosen.LatestModelCompletion is null
            && DevelopmentOrderWorkflow.Select(claim, chosen) == OrderWorkflowAction.GenerateCalculator,
            "ORDER_SELECTION_TEST_REPLAY");
        Reject(() => chosen.RecordSelection(claim, approval, catalog, record));
        Reject(() => DevelopmentOrderOperationLedger.DecodeSelection(evt + " "));
        var generation = chosen.Propose(job, "S01", "model", 30, now, OrderOperationAgentBinding.FromAssignment(assignment));
        Reject(() => initial.Reserve(job, limits, initial.Propose(job, "S01", "model", 30, now, generation.Assignment)));
        Reject(() => chosen.Reserve(job, limits, generation with
        {
            Assignment = OrderOperationAgentBinding.FromAssignment(assignment with { Agent = calculator.Profile.Identity })
        }));
        var generating = chosen.Reserve(job, limits, generation);
        OrderCheck.Require(generating.Models == 2 && generating.S01Models == 2 && generating.ReservedSeconds == 60,
            "ORDER_SELECTION_TEST_SHARED_CHARGE");

        // Synthetic independent S01 evidence, to check S02 eligibility and the
        // zero-cost unique assignment path without additional model calls.
        var candidate = new OrderCandidateCheckpoint(1, archiveHash, generation.OperationId, "S01",
            DevelopmentAgentContract.PairFirst, claim.Binding.CalculatorBaselineHash, claim.Binding.CalculatorBaselineHash,
            1, hash, "Generated", now);
        var generated = generating.Checkpoint(claim, candidate).Complete(new(2, generation.OperationId, hash, "succeeded", now));
        var guest = generated.Propose(job, "S01", "guest", 30, now, null, hash);
        var verified = generated.Reserve(job, limits, guest).CompleteGuest(new(1, archiveHash, guest,
            DevelopmentOrderGuestReconciliation.RunId(guest), hash, now));
        var accepted = new OrderS01Accepted(1, archiveHash, candidate, guest.OperationId, hash,
            claim.Binding.ScopeHash, claim.Binding.FormatterBaselineHash, now);
        var predecessor = verified.AcceptS01(claim, accepted);
        OrderCheck.Require(DevelopmentOrderWorkflow.Select(claim, predecessor) == OrderWorkflowAction.GenerateFormatter,
            "ORDER_SELECTION_TEST_PREDECESSOR");
        var uniqueIntent = OrderSelectionIntent.Create(claim, approval, "S02", catalog, "fixture-selector");
        var uniqueAssignment = new OrderAssignment(claim.Binding, Guid.ParseExact(job, "N"), "S02", 1,
            formatter.Profile.Identity, "Only eligible reviewed specialist.", new DateTimeOffset(now, TimeSpan.Zero));
        var uniqueRecord = new OrderSelectionRecord(1, uniqueIntent, null,
            new(catalog.Sha256, uniqueAssignment, null, null), now);
        Reject(() => initial.RecordSelection(claim, approval, catalog, uniqueRecord));
        var unique = predecessor.RecordSelection(claim, approval, catalog,
            DevelopmentOrderOperationLedger.DecodeSelection(DevelopmentOrderOperationLedger.EncodeSelection(uniqueRecord)));
        OrderCheck.Require(unique.S02Selection == uniqueRecord && unique.S01Selection == record
            && unique.AcceptedS01 == accepted && unique.Models == predecessor.Models
            && unique.Sequence == predecessor.Sequence && unique.ReservedSeconds == predecessor.ReservedSeconds
            && DevelopmentOrderWorkflow.Select(claim, unique) == OrderWorkflowAction.GenerateFormatter,
            "ORDER_SELECTION_TEST_UNIQUE");
        var formatterGeneration = unique.Propose(job, "S02", "model", 30, now,
            OrderOperationAgentBinding.FromAssignment(uniqueAssignment));
        var next = unique.Reserve(job, limits, formatterGeneration);
        OrderCheck.Require(next.Models == 3 && next.S02Models == 1 && next.ReservedSeconds == 120
            && next.AcceptedS01 == accepted, "ORDER_SELECTION_TEST_NEXT_STEP");
        Console.WriteLine("PASS: selection reservation and exact decision replay share step/model/time budgets; unique assignment is free, unknown pending and substitution blocked; no dispatch.");
    }

    private static void Reject(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException)
        {
            return;
        }
        throw new InvalidOperationException("Expected selection ledger rejection.");
    }
}
