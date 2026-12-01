using System.Text;
using System.Text.Json;

namespace HaMi.Agentic.Cli.Features.Development;

// A confirmed unsuccessful S02 guest is a spent operation, not acceptance
// and not a dispatch capability. No guest-controlled text enters the journal.
internal sealed record OrderKnownFormatterFailure(int Version, OrderGuestFailure Failure,
    string CandidateHash, int ExitCode, string Feedback,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Diagnostic = null)
{
    private const string Prefix = "s02-known-failure-v1:";
    private const string DiagnosticPrefix = "s02-known-failure-v2:";
    private const int MaxBytes = DevelopmentOrderOperationLedger.EventMaxBytes;

    internal static OrderKnownFormatterFailure FromProtected(DevelopmentJobStateStore.Lease owner,
        OrderCandidateCheckpoint candidate, OrderGuestFailure failure)
    {
        _ = owner.RequireOrderCandidate(candidate);
        byte[] bytes = owner.RequireOrderGuestFailure(failure);
        var report = JsonSerializer.Deserialize<DevelopmentSandboxRunner.SandboxRunReport>(bytes,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("ORDER_KNOWN_FAILURE_REPORT");
        OrderCheck.Require((report.SchemaVersion == 5 && report.FormatterDiagnostic is null
            || OrderFormatterDiagnostic.IsValidReport(failure.Reservation, report)) && failure.Reservation.Step == "S02",
            "ORDER_KNOWN_FAILURE_VERIFIER");
        int exitCode = failure.Kind switch
        {
            GuestFailureKind.RestoreNonzero => report.RestoreExitCode,
            GuestFailureKind.BuildNonzero => report.BuildExitCode,
            GuestFailureKind.ExecutionNonzero => report.ExecutionExitCode,
            GuestFailureKind.SemanticMismatch => report.ExecutionExitCode,
            _ => throw new InvalidOperationException("ORDER_KNOWN_FAILURE_KIND")
        };
        string? diagnostic = report.FormatterDiagnostic;
        return new(diagnostic is null ? 1 : 2, failure, candidate.ArtifactHash, exitCode,
            Describe(failure.Kind, exitCode, diagnostic), diagnostic);
    }

    internal void Validate(DevelopmentOrderClaim claim, OrderOperationReservation pending,
        OrderCandidateCheckpoint candidate)
    {
        var failure = Failure ?? throw new InvalidOperationException("ORDER_KNOWN_FAILURE_MISSING");
        OrderCheck.Require((Version == 1 && Diagnostic is null || Version == 2 && Diagnostic == OrderFormatterDiagnostic.CultureMinus)
            && failure.Version == 1 && failure.ArchiveHash == claim.ArchiveHash
            && failure.Reservation == pending && pending is { Step: "S02", Kind: "guest" }
            && failure.RunId == DevelopmentOrderGuestReconciliation.RunId(pending)
            && OrderCheck.Hash(failure.ReportHash) && failure.ObservedUtcTicks >= pending.ObservedUtcTicks
            && failure.ObservedUtcTicks <= DateTime.MaxValue.Ticks
            && candidate.Step == "S02" && candidate.Quality == "Generated"
            && OrderCheck.Hash(CandidateHash) && CandidateHash == candidate.ArtifactHash
            && Feedback == Describe(failure.Kind, ExitCode, Diagnostic), "ORDER_KNOWN_FAILURE_BINDING");
    }

    private static string Describe(GuestFailureKind kind, int exitCode, string? diagnostic) => diagnostic is not null
        ? (kind == GuestFailureKind.ExecutionNonzero && exitCode == 1 && diagnostic == OrderFormatterDiagnostic.CultureMinus
            ? OrderFormatterDiagnostic.CultureFeedback
            : throw new InvalidOperationException("ORDER_KNOWN_FAILURE_DIAGNOSTIC"))
        : (kind, exitCode) switch
        {
            (GuestFailureKind.RestoreNonzero, > 0) => FormattableString.Invariant(
                $"S02 restore: expected exit 0; observed exit {exitCode}."),
            (GuestFailureKind.BuildNonzero, > 0) => FormattableString.Invariant(
                $"S02 build: expected exit 0; observed exit {exitCode}."),
            (GuestFailureKind.ExecutionNonzero, > 0) => FormattableString.Invariant(
                $"S02 formatter execution: expected exit 0 and exact culture-invariant value [min,max]; observed exit {exitCode}. Actual formatted value not captured."),
            (GuestFailureKind.SemanticMismatch, 0) =>
                "S02 verifier: expected exact acceptance marker and empty stderr; observed output contract mismatch.",
            _ => throw new InvalidOperationException("ORDER_KNOWN_FAILURE_FEEDBACK")
        };

    internal static bool IsEvent(string evt) => evt.StartsWith(Prefix, StringComparison.Ordinal)
        || evt.StartsWith(DiagnosticPrefix, StringComparison.Ordinal);

    internal string Encode() => (Version == 2 ? DiagnosticPrefix : Prefix)
        + Encoding.UTF8.GetString(OrderStorageJson.Encode(this, MaxBytes));

    internal static OrderKnownFormatterFailure Decode(string evt)
    {
        string prefix = evt.StartsWith(DiagnosticPrefix, StringComparison.Ordinal) ? DiagnosticPrefix : Prefix;
        OrderCheck.Require(IsEvent(evt) && evt.Length <= prefix.Length + MaxBytes, "ORDER_KNOWN_FAILURE_EVENT");
        var decoded = OrderStorageJson.Decode<OrderKnownFormatterFailure>(
            new UTF8Encoding(false, true).GetBytes(evt[prefix.Length..]), MaxBytes);
        OrderCheck.Require(decoded.Version == (prefix == DiagnosticPrefix ? 2 : 1)
            && decoded.Encode() == evt, "ORDER_KNOWN_FAILURE_CANONICAL");
        return decoded;
    }
}
