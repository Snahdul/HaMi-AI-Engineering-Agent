using System.Text;

namespace HaMi.Agentic.Cli.Features.Development;

// Separate event preserves the historical S02-accepted-v1 format.
internal sealed record OrderImportedPairAccepted(int Version, string ArchiveHash, OrderImportedS01 Predecessor,
    OrderCandidateCheckpoint Candidate, OrderGuestOutcome FormatterGuest, string ScopeHash, long ObservedUtcTicks);

internal static class ImportedPairVerification
{
    internal static OrderRequiredOperation[] RequiredAfter(string step, string kind) => (step, kind) switch
    {
        ("S02", "model") => [new("S02", "guest", 420), new("FINAL", "guest", 420)],
        ("S02", "guest") => [new("FINAL", "guest", 420)],
        ("FINAL", "guest") => [],
        _ => throw new InvalidOperationException("ORDER_IMPORTED_OPERATION")
    };

    internal static string Encode(OrderImportedPairAccepted pair) =>
        "s02-imported-accepted-v1:" + Encoding.UTF8.GetString(OrderStorageJson.Encode(pair, DevelopmentOrderOperationLedger.EventMaxBytes));

    internal static OrderImportedPairAccepted Decode(string evt)
    {
        const string prefix = "s02-imported-accepted-v1:";
        OrderCheck.Require(evt.StartsWith(prefix, StringComparison.Ordinal)
            && evt.Length <= prefix.Length + DevelopmentOrderOperationLedger.EventMaxBytes, "ORDER_IMPORTED_PAIR_EVENT");
        var pair = OrderStorageJson.Decode<OrderImportedPairAccepted>(new UTF8Encoding(false, true).GetBytes(evt[prefix.Length..]),
            DevelopmentOrderOperationLedger.EventMaxBytes);
        OrderCheck.Require(Encode(pair) == evt, "ORDER_IMPORTED_PAIR_CANONICAL");
        return pair;
    }

    private static string Hash(OrderImportedPairAccepted pair) =>
        DevelopmentJobState.Hash(OrderStorageJson.Encode(pair, DevelopmentOrderOperationLedger.EventMaxBytes));

    internal static DevelopmentOrderOperationLedger AcceptPair(DevelopmentOrderClaim claim,
        DevelopmentOrderOperationLedger ledger, OrderImportedPairAccepted pair)
    {
        var imported = ledger.ImportedS01 ?? throw new InvalidOperationException("Import missing.");
        imported.RequireBinding(claim);
        var candidate = ledger.LatestCandidate ?? throw new InvalidOperationException("Candidate missing.");
        candidate.RequireFormatterInput(claim, imported);
        var guest = ledger.LatestGuestOutcome ?? throw new InvalidOperationException("Guest missing.");
        guest.Validate(claim.ArchiveHash, guest.Reservation);
        var limits = ledger.CurrentLimits ?? throw new InvalidOperationException("Budget missing.");
        bool autonomous = FailedPairImport.IsAutonomousCorrectionBudget(limits);
        int attempts = autonomous && ledger.FirstFormatterAttempt is not null ? 2 : 1;
        OrderCheck.Require((FailedPairImport.IsCorrectionBudget(limits) || autonomous) && ledger.Sequence == 2 * attempts
            && ledger.S02Models == attempts && ledger.S02Guests == attempts && ledger.FinalGuests == 0
            && ledger.S01Models == 0 && ledger.S01Guests == 0 && ledger.ReservedSeconds == 510 * attempts
            && ledger.CorrectionFailure is null
            && ledger.ArchiveHash == claim.ArchiveHash && ledger.PolicyHash == claim.Binding.PolicyHash
            && ledger.Pending is null && ledger.BudgetStop is null && ledger.SoftStop is null
            && ledger.AcceptedImportedPair is null && ledger.AcceptedS01 is null && ledger.AcceptedS02 is null
            && ledger.AcceptedOrder is null && pair.Version == 1 && pair.ArchiveHash == claim.ArchiveHash
            && pair.Predecessor == imported && pair.Candidate == candidate && pair.FormatterGuest == guest
            && pair.ScopeHash == claim.Binding.ScopeHash && candidate.Quality == "Generated"
            && candidate.ValidateBinding(claim) == 2 * attempts - 1
            && ledger.LatestModelCompletion is { Outcome: "succeeded" } model && model.OperationId == candidate.OperationId
            && guest.Reservation is { Step: "S02", Kind: "guest", ReservedSeconds: 420 }
            && guest.Reservation.OperationId == claim.JobId + (attempts == 1 ? ":2" : ":4")
            && ledger.LastOutcome == "succeeded"
            && ledger.LastEvidenceHash == DevelopmentJobState.Hash(OrderStorageJson.Encode(guest, DevelopmentOrderOperationLedger.EventMaxBytes))
            && ledger.Remaining(limits, pair.ObservedUtcTicks).Ticks >= 420 * TimeSpan.TicksPerSecond,
            "ORDER_IMPORTED_PAIR_ACCEPTANCE");
        return ledger with { AcceptedImportedPair = pair, LastUtcTicks = pair.ObservedUtcTicks };
    }

