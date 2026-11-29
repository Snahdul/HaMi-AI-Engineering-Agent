using System.Text;

namespace HaMi.Agentic.Cli.Features.Development;

// Immutable evidence bound to a new approved claim, not a workflow state.
// No source operation IDs are reissued and no historical charge is refunded.
internal sealed record FailedPairImport(int Version, string SuccessorJob, string SuccessorArchive,
    OrderBinding SuccessorBinding, string SourceJob, string SourceArchive, string SourceEvidence,
    string SourceDisposition, string CalculatorHash, int HistoricalCharge, long SourceApproval, byte[] Calculator)
{
    internal const string Suffix = ".imported-s01";
    internal const int MaxBytes = 8192;
    internal const int MinimumSeconds = 930;
    internal const string BaselineCommit = "44eb7f51a94eb69587426515333346d34b21997e";

    internal static bool IsCorrectionBudget(OrderOperationLimits limits) =>
        limits is
        {
            Models: 1, Guests: 2, S01Models: 0, S01Guests: 0,
            S02Models: 1, S02Guests: 1, FinalGuests: 1, Seconds: >= MinimumSeconds and <= 1800
        };

    internal static FailedPairImport Create(DevelopmentOrderClaim claim, DevelopmentOrderArchive archive,
        FailedPairHandover source)
    {
        var binding = claim.Binding;
        var disposition = source.Disposition;
        disposition.RequireHandoverIdentity();
        byte[] calculator = source.CalculatorSource.ToArray();
        disposition.RequireHandoverCalculator(calculator);
        var order = DevelopmentOrder.ParseIssueBody(Encoding.UTF8.GetBytes(
            "\x60\x60\x60hami-order-json\n" + archive.Plan + "\x60\x60\x60\n"));
        OrderCheck.Require(order.ImportsAcceptedCalculator && order.Sha256 == binding.OrderHash
            && archive.Binding == binding && DevelopmentJobState.Hash(archive.Serialize()) == claim.ArchiveHash
            && binding.IssueNumber > FailedPairDisposition.Issue && binding.BaseCommit == BaselineCommit
            && binding.OwnerId == 55017501 && binding.OwnerLogin == "Snahdul"
            && binding.ContractHash == "5D9C0D4C46FB32F599FE7099108AC32D5383CEBEBC3E7A6F8D5848EB2A08CBFE"
            && binding.ScopeHash == "AF9D146D246A9B27067891302BF0424943F3CED2F9B3C509B9A2EE942893D065"
            && binding.CalculatorBaselineHash == "01534C05F2AF110A2D566EDC7732882C913C602A9016449AD17BAF75BC4284A6"
            && binding.FormatterBaselineHash == "A55F72DABF44FF7077D2A71937050F13A2C3105D66C677BBDCF65858593765FD"
            && claim.JobId != disposition.JobId && IsCorrectionBudget(archive.EffectiveLimits)
            && disposition.JobId == FailedPairDisposition.HistoricalJob
            && disposition.ArchiveHash == FailedPairDisposition.HistoricalArchive
            && disposition.EvidenceHash == FailedPairDisposition.HistoricalEvidence
            && disposition.ReservedSeconds == FailedPairDisposition.HistoricalCharge
            && source.DispositionHash == FailedPairDisposition.HistoricalDisposition
            && DevelopmentJobState.Hash(OrderStorageJson.Encode(disposition, FailedPairDisposition.MaxBytes)) == source.DispositionHash
            && calculator.Length == 390, "ORDER_IMPORTED_PREDECESSOR_BINDING");
        return new(1, claim.JobId, claim.ArchiveHash, binding, disposition.JobId, disposition.ArchiveHash,
            disposition.EvidenceHash, source.DispositionHash, disposition.CalculatorHash,
            disposition.ReservedSeconds, disposition.Approval.Id, calculator);
    }
}
