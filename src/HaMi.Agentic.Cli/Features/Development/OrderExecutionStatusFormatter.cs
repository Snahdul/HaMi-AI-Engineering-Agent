namespace HaMi.Agentic.Cli.Features.Development;

using System.Globalization;

internal static class OrderExecutionStatusFormatter
{
    internal static string Format(OrderExecutionStatus status)
    {
        return string.Create(CultureInfo.InvariantCulture, $"ORDER_STATUS: state={FormatState(status.State)}; selectionReservations={status.SelectionReservations}; generationReservations={status.GenerationReservations}; guestReservations={status.GuestReservations}; uniqueAssignments={status.UniqueAssignments}; pending={FormatPending(status.Pending)}; reservedSeconds={status.ReservedSeconds}; unreservedSeconds={status.UnreservedSeconds}");
    }

    private static string FormatState(OrderExecutionState state)
    {
        return state switch
        {
            OrderExecutionState.Active => "active",
            OrderExecutionState.Pending => "pending",
            OrderExecutionState.AwaitBudget => "await-budget",
            OrderExecutionState.ReviewRequired => "review-required",
            OrderExecutionState.Completed => "completed",
            _ => throw new ArgumentOutOfRangeException(nameof(state))
        };
    }

    private static string FormatPending(OrderExecutionPending pending)
    {
        return pending switch
        {
            OrderExecutionPending.None => "none",
            OrderExecutionPending.Selection => "selection",
            OrderExecutionPending.Generation => "generation",
            OrderExecutionPending.Guest => "guest",
            _ => throw new ArgumentOutOfRangeException(nameof(pending))
        };
    }
}
