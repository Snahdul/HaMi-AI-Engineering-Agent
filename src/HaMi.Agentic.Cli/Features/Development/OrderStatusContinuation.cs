using System.Text;

namespace HaMi.Agentic.Cli.Features.Development;

// Explicit continuation for the first rejected S01 projection. Retain the
// original claim, selection, model evidence, failed guest and cumulative usage.
// This is a bounded acceptance profile, not the general budget-extension API.
internal sealed record OrderStatusContinuationGrant(string PreviousHost, string Host, string JobId,
    string CandidateHash, string ReportHash, string ConfigurationHash, int VerifierLine, OrderCommentObservation Comment)
{
    internal static readonly OrderOperationLimits Limits = new(5, 4, 3600, 3, 2, 2, 1, 1);

    internal const string LivePreviousHost = "4185def8449552c3b140f4ec8dd775f3cb51d28a";
    internal const string LiveJob = "67bf109a39ad490a8d6d00817ae540f0";
    internal const string LiveCandidate = "FC57E002951A51EFFB0E1A1323EAB027C666F8EA1EEA69C423DC8C80C7181A8A";
    internal const string LiveReport = "F124EE23EEF3A9C2823A0BDA36AD302802C6890F98C4E35CF433D3B0DB35B7EF";
    internal const string LivePlan = "8CF407FBF511148DB671EE203AD66CA2DFA439A63D8A35AEF65CD38380ED6FF0";

    internal static OrderStatusContinuationGrant Reviewed(string host, OrderCommentObservation comment) => new(
        LivePreviousHost, host, LiveJob, LiveCandidate, LiveReport,
        DevelopmentAiGenerator.StatusProjectionCorrectionConfigurationHash(OrderStatusSpecialists.StateId, OrderStatusAuthority.Model), 46, comment);

    internal string Marker(OrderBinding binding) => Marker(binding.OrderHash);

    internal string Marker(string orderHash) =>
        FormattableString.Invariant($"HaMi-Status-Continuation: v1 {JobId} {PreviousHost} {Host} {orderHash} {CandidateHash} {ReportHash} {ConfigurationHash} {VerifierLine} 5 4 3600 3 2 2 1 1");

    internal void Require(DevelopmentOrderClaim claim, DevelopmentOrderApproval approval, OrderAgentIdentity agent)
    {
        OrderStatusAuthority.RequireIdentity(claim.Binding);
        OrderCheck.Require(approval.Binding == claim.Binding && JobId == claim.JobId
            && OrderCheck.Commit(PreviousHost) && OrderCheck.Commit(Host) && PreviousHost != Host
            && OrderCheck.Hash(CandidateHash) && OrderCheck.Hash(ReportHash) && VerifierLine == 46
            && ConfigurationHash == DevelopmentAiGenerator.StatusProjectionCorrectionConfigurationHash(agent.Id, agent.Model)
            && Comment.Id > 0 && Comment.AuthorId == claim.Binding.OwnerId && Comment.AuthorLogin == claim.Binding.OwnerLogin
            && Comment.CreatedAt != default && Comment.CreatedAt == Comment.UpdatedAt
            && Comment.CreatedAt >= approval.Comment.CreatedAt && Comment.Body == Marker(claim.Binding),
            "ORDER_STATUS_CONTINUATION_AUTHORITY");
    }
}

internal sealed record OrderStatusContinuation(int Version, OrderStatusContinuationGrant Grant,
    OrderGuestFailure Failure, OrderCandidateCheckpoint Candidate, OrderOperationReservation Model,
    OrderOperationCompletion Completion, long ObservedUtcTicks)
{
    private const string Prefix = "status-continuation-v1:";
    internal const int PreviousCharge = 600;
    internal string Encode() => Prefix + Encoding.UTF8.GetString(OrderStorageJson.Encode(this, DevelopmentOrderOperationLedger.EventMaxBytes));
    internal static bool IsEvent(string value) => value.StartsWith(Prefix, StringComparison.Ordinal);
    internal static OrderStatusContinuation Decode(string value)
    {
        OrderCheck.Require(IsEvent(value), "ORDER_STATUS_CONTINUATION_EVENT");
        var decoded = OrderStorageJson.Decode<OrderStatusContinuation>(Encoding.UTF8.GetBytes(value[Prefix.Length..]),
            DevelopmentOrderOperationLedger.EventMaxBytes);
        OrderCheck.Require(decoded.Encode() == value, "ORDER_STATUS_CONTINUATION_EVENT");
        return decoded;
    }

    internal static OrderStatusContinuation Create(DevelopmentJobStateStore.Lease owner, DevelopmentOrderOperationLedger pending,
        OrderStatusContinuationGrant grant, long now)
    {
        var reservation = pending.Pending ?? throw new InvalidOperationException("ORDER_STATUS_CONTINUATION_PENDING");
        return new(1, grant, owner.ReadOrderGuestFailure(reservation),
            pending.LatestCandidate ?? throw new InvalidOperationException("ORDER_STATUS_CONTINUATION_CANDIDATE"),
            pending.LatestModelReservation ?? throw new InvalidOperationException("ORDER_STATUS_CONTINUATION_MODEL"),
            pending.LatestModelCompletion ?? throw new InvalidOperationException("ORDER_STATUS_CONTINUATION_MODEL"), now);
    }

    // Reconstruct from the original selection, original model receipt, and
    // exact failed snapshot. The continuation must not adopt a raw report.
    internal DevelopmentOrderOperationLedger Rebuild(DevelopmentJobStateStore.Lease owner,
        OrderStatusVerificationContext context, DevelopmentOrderOperationLedger selected)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var originalModel = selected.Reserve(claim.JobId, OrderStatusAuthority.Limits, Model)
            .Checkpoint(claim, Candidate).Complete(Completion);
        var originalContext = context with { Before = originalModel, Projection = null, Formatter = null };
        byte[] manifest = DevelopmentOrderSnapshot.CaptureBytes(OrderStatusVerifier.Prepare(owner, originalContext, "S01"), OrderStatusVerifier.Project);
        OrderCheck.Require(Failure.Reservation == originalModel.Propose(claim.JobId, "S01", "guest", 420,
            Failure.Reservation.ObservedUtcTicks, null, DevelopmentJobState.Hash(manifest))
            && owner.RequireOrderSnapshotManifest(Failure.Reservation).AsSpan().SequenceEqual(manifest),
            "ORDER_STATUS_CONTINUATION_SNAPSHOT");
        _ = owner.RequireOrderGuestFailure(Failure);
        var originalPending = originalModel.Reserve(claim.JobId, OrderStatusAuthority.Limits, Failure.Reservation);
        return originalPending.ResumeStatusProjection(claim, context.Approval, this);
    }
}
