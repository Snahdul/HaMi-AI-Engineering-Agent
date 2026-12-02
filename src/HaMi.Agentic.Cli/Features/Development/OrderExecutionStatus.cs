namespace HaMi.Agentic.Cli.Features.Development;

internal enum OrderExecutionPending
{
    None = 0,
    Selection = 1,
    Generation = 2,
    Guest = 3
}

internal enum OrderExecutionState
{
    Active = 0,
    Pending = 1,
    AwaitBudget = 2,
    ReviewRequired = 3,
    Completed = 4
}

internal sealed class OrderExecutionStatus
{
    public int SelectionReservations { get; }
    public int GenerationReservations { get; }
    public int GuestReservations { get; }
    public int UniqueAssignments { get; }
    public int ReservedSeconds { get; }
    public int UnreservedSeconds { get; }
    public OrderExecutionPending Pending { get; }
    public OrderExecutionState State { get; }

    private OrderExecutionStatus(
        int selectionReservations,
        int generationReservations,
        int guestReservations,
        int uniqueAssignments,
        int reservedSeconds,
        int unreservedSeconds,
        OrderExecutionPending pending,
        OrderExecutionState state)
    {
        SelectionReservations = selectionReservations;
        GenerationReservations = generationReservations;
        GuestReservations = guestReservations;
        UniqueAssignments = uniqueAssignments;
        ReservedSeconds = reservedSeconds;
        UnreservedSeconds = unreservedSeconds;
        Pending = pending;
        State = state;
    }

    internal static OrderExecutionStatus Project(
        int modelReservations,
        int guestReservations,
        int paidSelections,
        int uniqueAssignments,
        int reservedSeconds,
        int totalSeconds,
        OrderExecutionPending pending,
        bool completed,
        bool budgetStopped,
        bool needsReview)
    {
        if (modelReservations < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(modelReservations));
        }

        if (guestReservations < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(guestReservations));
        }

        if (paidSelections < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(paidSelections));
        }

        if (uniqueAssignments < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(uniqueAssignments));
        }

        if (reservedSeconds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(reservedSeconds));
        }

        if (totalSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalSeconds));
        }

        if (!Enum.IsDefined(typeof(OrderExecutionPending), pending))
        {
            throw new ArgumentOutOfRangeException(nameof(pending));
        }

        if (reservedSeconds > totalSeconds)
        {
            throw new ArgumentException("Reserved seconds cannot exceed total seconds.", nameof(reservedSeconds));
        }

        int selectionReservations;
        try
        {
            selectionReservations = checked(paidSelections + (pending == OrderExecutionPending.Selection ? 1 : 0));
        }
        catch (OverflowException ex)
        {
            throw new ArgumentOutOfRangeException(nameof(paidSelections), ex);
        }

        if (selectionReservations > modelReservations)
        {
            throw new ArgumentException("Selection reservations cannot exceed model reservations.", nameof(paidSelections));
        }

        int generationReservations;
        try
        {
            generationReservations = checked(modelReservations - selectionReservations);
        }
        catch (OverflowException ex)
        {
            throw new ArgumentOutOfRangeException(nameof(modelReservations), ex);
        }

        if (pending == OrderExecutionPending.Generation && generationReservations == 0)
        {
            throw new ArgumentException("Pending generation requires a generation reservation.", nameof(pending));
        }

        if (pending == OrderExecutionPending.Guest && guestReservations == 0)
        {
            throw new ArgumentException("Pending guest requires a guest reservation.", nameof(pending));
        }

        if (completed && (pending != OrderExecutionPending.None || budgetStopped || needsReview || guestReservations == 0))
        {
            throw new ArgumentException("Completed projection is not compatible with pending, budget stop, review requirement, or missing guest reservation.");
        }

        int combinedSelectionDecisions;
        try
        {
            combinedSelectionDecisions = checked(paidSelections + uniqueAssignments);
            combinedSelectionDecisions = checked(combinedSelectionDecisions + (pending == OrderExecutionPending.Selection ? 1 : 0));
        }
        catch (OverflowException ex)
        {
            throw new ArgumentOutOfRangeException(nameof(paidSelections), ex);
        }

        if (combinedSelectionDecisions > 2)
        {
            throw new ArgumentException("Completed paid, unique, and pending selection decisions cannot exceed two.");
        }

        int combinedReservedOperations;
        try
        {
            combinedReservedOperations = checked(selectionReservations + generationReservations);
            combinedReservedOperations = checked(combinedReservedOperations + guestReservations);
        }
        catch (OverflowException ex)
        {
            throw new ArgumentOutOfRangeException(nameof(guestReservations), ex);
        }

        if (reservedSeconds > 0 && combinedReservedOperations == 0)
        {
            throw new ArgumentException("Reserved seconds require at least one reserved operation.", nameof(reservedSeconds));
        }

        int modelAndGuestReservations;
        try
        {
            modelAndGuestReservations = checked(modelReservations + guestReservations);
        }
        catch (OverflowException ex)
        {
            throw new ArgumentOutOfRangeException(nameof(modelReservations), ex);
        }

        if (reservedSeconds < modelAndGuestReservations)
        {
            throw new ArgumentException("Reserved seconds cannot be fewer than model and guest reservations combined.", nameof(reservedSeconds));
        }

        int unreservedSeconds;
        try
        {
            unreservedSeconds = checked(totalSeconds - reservedSeconds);
        }
        catch (OverflowException ex)
        {
            throw new ArgumentOutOfRangeException(nameof(totalSeconds), ex);
        }

        OrderExecutionState state = completed
            ? OrderExecutionState.Completed
            : pending != OrderExecutionPending.None
                ? OrderExecutionState.Pending
                : budgetStopped
                    ? OrderExecutionState.AwaitBudget
                    : needsReview
                        ? OrderExecutionState.ReviewRequired
                        : OrderExecutionState.Active;

        return new OrderExecutionStatus(
            selectionReservations,
            generationReservations,
            guestReservations,
            uniqueAssignments,
            reservedSeconds,
            unreservedSeconds,
            pending,
            state);
    }
}
