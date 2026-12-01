using HaMi.Agentic.Cli.Features.Development;

// Pure assignment-binding fixture. No claims, protected file writes or dispatch.
internal static class AutonomousCorrectionModelProbe
{
    internal static void Run()
    {
        var policy = FailedPairImport.ReviewedAutonomousPolicy();
        string hash = new('A', 64);
        string job = new('a', 32);
        long now = DateTime.UtcNow.Ticks;
        var binding = new OrderBinding(GitHubIssueGateway.Repository, 1, 900001, 1, hash,
            FailedPairImport.BaselineCommit, 1, 55017501, "Snahdul", hash, hash, policy.Sha256, hash, hash);
        var claim = DevelopmentOrderClaim.Create(job, binding, hash);
        var imported = new OrderImportedS01(1, job, hash, hash, hash, FailedPairDisposition.HistoricalJob,
            FailedPairDisposition.HistoricalArchive, FailedPairDisposition.HistoricalEvidence,
            FailedPairDisposition.HistoricalDisposition, FailedPairDisposition.HistoricalCalculator,
            FailedPairDisposition.HistoricalCharge, 7255565818, now);
        var candidate = new OrderCandidateCheckpoint(2, hash, job + ":1", "S02", DevelopmentAgentContract.PairSecond,
            hash, OrderCandidateCheckpoint.FormatterInputHash(claim, imported), 1, hash, "Generated", now);
        var guest = new OrderOperationReservation(4, job + ":2", "S02", "guest", 420, now, null, hash);
        var failure = new OrderGuestFailure(1, hash, guest, DevelopmentOrderGuestReconciliation.RunId(guest),
            hash, now, GuestFailureKind.ExecutionNonzero);
        var known = new OrderKnownFormatterFailure(2, failure, hash, 1, OrderFormatterDiagnostic.CultureFeedback,
            OrderFormatterDiagnostic.CultureMinus);
        var correction = new OrderFormatterCorrection(candidate, known);
        const string model = "fixture-model";
        var agent = new OrderAgentIdentity("fixture", "1", hash, "openai", model,
            DevelopmentAiGenerator.ReservedConfigurationHash("S02-correction", model));
        var assignment = correction.Assignment(claim, imported, agent, now);
        var request = new OrderOperationReservation(4, job + ":3", "S02", "model", 90, now,
            OrderOperationAgentBinding.FromAssignment(assignment));
        correction.RequireAssignment(claim, imported, request);
        Reject(() => (correction with { KnownFailure = known with { Feedback = "raw log" } }).RequireAssignment(claim, imported, request));
        Reject(() => (correction with { KnownFailure = known with { Failure = failure with { ReportHash = new string('B', 64) } } })
            .RequireAssignment(claim, imported, request));
        Reject(() => (correction with { FailedCandidate = candidate with { ArtifactHash = new string('B', 64) } })
            .RequireAssignment(claim, imported, request));
        Reject(() => correction.RequireAssignment(claim, imported, request with { OperationId = job + ":1" }));
        Reject(() => correction.Assignment(claim, imported,
            agent with { ConfigurationHash = DevelopmentAiGenerator.ReservedConfigurationHash("S02", model) }, now));
        Console.WriteLine("PASS: correction assignment binds original candidate, failure report, imported S01 and new operation; tampering rejected.");
        Replay(claim, imported, candidate, known, request, policy);
    }