    internal static DevelopmentOrderOperationLedger AcceptTerminal(DevelopmentOrderClaim claim,
        DevelopmentOrderOperationLedger ledger, OrderAccepted terminal)
    {
        var pair = ledger.AcceptedImportedPair ?? throw new InvalidOperationException("Pair missing.");
        var guest = ledger.LatestGuestOutcome ?? throw new InvalidOperationException("Final guest missing.");
        guest.Validate(claim.ArchiveHash, guest.Reservation);
        int attempts = ledger.FirstFormatterAttempt is null ? 1 : 2;
        OrderCheck.Require((attempts == 1 || ledger.CurrentLimits is { } limits && FailedPairImport.IsAutonomousCorrectionBudget(limits))
            && ledger.CorrectionFailure is null
            && ledger.ImportedS01 == pair.Predecessor && ledger.LatestCandidate == pair.Candidate
            && ledger.AcceptedS01 is null && ledger.AcceptedS02 is null && ledger.AcceptedOrder is null
            && ledger.ArchiveHash == claim.ArchiveHash && ledger.PolicyHash == claim.Binding.PolicyHash
            && ledger.Sequence == 2 * attempts + 1 && ledger.Models == attempts && ledger.Guests == attempts + 1 && ledger.FinalGuests == 1
            && ledger.S01Models == 0 && ledger.S01Guests == 0 && ledger.ReservedSeconds == 510 * attempts + 420
            && ledger.Pending is null && ledger.BudgetStop is null && ledger.SoftStop is null
            && terminal.Version == 1 && terminal.ArchiveHash == claim.ArchiveHash
            && terminal.PairAcceptanceHash == Hash(pair) && terminal.GuestOperationId == claim.JobId + (attempts == 1 ? ":3" : ":5")
            && guest.Reservation is { Step: "FINAL", Kind: "guest", ReservedSeconds: 420 }
            && terminal.GuestOperationId == guest.Reservation.OperationId && terminal.GuestReportHash == guest.ReportHash
            && terminal.SnapshotHash == guest.Reservation.SnapshotHash && ledger.LastOutcome == "succeeded"
            && ledger.LastEvidenceHash == DevelopmentJobState.Hash(OrderStorageJson.Encode(guest, DevelopmentOrderOperationLedger.EventMaxBytes))
            && terminal.ObservedUtcTicks >= ledger.LastUtcTicks && terminal.ObservedUtcTicks <= DateTime.MaxValue.Ticks,
            "ORDER_IMPORTED_FINAL_ACCEPTANCE");
        return ledger with { AcceptedOrder = terminal, LastUtcTicks = terminal.ObservedUtcTicks };
    }

