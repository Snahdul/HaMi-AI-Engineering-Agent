namespace HaMi.Agentic.Cli.Features.Development;

// Deliberately restricted historical disposition, not a general retry policy.
// The old S02 guest has no protected live result. Never settle its pending
// reservation, infer success, or manufacture a new failure receipt.
internal sealed record FailedPairDisposition(int Version, string JobId, string ArchiveHash,
    string EvidenceHash, string DiagnosticHash, string InspectorCommit, long StartedUtcTicks,
    int ReservedSeconds, string CalculatorHash, string FormatterHash,
    OrderOperationReservation Reservation, OrderCommentObservation Approval, DateTimeOffset ObservedAt)
{
    internal const string Suffix = ".order-pair-abandoned";
    internal const int MaxBytes = 8192;
    internal const int Issue = 74;
    internal const string HistoricalJob = "00565f56e7a24728bfe4866273a5d6ab";
    internal const string HistoricalArchive = "616FD2DC5A862E98F73C8DF2E184F9511DB971714C42851218F4B1FD1B8BA2D4";
    internal const string HistoricalEvidence = "6B0373123E8652AD1F1ED25AEE6F4274B80148F5BB5E550712256EC6B3353E93";
    internal const string HistoricalDiagnostic = "29C8CE1415D12E9E5A04254F214584AC844814ED627EB9FD0958ACA4FC62E7D7";
    internal const string HistoricalCalculator = "0BE8565E821C90C5BEB74C7CA8ED07030E38F9F8B481F0C5F85E5497FC7A6C69";
    internal const string HistoricalFormatter = "4A0008ACB2D70C605C80C24E8091DEE3629F2A958F0674474C6F4242AF458337";
    internal const string HistoricalSnapshot = "E9DB7389C0FF3858A5CEE3E93CB298E5C373A6EC964EF0B39D0C67F3FC4F8195";
    internal const string HistoricalRun = "b302f4752039a450729920f7f9cb0948";
    internal const long HistoricalStart = 639315450359186633L;
    internal const int HistoricalCharge = 1020;
    internal const string HistoricalDisposition = "A8F49E175F0C9CD574FB2C236105F781A0B1FB00AD89DD1CC927907FD04D740F";

    // Same canonical digest as the reviewed read-only inspector.
    internal static string HashEvidence(IReadOnlyDictionary<string, byte[]> evidence) =>
        DevelopmentJobState.Hash(OrderStorageJson.Encode(evidence.OrderBy(file => file.Key, StringComparer.Ordinal)
            .Select(file => new { Name = file.Key, Hash = DevelopmentJobState.Hash(file.Value) }).ToArray(), 32 * 1024));

    internal static string Marker(string inspectorCommit) =>
        $"HaMi-Pair-Abandon: v1 {HistoricalJob} {HistoricalArchive} {HistoricalEvidence} {HistoricalDiagnostic} {inspectorCommit}";

    internal static OrderCommentObservation RequireApproval(DevelopmentOrderClaim claim, string inspectorCommit,
        OrderOperationReservation reservation, OrderIssueObservation observed)
    {
        var binding = claim.Binding;
        OrderCheck.Require(observed.Repository == binding.Repository && observed.Number == binding.IssueNumber
            && observed.IssueId == binding.IssueId && observed.AuthorId == binding.OwnerId
            && observed.AuthorLogin == binding.OwnerLogin && observed.CompleteHistory
            && observed.IsOpen && observed.IsActive && observed.ObservedAt != default
            && observed.Comments.Length <= 256, "ORDER_PAIR_ABANDONMENT_AUTHORITY");
        OrderCheck.Require(observed.Comments.All(comment =>
            (comment.AuthorId == binding.OwnerId) == (comment.AuthorLogin == binding.OwnerLogin)),
            "ORDER_PAIR_ABANDONMENT_COMMENT_AUTHORITY");
        var decisions = observed.Comments.Where(comment => comment.AuthorId == binding.OwnerId
            && comment.AuthorLogin == binding.OwnerLogin
            && comment.Body.Contains("HaMi-Pair-Abandon", StringComparison.Ordinal)).ToArray();
        OrderCheck.Require(decisions.Length == 1, "ORDER_PAIR_ABANDONMENT_APPROVAL");
        RequireDecision(claim, inspectorCommit, reservation, decisions[0], observed.ObservedAt);
        return decisions[0];
    }

    private static void RequireDecision(DevelopmentOrderClaim claim, string inspectorCommit,
        OrderOperationReservation reservation, OrderCommentObservation decision, DateTimeOffset observedAt)
    {
        OrderCheck.Require(OrderCheck.Commit(inspectorCommit) && decision.Id > 0
            && decision.AuthorId == claim.Binding.OwnerId && decision.AuthorLogin == claim.Binding.OwnerLogin
            && decision.Body == Marker(inspectorCommit)
            && decision.CreatedAt == decision.UpdatedAt && decision.CreatedAt <= observedAt
            && decision.CreatedAt.UtcTicks >= reservation.ObservedUtcTicks, "ORDER_PAIR_ABANDONMENT_APPROVAL");
    }

    internal void RequireBinding(DevelopmentOrderClaim claim, string actualEvidence)
    {
        OrderCheck.Require(Version == 1 && claim.Binding.IssueNumber == Issue && claim.Binding.IssueId == 6677186337L
            && claim.JobId == HistoricalJob && JobId == claim.JobId && claim.ArchiveHash == HistoricalArchive
            && ArchiveHash == claim.ArchiveHash && EvidenceHash == HistoricalEvidence && EvidenceHash == actualEvidence
            && DiagnosticHash == HistoricalDiagnostic && StartedUtcTicks == HistoricalStart && ReservedSeconds == HistoricalCharge
            && CalculatorHash == HistoricalCalculator && FormatterHash == HistoricalFormatter,
            "ORDER_PAIR_ABANDONMENT_BINDING");
        var reservation = Reservation ?? throw new InvalidOperationException("ORDER_PAIR_ABANDONMENT_RESERVATION");
        OrderCheck.Require(reservation is { Version: 4, Step: "S02", Kind: "guest", ReservedSeconds: 420, Assignment: null }
            && reservation.OperationId == JobId + ":4" && reservation.SnapshotHash == HistoricalSnapshot
            && reservation.ObservedUtcTicks >= StartedUtcTicks
            && DevelopmentOrderGuestReconciliation.RunId(reservation) == HistoricalRun, "ORDER_PAIR_ABANDONMENT_RESERVATION");
        RequireDecision(claim, InspectorCommit, reservation,
            Approval ?? throw new InvalidOperationException("ORDER_PAIR_ABANDONMENT_APPROVAL"), ObservedAt);
    }

    // The historical receipt is not a new order approval. Pin the actually
    // reviewed inspector and original owner decision before handing over S01.
    internal void RequireHandoverIdentity() =>
        OrderCheck.Require(InspectorCommit == "2c8ff505533e5f3b904a7009a2dc173e92d88144"
            && Approval is { Id: 7255565818, AuthorId: 55017501, AuthorLogin: "Snahdul" },
            "ORDER_PAIR_HANDOVER_IDENTITY");

    internal void RequireHandoverCalculator(byte[] source) =>
        OrderCheck.Require(source.Length is > 0 and <= OrderCandidateCheckpoint.MaxBytes
            && DevelopmentJobState.Hash(source) == HistoricalCalculator
            && CalculatorHash == HistoricalCalculator, "ORDER_PAIR_HANDOVER_CALCULATOR");

    internal static FailedPairDisposition Create(DevelopmentOrderClaim claim, DevelopmentOrderOperationLedger replayed,
        string evidenceHash, string diagnosticHash, string inspectorCommit, OrderIssueObservation observed)
    {
        var reservation = replayed.Pending ?? throw new InvalidOperationException("ORDER_PAIR_ABANDONMENT_PENDING");
        var accepted = replayed.AcceptedS01 ?? throw new InvalidOperationException("ORDER_PAIR_ABANDONMENT_S01");
        var formatter = replayed.LatestCandidate ?? throw new InvalidOperationException("ORDER_PAIR_ABANDONMENT_S02");
        OrderCheck.Require(replayed.Sequence == 4 && replayed.S01Models == 1 && replayed.S01Guests == 1
            && replayed.S02Models == 1 && replayed.S02Guests == 1 && replayed.FinalGuests == 0
            && replayed.ReservedSeconds == HistoricalCharge && replayed.StartedUtcTicks == HistoricalStart
            && replayed.BudgetRevision == 0 && replayed.BudgetStop is null && replayed.SoftStop is null
            && replayed.AcceptedS02 is null && replayed.AcceptedOrder is null
            && accepted.Candidate.ArtifactHash == HistoricalCalculator && formatter.ArtifactHash == HistoricalFormatter
            && formatter.Step == "S02" && formatter.OperationId == claim.JobId + ":3"
            && DevelopmentOrderWorkflow.Select(claim, replayed) == OrderWorkflowAction.ReconcilePending,
            "ORDER_PAIR_ABANDONMENT_REPLAY");
        formatter.RequireFormatterInput(claim, accepted);
        var approval = RequireApproval(claim, inspectorCommit, reservation, observed);
        var result = new FailedPairDisposition(1, claim.JobId, claim.ArchiveHash, evidenceHash, diagnosticHash,
            inspectorCommit, replayed.StartedUtcTicks, replayed.ReservedSeconds,
            accepted.Candidate.ArtifactHash, formatter.ArtifactHash, reservation, approval, observed.ObservedAt);
        result.RequireBinding(claim, evidenceHash);
        return result;
    }
}

// In-memory read result only; neither a workflow event nor a dispatch grant.
internal sealed record FailedPairHandover(FailedPairDisposition Disposition,
    string DispositionHash, ReadOnlyMemory<byte> CalculatorSource);
