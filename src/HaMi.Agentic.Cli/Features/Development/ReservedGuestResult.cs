namespace HaMi.Agentic.Cli.Features.Development;

// Closed live-result contract. A failed operation is not an accepted
// guest completion. Unknown effects remain blocked; neither case grants retry.
internal sealed record GuestRunSucceeded(OrderGuestOutcome Outcome);
internal sealed record GuestRunFailed(OrderGuestFailure Failure);
internal sealed record GuestRunUnknown(GuestUnknownReason Reason);
internal union ReservedGuestResult(GuestRunSucceeded, GuestRunFailed, GuestRunUnknown);

internal enum GuestUnknownReason
{
    ReportUnconfirmed,
    RemovalUnconfirmed,
    ObservationTimeout
}

internal enum GuestFailureKind
{
    Unconfirmed,
    RestoreNonzero,
    BuildNonzero,
    ExecutionNonzero,
    SemanticMismatch
}

internal sealed record OrderGuestFailure(int Version, string ArchiveHash,
    OrderOperationReservation Reservation, string RunId, string ReportHash,
    long ObservedUtcTicks, GuestFailureKind Kind)
{
    internal void Validate(string archiveHash, OrderOperationReservation reservation, byte[] bytes)
    {
        OrderCheck.Require(Version == 1 && ArchiveHash == archiveHash && OrderCheck.Hash(archiveHash)
            && Reservation == reservation && RunId == DevelopmentOrderGuestReconciliation.RunId(reservation)
            && ReportHash == DevelopmentJobState.Hash(bytes) && ObservedUtcTicks >= reservation.ObservedUtcTicks
            && ObservedUtcTicks <= DateTime.MaxValue.Ticks && Kind != GuestFailureKind.Unconfirmed
            && Kind == DevelopmentOrderGuestReconciliation.ClassifyFailure(reservation, bytes),
            "ORDER_GUEST_FAILURE_BINDING");
    }
}

internal sealed record OrderGuestFailureReceipt(OrderGuestFailure Failure, byte[] Report)
{
    internal const int MaxBytes = 64 * 1024;
}

internal static class ReservedGuestResults
{
    internal static OrderGuestOutcome RequireSuccess(ReservedGuestResult result) => result switch
    {
        GuestRunSucceeded succeeded => succeeded.Outcome,
        GuestRunFailed failed => throw new InvalidOperationException("ACCEPTANCE_GUEST_FAILED: " + failed.Failure.Kind),
        GuestRunUnknown unknown => throw new InvalidOperationException("ACCEPTANCE_GUEST_UNCONFIRMED: " + unknown.Reason),
        null => throw new InvalidOperationException("ACCEPTANCE_GUEST_UNCONFIRMED: MissingResult")
    };
}
