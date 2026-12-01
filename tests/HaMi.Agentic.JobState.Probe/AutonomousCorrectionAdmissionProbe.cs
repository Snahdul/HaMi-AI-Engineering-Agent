using HaMi.Agentic.Cli.Features.Development;

// Pure reducer fixture, not a protected receipt or real provider dispatch.
internal static class AutonomousCorrectionAdmissionProbe
{
    internal static void Run()
    {
        var policy = FailedPairImport.ReviewedAutonomousPolicy();
        var limits = policy.Defaults;
        string hash = new('A', 64);
        string job = new('a', 32);
        long start = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc).Ticks;
        long At(int seconds) => start + (long)seconds * TimeSpan.TicksPerSecond;
        var binding = new OrderBinding(GitHubIssueGateway.Repository, 1, 900001, 1, hash,
            FailedPairImport.BaselineCommit, 1, 55017501, "Snahdul", hash, hash, policy.Sha256, hash, hash);
        var claim = DevelopmentOrderClaim.Create(job, binding, hash);
        var imported = new OrderImportedS01(1, job, hash, hash, hash,
            FailedPairDisposition.HistoricalJob, FailedPairDisposition.HistoricalArchive,
            FailedPairDisposition.HistoricalEvidence, FailedPairDisposition.HistoricalDisposition,
            FailedPairDisposition.HistoricalCalculator, FailedPairDisposition.HistoricalCharge, 7255565818, start);
        var initial = new DevelopmentOrderOperationLedger().Start(new(1, hash, start), hash, limits, policy)
            .ImportS01(claim, imported);
        var agent = new OrderOperationAgentBinding(1, new("fixture", "1", hash, "openai", "fixture", hash), hash);
        var model = initial.Propose(job, "S02", "model", 90, At(1), agent);
        var pendingModel = initial.ReserveWithRequiredWork(job, limits, model, ImportedPairVerification.RequiredAfter("S02", "model"));
        Reject(() => pendingModel.Reserve(job, limits, model));
        var candidate = new OrderCandidateCheckpoint(2, hash, model.OperationId, "S02", DevelopmentAgentContract.PairSecond,
            hash, OrderCandidateCheckpoint.FormatterInputHash(claim, imported), 1, hash, "Generated", At(2));
        var generated = pendingModel.Checkpoint(claim, candidate).Complete(new(2, model.OperationId, hash, "succeeded", At(3)));
        var guest = generated.Propose(job, "S02", "guest", 420, At(4), null, hash);
        var pendingGuest = generated.ReserveWithRequiredWork(job, limits, guest, ImportedPairVerification.RequiredAfter("S02", "guest"));
        // Unknown guest effect: a retry cannot be admitted merely by having budget.
        var unknownRetry = pendingGuest.Propose(job, "S02", "model", 90, At(5), agent);
        Reject(() => pendingGuest.Reserve(job, limits, unknownRetry));
        var failure = new OrderGuestFailure(1, hash, guest, DevelopmentOrderGuestReconciliation.RunId(guest),
            hash, At(5), GuestFailureKind.ExecutionNonzero);
        var known = new OrderKnownFormatterFailure(2, failure, candidate.ArtifactHash, 1,
            OrderFormatterDiagnostic.CultureFeedback, OrderFormatterDiagnostic.CultureMinus);
        var failed = pendingGuest.CompleteKnownFormatterFailure(claim, known);
        var request = failed.Propose(job, "S02", "model", 90, At(1000), agent);
        var after = ImportedPairVerification.RequiredAfter("S02", "model");
        Require(request.OperationId == job + ":3" && failed.BudgetDenial(job, limits, request) is null
            && failed.SoftStopDenial(job, limits, request, after) == "time");
        var retry = failed.ReserveWithRequiredWork(job, limits, request, after);
        Require(retry.Pending == request && retry.Sequence == 3 && retry.ReservedSeconds == 600
            && retry.ImportedS01 == imported && retry.KnownFormatterFailure == known
            && retry.DispatchAllowance(limits, request.OperationId, At(1031)) == TimeSpan.FromSeconds(59));
        // A provider abort with an unknown result cannot clear Pending. No
        // new operation, reissued ID or budget change makes it dispatchable.
        Reject(() => retry.Reserve(job, limits, request));
        Reject(() => retry.Reserve(job, limits, retry.Propose(job, "S02", "model", 90, At(1031), agent)));
        Reject(() => retry.Reserve(job, limits with { Seconds = 1801 }, request));
        Reject(() => (failed with { KnownFormatterFailure = null }).Reserve(job, limits, request));
        Reject(() => (failed with { LastEvidenceHash = new string('B', 64) }).Reserve(job, limits, request));
        Reject(() => (failed with { KnownFormatterFailure = known with { Diagnostic = "unknown" } }).Reserve(job, limits, request));
        var late = failed.Propose(job, "S02", "model", 90, At(1291), agent);
        Require(failed.BudgetDenial(job, limits, late) == "time");
        Reject(() => failed.ReserveWithRequiredWork(job, limits, late, after));
        Require(failed.Sequence == 2 && failed.ReservedSeconds == 510 && pendingGuest.Pending == guest);
        Console.WriteLine("PASS: next useful correction admitted despite forecast; hard reserve and unknown-effect block retained; no dispatch.");
    }

    private static void Require(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Autonomous correction admission assertion failed.");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Invalid autonomous correction admission accepted.");
    }
}
