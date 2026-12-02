namespace HaMi.Agentic.Cli.Features.Development;

// Actual historical views from the existing journal. The observations must
// come from independent current sandbox-absence checks, never guest claims.
internal sealed record OrderStatusStepHistory(DevelopmentOrderOperationLedger Model,
    DevelopmentOrderOperationLedger Guest, DevelopmentOrderOperationLedger Accepted, OrderGuestOutcome? Observed);

internal sealed record OrderStatusVerificationContext(DevelopmentOrderApproval Approval, OrderAgentCatalog Catalog,
    DevelopmentOrderOperationLedger Before, OrderStatusStepHistory? Projection = null, OrderStatusStepHistory? Formatter = null);

// Fixed verifier boundary for the single add-only production task. No model
// call, guest dispatch, journal append or publication occurs in this class.
internal static class OrderStatusVerifier
{
    internal const string Project = "Demo.csproj";
    internal const string ProjectionId = "status-projection";
    internal const string FormatterId = "status-formatter";
    internal const string FinalId = "status-final";

    internal static string Id(string step) => step switch
    {
        "S01" => ProjectionId,
        "S02" => FormatterId,
        "FINAL" => FinalId,
        _ => throw new InvalidOperationException("ORDER_STATUS_VERIFIER_STEP")
    };

    internal static string ExpectedStdout(string step) => step switch
    {
        "S01" => "HaMi execution status projection passed",
        "S02" => "HaMi execution status formatter passed",
        "FINAL" => "HaMi execution status final passed",
        _ => throw new InvalidOperationException("ORDER_STATUS_VERIFIER_STEP")
    };

    internal static bool MatchesOutput(string step, string output, string error) =>
        error.Length == 0 && (output == ExpectedStdout(step) + "\n" || output == ExpectedStdout(step) + "\r\n");

