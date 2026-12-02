using System.Globalization;
using System.Text;

namespace HaMi.Agentic.Cli.Features.Development;

// Pure journal reducer for the reviewed sequential two-step profile.
// Never dispatches work. Actor/host must separately enforce step eligibility,
// current authority, timeouts and independently verified outcome evidence.
internal sealed record OrderOperationLimits(
    int Models, int Guests, int Seconds, int S01Models, int S01Guests,
    int S02Models, int S02Guests, int FinalGuests);

internal sealed record OrderExecutionStart(int Version, string ArchiveHash, long UtcTicks);

// Compact immutable correlation with an already validated OrderAssignment.
// It grants no capability; the host must validate the assignment against its
// trusted catalog and current authorization before dispatch.
internal sealed record OrderOperationAgentBinding(int Revision, OrderAgentIdentity Agent, string AssignmentHash)
{
    internal static OrderOperationAgentBinding FromAssignment(OrderAssignment assignment) =>
        new(assignment.Revision, assignment.Agent,
            DevelopmentJobState.Hash(OrderStorageJson.Encode(assignment, DevelopmentJobState.MaxBytes)));

    internal void Validate()
    {
        OrderAgentIdentity agent = Agent ?? throw new InvalidOperationException("ORDER_OPERATION_AGENT");
        OrderCheck.Require(Revision > 0 && OrderCheck.Hash(AssignmentHash)
            && OrderCheck.Text(agent.Id, 100) && OrderCheck.Text(agent.Version, 100)
            && OrderCheck.Text(agent.Provider, 100) && OrderCheck.Text(agent.Model, 100)
            && OrderCheck.Hash(agent.ProfileHash) && OrderCheck.Hash(agent.ConfigurationHash),
            "ORDER_OPERATION_AGENT");
    }

    internal void RequireAssignment(OrderAssignment assignment)
    {
        Validate();
        OrderCheck.Require(this == FromAssignment(assignment), "ORDER_OPERATION_ASSIGNMENT");
    }
}

internal sealed record OrderOperationReservation(
    int Version, string OperationId, string Step, string Kind, int ReservedSeconds, long ObservedUtcTicks,
    OrderOperationAgentBinding? Assignment, string? SnapshotHash = null);

internal sealed record OrderOperationCompletion(
    int Version, string OperationId, string EvidenceHash, string Outcome, long ObservedUtcTicks);

// Descriptor for the bounded pair acceptance. Private bytes and independent
// scope/guest observations must be checked before an event is appended.
internal sealed record OrderS01Accepted(int Version, string ArchiveHash, OrderCandidateCheckpoint Candidate,
    string GuestOperationId, string GuestReportHash, string ScopeHash, string FormatterBaselineHash, long ObservedUtcTicks);

internal sealed record OrderS02Accepted(int Version, string ArchiveHash, OrderS01Accepted Predecessor,
    OrderCandidateCheckpoint Candidate, string GuestOperationId, string GuestReportHash, string ScopeHash, long ObservedUtcTicks);

internal sealed record OrderAccepted(int Version, string ArchiveHash, string PairAcceptanceHash,
    string GuestOperationId, string GuestReportHash, string SnapshotHash, long ObservedUtcTicks);

internal sealed record OrderBudgetExhausted(int Version, OrderOperationReservation Request, string Reason);

internal sealed record OrderRequiredOperation(string Step, string Kind, int Seconds);

internal sealed record OrderSoftStop(int Version, OrderOperationReservation Request,
    OrderRequiredOperation[] RequiredAfter, string Reason);

internal sealed record OrderBudgetExtensionApproved(
    int Version, string JobId, string ArchiveHash, int PreviousRevision,
    OrderOperationLimits Limits, string ApprovalHash, long ObservedUtcTicks);

// Derived from the original events when a second model is reserved; not a new journal event.
internal sealed record OrderFormatterAttempt(OrderOperationReservation Reservation,
    OrderCandidateCheckpoint Candidate, OrderOperationCompletion Completion);

