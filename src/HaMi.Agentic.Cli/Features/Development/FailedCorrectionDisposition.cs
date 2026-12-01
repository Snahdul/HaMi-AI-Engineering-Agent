namespace HaMi.Agentic.Cli.Features.Development;

// Terminal disposition of the exact reviewed #75 failure, not a completion
// event, retry permission or general registry bypass.
internal sealed record FailedCorrectionDisposition(int Version, string JobId, string ArchiveHash,
    string EvidenceHash, string ReportHash, string InspectorCommit, long StartedUtcTicks,
    int ReservedSeconds, OrderGuestFailure Failure, OrderCommentObservation Approval, DateTimeOffset ObservedAt)
{
    internal const string Suffix = ".order-correction-failed";
    internal const int MaxBytes = 8192;
    internal const string HistoricalJob = "2ab30716b6ee4c3295ceec7c5a95a60f";
    internal const string HistoricalArchive = "4194374B42FF255AC408F51FEA1AD8DF3549D0FB4CF455DB940DD02219839554";
    internal const string HistoricalEvidence = "71F7970A3B73CDFA0D79936925BFF4B66215D570FAF5ED9D5994BC4F05B821DE";
    internal const string HistoricalReport = "1BC424E4E93916E0703F338A977E9E72CA8FD58EFC3E54FA1BD627EEF43BA44E";
    internal const long HistoricalStart = 639316350460253641L;

    internal static string Marker(string inspectorCommit) =>
        $"HaMi-Correction-Terminate: v1 {HistoricalJob} {HistoricalArchive} {HistoricalEvidence} {HistoricalReport} {inspectorCommit}";

    private void RequireDecision(DevelopmentOrderClaim claim)
    {
        OrderCheck.Require(OrderCheck.Commit(InspectorCommit) && Approval is not null
            && Approval.Id > 0 && Approval.AuthorId == claim.Binding.OwnerId
            && Approval.AuthorLogin == claim.Binding.OwnerLogin && Approval.Body == Marker(InspectorCommit)
            && Approval.CreatedAt == Approval.UpdatedAt && Approval.CreatedAt <= ObservedAt
            && Approval.CreatedAt.UtcTicks >= Failure.ObservedUtcTicks,
            "ORDER_CORRECTION_TERMINAL_APPROVAL");
    }

    internal void RequireBinding(DevelopmentOrderClaim claim, IReadOnlyDictionary<string, byte[]> files)
    {
        OrderCheck.Require(Version == 1 && JobId == HistoricalJob && claim.JobId == JobId
            && claim.Binding.IssueNumber == FailedPairImport.CorrectionIssue
            && claim.Binding.IssueId == FailedPairImport.CorrectionIssueId
            && claim.Binding.OrderHash == FailedPairImport.CorrectionPlanHash
            && claim.Binding.OwnerId == 55017501 && claim.Binding.OwnerLogin == "Snahdul"
            && claim.ArchiveHash == HistoricalArchive && ArchiveHash == HistoricalArchive
            && EvidenceHash == HistoricalEvidence && FailedPairDisposition.HashEvidence(files) == EvidenceHash
            && ReportHash == HistoricalReport && StartedUtcTicks == HistoricalStart && ReservedSeconds == 510,
            "ORDER_CORRECTION_TERMINAL_BINDING");
        var receipt = OrderStorageJson.Decode<OrderGuestFailureReceipt>(files["issue-75.order.db.guest-failure-2"],
            OrderGuestFailureReceipt.MaxBytes);
        var reservation = receipt.Failure.Reservation;
        OrderCheck.Require(Failure == receipt.Failure && Failure.Kind == GuestFailureKind.ExecutionNonzero
            && Failure.ReportHash == ReportHash && reservation is { Version: 4, Step: "S02", Kind: "guest", ReservedSeconds: 420, Assignment: null }
            && reservation.OperationId == JobId + ":2" && reservation.ObservedUtcTicks >= StartedUtcTicks
            && reservation.SnapshotHash == FailedPairDisposition.HistoricalSnapshot
            && Failure.RunId == "d71531bd9db20a01cfe78ceecaf759c8", "ORDER_CORRECTION_TERMINAL_FAILURE");
        Failure.Validate(ArchiveHash, reservation, receipt.Report);
        RequireDecision(claim);
    }

    internal static FailedCorrectionDisposition Create(DevelopmentOrderClaim claim, DevelopmentOrderOperationLedger ledger,
        IReadOnlyDictionary<string, byte[]> files, string inspectorCommit, OrderGuestFailure failure, OrderIssueObservation observed)
    {
        OrderCheck.Require(ledger.Sequence == 2 && ledger.S01Models == 0 && ledger.S01Guests == 0
            && ledger.S02Models == 1 && ledger.S02Guests == 1 && ledger.FinalGuests == 0
            && ledger.ReservedSeconds == 510 && ledger.StartedUtcTicks == HistoricalStart
            && ledger.FinalReserveSeconds == 420 && ledger.BudgetRevision == 0
            && ledger.BudgetStop is null && ledger.SoftStop is null && ledger.Pending == failure.Reservation
            && ledger.ImportedS01?.CalculatorHash == FailedPairDisposition.HistoricalCalculator
            && ledger.LatestCandidate?.ArtifactHash == FailedPairDisposition.HistoricalFormatter
            && ledger.AcceptedS01 is null && ledger.AcceptedS02 is null && ledger.AcceptedImportedPair is null
            && ledger.AcceptedOrder is null && DevelopmentOrderWorkflow.Select(claim, ledger) == OrderWorkflowAction.ReconcilePending,
            "ORDER_CORRECTION_TERMINAL_REPLAY");
        var binding = claim.Binding;
        OrderCheck.Require(observed.Repository == binding.Repository && observed.Number == binding.IssueNumber
            && observed.IssueId == binding.IssueId && observed.AuthorId == binding.OwnerId
            && observed.AuthorLogin == binding.OwnerLogin && observed.IsOpen && !observed.IsActive
            && observed.CompleteHistory && observed.ObservedAt != default && observed.Comments.Length <= 256
            && DevelopmentOrder.ParseIssueBody(observed.Body).Sha256 == binding.OrderHash,
            "ORDER_CORRECTION_TERMINAL_AUTHORITY");
        OrderCheck.Require(observed.Comments.All(comment => (comment.AuthorId == binding.OwnerId)
            == (comment.AuthorLogin == binding.OwnerLogin)), "ORDER_CORRECTION_TERMINAL_COMMENT_AUTHORITY");
        var decisions = observed.Comments.Where(comment => comment.AuthorId == binding.OwnerId
            && comment.Body.Contains("HaMi-Correction-Terminate", StringComparison.Ordinal)).ToArray();
        OrderCheck.Require(decisions.Length == 1, "ORDER_CORRECTION_TERMINAL_APPROVAL");
        var result = new FailedCorrectionDisposition(1, claim.JobId, claim.ArchiveHash,
            FailedPairDisposition.HashEvidence(files), failure.ReportHash, inspectorCommit,
            ledger.StartedUtcTicks, ledger.ReservedSeconds, failure, decisions[0], observed.ObservedAt);
        result.RequireBinding(claim, files);
        return result;
    }
}
