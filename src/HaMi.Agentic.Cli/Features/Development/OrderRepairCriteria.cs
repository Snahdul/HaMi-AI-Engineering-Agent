namespace HaMi.Agentic.Cli.Features.Development;

// Normalized, trusted diagnostic identity. Do not include report hashes,
// line numbers or free-form messages in this key. ParameterFingerprint,
// if available, is a digest of structured, normalized diagnostic arguments.
internal sealed record OrderRepairFailureIdentity(string Source, string DiagnosticId,
    string Component, string? Symbol = null, string? ParameterFingerprint = null);

internal static class OrderRepairCriteria
{
    // Prior attempts exclude the current failure. Count each identity at
    // most once per attempt; an intervening different error does not reset
    // the count. Admission and budget authority remain with the ledger.
    internal static bool MayRepair(OrderRepairFailureIdentity current,
        IReadOnlyList<IReadOnlyCollection<OrderRepairFailureIdentity>> priorAttempts, int maxRepairs)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxRepairs);
        return priorAttempts.Count(attempt => attempt.Contains(current)) < maxRepairs;
    }

    // Only the existing deterministic, independently confirmed formatter
    // diagnostic is eligible in this slice. No inference from raw output.
    internal static OrderRepairFailureIdentity? FormatterIdentity(OrderKnownFormatterFailure failure) =>
        failure is { Version: 2, ExitCode: 1 }
            && failure.Failure.Kind == GuestFailureKind.ExecutionNonzero
            && failure.Diagnostic == OrderFormatterDiagnostic.CultureMinus
            && failure.Feedback == OrderFormatterDiagnostic.CultureFeedback
            ? new("HaMiVerifier", OrderFormatterDiagnostic.CultureMinus,
                DevelopmentAgentContract.PairSecond, "PairFormatter.Format")
            : null;

    internal static bool MayRepairFormatter(OrderKnownFormatterFailure failure) =>
        FormatterIdentity(failure) is { } identity && MayRepair(identity, [], maxRepairs: 2);

    // Same immutable verifier inputs in this order; the protected failure
    // was already established. Do not launch an identical candidate again.
    internal static bool IsPreviouslyRejectedFormatter(OrderKnownFormatterFailure failure, string candidateHash) =>
        FormatterIdentity(failure) is not null && failure.CandidateHash == candidateHash;
}
