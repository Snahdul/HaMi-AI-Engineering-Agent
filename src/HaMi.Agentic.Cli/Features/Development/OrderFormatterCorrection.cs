using System.Text;

namespace HaMi.Agentic.Cli.Features.Development;

// The first failed candidate and its journaled diagnostic are immutable inputs.
// This descriptor grants no retry or dispatch authority by itself.
internal sealed record OrderFormatterCorrection(OrderCandidateCheckpoint FailedCandidate,
    OrderKnownFormatterFailure KnownFailure)
{
    internal string BindingHash(DevelopmentOrderClaim claim, OrderImportedS01 predecessor)
    {
        predecessor.RequireBinding(claim);
        FailedCandidate.RequireFormatterInput(claim, predecessor);
        KnownFailure.Validate(claim, KnownFailure.Failure.Reservation, FailedCandidate);
        OrderCheck.Require(claim.Binding.PolicyHash == FailedPairImport.ReviewedAutonomousPolicy().Sha256
            && FailedCandidate.OperationId == claim.JobId + ":1"
            && KnownFailure.Failure.Reservation.OperationId == claim.JobId + ":2"
            && KnownFailure.Version == 2 && KnownFailure.Diagnostic == OrderFormatterDiagnostic.CultureMinus
            && KnownFailure.Feedback == OrderFormatterDiagnostic.CultureFeedback
            && KnownFailure.Failure.ObservedUtcTicks >= FailedCandidate.ObservedUtcTicks,
            "ORDER_CORRECTION_MODEL_INPUT");
        return DevelopmentJobState.Hash(OrderStorageJson.Encode(new
        {
            Version = 1,
            PredecessorHash = OrderCandidateCheckpoint.FormatterInputHash(claim, predecessor),
            FailedCandidate,
            KnownFailure
        }, DevelopmentJobState.MaxBytes));
    }

    // Reuse the existing immutable assignment hash already present in both
    // the journal reservation and the protected dispatch/model receipts.
    internal OrderAssignment Assignment(DevelopmentOrderClaim claim, OrderImportedS01 predecessor,
        OrderAgentIdentity agent, long now)
    {
        OrderCheck.Require(agent.Provider == "openai"
            && agent.ConfigurationHash == DevelopmentAiGenerator.ReservedConfigurationHash("S02-correction", agent.Model)
            && now >= KnownFailure.Failure.ObservedUtcTicks && now <= DateTime.MaxValue.Ticks,
            "ORDER_CORRECTION_MODEL_ASSIGNMENT");
        return new(claim.Binding, Guid.ParseExact(claim.JobId, "N"), "S02", 2, agent,
            "Reviewed S02 correction v1; input=" + BindingHash(claim, predecessor),
            new DateTimeOffset(now, TimeSpan.Zero));
    }

    internal void RequireAssignment(DevelopmentOrderClaim claim, OrderImportedS01 predecessor,
        OrderOperationReservation reservation)
    {
        var assignment = reservation.Assignment ?? throw new InvalidOperationException("ORDER_CORRECTION_MODEL_ASSIGNMENT");
        OrderCheck.Require(reservation is { Step: "S02", Kind: "model", ReservedSeconds: 90, SnapshotHash: null }
            && reservation.OperationId == claim.JobId + ":3", "ORDER_CORRECTION_MODEL_OPERATION");
        assignment.RequireAssignment(Assignment(claim, predecessor, assignment.Agent, reservation.ObservedUtcTicks));
    }

    internal static void RequireProtectedReservation(DevelopmentJobStateStore.Lease owner,
        DevelopmentOrderClaim claim, OrderImportedModelContext imported, OrderOperationReservation reservation)
    {
        if (reservation.OperationId == claim.JobId + ":1")
        {
            OrderCheck.Require(imported.Correction is null, "ORDER_CORRECTION_MODEL_FIRST_ATTEMPT");
            return;
        }
        var correction = imported.Correction ?? throw new InvalidOperationException("ORDER_CORRECTION_MODEL_INPUT");
        OrderCheck.Require(imported.UseFormatterDiagnostic, "ORDER_CORRECTION_MODEL_DIAGNOSTIC");
        correction.RequireAssignment(claim, imported.Descriptor, reservation);
        OrderCheck.Require(correction.KnownFailure == OrderKnownFormatterFailure.FromProtected(owner,
            correction.FailedCandidate, correction.KnownFailure.Failure), "ORDER_CORRECTION_MODEL_EVIDENCE");
    }

    internal static void RequirePending(DevelopmentOrderClaim claim, DevelopmentOrderOperationLedger acknowledged,
        OrderImportedModelContext imported, OrderOperationReservation reservation)
    {
        var correction = imported.Correction ?? throw new InvalidOperationException("ORDER_CORRECTION_MODEL_INPUT");
        OrderCheck.Require(acknowledged.CurrentLimits is { } limits && FailedPairImport.IsAutonomousCorrectionBudget(limits)
            && acknowledged.PolicyHash == claim.Binding.PolicyHash && acknowledged.ArchiveHash == claim.ArchiveHash
            && acknowledged.ImportedS01 == imported.Descriptor && acknowledged.Pending == reservation
            && acknowledged.Sequence == 3 && acknowledged.S02Models == 2 && acknowledged.S02Guests == 1
            && acknowledged.ReservedSeconds == 600 && acknowledged.LatestCandidate == correction.FailedCandidate
            && acknowledged.KnownFormatterFailure == correction.KnownFailure && acknowledged.LastOutcome == "failed"
            && acknowledged.LastEvidenceHash == DevelopmentJobState.Hash(Encoding.UTF8.GetBytes(correction.KnownFailure.Encode())),
            "ORDER_CORRECTION_MODEL_PENDING");
    }
}