internal sealed record DevelopmentOrderOperationLedger(
    int Sequence = 0, int S01Models = 0, int S01Guests = 0,
    int S02Models = 0, int S02Guests = 0, int FinalGuests = 0,
    int ReservedSeconds = 0, OrderOperationReservation? Pending = null,
    long StartedUtcTicks = 0, long LastUtcTicks = 0, string? LastOutcome = null,
    string? LastEvidenceHash = null, OrderOperationLimits? CurrentLimits = null,
    string? ArchiveHash = null, string? PolicyHash = null, int FinalReserveSeconds = 0,
    int BudgetRevision = 0, OrderBudgetExhausted? BudgetStop = null, string ExtensionHashes = "",
    OrderCandidateCheckpoint? LatestCandidate = null, OrderGuestOutcome? LatestGuestOutcome = null,
    OrderOperationReservation? LatestModelReservation = null, OrderOperationCompletion? LatestModelCompletion = null,
    OrderSoftStop? SoftStop = null, OrderS01Accepted? AcceptedS01 = null, OrderS02Accepted? AcceptedS02 = null,
    OrderAccepted? AcceptedOrder = null, OrderImportedS01? ImportedS01 = null,
    OrderImportedPairAccepted? AcceptedImportedPair = null, OrderKnownFormatterFailure? KnownFormatterFailure = null,
    OrderFormatterAttempt? FirstFormatterAttempt = null, OrderKnownFormatterFailure? CorrectionFailure = null,
    bool AgentSelectionEnabled = false, OrderSelectionRecord? S01Selection = null, OrderSelectionRecord? S02Selection = null,
    OrderStatusContinuation? StatusContinuation = null)
{
    internal int Models => S01Models + S02Models;
    internal int Guests => S01Guests + S02Guests + FinalGuests;
    internal const int EventMaxBytes = 4096;

    // A reservation is identified by the immutable job and next journaled
    // sequence, not by a transient actor address or regenerated GUID.
    internal DevelopmentOrderOperationLedger Start(OrderExecutionStart start, string archiveHash,
        OrderOperationLimits limits, DevelopmentOrderBudgetPolicy policy)
    {
        policy.ValidateEffective(limits);
        OrderCheck.Require(StartedUtcTicks == 0 && Sequence == 0 && start.Version == 1
            && OrderCheck.Hash(archiveHash) && start.ArchiveHash == archiveHash
            && limits.Seconds > 0 && start.UtcTicks > 0
            && start.UtcTicks <= DateTime.MaxValue.Ticks - (long)limits.Seconds * TimeSpan.TicksPerSecond,
            "ORDER_EXECUTION_START");
        return this with
        {
            StartedUtcTicks = start.UtcTicks,
            LastUtcTicks = start.UtcTicks,
            CurrentLimits = limits,
            ArchiveHash = archiveHash,
            PolicyHash = policy.Sha256,
            FinalReserveSeconds = policy.FinalVerificationSeconds,
            AgentSelectionEnabled = policy.AgentSelectionEnabled
        };
    }

    internal DevelopmentOrderOperationLedger ImportS01(DevelopmentOrderClaim claim, OrderImportedS01 imported)
    {
        var limits = CurrentLimits ?? throw new InvalidOperationException("Order budget missing.");
        imported.RequireBinding(claim);
        OrderCheck.Require((FailedPairImport.IsCorrectionBudget(limits) || FailedPairImport.IsAutonomousCorrectionBudget(limits))
            && ArchiveHash == claim.ArchiveHash
            && PolicyHash == claim.Binding.PolicyHash && FinalReserveSeconds == 420
            && StartedUtcTicks > 0 && this == new DevelopmentOrderOperationLedger(
                StartedUtcTicks: StartedUtcTicks, LastUtcTicks: StartedUtcTicks, CurrentLimits: limits,
                ArchiveHash: ArchiveHash, PolicyHash: PolicyHash, FinalReserveSeconds: FinalReserveSeconds),
            "ORDER_IMPORTED_S01_STATE");
        OrderCheck.Require(Remaining(limits, imported.ObservedUtcTicks).Ticks
            >= (long)FailedPairImport.MinimumSeconds * TimeSpan.TicksPerSecond, "ORDER_IMPORTED_S01_TIME");
        return this with { ImportedS01 = imported, LastUtcTicks = imported.ObservedUtcTicks };
    }

    internal OrderOperationReservation Propose(string jobId, string step, string kind, int seconds, long now,
        OrderOperationAgentBinding? assignment, string? snapshotHash = null) =>
        new(4, OperationId(jobId, checked(Sequence + 1)), step, kind, seconds, now, assignment, snapshotHash);

    // The persisted UTC window includes downtime. Never reset it on reentry.
    // Trust the designated host clock; reject observed rollback, and use a
    // monotonic local cancellation deadline for actual dispatch.
    private void RequireObservation(long now) =>
        OrderCheck.Require(StartedUtcTicks > 0 && now >= LastUtcTicks
            && now <= DateTime.MaxValue.Ticks, "ORDER_EXECUTION_CLOCK");

    internal TimeSpan Remaining(OrderOperationLimits limits, long now)
    {
        RequireObservation(now);
        OrderCheck.Require(limits == CurrentLimits, "ORDER_BUDGET_REVISION");
        // The approved continuation opens a fresh bounded window for the
        // remaining reservation budget. Never reset the historical start or charge.
        long end = StatusContinuation is { } continuation
            ? checked(continuation.ObservedUtcTicks + (long)(limits.Seconds - OrderStatusContinuation.PreviousCharge) * TimeSpan.TicksPerSecond)
            : checked(StartedUtcTicks + (long)limits.Seconds * TimeSpan.TicksPerSecond);
        return TimeSpan.FromTicks(Math.Max(0, end - now));
    }

    // Use only after the fresh Persist acknowledgement, never to redispatch
    // a recovered pending operation. Both windows include journal/ack time.
    internal TimeSpan DispatchAllowance(OrderOperationLimits limits, string operationId, long now)
    {
        OrderCheck.Require(Pending is not null && Pending.OperationId == operationId,
            "ORDER_OPERATION_DISPATCH_ID");
        var reservation = Pending ?? throw new InvalidOperationException("ORDER_OPERATION_DISPATCH_ID");
        TimeSpan remaining = Remaining(limits, now);
        long elapsed = now - reservation.ObservedUtcTicks;
        long operationTicks = (long)reservation.ReservedSeconds * TimeSpan.TicksPerSecond - elapsed;
        long closingTicks = reservation.Step == "FINAL" ? 0 : (long)FinalReserveSeconds * TimeSpan.TicksPerSecond;
        long allowed = Math.Min(remaining.Ticks - closingTicks, operationTicks);
        OrderCheck.Require(allowed > 0, "ORDER_OPERATION_DISPATCH_EXPIRED");
        return TimeSpan.FromTicks(allowed);
    }

    // A malformed proposal is not budget exhaustion. Only a well-formed,
    // eligible operation that cannot fit may produce the durable stop event.
    internal string? BudgetDenial(string jobId, OrderOperationLimits limits, OrderOperationReservation reservation)
    {
        bool autonomous = FailedPairImport.IsAutonomousCorrectionBudget(limits);
        // Historical profiles retain their known-failure review boundary.
        OrderCheck.Require(autonomous || KnownFormatterFailure is null, "ORDER_KNOWN_FAILURE_REVIEW_REQUIRED");
        if (autonomous)
            RequireAutonomousReservation(jobId, limits, reservation);
        else if (FailedPairImport.IsCorrectionBudget(limits))
            OrderCheck.Require(CurrentLimits == limits && ImportedS01 is { } imported
                && imported.JobId == jobId && imported.ArchiveHash == ArchiveHash
                && AcceptedS01 is null && AcceptedS02 is null && S01Models == 0 && S01Guests == 0
                && ((Sequence == 0 && S02Models == 0 && S02Guests == 0 && FinalGuests == 0 && ReservedSeconds == 0
                    && reservation is { Step: "S02", Kind: "model", ReservedSeconds: 90 })
                    || (Sequence == 1 && S02Models == 1 && S02Guests == 0 && FinalGuests == 0 && ReservedSeconds == 90
                        && LatestModelCompletion is { Outcome: "succeeded" } && LatestCandidate is { Quality: "Generated" }
                        && AcceptedImportedPair is null && reservation is { Step: "S02", Kind: "guest", ReservedSeconds: 420 })
                    || (Sequence == 2 && S02Models == 1 && S02Guests == 1 && FinalGuests == 0 && ReservedSeconds == 510
                        && AcceptedImportedPair is not null && reservation is { Step: "FINAL", Kind: "guest", ReservedSeconds: 420 })),
                "ORDER_IMPORTED_RESERVATION_STAGE");
        else
            OrderCheck.Require(limits is { S01Models: > 0, S01Guests: > 0 } && ImportedS01 is null,
                "ORDER_IMPORTED_PREDECESSOR_NOT_ENABLED");
        OrderCheck.Require(AcceptedOrder is null, "ORDER_ALREADY_ACCEPTED");
        OrderCheck.Require(Pending is null, "ORDER_OPERATION_PENDING");
        OrderCheck.Require(reservation.Version == 4
            && reservation.OperationId == OperationId(jobId, checked(Sequence + 1))
            && reservation.ReservedSeconds > 0, "ORDER_OPERATION_ID");
        OrderCheck.Require((reservation.Step, reservation.Kind) is
            ("S01" or "S02", "model" or "guest" or "selection") or ("FINAL", "guest"), "ORDER_OPERATION_KIND");
        OrderCheck.Require(reservation.Kind != "selection" || AgentSelectionEnabled, "ORDER_SELECTION_DISABLED");
        OrderCheck.Require(AcceptedS01 is null || reservation.Step != "S01", "ORDER_S01_ALREADY_ACCEPTED");
        OrderCheck.Require(AcceptedS02 is null || reservation.Step == "FINAL", "ORDER_S02_ALREADY_ACCEPTED");
        if (reservation.Kind == "selection")
        {
            RequireSelectionStage(reservation.Step, charged: false);
            OrderCheck.Require(reservation.Assignment is null && OrderCheck.Hash(reservation.SnapshotHash),
                "ORDER_SELECTION_RESERVATION");
        }
        else if (reservation.Kind == "model")
        {
            OrderCheck.Require(reservation.SnapshotHash is null, "ORDER_MODEL_SNAPSHOT");
            var assignment = reservation.Assignment ?? throw new InvalidOperationException("ORDER_OPERATION_ASSIGNMENT");
            assignment.Validate();
            if (AgentSelectionEnabled)
                assignment.RequireAssignment((SelectionFor(reservation.Step)
                    ?? throw new InvalidOperationException("ORDER_SELECTION_REQUIRED")).Decision.Assignment);
        }
        else
            _ = DevelopmentOrderGuestReconciliation.RunId(reservation);
        OrderCheck.Require(FinalGuests == 0 || reservation.Step == "FINAL", "ORDER_FINAL_ALREADY_RESERVED");
        int closing = reservation.Step == "FINAL" ? 0 : FinalReserveSeconds;
        OrderCheck.Require(reservation.Step != "FINAL" || reservation.ReservedSeconds >= FinalReserveSeconds,
            "ORDER_FINAL_TIME_TOO_SHORT");
        TimeSpan remaining = Remaining(limits, reservation.ObservedUtcTicks);
        long requested = (long)reservation.ReservedSeconds + closing;
        if (requested > limits.Seconds - ReservedSeconds
            || requested * TimeSpan.TicksPerSecond > remaining.Ticks)
            return "time";
        bool fits = (reservation.Step, reservation.Kind) switch
        {
            ("S01", "selection") => S01Models + 2 <= limits.S01Models && Models + 2 <= limits.Models,
            ("S02", "selection") => S02Models + 2 <= limits.S02Models && Models + 2 <= limits.Models,
            ("S01", "model") => S01Models < limits.S01Models && Models < limits.Models,
            ("S02", "model") => S02Models < limits.S02Models && Models < limits.Models,
            ("S01", "guest") => S01Guests < limits.S01Guests && Guests < limits.Guests - (limits.FinalGuests - FinalGuests),
            ("S02", "guest") => S02Guests < limits.S02Guests && Guests < limits.Guests - (limits.FinalGuests - FinalGuests),
            ("FINAL", "guest") => FinalGuests < limits.FinalGuests && Guests < limits.Guests,
            _ => false
        };
        return fits ? null : "count";
    }

    // Pure admission only. A host must still replay, verify protected evidence,
    // obtain current authority and persist the fresh reservation before dispatch.
    private void RequireAutonomousReservation(string jobId, OrderOperationLimits limits,
        OrderOperationReservation request)
    {
        OrderCheck.Require(Pending is null, "ORDER_OPERATION_PENDING");
        OrderCheck.Require(CurrentLimits == limits && ImportedS01 is { } imported
            && imported.JobId == jobId && imported.ArchiveHash == ArchiveHash
            && AcceptedS01 is null && AcceptedS02 is null && AcceptedOrder is null
            && S01Models == 0 && S01Guests == 0 && FinalGuests == 0
            && CorrectionFailure is null,
            "ORDER_AUTONOMOUS_RESERVATION_STATE");
        if (AcceptedImportedPair is { } pair)
        {
            int attempts = FirstFormatterAttempt is null ? 1 : 2;
            OrderCheck.Require(request is { Step: "FINAL", Kind: "guest", ReservedSeconds: 420 }
                && Sequence == 2 * attempts && S02Models == attempts && S02Guests == attempts
                && ReservedSeconds == 510 * attempts && LatestGuestOutcome == pair.FormatterGuest
                && LatestCandidate == pair.Candidate && LastOutcome == "succeeded", "ORDER_AUTONOMOUS_FINAL_STAGE");
            return;
        }
        OrderCheck.Require(LatestGuestOutcome is null, "ORDER_AUTONOMOUS_RESERVATION_STATE");
        bool model = request is { Step: "S02", Kind: "model", ReservedSeconds: 90 };
        bool guest = request is { Step: "S02", Kind: "guest", ReservedSeconds: 420 };
        bool GeneratedAt(int sequence) => LatestCandidate is { Step: "S02", Quality: "Generated" } candidate
            && candidate.ArchiveHash == ArchiveHash && candidate.OperationId == OperationId(jobId, sequence)
            && LatestModelReservation?.OperationId == candidate.OperationId
            && LatestModelCompletion is { Outcome: "succeeded" } completed
            && completed.OperationId == candidate.OperationId;
        bool KnownAtFirstGuest() => KnownFormatterFailure is { Version: 2 } known
            && known.Diagnostic == OrderFormatterDiagnostic.CultureMinus
            && known.Feedback == OrderFormatterDiagnostic.CultureFeedback
            && known.ExitCode == 1 && known.Failure.Kind == GuestFailureKind.ExecutionNonzero
            && known.Failure.ArchiveHash == ArchiveHash
            && known.Failure.Reservation is { Step: "S02", Kind: "guest", ReservedSeconds: 420 } failed
            && failed.OperationId == OperationId(jobId, 2)
            && known.Failure.RunId == DevelopmentOrderGuestReconciliation.RunId(failed)
            && OrderCheck.Hash(known.Failure.ReportHash);
        bool eligible = Sequence switch
        {
            0 => model && S02Models == 0 && S02Guests == 0 && ReservedSeconds == 0
                && KnownFormatterFailure is null && LatestCandidate is null && LatestModelCompletion is null,
            1 => guest && S02Models == 1 && S02Guests == 0 && ReservedSeconds == 90
                && KnownFormatterFailure is null && GeneratedAt(1) && LastOutcome == "succeeded",
            2 => model && S02Models == 1 && S02Guests == 1 && ReservedSeconds == 510
                && GeneratedAt(1) && KnownAtFirstGuest() && KnownFormatterFailure is { } known
                && known.CandidateHash == LatestCandidate?.ArtifactHash && LastOutcome == "failed"
                && LastEvidenceHash == DevelopmentJobState.Hash(Encoding.UTF8.GetBytes(known.Encode())),
            3 => guest && S02Models == 2 && S02Guests == 1 && ReservedSeconds == 600
                && KnownAtFirstGuest() && GeneratedAt(3) && LastOutcome == "succeeded"
                && KnownFormatterFailure is { } priorFailure && LatestCandidate is { } corrected
                && !OrderRepairCriteria.IsPreviouslyRejectedFormatter(priorFailure, corrected.ArtifactHash)
                && LatestModelCompletion?.EvidenceHash == LastEvidenceHash,
            _ => false
        };
        OrderCheck.Require(eligible, "ORDER_AUTONOMOUS_RESERVATION_STAGE");
    }

    internal OrderSelectionRecord? SelectionFor(string step) => step switch
    {
        "S01" => S01Selection,
        "S02" => S02Selection,
        _ => throw new InvalidOperationException("ORDER_SELECTION_STEP")
    };

    private void RequireSelectionStage(string step, bool charged)
    {
        int models = charged ? 1 : 0;
        OrderCheck.Require(AgentSelectionEnabled && ImportedS01 is null && AcceptedOrder is null
            && BudgetStop is null && SoftStop is null && FinalGuests == 0
            && SelectionFor(step) is null && (step == "S01" && AcceptedS01 is null && AcceptedS02 is null
                && S01Models == models && S01Guests == 0 && S02Models == 0 && S02Guests == 0
                || step == "S02" && AcceptedS01 is not null && S01Selection is not null && AcceptedS02 is null
                && S02Models == models && S02Guests == 0), "ORDER_SELECTION_STAGE");
    }

    // Fold only a validated host-observed decision. The actor must independently
    // obtain/verify protected receipt bytes and the exact archived catalog before
    // append/replay; this pure method performs no model or storage operation.
    internal DevelopmentOrderOperationLedger RecordSelection(DevelopmentOrderClaim claim,
        DevelopmentOrderApproval approval, OrderAgentCatalog catalog, OrderSelectionRecord recorded)
    {
        OrderCheck.Require(ArchiveHash == claim.ArchiveHash && PolicyHash == claim.Binding.PolicyHash
            && (CurrentLimits == approval.EffectiveLimits || approval.BudgetPolicy.StatusProfile
                && StatusContinuation is not null && CurrentLimits == OrderStatusContinuationGrant.Limits)
            && Pending == recorded.Reservation
            && (Pending is null || Pending.OperationId == OperationId(claim.JobId, Sequence)),
            "ORDER_SELECTION_LEDGER_BINDING");
        recorded.Validate(claim, approval, catalog);
        OrderCheck.Require(recorded.Intent.StepId != "S02" || S01Selection?.Intent.CatalogHash == catalog.Sha256,
            "ORDER_SELECTION_CATALOG_CHANGED");
        RequireSelectionStage(recorded.Intent.StepId, recorded.Reservation is not null);
        RequireObservation(recorded.ObservedUtcTicks);
        var next = recorded.Reservation is { } reserved
            ? Settle(new(2, reserved.OperationId, recorded.Digest(), "succeeded", recorded.ObservedUtcTicks))
            : this with { LastUtcTicks = recorded.ObservedUtcTicks };
        return recorded.Intent.StepId == "S01"
            ? next with { S01Selection = recorded } : next with { S02Selection = recorded };
    }

    internal static string EncodeSelection(OrderSelectionRecord recorded) =>
        "selection-v1:" + Encoding.UTF8.GetString(OrderStorageJson.Encode(recorded, EventMaxBytes));

    internal static OrderSelectionRecord DecodeSelection(string evt) =>
        OrderStorageJson.Decode<OrderSelectionRecord>(EventBytes(evt, "selection-v1:"), EventMaxBytes);

    internal DevelopmentOrderOperationLedger Reserve(string jobId, OrderOperationLimits limits,
        OrderOperationReservation reservation)
    {
        OrderCheck.Require(BudgetStop is null, "ORDER_BUDGET_EXHAUSTED");
        OrderCheck.Require(SoftStop is null, "ORDER_SOFT_STOPPED");
        OrderCheck.Require(BudgetDenial(jobId, limits, reservation) is null, "ORDER_OPERATION_BUDGET");
        var charged = (reservation.Step, reservation.Kind) switch
        {
            ("S01", "model" or "selection") => this with { S01Models = S01Models + 1 },
            ("S01", "guest") => this with { S01Guests = S01Guests + 1 },
            ("S02", "model" or "selection") => this with { S02Models = S02Models + 1 },
            ("S02", "guest") => this with { S02Guests = S02Guests + 1 },
            ("FINAL", "guest") => this with { FinalGuests = FinalGuests + 1 },
            _ => throw new InvalidOperationException("ORDER_OPERATION_KIND")
        };
        OrderFormatterAttempt? first = FirstFormatterAttempt;
        if (FailedPairImport.IsAutonomousCorrectionBudget(limits) && Sequence == 2
            && reservation is { Step: "S02", Kind: "model" })
        {
            OrderCheck.Require(first is null, "ORDER_CORRECTION_FIRST_HISTORY");
            first = new(LatestModelReservation ?? throw new InvalidOperationException("First model missing."),
                LatestCandidate ?? throw new InvalidOperationException("First candidate missing."),
                LatestModelCompletion ?? throw new InvalidOperationException("First completion missing."));
        }
        return charged with
        {
            Sequence = checked(Sequence + 1),
            ReservedSeconds = checked(ReservedSeconds + reservation.ReservedSeconds),
            Pending = reservation,
            LastUtcTicks = reservation.ObservedUtcTicks,
            FirstFormatterAttempt = first
        };
    }

    // Supervisor supplies the reviewed, still mandatory operations after the
    // requested next operation. These are cost estimates, not reservations or
    // authority to execute. The last FINAL guest must be accounted for once.
    internal string? SoftStopDenial(string jobId, OrderOperationLimits limits,
        OrderOperationReservation request, IReadOnlyList<OrderRequiredOperation> requiredAfter)
    {
        string? hardDenial = BudgetDenial(jobId, limits, request);
        OrderCheck.Require(requiredAfter is not null && requiredAfter.Count <= OrderCandidateCheckpoint.MaxSequence - 1,
            "ORDER_SOFT_STOP_PLAN");
        var plan = new[] { new OrderRequiredOperation(request.Step, request.Kind, request.ReservedSeconds) }
            .Concat(requiredAfter!).ToArray();
        string? remainingDenial = RemainingWorkDenial(limits, request.ObservedUtcTicks, plan);
        return hardDenial ?? remainingDenial;
    }

    // Estimate mandatory remaining work against the same persisted charge,
    // elapsed wall time and shared counts. This is not dispatch authority.
    // The supervisor still reserves through ReserveWithRequiredWork.
    internal string? RemainingWorkDenial(OrderOperationLimits limits, long now,
        IReadOnlyList<OrderRequiredOperation> plan)
    {
        OrderCheck.Require(plan.Count is > 0 && plan.Count <= OrderCandidateCheckpoint.MaxSequence,
            "ORDER_SOFT_STOP_PLAN");
        TimeSpan remaining = Remaining(limits, now);
        int lastRank = -1;
        foreach (var item in plan)
        {
            OrderCheck.Require(item is not null, "ORDER_SOFT_STOP_PLAN");
            OrderCheck.Require(item!.Kind != "selection" || AgentSelectionEnabled, "ORDER_SELECTION_DISABLED");
            int rank = (item!.Step, item.Kind) switch
            {
                ("S01", "model" or "guest" or "selection") => 0,
                ("S02", "model" or "guest" or "selection") => 1,
                ("FINAL", "guest") => 2,
                _ => -1
            };
            OrderCheck.Require(rank >= 0 && rank >= lastRank && item.Seconds > 0
                && item.Seconds <= 1800, "ORDER_SOFT_STOP_PLAN");
            lastRank = rank;
        }
        OrderCheck.Require(plan.Count(x => x.Step == "FINAL") == 1
            && plan[^1].Step == "FINAL" && plan[^1].Seconds >= FinalReserveSeconds,
            "ORDER_SOFT_STOP_FINAL");
        long seconds = plan.Sum(x => (long)x.Seconds);
        if (seconds > limits.Seconds - ReservedSeconds
            || seconds * TimeSpan.TicksPerSecond > remaining.Ticks)
            return "time";
        int Count(string step, string kind) => plan.Count(x => x.Step == step && x.Kind == kind);
        if (S01Models + Count("S01", "model") + Count("S01", "selection") > limits.S01Models
            || S02Models + Count("S02", "model") + Count("S02", "selection") > limits.S02Models
            || S01Guests + Count("S01", "guest") > limits.S01Guests
            || S02Guests + Count("S02", "guest") > limits.S02Guests
            || FinalGuests + Count("FINAL", "guest") > limits.FinalGuests
            || Models + plan.Count(x => x.Kind is "model" or "selection") > limits.Models
            || Guests + plan.Count(x => x.Kind == "guest") > limits.Guests)
            return "count";
        return null;
    }

    // One checked supervisor admission boundary. Direct Reserve is the
    // historical reducer primitive; the execution host must use this gate
    // for every new bounded effect, and persist the selected event first.
    internal DevelopmentOrderOperationLedger ReserveWithRequiredWork(string jobId, OrderOperationLimits limits,
        OrderOperationReservation request, IReadOnlyList<OrderRequiredOperation> requiredAfter)
    {
        string? forecast = SoftStopDenial(jobId, limits, request, requiredAfter);
        // The new profile can persist useful partial work. Reserve still
        // enforces the current budget, FINAL reserve and all hard boundaries.
        // Older profiles retain their mandatory full-work admission rule.
        OrderCheck.Require(AgentSelectionEnabled || FailedPairImport.IsAutonomousCorrectionBudget(limits) || forecast is null,
            "ORDER_SOFT_STOP_REQUIRED_WORK");
        return Reserve(jobId, limits, request);
    }

    internal DevelopmentOrderOperationLedger StopSoft(string jobId, OrderOperationLimits limits, OrderSoftStop stop)
    {
        OrderCheck.Require(SoftStop is null && BudgetStop is null && stop.Version == 1
            && stop.Reason is "time" or "count"
            && BudgetDenial(jobId, limits, stop.Request) is null
            && SoftStopDenial(jobId, limits, stop.Request, stop.RequiredAfter) == stop.Reason,
            "ORDER_SOFT_STOP");
        // Copy caller-owned collection before retaining the event.
        return this with
        {
            SoftStop = stop with { RequiredAfter = stop.RequiredAfter.ToArray() },
            LastUtcTicks = stop.Request.ObservedUtcTicks
        };
    }

    internal DevelopmentOrderOperationLedger StopForBudget(string jobId, OrderOperationLimits limits,
        OrderBudgetExhausted stop)
    {
        OrderCheck.Require(BudgetStop is null && SoftStop is null && stop.Version == 1
            && stop.Reason is "time" or "count"
            && BudgetDenial(jobId, limits, stop.Request) == stop.Reason, "ORDER_BUDGET_STOP");
        return this with { BudgetStop = stop, LastUtcTicks = stop.Request.ObservedUtcTicks };
    }

    // Only folds an already authenticated human decision. The host must
    // independently check its exact evidence and current stricter ceilings.
    // The archived policy is the historical ceiling for deterministic replay.
    internal DevelopmentOrderOperationLedger Extend(string jobId, DevelopmentOrderBudgetPolicy policy,
        OrderBudgetExtensionApproved extension)
    {
        OrderCheck.Require(AcceptedOrder is null, "ORDER_ALREADY_ACCEPTED");
        OrderCheck.Require(ImportedS01 is null, "ORDER_IMPORTED_BUDGET_EXTENSION_FORBIDDEN");
        OrderCheck.Require(!AgentSelectionEnabled, "ORDER_SELECTION_EXTENSION_NOT_ENABLED");
        var requestAtStop = BudgetStop?.Request ?? SoftStop?.Request
            ?? throw new InvalidOperationException("ORDER_BUDGET_NOT_STOPPED");
        var old = CurrentLimits ?? throw new InvalidOperationException("ORDER_BUDGET_REVISION");
        OrderCheck.Require(Pending is null && extension.Version == 1 && extension.JobId == jobId
            && requestAtStop.OperationId == OperationId(jobId, checked(Sequence + 1))
            && extension.ArchiveHash == ArchiveHash && policy.Sha256 == PolicyHash
            && extension.PreviousRevision == BudgetRevision && OrderCheck.Hash(extension.ApprovalHash)
            && !ExtensionHashes.Contains(extension.ApprovalHash, StringComparison.Ordinal), "ORDER_BUDGET_EXTENSION_BINDING");
        RequireObservation(extension.ObservedUtcTicks);
        var next = extension.Limits;
        policy.ValidateEffective(next);
        OrderCheck.Require(next != old && next.Models >= old.Models && next.Guests >= old.Guests
            && next.Seconds >= old.Seconds && next.S01Models >= old.S01Models && next.S01Guests >= old.S01Guests
            && next.S02Models >= old.S02Models && next.S02Guests >= old.S02Guests
            && next.FinalGuests >= old.FinalGuests
            && StartedUtcTicks <= DateTime.MaxValue.Ticks - (long)next.Seconds * TimeSpan.TicksPerSecond,
            "ORDER_BUDGET_EXTENSION_LIMITS");
        var extended = this with
        {
            CurrentLimits = next,
            BudgetRevision = checked(BudgetRevision + 1),
            LastUtcTicks = extension.ObservedUtcTicks,
            BudgetStop = null,
            SoftStop = null,
            ExtensionHashes = ExtensionHashes + extension.ApprovalHash + ";"
        };
        var request = requestAtStop with { ObservedUtcTicks = extension.ObservedUtcTicks };
        string? denial = extended.BudgetDenial(jobId, next, request);
        if (SoftStop is { } soft)
        {
            // Keep the entire required-work estimate even if the immediate
            // request has meanwhile become hard-denied. No loss of the gate.
            string? requiredDenial = extended.SoftStopDenial(jobId, next, request, soft.RequiredAfter);
            return requiredDenial is null ? extended : extended with
            { SoftStop = new(1, request, soft.RequiredAfter.ToArray(), requiredDenial) };
        }

        return denial is null ? extended : extended with { BudgetStop = new(1, request, denial) };
    }

    // Descriptor only; the host verifies exact private bytes before append
    // and before any reuse after replay. A candidate never settles Pending.
    internal DevelopmentOrderOperationLedger Checkpoint(DevelopmentOrderClaim claim, OrderCandidateCheckpoint candidate)
    {
        int sequence = candidate.ValidateBinding(claim);
        OrderCheck.Require(ArchiveHash == claim.ArchiveHash && Pending is { Kind: "model" }
            && Pending.Step == candidate.Step && Pending.OperationId == candidate.OperationId
            && sequence == Sequence && LatestCandidate?.OperationId != candidate.OperationId,
            "ORDER_CANDIDATE_PENDING");
        if (candidate.Step == "S02")
        {
            if (ImportedS01 is { } imported)
                candidate.RequireFormatterInput(claim, imported);
            else
                candidate.RequireFormatterInput(claim, AcceptedS01
                    ?? throw new InvalidOperationException("ORDER_FORMATTER_PREDECESSOR"));
        }
        RequireObservation(candidate.ObservedUtcTicks);
        return this with { LatestCandidate = candidate, LastUtcTicks = candidate.ObservedUtcTicks };
    }

    // This is only the fold of an already established outcome. A hash alone
    // is not evidence: caller must verify the actual bytes and provenance
    // before persisting this event. A known failure is also a spent operation.
    internal DevelopmentOrderOperationLedger Complete(OrderOperationCompletion completion)
    {
        var reservation = Pending ?? throw new InvalidOperationException("ORDER_MODEL_COMPLETION_REQUIRED");
        OrderCheck.Require(reservation.Kind == "model", "ORDER_MODEL_COMPLETION_REQUIRED");
        return Settle(completion) with
        {
            LatestModelReservation = reservation,
            LatestModelCompletion = completion
        };
    }

    // Only the typed guest outcome may settle a guest reservation. The
    // trusted host independently verifies report bytes and sandbox absence
    // before journaling; pure replay does not repeat inspect or guest work.
    internal DevelopmentOrderOperationLedger CompleteGuest(OrderGuestOutcome outcome)
    {
        var reservation = Pending ?? throw new InvalidOperationException("ORDER_GUEST_PENDING");
        string archiveHash = ArchiveHash ?? throw new InvalidOperationException("ORDER_GUEST_ARCHIVE");
        outcome.Validate(archiveHash, reservation);
        string evidenceHash = DevelopmentJobState.Hash(OrderStorageJson.Encode(outcome, EventMaxBytes));
        return Settle(new(2, reservation.OperationId, evidenceHash, "succeeded", outcome.ObservedUtcTicks))
            with
        { LatestGuestOutcome = outcome };
    }

    internal DevelopmentOrderOperationLedger ResumeStatusProjection(DevelopmentOrderClaim claim,
        DevelopmentOrderApproval approval, OrderStatusContinuation continuation)
    {
        var selected = S01Selection ?? throw new InvalidOperationException("ORDER_STATUS_CONTINUATION_SELECTION");
        continuation.Grant.Require(claim, approval, selected.Decision.Assignment.Agent);
        var failure = continuation.Failure;
        OrderCheck.Require(continuation.Version == 1 && StatusContinuation is null && AgentSelectionEnabled
            && ArchiveHash == claim.ArchiveHash && PolicyHash == claim.Binding.PolicyHash
            && CurrentLimits == OrderStatusAuthority.Limits && BudgetRevision == 0
            && Sequence == 3 && S01Models == 2 && S01Guests == 1 && Models == 2 && Guests == 1
            && ReservedSeconds == OrderStatusContinuation.PreviousCharge && Pending == failure.Reservation
            && Pending is { Step: "S01", Kind: "guest", ReservedSeconds: 420 }
            && failure.Kind == GuestFailureKind.ExecutionNonzero && failure.ArchiveHash == ArchiveHash
            && failure.ReportHash == continuation.Grant.ReportHash && failure.ObservedUtcTicks >= LastUtcTicks
            && continuation.Candidate == LatestCandidate && continuation.Candidate.ArtifactHash == continuation.Grant.CandidateHash
            && continuation.Candidate.ValidateBinding(claim) == 2
            && continuation.Model == LatestModelReservation && continuation.Completion == LatestModelCompletion
            && continuation.Completion.Outcome == "succeeded" && LastOutcome == "succeeded"
            && AcceptedS01 is null && AcceptedS02 is null && AcceptedOrder is null && LatestGuestOutcome is null
            && BudgetStop is null && SoftStop is null && continuation.ObservedUtcTicks >= failure.ObservedUtcTicks
            && continuation.ObservedUtcTicks >= continuation.Grant.Comment.CreatedAt.UtcTicks
            && continuation.ObservedUtcTicks <= DateTime.MaxValue.Ticks - (long)OrderStatusContinuationGrant.Limits.Seconds * TimeSpan.TicksPerSecond,
            "ORDER_STATUS_CONTINUATION_STATE");
        var settled = Settle(new(2, failure.Reservation.OperationId,
            DevelopmentJobState.Hash(Encoding.UTF8.GetBytes(continuation.Encode())), "failed", failure.ObservedUtcTicks));
        return settled with
        {
            StatusContinuation = continuation,
            BudgetRevision = 1,
            CurrentLimits = OrderStatusContinuationGrant.Limits,
            LastUtcTicks = continuation.ObservedUtcTicks
        };
    }

    // Bounded imported-S01 path only. The host checks protected receipt,
    // candidate bytes and snapshot before append/reuse. No budget is refunded.
    internal DevelopmentOrderOperationLedger CompleteKnownFormatterFailure(DevelopmentOrderClaim claim,
        OrderKnownFormatterFailure known)
    {
        var reservation = Pending ?? throw new InvalidOperationException("ORDER_KNOWN_FAILURE_PENDING");
        var imported = ImportedS01 ?? throw new InvalidOperationException("ORDER_IMPORTED_PREDECESSOR_NOT_ENABLED");
        var candidate = LatestCandidate ?? throw new InvalidOperationException("ORDER_KNOWN_FAILURE_CANDIDATE");
        int candidateSequence = candidate.ValidateBinding(claim);
        candidate.RequireFormatterInput(claim, imported);
        if (Sequence == 4 && CurrentLimits is { } autonomous && FailedPairImport.IsAutonomousCorrectionBudget(autonomous))
        {
            OrderCheck.Require(ArchiveHash == claim.ArchiveHash && PolicyHash == claim.Binding.PolicyHash
                && candidateSequence == 3 && S02Models == 2 && S02Guests == 2 && S01Models == 0 && S01Guests == 0
                && FinalGuests == 0 && ReservedSeconds == 1020 && FirstFormatterAttempt is not null
                && KnownFormatterFailure is not null && CorrectionFailure is null && LatestGuestOutcome is null
                && reservation.OperationId == OperationId(claim.JobId, Sequence)
                && LatestModelReservation?.OperationId == candidate.OperationId
                && LatestModelCompletion is { Outcome: "succeeded" } corrected && corrected.OperationId == candidate.OperationId
                && AcceptedS01 is null && AcceptedS02 is null && AcceptedImportedPair is null && AcceptedOrder is null
                && BudgetStop is null && SoftStop is null, "ORDER_CORRECTION_FAILURE_STATE");
            known.Validate(claim, reservation, candidate);
            string correctionHash = DevelopmentJobState.Hash(Encoding.UTF8.GetBytes(known.Encode()));
            return Settle(new(2, reservation.OperationId, correctionHash, "failed", known.Failure.ObservedUtcTicks))
                with
            { CorrectionFailure = known };
        }
        OrderCheck.Require(CurrentLimits is { } limits
            && (FailedPairImport.IsCorrectionBudget(limits) || FailedPairImport.IsAutonomousCorrectionBudget(limits))
            && ArchiveHash == claim.ArchiveHash && PolicyHash == claim.Binding.PolicyHash
            && Sequence == 2 && candidateSequence == 1 && Models == 1 && Guests == 1
            && S02Models == 1 && S02Guests == 1 && FinalGuests == 0 && ReservedSeconds == 510
            && reservation.OperationId == OperationId(claim.JobId, Sequence)
            && LatestModelReservation?.OperationId == candidate.OperationId
            && LatestModelCompletion is { Outcome: "succeeded" } model && model.OperationId == candidate.OperationId
            && LatestGuestOutcome is null && KnownFormatterFailure is null && AcceptedImportedPair is null
            && AcceptedS01 is null && AcceptedS02 is null && AcceptedOrder is null
            && BudgetStop is null && SoftStop is null, "ORDER_KNOWN_FAILURE_STATE");
        known.Validate(claim, reservation, candidate);
        string evidenceHash = DevelopmentJobState.Hash(Encoding.UTF8.GetBytes(known.Encode()));
        return Settle(new(2, reservation.OperationId, evidenceHash, "failed", known.Failure.ObservedUtcTicks))
            with
        { KnownFormatterFailure = known };
    }

    // Pure event fold: never reads files, performs verification or dispatches.
    // The host must independently establish the descriptor before Persist.
    internal DevelopmentOrderOperationLedger AcceptS01(DevelopmentOrderClaim claim, OrderS01Accepted accepted)
    {
        var guest = LatestGuestOutcome ?? throw new InvalidOperationException("ORDER_S01_GUEST_REQUIRED");
        var candidate = LatestCandidate ?? throw new InvalidOperationException("ORDER_S01_CANDIDATE_REQUIRED");
        int modelSequence = candidate.ValidateBinding(claim);
        OrderCheck.Require(AcceptedS01 is null && Pending is null && BudgetStop is null && SoftStop is null
            && accepted.Version == 1 && accepted.ArchiveHash == claim.ArchiveHash
            && ArchiveHash == claim.ArchiveHash && PolicyHash == claim.Binding.PolicyHash
            && accepted.Candidate == candidate && candidate.Quality == "Generated"
            && LatestModelReservation?.OperationId == candidate.OperationId
            && LatestModelCompletion is { Outcome: "succeeded" } model && model.OperationId == candidate.OperationId
            && modelSequence + 1 == Sequence && guest.Reservation.Step == "S01"
            && guest.Reservation.OperationId == OperationId(claim.JobId, Sequence)
            && accepted.GuestOperationId == guest.Reservation.OperationId && accepted.GuestReportHash == guest.ReportHash
            && LastOutcome == "succeeded"
            && LastEvidenceHash == DevelopmentJobState.Hash(OrderStorageJson.Encode(guest, EventMaxBytes))
            && accepted.ScopeHash == claim.Binding.ScopeHash
            && accepted.FormatterBaselineHash == claim.Binding.FormatterBaselineHash,
            "ORDER_S01_ACCEPTANCE_BINDING");
        guest.Validate(claim.ArchiveHash, guest.Reservation);
        var limits = CurrentLimits ?? throw new InvalidOperationException("Order budget missing.");
        OrderCheck.Require(Remaining(limits, accepted.ObservedUtcTicks).Ticks
            >= (long)FinalReserveSeconds * TimeSpan.TicksPerSecond, "ORDER_S01_ACCEPTANCE_TIME");
        return this with { AcceptedS01 = accepted, LastUtcTicks = accepted.ObservedUtcTicks };
    }

    // Pure replay fold; actual evidence and independent scope observations
    // are mandatory at the live host command boundary before persistence.
    internal DevelopmentOrderOperationLedger AcceptS02(DevelopmentOrderClaim claim, OrderS02Accepted accepted)
    {
        var predecessor = AcceptedS01 ?? throw new InvalidOperationException("ORDER_FORMATTER_PREDECESSOR");
        var guest = LatestGuestOutcome ?? throw new InvalidOperationException("ORDER_S02_GUEST_REQUIRED");
        var candidate = LatestCandidate ?? throw new InvalidOperationException("ORDER_S02_CANDIDATE_REQUIRED");
        int modelSequence = candidate.ValidateBinding(claim);
        candidate.RequireFormatterInput(claim, predecessor);
        OrderCheck.Require(AcceptedS02 is null && Pending is null && BudgetStop is null && SoftStop is null
            && FinalGuests == 0 && accepted.Version == 1 && accepted.ArchiveHash == claim.ArchiveHash
            && ArchiveHash == claim.ArchiveHash && PolicyHash == claim.Binding.PolicyHash
            && accepted.Predecessor == predecessor && accepted.Candidate == candidate
            && candidate is { Step: "S02", Quality: "Generated" }
            && LatestModelReservation is { Step: "S02", Kind: "model" } reservation
            && reservation.OperationId == candidate.OperationId
            && LatestModelCompletion is { Outcome: "succeeded" } model && model.OperationId == candidate.OperationId
            && modelSequence + 1 == Sequence && guest.Reservation.Step == "S02"
            && guest.Reservation.OperationId == OperationId(claim.JobId, Sequence)
            && accepted.GuestOperationId == guest.Reservation.OperationId && accepted.GuestReportHash == guest.ReportHash
            && LastOutcome == "succeeded"
            && LastEvidenceHash == DevelopmentJobState.Hash(OrderStorageJson.Encode(guest, EventMaxBytes))
            && accepted.ScopeHash == claim.Binding.ScopeHash,
            "ORDER_S02_ACCEPTANCE_BINDING");
        guest.Validate(claim.ArchiveHash, guest.Reservation);
        var limits = CurrentLimits ?? throw new InvalidOperationException("Order budget missing.");
        OrderCheck.Require(Remaining(limits, accepted.ObservedUtcTicks).Ticks
            >= (long)FinalReserveSeconds * TimeSpan.TicksPerSecond, "ORDER_S02_ACCEPTANCE_TIME");
        return this with { AcceptedS02 = accepted, LastUtcTicks = accepted.ObservedUtcTicks };
    }

    internal static string PairAcceptanceHash(OrderS02Accepted pair) =>
        DevelopmentJobState.Hash(OrderStorageJson.Encode(pair, EventMaxBytes));

    // Terminal pure fold. Late acknowledgement of already completed work
    // is allowed, but never changes the original window or permits new effects.
    // The host must independently verify the full chain before persistence.
    internal DevelopmentOrderOperationLedger AcceptOrder(DevelopmentOrderClaim claim, OrderAccepted accepted)
    {
        if (ImportedS01 is not null)
            return ImportedPairVerification.AcceptTerminal(claim, this, accepted);
        var pair = AcceptedS02 ?? throw new InvalidOperationException("ORDER_FINAL_ACCEPTANCE_REQUIRED");
        var guest = LatestGuestOutcome ?? throw new InvalidOperationException("ORDER_FINAL_GUEST_REQUIRED");
        int formatterSequence = pair.Candidate.ValidateBinding(claim);
        pair.Candidate.RequireFormatterInput(claim, pair.Predecessor);
        OrderCheck.Require(AcceptedOrder is null && Pending is null && BudgetStop is null && SoftStop is null
            && FinalGuests == 1 && accepted.Version == 1 && accepted.ArchiveHash == claim.ArchiveHash
            && ArchiveHash == claim.ArchiveHash && PolicyHash == claim.Binding.PolicyHash
            && AcceptedS01 == pair.Predecessor && LatestCandidate == pair.Candidate
            && pair.ArchiveHash == claim.ArchiveHash && pair.ScopeHash == claim.Binding.ScopeHash
            && accepted.PairAcceptanceHash == PairAcceptanceHash(pair)
            && formatterSequence + 2 == Sequence && guest.Reservation is { Step: "FINAL", Kind: "guest" }
            && guest.Reservation.OperationId == OperationId(claim.JobId, Sequence)
            && accepted.GuestOperationId == guest.Reservation.OperationId && accepted.GuestReportHash == guest.ReportHash
            && accepted.SnapshotHash == guest.Reservation.SnapshotHash
            && LastOutcome == "succeeded"
            && LastEvidenceHash == DevelopmentJobState.Hash(OrderStorageJson.Encode(guest, EventMaxBytes)),
            "ORDER_FINAL_ACCEPTANCE_BINDING");
        guest.Validate(claim.ArchiveHash, guest.Reservation);
        RequireObservation(accepted.ObservedUtcTicks);
        return this with { AcceptedOrder = accepted, LastUtcTicks = accepted.ObservedUtcTicks };
    }

    private DevelopmentOrderOperationLedger Settle(OrderOperationCompletion completion)
    {
        OrderCheck.Require(completion.Version == 2 && Pending is not null
            && completion.OperationId == Pending.OperationId && OrderCheck.Hash(completion.EvidenceHash)
            && completion.Outcome is "succeeded" or "failed", "ORDER_OPERATION_COMPLETION");
        RequireObservation(completion.ObservedUtcTicks);
        // Late evidence may settle a spent operation; it does not extend the
        // window or permit a new dispatch after expiry.
        return this with
        {
            Pending = null,
            LastUtcTicks = completion.ObservedUtcTicks,
            LastOutcome = completion.Outcome,
            LastEvidenceHash = completion.EvidenceHash
        };
    }

    private static string OperationId(string jobId, int sequence)
    {
        OrderCheck.Require(jobId is { Length: 32 }
            && jobId.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') && sequence > 0,
            "ORDER_OPERATION_JOB");
        return jobId + ":" + sequence.ToString(CultureInfo.InvariantCulture);
    }

    internal static string EncodeStart(OrderExecutionStart start) =>
        "start-v1:" + Encoding.UTF8.GetString(OrderStorageJson.Encode(start, EventMaxBytes));

    internal static OrderExecutionStart DecodeStart(string evt) =>
        OrderStorageJson.Decode<OrderExecutionStart>(EventBytes(evt, "start-v1:"), EventMaxBytes);

    internal static string EncodeImportedS01(OrderImportedS01 imported) =>
        "s01-imported-v1:" + Encoding.UTF8.GetString(OrderStorageJson.Encode(imported, EventMaxBytes));

    internal static OrderImportedS01 DecodeImportedS01(string evt)
    {
        var imported = OrderStorageJson.Decode<OrderImportedS01>(EventBytes(evt, "s01-imported-v1:"), EventMaxBytes);
        OrderCheck.Require(EncodeImportedS01(imported) == evt, "ORDER_IMPORTED_S01_CANONICAL");
        return imported;
    }

    internal static string EncodeReservation(OrderOperationReservation reservation) =>
        "reserve-v4:" + Encoding.UTF8.GetString(OrderStorageJson.Encode(reservation, EventMaxBytes));

    internal static OrderOperationReservation DecodeReservation(string evt) =>
        OrderStorageJson.Decode<OrderOperationReservation>(EventBytes(evt, "reserve-v4:"), EventMaxBytes);

    internal static string EncodeCompletion(OrderOperationCompletion completion) =>
        "complete-v2:" + Encoding.UTF8.GetString(OrderStorageJson.Encode(completion, EventMaxBytes));

    internal static OrderOperationCompletion DecodeCompletion(string evt) =>
        OrderStorageJson.Decode<OrderOperationCompletion>(EventBytes(evt, "complete-v2:"), EventMaxBytes);

    internal static string EncodeBudgetStop(OrderBudgetExhausted stop) =>
        "budget-stop-v1:" + Encoding.UTF8.GetString(OrderStorageJson.Encode(stop, EventMaxBytes));

    internal static OrderBudgetExhausted DecodeBudgetStop(string evt) =>
        OrderStorageJson.Decode<OrderBudgetExhausted>(EventBytes(evt, "budget-stop-v1:"), EventMaxBytes);

    internal static string EncodeSoftStop(OrderSoftStop stop) =>
        "soft-stop-v1:" + Encoding.UTF8.GetString(OrderStorageJson.Encode(stop, EventMaxBytes));

    internal static OrderSoftStop DecodeSoftStop(string evt) =>
        OrderStorageJson.Decode<OrderSoftStop>(EventBytes(evt, "soft-stop-v1:"), EventMaxBytes);

    internal static string EncodeBudgetExtension(OrderBudgetExtensionApproved extension) =>
        "budget-extension-v1:" + Encoding.UTF8.GetString(OrderStorageJson.Encode(extension, EventMaxBytes));

    internal static OrderBudgetExtensionApproved DecodeBudgetExtension(string evt) =>
        OrderStorageJson.Decode<OrderBudgetExtensionApproved>(EventBytes(evt, "budget-extension-v1:"), EventMaxBytes);

    internal static string EncodeCandidate(OrderCandidateCheckpoint candidate)
    {
        OrderCheck.Require(candidate.Version is 1 or 2, "ORDER_CANDIDATE_VERSION");
        return (candidate.Version == 1 ? "candidate-v1:" : "candidate-v2:")
            + Encoding.UTF8.GetString(OrderStorageJson.Encode(candidate, EventMaxBytes));
    }

    internal static OrderCandidateCheckpoint DecodeCandidate(string evt)
    {
        bool v2 = evt.StartsWith("candidate-v2:", StringComparison.Ordinal);
        var candidate = OrderStorageJson.Decode<OrderCandidateCheckpoint>(
            EventBytes(evt, v2 ? "candidate-v2:" : "candidate-v1:"), EventMaxBytes);
        OrderCheck.Require(candidate.Version == (v2 ? 2 : 1), "ORDER_CANDIDATE_VERSION");
        return candidate;
    }

    internal static string EncodeGuestOutcome(OrderGuestOutcome outcome) =>
        "guest-outcome-v1:" + Encoding.UTF8.GetString(OrderStorageJson.Encode(outcome, EventMaxBytes));

    internal static OrderGuestOutcome DecodeGuestOutcome(string evt) =>
        OrderStorageJson.Decode<OrderGuestOutcome>(EventBytes(evt, "guest-outcome-v1:"), EventMaxBytes);

    internal static string EncodeS01Accepted(OrderS01Accepted accepted) =>
        "s01-accepted-v1:" + Encoding.UTF8.GetString(OrderStorageJson.Encode(accepted, EventMaxBytes));

    internal static OrderS01Accepted DecodeS01Accepted(string evt) =>
        OrderStorageJson.Decode<OrderS01Accepted>(EventBytes(evt, "s01-accepted-v1:"), EventMaxBytes);

    internal static string EncodeS02Accepted(OrderS02Accepted accepted) =>
        "s02-accepted-v1:" + Encoding.UTF8.GetString(OrderStorageJson.Encode(accepted, EventMaxBytes));

    internal static OrderS02Accepted DecodeS02Accepted(string evt) =>
        OrderStorageJson.Decode<OrderS02Accepted>(EventBytes(evt, "s02-accepted-v1:"), EventMaxBytes);

    internal static string EncodeOrderAccepted(OrderAccepted accepted) =>
        "order-accepted-v1:" + Encoding.UTF8.GetString(OrderStorageJson.Encode(accepted, EventMaxBytes));

    internal static OrderAccepted DecodeOrderAccepted(string evt) =>
        OrderStorageJson.Decode<OrderAccepted>(EventBytes(evt, "order-accepted-v1:"), EventMaxBytes);

    private static byte[] EventBytes(string evt, string prefix)
    {
        OrderCheck.Require(evt.StartsWith(prefix, StringComparison.Ordinal)
            && evt.Length <= EventMaxBytes + prefix.Length, "ORDER_OPERATION_EVENT");
        return new UTF8Encoding(false, true).GetBytes(evt[prefix.Length..]);
    }
}