    // Reconstruct from the exact sequence of bounded transitions, not from
    // counters alone. A pending operation always remains reconciliation-only.
    internal static OrderWorkflowAction Select(DevelopmentOrderClaim claim, DevelopmentOrderOperationLedger ledger,
        OrderOperationLimits limits)
    {
        var initial = new DevelopmentOrderOperationLedger(StartedUtcTicks: ledger.StartedUtcTicks,
            LastUtcTicks: ledger.StartedUtcTicks, CurrentLimits: limits, ArchiveHash: claim.ArchiveHash,
            PolicyHash: claim.Binding.PolicyHash, FinalReserveSeconds: 420);
        if (ledger.ImportedS01 is not { } imported)
            return Match(initial, OrderWorkflowAction.ImportCalculator);
        var origin = initial.ImportS01(claim, imported);
        if (ledger.Sequence == 0)
            return Boundary(origin, OrderWorkflowAction.GenerateFormatter);
        var first = ledger.FirstFormatterAttempt;
        bool autonomous = FailedPairImport.IsAutonomousCorrectionBudget(limits);
        OrderCheck.Require(first is null || autonomous && ledger.Sequence >= 3, "ORDER_CORRECTION_FIRST_HISTORY");
        var model = ledger.Sequence == 1 && ledger.Pending is not null ? ledger.Pending : first?.Reservation ?? ledger.LatestModelReservation;
        var modelRequest = model ?? throw new InvalidOperationException("Model reservation missing.");
        var folded = origin.ReserveWithRequiredWork(claim.JobId, limits, modelRequest, RequiredAfter("S02", "model"));
        var candidate = first?.Candidate ?? ledger.LatestCandidate;
        if (candidate is not null)
            folded = folded.Checkpoint(claim, candidate);
        if (ledger.Sequence == 1 && ledger.Pending is not null)
            return Match(folded, OrderWorkflowAction.ReconcilePending);
        var completion = first?.Completion ?? ledger.LatestModelCompletion ?? throw new InvalidOperationException("Model completion missing.");
        folded = folded.Complete(completion);
        if (completion.Outcome == "failed" && candidate is null)
            return Match(folded, OrderWorkflowAction.ReviewRejectedModel);
        OrderCheck.Require(completion.Outcome == "succeeded" && candidate is { Quality: "Generated" },
            "ORDER_IMPORTED_MODEL_OUTCOME");
        if (ledger.Sequence == 1)
            return Boundary(folded, OrderWorkflowAction.VerifyFormatter);
        var formatter = ledger.AcceptedImportedPair?.FormatterGuest ?? ledger.LatestGuestOutcome;
        var formatterRequest = ledger.Sequence == 2 && ledger.Pending is not null ? ledger.Pending
            : ledger.KnownFormatterFailure?.Failure.Reservation ?? formatter?.Reservation;
        folded = folded.ReserveWithRequiredWork(claim.JobId, limits,
            formatterRequest ?? throw new InvalidOperationException("Formatter reservation missing."), RequiredAfter("S02", "guest"));
        if (ledger.Sequence == 2 && ledger.Pending is not null)
            return Match(folded, OrderWorkflowAction.ReconcilePending);
        if (ledger.KnownFormatterFailure is { } known)
        {
            folded = folded.CompleteKnownFormatterFailure(claim, known);
            if (!autonomous || !OrderRepairCriteria.MayRepairFormatter(known))
                return Match(folded, OrderWorkflowAction.ReviewKnownFormatterFailure);
            var correction = new OrderFormatterCorrection(candidate ?? throw new InvalidOperationException("First candidate missing."), known);
            _ = correction.BindingHash(claim, imported);
            if (ledger.Sequence == 2)
                return Boundary(folded, OrderWorkflowAction.CorrectFormatter);
            var correctedRequest = ledger.Sequence == 3 && ledger.Pending is not null ? ledger.Pending
                : ledger.LatestModelReservation ?? throw new InvalidOperationException("Correction reservation missing.");
            correction.RequireAssignment(claim, imported, correctedRequest);
            folded = folded.ReserveWithRequiredWork(claim.JobId, limits, correctedRequest, RequiredAfter("S02", "model"));
            if (ledger.LatestCandidate is { } corrected && corrected.OperationId == correctedRequest.OperationId)
                folded = folded.Checkpoint(claim, corrected);
            if (ledger.Sequence == 3 && ledger.Pending is not null)
                return Match(folded, OrderWorkflowAction.ReconcilePending);
            var correctedCompletion = ledger.LatestModelCompletion ?? throw new InvalidOperationException("Correction completion missing.");
            folded = folded.Complete(correctedCompletion);
            if (correctedCompletion.Outcome == "failed")
            {
                OrderCheck.Require(folded.LatestCandidate == candidate, "ORDER_CORRECTION_REJECTED_CANDIDATE");
                return Match(folded, OrderWorkflowAction.ReviewRejectedModel);
            }
            var correctedCandidate = folded.LatestCandidate
                ?? throw new InvalidOperationException("ORDER_CORRECTION_CANDIDATE");
            OrderCheck.Require(correctedCandidate.Quality == "Generated"
                && correctedCandidate.OperationId == correctedRequest.OperationId, "ORDER_CORRECTION_CANDIDATE");
            if (OrderRepairCriteria.IsPreviouslyRejectedFormatter(known, correctedCandidate.ArtifactHash))
                return Match(folded, OrderWorkflowAction.ReviewKnownFormatterFailure);
            if (ledger.Sequence == 3)
                return Boundary(folded, OrderWorkflowAction.VerifyFormatter);
            var correctedGuest = ledger.Sequence == 4 && ledger.Pending is not null ? ledger.Pending
                : ledger.CorrectionFailure?.Failure.Reservation ?? formatter?.Reservation
                    ?? throw new InvalidOperationException("Correction guest missing.");
            folded = folded.ReserveWithRequiredWork(claim.JobId, limits, correctedGuest, RequiredAfter("S02", "guest"));
            if (ledger.Sequence == 4 && ledger.Pending is not null)
                return Match(folded, OrderWorkflowAction.ReconcilePending);
            if (ledger.CorrectionFailure is { } secondFailure)
                return Match(folded.CompleteKnownFormatterFailure(claim, secondFailure), OrderWorkflowAction.ReviewKnownFormatterFailure);
        }
        folded = folded.CompleteGuest(formatter ?? throw new InvalidOperationException("Formatter outcome missing."));
        if (ledger.AcceptedImportedPair is not { } pair)
            return Match(folded, OrderWorkflowAction.AcceptFormatter);
        folded = AcceptPair(claim, folded, pair);
        if (ledger.Sequence == folded.Sequence)
            return Boundary(folded, OrderWorkflowAction.VerifyIntegration);
        var finalRequest = ledger.Pending ?? ledger.LatestGuestOutcome?.Reservation
            ?? throw new InvalidOperationException("Final reservation missing.");
        folded = folded.ReserveWithRequiredWork(claim.JobId, limits, finalRequest, []);
        if (ledger.Pending is not null)
            return Match(folded, OrderWorkflowAction.ReconcilePending);
        folded = folded.CompleteGuest(ledger.LatestGuestOutcome ?? throw new InvalidOperationException("Final outcome missing."));
        return ledger.AcceptedOrder is { } terminal
            ? Match(AcceptTerminal(claim, folded, terminal), OrderWorkflowAction.InspectCompletedOrder)
            : Match(folded, OrderWorkflowAction.AcceptOrder);

        OrderWorkflowAction Match(DevelopmentOrderOperationLedger expected, OrderWorkflowAction action)
        {
            OrderCheck.Require(ledger == expected, "ORDER_IMPORTED_REPLAY_CHAIN");
            return action;
        }

        OrderWorkflowAction Boundary(DevelopmentOrderOperationLedger expected, OrderWorkflowAction action)
        {
            if (ledger.BudgetStop is { } hard)
                return Match(expected.StopForBudget(claim.JobId, limits, hard), OrderWorkflowAction.AwaitBudgetExtension);
            if (ledger.SoftStop is { } soft)
            {
                OrderCheck.Require(soft.RequiredAfter.SequenceEqual(RequiredAfter(soft.Request.Step, soft.Request.Kind)),
                    "ORDER_IMPORTED_REQUIRED_WORK");
                var stopped = expected.StopSoft(claim.JobId, limits, soft);
                OrderCheck.Require((ledger with { SoftStop = null }) == (stopped with { SoftStop = null }),
                    "ORDER_IMPORTED_REPLAY_STOP");
                return OrderWorkflowAction.AwaitBudgetExtension;
            }
            return Match(expected, action);
        }
    }

