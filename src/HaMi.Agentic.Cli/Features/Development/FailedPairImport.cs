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
    internal const int CorrectionIssue = 75;
    internal const int AutonomousFixtureIssue = 900001;
    internal const int AutonomousLiveIssue = 80;
    internal const long AutonomousLiveIssueId = 6719896139L;
    internal const string AutonomousLivePlanHash = "D059BA46550AF3A2611944FF1D79A17817A2A5635F4388A37D53E848C560767C";

    internal static bool IsAutonomousIssue(int issue) => issue is AutonomousFixtureIssue or AutonomousLiveIssue;

    internal static bool IsAutonomousLiveBinding(OrderBinding binding) =>
        binding.IssueNumber == AutonomousLiveIssue && binding.IssueId == AutonomousLiveIssueId
        && binding.Revision == 1 && binding.OrderHash == AutonomousLivePlanHash;
    internal const long CorrectionIssueId = 6694667170L;
    internal const string CorrectionPlanHash = "DD96C235006D6BF21157AB718803C0FE18AC5DD321FF1460C4387120B5C5F89A";
    internal const string BaselineCommit = "44eb7f51a94eb69587426515333346d34b21997e";

    internal static bool IsCorrectionBudget(OrderOperationLimits limits) =>
        limits is
        {
            Models: 1, Guests: 2, S01Models: 0, S01Guests: 0,
            S02Models: 1, S02Guests: 1, FinalGuests: 1, Seconds: >= MinimumSeconds and <= 1800
        };

    // New successor profile only; never reinterpret an archived #75 policy.
    internal static bool IsAutonomousCorrectionBudget(OrderOperationLimits limits) =>
        limits is
        {
            Models: 2, Guests: 3, S01Models: 0, S01Guests: 0,
            S02Models: 2, S02Guests: 2, FinalGuests: 1, Seconds: 1800
        };

    internal static DevelopmentOrderBudgetPolicy ReviewedAutonomousPolicy() =>
        DevelopmentOrderBudgetPolicy.Parse(Encoding.UTF8.GetBytes("""
            {"version":2,"defaults":{"modelCalls":2,"sandboxRuns":3,"elapsedSeconds":1800,"s01ModelCalls":0,"s01SandboxRuns":0,"s02ModelCalls":2,"s02SandboxRuns":2,"finalSandboxRuns":1},"maximums":{"modelCalls":2,"sandboxRuns":3,"elapsedSeconds":1800,"s01ModelCalls":0,"s01SandboxRuns":0,"s02ModelCalls":2,"s02SandboxRuns":2,"finalSandboxRuns":1},"finalVerificationSeconds":420,"safetyReserveSeconds":150}
            """));

    internal static DevelopmentOrderBudgetPolicy ReviewedPolicy()
    {
        var correctionPolicy = DevelopmentOrderBudgetPolicy.Parse(Encoding.UTF8.GetBytes("""
            {"version":2,"defaults":{"modelCalls":1,"sandboxRuns":2,"elapsedSeconds":1200,"s01ModelCalls":0,"s01SandboxRuns":0,"s02ModelCalls":1,"s02SandboxRuns":1,"finalSandboxRuns":1},"maximums":{"modelCalls":1,"sandboxRuns":2,"elapsedSeconds":1200,"s01ModelCalls":0,"s01SandboxRuns":0,"s02ModelCalls":1,"s02SandboxRuns":1,"finalSandboxRuns":1},"finalVerificationSeconds":420,"safetyReserveSeconds":150}
            """));
        return correctionPolicy;
    }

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
            && claim.JobId != disposition.JobId && (IsCorrectionBudget(archive.EffectiveLimits)
                || (binding.IssueNumber == AutonomousFixtureIssue || IsAutonomousLiveBinding(binding))
                    && IsAutonomousCorrectionBudget(archive.EffectiveLimits)
                    && binding.PolicyHash == ReviewedAutonomousPolicy().Sha256)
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

// A distinct journal event: the historical S01 was accepted in another
// order. EvidenceHash identifies the protected successor import envelope.
internal sealed record OrderImportedS01(int Version, string JobId, string ArchiveHash, string OrderHash,
    string EvidenceHash, string SourceJob, string SourceArchive, string SourceEvidence,
    string SourceDisposition, string CalculatorHash, int HistoricalCharge, long SourceApproval, long ObservedUtcTicks)
{
    internal static OrderImportedS01 Observe(DevelopmentJobStateStore.Lease owner, string evidenceHash,
        FailedPairHandover source, long now)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var imported = owner.RequireImportedCalculator(evidenceHash, source);
        var evt = new OrderImportedS01(1, claim.JobId, claim.ArchiveHash, claim.Binding.OrderHash,
            evidenceHash, imported.SourceJob, imported.SourceArchive, imported.SourceEvidence,
            imported.SourceDisposition, imported.CalculatorHash, imported.HistoricalCharge,
            imported.SourceApproval, now);
        evt.RequireBinding(claim);
        return evt;
    }

    internal void RequireBinding(DevelopmentOrderClaim claim)
    {
        OrderCheck.Require(Version == 1 && JobId == claim.JobId && ArchiveHash == claim.ArchiveHash
            && OrderHash == claim.Binding.OrderHash && OrderCheck.Hash(EvidenceHash)
            && claim.Binding.IssueNumber > FailedPairDisposition.Issue
            && claim.Binding.BaseCommit == FailedPairImport.BaselineCommit
            && JobId != SourceJob && SourceJob == FailedPairDisposition.HistoricalJob
            && SourceArchive == FailedPairDisposition.HistoricalArchive
            && SourceEvidence == FailedPairDisposition.HistoricalEvidence
            && SourceDisposition == FailedPairDisposition.HistoricalDisposition
            && CalculatorHash == FailedPairDisposition.HistoricalCalculator
            && HistoricalCharge == FailedPairDisposition.HistoricalCharge
            && SourceApproval == 7255565818 && ObservedUtcTicks > 0
            && ObservedUtcTicks <= DateTime.MaxValue.Ticks, "ORDER_IMPORTED_S01_BINDING");
    }

    // Replay is pure; the command boundary must compare actual protected
    // evidence again before exposing the recovered state for further work.
    internal void RequireEvidence(DevelopmentJobStateStore.Lease owner, FailedPairHandover source) =>
        OrderCheck.Require(this == Observe(owner, EvidenceHash, source, ObservedUtcTicks),
            "ORDER_IMPORTED_S01_EVIDENCE");
}

// Runtime-only context. The source is revalidated against protected storage;
// the journal stores only the immutable descriptor and its evidence digest.
// The diagnostic harness is opt-in; its exact bytes are bound by the snapshot.
internal sealed record OrderImportedModelContext(OrderImportedS01 Descriptor, FailedPairHandover Source,
    bool UseFormatterDiagnostic = false, OrderFormatterCorrection? Correction = null);