    private static void Replay(DevelopmentOrderClaim claim, OrderImportedS01 imported, OrderCandidateCheckpoint candidate,
        OrderKnownFormatterFailure known, OrderOperationReservation request, DevelopmentOrderBudgetPolicy policy)
    {
        var limits = policy.Defaults;
        long now = imported.ObservedUtcTicks;
        string hash = claim.ArchiveHash;
        var firstAgent = new OrderOperationAgentBinding(1, new("fixture", "1", hash, "openai", "fixture", hash), hash);
        var initial = new DevelopmentOrderOperationLedger().Start(new(1, hash, now), hash, limits, policy).ImportS01(claim, imported);
        var firstRequest = initial.Propose(claim.JobId, "S02", "model", 90, now, firstAgent);
        var model = initial.ReserveWithRequiredWork(claim.JobId, limits, firstRequest, ImportedPairVerification.RequiredAfter("S02", "model"))
            .Checkpoint(claim, candidate).Complete(new(2, firstRequest.OperationId, hash, "succeeded", now));
        var failed = model.ReserveWithRequiredWork(claim.JobId, limits, known.Failure.Reservation,
            ImportedPairVerification.RequiredAfter("S02", "guest")).CompleteKnownFormatterFailure(claim, known);
        OrderCheck.Require(DevelopmentOrderWorkflow.Select(claim, failed) == OrderWorkflowAction.CorrectFormatter,
            "ORDER_CORRECTION_FIXTURE_ACTION");
        var decision = DevelopmentOrderAdmission.Decide(claim, failed, request, ImportedPairVerification.RequiredAfter("S02", "model"));
        var pending = decision.Ledger;
        DevelopmentOrderAdmission.RequireAcknowledged(claim, decision, pending);
        // Replay of a reservation, even after a provider failure, never authorizes another call.
        OrderCheck.Require(DevelopmentOrderWorkflow.Select(claim, pending) == OrderWorkflowAction.ReconcilePending
            && pending.ReservedSeconds == 600, "ORDER_CORRECTION_FIXTURE_PENDING");
        Reject(() => DevelopmentOrderAdmission.Decide(claim, pending, request, ImportedPairVerification.RequiredAfter("S02", "model")));
        var unchanged = pending.Checkpoint(claim, candidate with { OperationId = request.OperationId })
            .Complete(new(2, request.OperationId, hash, "succeeded", now));
        OrderCheck.Require(DevelopmentOrderWorkflow.Select(claim, unchanged) == OrderWorkflowAction.ReviewKnownFormatterFailure,
            "ORDER_CORRECTION_FIXTURE_UNCHANGED");
        var duplicateGuest = unchanged.Propose(claim.JobId, "S02", "guest", 420, now, null, hash);
        Reject(() => unchanged.Reserve(claim.JobId, limits, duplicateGuest));
        Reject(() => DevelopmentOrderAdmission.Decide(claim, unchanged, duplicateGuest,
            ImportedPairVerification.RequiredAfter("S02", "guest")));
        OrderRepairCriteriaProbe.Run(known);
        var corrected = candidate with { OperationId = request.OperationId, ArtifactHash = new string('B', 64) };
        var checkpointed = pending.Checkpoint(claim, corrected);
        OrderCheck.Require(DevelopmentOrderWorkflow.Select(claim, checkpointed) == OrderWorkflowAction.ReconcilePending,
            "ORDER_CORRECTION_FIXTURE_CHECKPOINT_PENDING");
        var completed = checkpointed.Complete(new(2, request.OperationId, hash, "succeeded", now));
        OrderCheck.Require(DevelopmentOrderWorkflow.Select(claim, completed) == OrderWorkflowAction.VerifyFormatter,
            "ORDER_CORRECTION_FIXTURE_VERIFY");
        var guest = completed.Propose(claim.JobId, "S02", "guest", 420, now, null, hash);
        var pendingGuest = DevelopmentOrderAdmission.Decide(claim, completed, guest, ImportedPairVerification.RequiredAfter("S02", "guest")).Ledger;
        OrderCheck.Require(DevelopmentOrderWorkflow.Select(claim, pendingGuest) == OrderWorkflowAction.ReconcilePending,
            "ORDER_CORRECTION_FIXTURE_GUEST_PENDING");
        var failedAgain = known with
        {
            CandidateHash = corrected.ArtifactHash,
            Failure = known.Failure with
            { Reservation = guest, RunId = DevelopmentOrderGuestReconciliation.RunId(guest) }
        };
        var stopped = pendingGuest.CompleteKnownFormatterFailure(claim, failedAgain);
        OrderCheck.Require(DevelopmentOrderWorkflow.Select(claim, stopped) == OrderWorkflowAction.ReviewKnownFormatterFailure
            && stopped.ReservedSeconds == 1020, "ORDER_CORRECTION_FIXTURE_SECOND_FAILURE");
        var outcome = new OrderGuestOutcome(1, hash, guest, DevelopmentOrderGuestReconciliation.RunId(guest), hash, now);
        var verified = pendingGuest.CompleteGuest(outcome);
        var pair = new OrderImportedPairAccepted(1, hash, imported, corrected, outcome, claim.Binding.ScopeHash, now);
        var accepted = ImportedPairVerification.AcceptPair(claim, verified, pair);
        OrderCheck.Require(DevelopmentOrderWorkflow.Select(claim, accepted) == OrderWorkflowAction.VerifyIntegration,
            "ORDER_CORRECTION_FIXTURE_FINAL");
        var final = accepted.Propose(claim.JobId, "FINAL", "guest", 420, now, null, hash);
        var finalPending = DevelopmentOrderAdmission.Decide(claim, accepted, final, []).Ledger;
        var finalOutcome = new OrderGuestOutcome(1, hash, final, DevelopmentOrderGuestReconciliation.RunId(final), hash, now);
        var finalCompleted = finalPending.CompleteGuest(finalOutcome);
        string pairHash = DevelopmentJobState.Hash(OrderStorageJson.Encode(pair, DevelopmentOrderOperationLedger.EventMaxBytes));
        var terminal = ImportedPairVerification.AcceptTerminal(claim, finalCompleted,
            new(1, hash, pairHash, final.OperationId, hash, hash, now));
        OrderCheck.Require(DevelopmentOrderWorkflow.Select(claim, terminal) == OrderWorkflowAction.InspectCompletedOrder
            && terminal.ReservedSeconds == 1440 && terminal.Models == 2 && terminal.Guests == 3
            && terminal.FirstFormatterAttempt?.Candidate == candidate && terminal.KnownFormatterFailure == known,
            "ORDER_CORRECTION_FIXTURE_TERMINAL");
        Reject(() => DevelopmentOrderWorkflow.Select(claim, terminal with { FirstFormatterAttempt = null }));
        Console.WriteLine("PASS: correction workflow folds first failure, unknown pending, second failure stop and terminal success; no dispatch.");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Invalid correction assignment accepted.");
    }
}