    internal static Dictionary<string, byte[]> PrepareFinal(DevelopmentJobStateStore.Lease owner,
        DevelopmentOrderOperationLedger origin, DevelopmentOrderOperationLedger model,
        DevelopmentOrderOperationLedger formatter, DevelopmentOrderOperationLedger pair,
        OrderImportedModelContext context, OrderGitBaseline baseline, OrderGuestOutcome? observed)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var accepted = pair.AcceptedImportedPair ?? throw new InvalidOperationException("Pair missing.");
        var expected = ProposePair(owner, origin, model, formatter, context, baseline, observed, accepted.ObservedUtcTicks,
            historical: true);
        OrderCheck.Require(accepted == expected && pair == AcceptPair(claim, formatter, expected),
            "ORDER_IMPORTED_FINAL_HISTORY");
        var files = DevelopmentOrderFormatterVerifier.PrepareImported(owner, origin, model, context, baseline);
        files.Remove("PairFormatterVerifier.cs");
        files.Remove("PairFormatterDiagnostic.cs");
        files["Program.cs"] = DevelopmentOrderIntegrationVerifier.ReadProgram();
        return files;
    }

    internal static OrderImportedPairAccepted ProposePair(DevelopmentJobStateStore.Lease owner,
        DevelopmentOrderOperationLedger origin, DevelopmentOrderOperationLedger model,
        DevelopmentOrderOperationLedger formatter, OrderImportedModelContext context, OrderGitBaseline baseline,
        OrderGuestOutcome? observed, long now, bool historical = false)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var files = DevelopmentOrderFormatterVerifier.PrepareImported(owner, origin, model, context, baseline);
        var guest = RequireGuest(owner, model, formatter, files, "S02", observed);
        var candidate = model.LatestCandidate ?? throw new InvalidOperationException("Candidate missing.");
        OrderCheck.Require(observed is not null && (historical || now >= observed.ObservedUtcTicks),
            "ORDER_IMPORTED_PAIR_CLOCK");
        var pair = new OrderImportedPairAccepted(1, claim.ArchiveHash, context.Descriptor, candidate, guest,
            claim.Binding.ScopeHash, now);
        _ = AcceptPair(claim, formatter, pair);
        return pair;
    }

    internal static OrderAccepted ProposeTerminal(DevelopmentJobStateStore.Lease owner,
        DevelopmentOrderOperationLedger pair, DevelopmentOrderOperationLedger completed,
        IReadOnlyDictionary<string, byte[]> files, OrderGuestOutcome? observed, long now)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var accepted = pair.AcceptedImportedPair ?? throw new InvalidOperationException("Pair missing.");
        var guest = RequireGuest(owner, pair, completed, files, "FINAL", observed);
        OrderCheck.Require(observed is not null && now >= observed.ObservedUtcTicks, "ORDER_IMPORTED_FINAL_CLOCK");
        var terminal = new OrderAccepted(1, claim.ArchiveHash, Hash(accepted), guest.Reservation.OperationId,
            guest.ReportHash, guest.Reservation.SnapshotHash ?? throw new InvalidOperationException("Snapshot missing."), now);
        _ = AcceptTerminal(claim, completed, terminal);
        return terminal;
    }

    internal static OrderOperationReservation ProposeGuest(DevelopmentOrderClaim claim, DevelopmentOrderOperationLedger before,
        IReadOnlyDictionary<string, byte[]> files, string step, long now) =>
        before.Propose(claim.JobId, step, "guest", 420, now, null,
            DevelopmentJobState.Hash(DevelopmentOrderSnapshot.CaptureBytes(files, "Demo.csproj")));

    internal static void RequireSnapshot(DevelopmentJobStateStore.Lease owner, DevelopmentOrderOperationLedger before,
        IReadOnlyDictionary<string, byte[]> files, string step, OrderOperationReservation reservation)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        byte[] manifest = DevelopmentOrderSnapshot.CaptureBytes(files, "Demo.csproj");
        OrderCheck.Require(reservation == ProposeGuest(claim, before, files, step, reservation.ObservedUtcTicks)
            && owner.RequireOrderSnapshotManifest(reservation).AsSpan().SequenceEqual(manifest),
            "ORDER_IMPORTED_GUEST_SNAPSHOT");
    }

    internal static OrderGuestOutcome RequireGuest(DevelopmentJobStateStore.Lease owner,
        DevelopmentOrderOperationLedger before, DevelopmentOrderOperationLedger completed,
        IReadOnlyDictionary<string, byte[]> files, string step, OrderGuestOutcome? observed)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var guest = completed.LatestGuestOutcome ?? throw new InvalidOperationException("Guest missing.");
        var limits = before.CurrentLimits ?? throw new InvalidOperationException("Budget missing.");
        RequireSnapshot(owner, before, files, step, guest.Reservation);
        OrderCheck.Require(completed == before.ReserveWithRequiredWork(claim.JobId, limits, guest.Reservation,
            RequiredAfter(step, "guest")).CompleteGuest(guest), "ORDER_IMPORTED_GUEST_HISTORY");
        byte[] report = owner.RequireOrderGuestReport(guest, guest.Reservation);
        OrderCheck.Require(step == "S02" ? DevelopmentOrderGuestReconciliation.IsFormatterReport(guest.Reservation, report)
            : DevelopmentOrderGuestReconciliation.IsIntegrationReport(guest.Reservation, report), "ORDER_IMPORTED_GUEST_REPORT");
        DevelopmentOrderGuestReconciliation.RequireObserved(guest, observed);
        return guest;
    }
}

// Runtime-only verified adjacent journal views. The real runner reconstructs
// its exact source manifest before consuming the once-only guest receipt.
internal sealed record ImportedGuestVerificationContext(DevelopmentOrderOperationLedger Origin,
    DevelopmentOrderOperationLedger Model, OrderImportedModelContext Import, OrderGitBaseline Baseline,
    DevelopmentOrderOperationLedger? Formatter = null, DevelopmentOrderOperationLedger? Pair = null,
    OrderGuestOutcome? ObservedFormatter = null)
{
    internal DevelopmentOrderOperationLedger Before => Pair ?? Model;

    internal Dictionary<string, byte[]> Prepare(DevelopmentJobStateStore.Lease owner, string step) => step switch
    {
        "S02" when Formatter is null && Pair is null && ObservedFormatter is null =>
            DevelopmentOrderFormatterVerifier.PrepareImported(owner, Origin, Model, Import, Baseline),
        "FINAL" when Formatter is not null && Pair is not null && ObservedFormatter is not null =>
            ImportedPairVerification.PrepareFinal(owner, Origin, Model, Formatter, Pair, Import, Baseline, ObservedFormatter),
        _ => throw new InvalidOperationException("ORDER_IMPORTED_GUEST_CONTEXT")
    };
}