    private static DevelopmentOrderClaim RequireProfile(DevelopmentJobStateStore.Lease owner,
        OrderStatusVerificationContext context)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        OrderStatusAuthority.RequireIdentity(claim.Binding);
        var approval = context.Approval;
        var archive = owner.RequireArchivedOrder();
        OrderCheck.Require(approval.Binding == claim.Binding && approval.BudgetPolicy.StatusProfile
            && archive == DevelopmentOrderArchive.From(approval) && archive.EffectiveLimits == OrderStatusAuthority.Limits,
            "ORDER_STATUS_VERIFIER_PROFILE");
        owner.RequireOrderSelectionCatalog(approval, context.Catalog);
        return claim;
    }

    internal static OrderRequiredOperation[] RequiredAfter(string step, string kind) => (step, kind) switch
    {
        ("S01", "model") => [new("S01", "guest", 420), new("S02", "model", 90), new("S02", "guest", 420), new("FINAL", "guest", 420)],
        ("S01", "guest") => [new("S02", "model", 90), new("S02", "guest", 420), new("FINAL", "guest", 420)],
        ("S02", "model") => [new("S02", "guest", 420), new("FINAL", "guest", 420)],
        ("S02", "guest") => [new("FINAL", "guest", 420)],
        ("FINAL", "guest") => [],
        _ => throw new InvalidOperationException("ORDER_STATUS_REQUIRED_WORK")
    };

    private static bool ReviewedLimits(DevelopmentOrderOperationLedger ledger) =>
        ledger.StatusContinuation is null ? ledger.CurrentLimits == OrderStatusAuthority.Limits
            : ledger.CurrentLimits == OrderStatusContinuationGrant.Limits && ledger.BudgetRevision == 1;

    // Generation uses only the accepted predecessor, with the exact selection
    // continuation. No unreviewed baseline contents or caller supplied source.
    internal static OrderAssignment RequireGenerationOrigin(DevelopmentJobStateStore.Lease owner,
        OrderStatusVerificationContext context, string step)
    {
        var claim = RequireProfile(owner, context);
        var before = context.Before;
        OrderCheck.Require(before.Pending is null && before.AcceptedOrder is null && ReviewedLimits(before)
            && before.AgentSelectionEnabled && before.ImportedS01 is null && context.Formatter is null,
            "ORDER_STATUS_GENERATION_ORIGIN");
        bool first = step == "S01";
        OrderCheck.Require((first && context.Projection is null
            && DevelopmentOrderWorkflow.Select(claim, before) == OrderWorkflowAction.GenerateCalculator)
            || (step == "S02" && context.Projection is not null
                && DevelopmentOrderWorkflow.Select(claim, before) == OrderWorkflowAction.GenerateFormatter),
            "ORDER_STATUS_GENERATION_ORIGIN");
        DevelopmentOrderOperationLedger origin;
        if (first)
            origin = new DevelopmentOrderOperationLedger().Start(new(1, claim.ArchiveHash, before.StartedUtcTicks),
                claim.ArchiveHash, context.Approval.EffectiveLimits, context.Approval.BudgetPolicy);
        else
        {
            var history = context.Projection ?? throw new InvalidOperationException("ORDER_STATUS_PROJECTION_HISTORY");
            var historical = context with { Before = history.Model, Projection = null };
            var guest = RequireCompletedGuest(owner, historical, "S01", history.Guest, history.Observed);
            var accepted = history.Accepted.AcceptedS01 ?? throw new InvalidOperationException("ORDER_STATUS_PROJECTION_HISTORY");
            OrderCheck.Require(history.Accepted == history.Guest.AcceptS01(claim, accepted)
                && guest.ReportHash == accepted.GuestReportHash && before.AcceptedS01 == accepted,
                "ORDER_STATUS_PROJECTION_HISTORY");
            origin = history.Accepted;
        }
        var selected = before.SelectionFor(step) ?? throw new InvalidOperationException("ORDER_SELECTION_REQUIRED");
        owner.RequireOrderSelectionRecord(context.Approval, context.Catalog, selected);
        OrderCheck.Require(first ? selected.Reservation is { ReservedSeconds: 90 } : selected.Reservation is null,
            "ORDER_STATUS_GENERATION_SELECTION");
        var pending = selected.Reservation is { } reserved
            ? origin.Reserve(claim.JobId, origin.CurrentLimits!, reserved) : origin;
        var assigned = pending.RecordSelection(claim, context.Approval, context.Catalog, selected);
        if (first && before.StatusContinuation is { } continuation)
            assigned = continuation.Rebuild(owner, context, assigned);
        OrderCheck.Require(before == assigned,
            "ORDER_STATUS_GENERATION_HISTORY");
        return selected.Decision.Assignment;
    }

    // Fixed file names and embedded, host-reviewed resources only. S02 and
    // FINAL use the original protected, accepted S01 bytes, not a model's
    // proposed replacement. No repository path or program name from a model.
    private static Dictionary<string, byte[]> PrepareInputs(DevelopmentJobStateStore.Lease owner, DevelopmentOrderClaim claim,
        string step, OrderCandidateCheckpoint current, OrderS01Accepted? predecessor)
    {
        _ = Id(step);
        _ = current.ValidateBinding(claim);
        OrderCheck.Require(current.Quality == "Generated" && current.Step == (step == "S01" ? "S01" : "S02"),
            "ORDER_STATUS_VERIFIER_CANDIDATE");
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [Project] = OrderStatusAuthority.ReadVerifier("Status.csproj.txt"),
            ["Program.cs"] = OrderStatusAuthority.ReadVerifier(step switch
            {
                "S01" => "StatusProjectionProgram.cs.txt",
                "S02" => "StatusFormatterProgram.cs.txt",
                "FINAL" => "StatusFinalProgram.cs.txt",
                _ => throw new InvalidOperationException("ORDER_STATUS_VERIFIER_STEP")
            })
        };
        if (step == "S01")
        {
            OrderCheck.Require(predecessor is null, "ORDER_STATUS_VERIFIER_PREDECESSOR");
            files.Add("OrderExecutionStatus.cs", owner.RequireOrderCandidate(current));
        }
        else
        {
            var accepted = predecessor ?? throw new InvalidOperationException("ORDER_STATUS_VERIFIER_PREDECESSOR");
            current.RequireFormatterInput(claim, accepted);
            OrderCheck.Require(current.ValidateBinding(claim) > accepted.Candidate.ValidateBinding(claim),
                "ORDER_STATUS_VERIFIER_PREDECESSOR");
            files.Add("OrderExecutionStatus.cs", owner.RequireOrderCandidate(accepted.Candidate));
            files.Add("OrderExecutionStatusFormatter.cs", owner.RequireOrderCandidate(current));
        }
        if (step is "S01" or "FINAL")
            files.Add("StatusProjectionChecks.cs", OrderStatusAuthority.ReadVerifier("StatusProjectionChecks.cs.txt"));
        if (step is "S02" or "FINAL")
            files.Add("StatusFormatterChecks.cs", OrderStatusAuthority.ReadVerifier("StatusFormatterChecks.cs.txt"));
        return files;
    }

    internal static Dictionary<string, byte[]> Prepare(DevelopmentJobStateStore.Lease owner,
        OrderStatusVerificationContext context, string step)
    {
        var claim = RequireProfile(owner, context);
        var before = context.Before;
        OrderCheck.Require(before.Pending is null && before.AcceptedOrder is null && before.AgentSelectionEnabled
            && ReviewedLimits(before) && before.ImportedS01 is null,
            "ORDER_STATUS_VERIFIER_STATE");
        var action = DevelopmentOrderWorkflow.Select(claim, before);
        OrderS01Accepted? predecessor = null;
        DevelopmentOrderOperationLedger origin;
        if (step == "S01")
        {
            OrderCheck.Require(action == OrderWorkflowAction.VerifyCalculator && context.Projection is null
                && context.Formatter is null, "ORDER_STATUS_VERIFIER_STATE");
            origin = new DevelopmentOrderOperationLedger().Start(new(1, claim.ArchiveHash, before.StartedUtcTicks),
                claim.ArchiveHash, context.Approval.EffectiveLimits, context.Approval.BudgetPolicy);
        }
        else
        {
            var projection = context.Projection ?? throw new InvalidOperationException("ORDER_STATUS_PROJECTION_HISTORY");
            var projectionContext = context with { Before = projection.Model, Projection = null, Formatter = null };
            var projectionGuest = RequireCompletedGuest(owner, projectionContext, "S01", projection.Guest, projection.Observed);
            predecessor = projection.Accepted.AcceptedS01 ?? throw new InvalidOperationException("ORDER_STATUS_PROJECTION_HISTORY");
            OrderCheck.Require(projection.Accepted == projection.Guest.AcceptS01(claim, predecessor)
                && projectionGuest.ReportHash == predecessor.GuestReportHash && before.AcceptedS01 == predecessor,
                "ORDER_STATUS_PROJECTION_HISTORY");
            origin = projection.Accepted;
        }
        if (step == "FINAL")
        {
            var formatter = context.Formatter ?? throw new InvalidOperationException("ORDER_STATUS_FORMATTER_HISTORY");
            var formatterContext = context with { Before = formatter.Model, Formatter = null };
            var formatterGuest = RequireCompletedGuest(owner, formatterContext, "S02", formatter.Guest, formatter.Observed);
            var pair = formatter.Accepted.AcceptedS02 ?? throw new InvalidOperationException("ORDER_FINAL_ACCEPTANCE_REQUIRED");
            OrderCheck.Require(action == OrderWorkflowAction.VerifyIntegration && before == formatter.Accepted
                && before == formatter.Guest.AcceptS02(claim, pair) && pair.Predecessor == predecessor
                && pair.GuestReportHash == formatterGuest.ReportHash, "ORDER_STATUS_FORMATTER_HISTORY");
            return PrepareInputs(owner, claim, step, pair.Candidate, predecessor);
        }
        OrderCheck.Require(step == "S01" || step == "S02" && action == OrderWorkflowAction.VerifyFormatter
            && context.Formatter is null, "ORDER_STATUS_VERIFIER_STATE");
        var model = DevelopmentOrderModelReconciliation.Observe(owner, before);
        var candidate = model.Candidate ?? throw new InvalidOperationException("ORDER_STATUS_VERIFIER_CANDIDATE");
        var completion = model.Completion ?? throw new InvalidOperationException("ORDER_STATUS_VERIFIER_CANDIDATE");
        var selection = (step == "S01" ? before.S01Selection : before.S02Selection)
            ?? throw new InvalidOperationException("ORDER_SELECTION_REQUIRED");
        owner.RequireOrderSelectionRecord(context.Approval, context.Catalog, selection);
        var selected = (selection.Reservation is { } reserved
            ? origin.Reserve(claim.JobId, origin.CurrentLimits!, reserved) : origin).RecordSelection(claim, context.Approval, context.Catalog, selection);
        if (step == "S01" && before.StatusContinuation is { } continuation)
            selected = continuation.Rebuild(owner, context, selected);
        var limits = before.CurrentLimits!;
        OrderCheck.Require(model.Status == OrderModelRecoveryStatus.Generated && model.Reservation.Step == step
            && model.Reservation.ReservedSeconds == 90 && model.Reservation.Assignment == OrderOperationAgentBinding.FromAssignment(selection.Decision.Assignment)
            && (step == "S01" ? selection.Reservation is { ReservedSeconds: 90 } : selection.Reservation is null)
            && before == selected.Reserve(claim.JobId, limits, model.Reservation).Checkpoint(claim, candidate).Complete(completion),
            "ORDER_STATUS_VERIFIER_HISTORY");
        return PrepareInputs(owner, claim, step, candidate, predecessor);
    }

    private static byte[] ExpectedManifest(DevelopmentJobStateStore.Lease owner, OrderStatusVerificationContext context, string step) =>
        DevelopmentOrderSnapshot.CaptureBytes(Prepare(owner, context, step), Project);

    internal static OrderOperationReservation ProposeGuest(DevelopmentJobStateStore.Lease owner,
        OrderStatusVerificationContext context, string step, long now)
    {
        byte[] manifest = ExpectedManifest(owner, context, step);
        var claim = RequireProfile(owner, context);
        return context.Before.Propose(claim.JobId, step, "guest", 420, now, null, DevelopmentJobState.Hash(manifest));
    }

    // Called with an exclusively host-controlled stage, before ACK. Only
    // the exact independently prepared manifest is stored.
    internal static void StoreGuestSnapshot(DevelopmentJobStateStore.Lease owner,
        OrderStatusVerificationContext context, OrderOperationReservation reservation, string source)
    {
        byte[] expected = RequireStage(owner, context, reservation, source);
        owner.StoreOrderSnapshotManifest(reservation, expected);
        RequireGuestSnapshot(owner, context, reservation, source);
    }

    internal static void RequireGuestSnapshot(DevelopmentJobStateStore.Lease owner,
        OrderStatusVerificationContext context, OrderOperationReservation reservation, string source)
    {
        byte[] expected = RequireStage(owner, context, reservation, source);
        OrderCheck.Require(owner.RequireOrderSnapshotManifest(reservation).AsSpan().SequenceEqual(expected),
            "ORDER_STATUS_VERIFIER_MANIFEST");
    }

    private static byte[] RequireStage(DevelopmentJobStateStore.Lease owner,
        OrderStatusVerificationContext context, OrderOperationReservation reservation, string source)
    {
        byte[] expected = ExpectedManifest(owner, context, reservation.Step);
        var claim = RequireProfile(owner, context);
        OrderCheck.Require(reservation == context.Before.Propose(claim.JobId, reservation.Step, "guest", 420,
            reservation.ObservedUtcTicks, null, DevelopmentJobState.Hash(expected)), "ORDER_STATUS_VERIFIER_RESERVATION");
        OrderCheck.Require(DevelopmentOrderSnapshot.CaptureBytes(source, Project).AsSpan().SequenceEqual(expected),
            "ORDER_STATUS_VERIFIER_SNAPSHOT");
        return expected;
    }

    internal static OrderGuestOutcome RequireCompletedGuest(DevelopmentJobStateStore.Lease owner,
        OrderStatusVerificationContext context, string step, DevelopmentOrderOperationLedger completed,
        OrderGuestOutcome? independentlyObserved)
    {
        var claim = RequireProfile(owner, context);
        var outcome = completed.LatestGuestOutcome ?? throw new InvalidOperationException("ORDER_STATUS_GUEST_OUTCOME");
        var reservation = outcome.Reservation;
        byte[] expected = ExpectedManifest(owner, context, step);
        OrderCheck.Require(reservation == context.Before.Propose(claim.JobId, step, "guest", 420,
            reservation.ObservedUtcTicks, null, DevelopmentJobState.Hash(expected))
            && completed == context.Before.Reserve(claim.JobId, context.Before.CurrentLimits!, reservation).CompleteGuest(outcome),
            "ORDER_STATUS_GUEST_HISTORY");
        OrderCheck.Require(owner.RequireOrderSnapshotManifest(reservation).AsSpan().SequenceEqual(expected),
            "ORDER_STATUS_VERIFIER_MANIFEST");
        owner.RequireOrderGuestDispatch(reservation);
        byte[] report = owner.RequireOrderGuestReport(outcome, reservation);
        OrderCheck.Require(DevelopmentOrderGuestReconciliation.IsStatusReport(reservation, report), "ORDER_STATUS_VERIFIER_REPORT");
        DevelopmentOrderGuestReconciliation.RequireObserved(outcome, independentlyObserved);
        return outcome;
    }

    // Only proposals. The trusted actor must persist the matching event;
    // these helpers neither create an ACK nor authorize the next operation.
    internal static OrderS01Accepted ProposeProjectionAcceptance(DevelopmentJobStateStore.Lease owner,
        OrderStatusVerificationContext context, DevelopmentOrderOperationLedger completed, OrderGuestOutcome? observed, long now)
    {
        var claim = RequireProfile(owner, context);
        var guest = RequireCompletedGuest(owner, context, "S01", completed, observed);
        var candidate = context.Before.LatestCandidate ?? throw new InvalidOperationException("ORDER_STATUS_VERIFIER_CANDIDATE");
        var proposal = new OrderS01Accepted(1, claim.ArchiveHash, candidate, guest.Reservation.OperationId,
            guest.ReportHash, claim.Binding.ScopeHash, claim.Binding.FormatterBaselineHash, now);
        OrderCheck.Require(observed is not null && now >= observed.ObservedUtcTicks, "ORDER_STATUS_ACCEPTANCE_CLOCK");
        _ = completed.AcceptS01(claim, proposal);
        return proposal;
    }

    internal static OrderS02Accepted ProposeFormatterAcceptance(DevelopmentJobStateStore.Lease owner,
        OrderStatusVerificationContext context, DevelopmentOrderOperationLedger completed, OrderGuestOutcome? observed, long now)
    {
        var claim = RequireProfile(owner, context);
        var guest = RequireCompletedGuest(owner, context, "S02", completed, observed);
        var predecessor = context.Before.AcceptedS01 ?? throw new InvalidOperationException("ORDER_STATUS_PROJECTION_HISTORY");
        var candidate = context.Before.LatestCandidate ?? throw new InvalidOperationException("ORDER_STATUS_VERIFIER_CANDIDATE");
        var proposal = new OrderS02Accepted(1, claim.ArchiveHash, predecessor, candidate, guest.Reservation.OperationId,
            guest.ReportHash, claim.Binding.ScopeHash, now);
        OrderCheck.Require(observed is not null && now >= observed.ObservedUtcTicks
            && context.Projection?.Observed is { } projection && now >= projection.ObservedUtcTicks,
            "ORDER_STATUS_ACCEPTANCE_CLOCK");
        _ = completed.AcceptS02(claim, proposal);
        return proposal;
    }

    internal static OrderAccepted ProposeFinalAcceptance(DevelopmentJobStateStore.Lease owner,
        OrderStatusVerificationContext context, DevelopmentOrderOperationLedger completed, OrderGuestOutcome? observed, long now)
    {
        var claim = RequireProfile(owner, context);
        var guest = RequireCompletedGuest(owner, context, "FINAL", completed, observed);
        var pair = context.Before.AcceptedS02 ?? throw new InvalidOperationException("ORDER_FINAL_ACCEPTANCE_REQUIRED");
        var proposal = new OrderAccepted(1, claim.ArchiveHash, DevelopmentOrderOperationLedger.PairAcceptanceHash(pair),
            guest.Reservation.OperationId, guest.ReportHash,
            guest.Reservation.SnapshotHash ?? throw new InvalidOperationException("ORDER_STATUS_VERIFIER_MANIFEST"), now);
        OrderCheck.Require(observed is not null && now >= observed.ObservedUtcTicks
            && context.Projection?.Observed is { } projection && now >= projection.ObservedUtcTicks
            && context.Formatter?.Observed is { } formatter && now >= formatter.ObservedUtcTicks, "ORDER_STATUS_ACCEPTANCE_CLOCK");
        _ = completed.AcceptOrder(claim, proposal);
        return proposal;
    }
}
