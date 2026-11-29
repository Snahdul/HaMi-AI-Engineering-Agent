namespace HaMi.Agentic.Cli.Features.Development;

// Terminal lifecycle disposition, separate from the journal's unresolved
// operation. Limited to a first-model dispatch with no other effect evidence.
internal sealed record OrderAbandonment(int Version, string JobId, string ArchiveHash,
    string ClaimHash, string JournalHash, string DispatchHash, string InspectorCommit,
    long StartedUtcTicks, OrderOperationReservation Reservation, OrderCommentObservation Approval,
    DateTimeOffset ObservedAt)
{
    internal const string Suffix = ".order-abandoned";
    internal const int MaxBytes = 8192;

    internal static string Marker(DevelopmentOrderClaim claim, string journalHash,
        string dispatchHash, string inspectorCommit) =>
        $"HaMi-Order-Abandon: v1 {claim.JobId} {claim.ArchiveHash} {journalHash} {dispatchHash} {inspectorCommit}";

    internal static OrderCommentObservation RequireApproval(DevelopmentOrderClaim claim,
        string journalHash, string dispatchHash, string inspectorCommit,
        OrderOperationReservation reservation, OrderIssueObservation observed)
    {
        var binding = claim.Binding;
        OrderCheck.Require(observed.Repository == binding.Repository && observed.Number == binding.IssueNumber
            && observed.IssueId == binding.IssueId && observed.AuthorId == binding.OwnerId
            && observed.AuthorLogin == binding.OwnerLogin && observed.CompleteHistory
            && observed.IsOpen && observed.IsActive && observed.ObservedAt != default
            && observed.Comments.Length <= 256, "ORDER_ABANDONMENT_AUTHORITY");
        OrderCheck.Require(observed.Comments.All(comment =>
            (comment.AuthorId == binding.OwnerId) == (comment.AuthorLogin == binding.OwnerLogin)),
            "ORDER_ABANDONMENT_COMMENT_AUTHORITY");
        var candidates = observed.Comments.Where(comment => comment.AuthorId == binding.OwnerId
            && comment.AuthorLogin == binding.OwnerLogin
            && comment.Body.Contains("HaMi-Order-Abandon", StringComparison.Ordinal)).ToArray();
        OrderCheck.Require(candidates.Length == 1, "ORDER_ABANDONMENT_APPROVAL");
        RequireDecision(claim, journalHash, dispatchHash, inspectorCommit, reservation,
            candidates[0], observed.ObservedAt);
        return candidates[0];
    }

    private static void RequireDecision(DevelopmentOrderClaim claim, string journalHash,
        string dispatchHash, string inspectorCommit, OrderOperationReservation reservation,
        OrderCommentObservation decision, DateTimeOffset observedAt)
    {
        OrderCheck.Require(OrderCheck.Hash(journalHash) && OrderCheck.Hash(dispatchHash)
            && OrderCheck.Commit(inspectorCommit) && decision.Id > 0
            && decision.AuthorId == claim.Binding.OwnerId && decision.AuthorLogin == claim.Binding.OwnerLogin
            && decision.Body == Marker(claim, journalHash, dispatchHash, inspectorCommit)
            && decision.CreatedAt == decision.UpdatedAt && decision.CreatedAt <= observedAt
            && decision.CreatedAt.UtcTicks >= reservation.ObservedUtcTicks, "ORDER_ABANDONMENT_APPROVAL");
    }

    internal void RequireBinding(DevelopmentOrderClaim claim, string claimHash, string journalHash, string dispatchHash)
    {
        OrderCheck.Require(Version == 1 && JobId == claim.JobId && ArchiveHash == claim.ArchiveHash
            && ClaimHash == claimHash && JournalHash == journalHash && DispatchHash == dispatchHash
            && OrderCheck.Hash(claimHash) && StartedUtcTicks > 0, "ORDER_ABANDONMENT_BINDING");
        var reservation = Reservation ?? throw new InvalidOperationException("ORDER_ABANDONMENT_RESERVATION");
        OrderCheck.Require(reservation.Version == 4 && reservation.OperationId == claim.JobId + ":1"
            && reservation.Step == "S01" && reservation.Kind == "model" && reservation.ReservedSeconds > 0
            && reservation.SnapshotHash is null && reservation.ObservedUtcTicks >= StartedUtcTicks,
            "ORDER_ABANDONMENT_RESERVATION");
        (reservation.Assignment ?? throw new InvalidOperationException("ORDER_ABANDONMENT_ASSIGNMENT")).Validate();
        RequireDecision(claim, journalHash, dispatchHash, InspectorCommit, reservation,
            Approval ?? throw new InvalidOperationException("ORDER_ABANDONMENT_APPROVAL"), ObservedAt);
    }
}
