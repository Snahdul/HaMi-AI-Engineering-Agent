using System.Text;

namespace HaMi.Agentic.Cli.Features.Development;

internal sealed record OrderModelDispatchResult(OrderCandidateCheckpoint? Candidate, OrderOperationCompletion Completion);

// A trusted host supplies a verified assignment and a single
// tool-free source-extraction transport. This is not a provider factory,
// a retry policy, a verifier or a journal writer. Never invoke during replay.
internal static class DevelopmentOrderModelDispatch
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // Real composition fixes the retry-disabled provider factory. The
    // injected core below is used only by the controlled offline probe.
    internal static async Task<OrderModelDispatchResult> RunS01Async(
        DevelopmentJobStateStore.Lease owner, DevelopmentOrderOperationLedger acknowledged,
        OrderOperationReservation reservation, DevelopmentOrderApproval approval,
        OrderAssignment assignment, IReadOnlyList<OrderAgentProfile> catalog, byte[] baseline,
        string apiKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var client = DevelopmentAiGenerator.CreateReservedClient(apiKey);
        var generator = new DevelopmentAiGenerator(client, assignment.Agent.Model);
        return await RunS01CoreAsync(owner, acknowledged, reservation, approval, assignment, catalog,
            baseline, generator, cancellationToken);
    }

    internal static Task<OrderModelDispatchResult> RunS01CoreAsync(
        DevelopmentJobStateStore.Lease owner, DevelopmentOrderOperationLedger acknowledged,
        OrderOperationReservation reservation, DevelopmentOrderApproval approval,
        OrderAssignment assignment, IReadOnlyList<OrderAgentProfile> catalog, byte[] baseline,
        DevelopmentAiGenerator generator, CancellationToken cancellationToken = default)
    {
        OrderCheck.Require(assignment.Agent.Provider == "openai"
            && assignment.Agent.Model == generator.ModelId
            && assignment.Agent.ConfigurationHash == generator.S01ConfigurationHash,
            "ORDER_MODEL_CONFIGURATION");
        return RunAsync(owner, acknowledged, reservation, approval, assignment, catalog,
            baseline, generator.GenerateS01Async, cancellationToken);
    }

    internal static async Task<OrderModelDispatchResult> RunS02Async(
        DevelopmentJobStateStore.Lease owner, DevelopmentOrderOperationLedger acknowledged,
        OrderOperationReservation reservation, DevelopmentOrderApproval approval,
        OrderAssignment assignment, IReadOnlyList<OrderAgentProfile> catalog, OrderFormatterInputs inputs,
        string apiKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var client = DevelopmentAiGenerator.CreateReservedClient(apiKey);
        var generator = new DevelopmentAiGenerator(client, assignment.Agent.Model);
        return await RunS02CoreAsync(owner, acknowledged, reservation, approval, assignment, catalog,
            inputs, generator, cancellationToken);
    }

    internal static Task<OrderModelDispatchResult> RunS02CoreAsync(
        DevelopmentJobStateStore.Lease owner, DevelopmentOrderOperationLedger acknowledged,
        OrderOperationReservation reservation, DevelopmentOrderApproval approval,
        OrderAssignment assignment, IReadOnlyList<OrderAgentProfile> catalog, OrderFormatterInputs inputs,
        DevelopmentAiGenerator generator, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        OrderCheck.Require(reservation.Step == "S02" && assignment.Agent.Provider == "openai"
            && assignment.Agent.Model == generator.ModelId
            && assignment.Agent.ConfigurationHash == generator.S02ConfigurationHash,
            "ORDER_MODEL_CONFIGURATION");
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var accepted = acknowledged.AcceptedS01 ?? throw new InvalidOperationException("ORDER_FORMATTER_PREDECESSOR");
        var copied = new OrderFormatterInputs(inputs.CalculatorAcceptance, inputs.Calculator.ToArray(),
            inputs.FormatterBaseline.ToArray());
        string inputHash = DevelopmentOrderFormatterVerifier.RequireInputHash(claim, accepted, copied);
        OrderCheck.Require(owner.RequireOrderCandidate(accepted.Candidate).AsSpan().SequenceEqual(copied.Calculator),
            "ORDER_FORMATTER_PREDECESSOR");
        string calculator = DecodeSource(copied.Calculator);
        return RunCoreAsync(owner, acknowledged, reservation, approval, assignment, catalog,
            copied.FormatterBaseline, (source, token) => generator.GenerateS02Async(source, calculator, token),
            accepted, inputHash, cancellationToken);
    }

    internal static async Task<OrderModelDispatchResult> RunImportedS02Async(
        DevelopmentJobStateStore.Lease owner, DevelopmentOrderOperationLedger acknowledged,
        OrderOperationReservation reservation, DevelopmentOrderApproval approval,
        OrderAssignment assignment, IReadOnlyList<OrderAgentProfile> catalog, OrderImportedModelContext imported,
        byte[] formatterBaseline, string apiKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var client = DevelopmentAiGenerator.CreateReservedClient(apiKey);
        var generator = new DevelopmentAiGenerator(client, assignment.Agent.Model);
        return await RunImportedS02CoreAsync(owner, acknowledged, reservation, approval, assignment, catalog,
            imported, formatterBaseline, generator.GenerateS02Async, cancellationToken);
    }

    internal static Task<OrderModelDispatchResult> RunImportedS02CoreAsync(
        DevelopmentJobStateStore.Lease owner, DevelopmentOrderOperationLedger acknowledged,
        OrderOperationReservation reservation, DevelopmentOrderApproval approval,
        OrderAssignment assignment, IReadOnlyList<OrderAgentProfile> catalog, OrderImportedModelContext imported,
        byte[] formatterBaseline, Func<string, string, CancellationToken, Task<string>> generate,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        OrderCheck.Require(imported.Correction is null && reservation.OperationId == claim.JobId + ":1",
            "ORDER_CORRECTION_MODEL_FIRST_ATTEMPT");
        OrderCheck.Require(acknowledged.ImportedS01 == imported.Descriptor && acknowledged.AcceptedS01 is null
            && assignment.StepId == "S02" && assignment.Agent.Provider == "openai"
            && assignment.Agent.ConfigurationHash == DevelopmentAiGenerator.ReservedConfigurationHash("S02", assignment.Agent.Model),
            "ORDER_IMPORTED_S02_MODEL_CONFIGURATION");
        imported.Descriptor.RequireEvidence(owner, imported.Source);
        byte[] calculator = owner.RequireImportedCalculator(imported.Descriptor.EvidenceHash, imported.Source).Calculator;
        string calculatorText = DecodeSource(calculator);
        string inputHash = OrderCandidateCheckpoint.FormatterInputHash(claim, imported.Descriptor);
        return RunCoreAsync(owner, acknowledged, reservation, approval, assignment, catalog,
            formatterBaseline.ToArray(), (source, token) => generate(source, calculatorText, token),
            null, inputHash, cancellationToken, imported);
    }

    // Same deadline, once-only receipt, source extraction and evidence write
    // as the original model operation. Unknown provider effects propagate.
    internal static async Task<OrderModelDispatchResult> RunImportedS02CorrectionAsync(
        DevelopmentJobStateStore.Lease owner, DevelopmentOrderOperationLedger acknowledged,
        OrderOperationReservation reservation, DevelopmentOrderApproval approval,
        OrderAssignment assignment, IReadOnlyList<OrderAgentProfile> catalog, OrderImportedModelContext imported,
        byte[] formatterBaseline, string apiKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var client = DevelopmentAiGenerator.CreateReservedClient(apiKey);
        var generator = new DevelopmentAiGenerator(client, assignment.Agent.Model);
        return await RunImportedS02CorrectionCoreAsync(owner, acknowledged, reservation, approval, assignment,
            catalog, imported, formatterBaseline, generator, cancellationToken);
    }

    internal static Task<OrderModelDispatchResult> RunImportedS02CorrectionCoreAsync(
        DevelopmentJobStateStore.Lease owner, DevelopmentOrderOperationLedger acknowledged,
        OrderOperationReservation reservation, DevelopmentOrderApproval approval,
        OrderAssignment assignment, IReadOnlyList<OrderAgentProfile> catalog, OrderImportedModelContext imported,
        byte[] formatterBaseline, DevelopmentAiGenerator generator, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var correction = imported.Correction ?? throw new InvalidOperationException("ORDER_CORRECTION_MODEL_INPUT");
        OrderFormatterCorrection.RequirePending(claim, acknowledged, imported, reservation);
        OrderFormatterCorrection.RequireProtectedReservation(owner, claim, imported, reservation);
        OrderCheck.Require(assignment == correction.Assignment(claim, imported.Descriptor, assignment.Agent,
            reservation.ObservedUtcTicks) && generator.ModelId == assignment.Agent.Model,
            "ORDER_CORRECTION_MODEL_ASSIGNMENT");
        imported.Descriptor.RequireEvidence(owner, imported.Source);
        string calculator = DecodeSource(owner.RequireImportedCalculator(imported.Descriptor.EvidenceHash, imported.Source).Calculator);
        string failed = DecodeSource(owner.RequireOrderCandidate(correction.FailedCandidate));
        string inputHash = OrderCandidateCheckpoint.FormatterInputHash(claim, imported.Descriptor);
        return RunCoreAsync(owner, acknowledged, reservation, approval, assignment, catalog,
            formatterBaseline.ToArray(), (source, token) => generator.GenerateS02CorrectionAsync(source, calculator,
                failed, correction.KnownFailure.Feedback, token), null, inputHash, cancellationToken, imported);
    }

    internal static Task<OrderModelDispatchResult> RunAsync(
        DevelopmentJobStateStore.Lease owner, DevelopmentOrderOperationLedger acknowledged,
        OrderOperationReservation reservation, DevelopmentOrderApproval approval,
        OrderAssignment assignment, IReadOnlyList<OrderAgentProfile> catalog, byte[] baseline,
        Func<string, CancellationToken, Task<string>> generate,
        CancellationToken cancellationToken = default) =>
        RunCoreAsync(owner, acknowledged, reservation, approval, assignment, catalog, baseline, generate,
            null, null, cancellationToken);

    private static async Task<OrderModelDispatchResult> RunCoreAsync(
        DevelopmentJobStateStore.Lease owner, DevelopmentOrderOperationLedger acknowledged,
        OrderOperationReservation reservation, DevelopmentOrderApproval approval,
        OrderAssignment assignment, IReadOnlyList<OrderAgentProfile> catalog, byte[] baseline,
        Func<string, CancellationToken, Task<string>> generate, OrderS01Accepted? accepted,
        string? formatterInputHash, CancellationToken cancellationToken, OrderImportedModelContext? imported = null)
    {
        using var deadline = DevelopmentOrderDispatchDeadline.Start(acknowledged, reservation, cancellationToken);
        var archive = owner.RequireArchivedOrder();
        DevelopmentOrderClaim claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        OrderCheck.Require(claim.Binding.IssueNumber != OrderStatusContract.Issue, "ORDER_STATUS_DISPATCH_CONTEXT");
        bool formatter = accepted is not null || imported is not null;
        string step = formatter ? "S02" : "S01";
        string baselineHash = formatter ? claim.Binding.FormatterBaselineHash : claim.Binding.CalculatorBaselineHash;
        string inputHash = formatterInputHash ?? baselineHash;
        OrderCheck.Require(reservation.Step == step && reservation.Kind == "model"
            && acknowledged.ImportedS01 == imported?.Descriptor
            && (!formatter || (acknowledged.AcceptedS01 == accepted
                && inputHash == (imported is null ? OrderCandidateCheckpoint.FormatterInputHash(claim, accepted!)
                    : OrderCandidateCheckpoint.FormatterInputHash(claim, imported.Descriptor))))
            && reservation.SnapshotHash is null && acknowledged.ArchiveHash == claim.ArchiveHash
            && acknowledged.PolicyHash == claim.Binding.PolicyHash
            && approval.Binding == claim.Binding && approval.Order.Plan == archive.Plan,
            "ORDER_MODEL_DISPATCH_BINDING");
        DevelopmentOrderHandover.ValidateAssignment(approval, Guid.ParseExact(claim.JobId, "N"), assignment, catalog);
        OrderCheck.Require(assignment.StepId == reservation.Step, "ORDER_MODEL_DISPATCH_ASSIGNMENT");
        (reservation.Assignment ?? throw new InvalidOperationException("ORDER_OPERATION_ASSIGNMENT")).RequireAssignment(assignment);

        // Copy caller input before checking and decoding. Never give the
        // model access to the repository, other files or private storage.
        OrderCheck.Require(baseline.Length is > 0 and <= OrderCandidateCheckpoint.MaxBytes,
            "ORDER_MODEL_BASELINE_SIZE");
        byte[] input = baseline.ToArray();
        OrderCheck.Require(DevelopmentJobState.Hash(input) == baselineHash,
            "ORDER_MODEL_BASELINE_HASH");
        string source = DecodeSource(input);
        _ = deadline.Limit(TimeSpan.FromSeconds(1));
        owner.ConsumeOrderModelDispatch(acknowledged, reservation, imported);
        _ = deadline.Limit(TimeSpan.FromSeconds(1));

        // The adapter must be asynchronous and honour cancellation. A
        // provider may ignore cancellation or complete remotely afterwards;
        // never turn that ambiguity into a retryable failure.
        string generated;
        try
        {
            generated = await generate(source, deadline.Token).WaitAsync(deadline.Token);
        }
        catch (DevelopmentAiGenerator.S01TerminalResponseRejectedException)
        {
            // This catch covers only the trusted response adapter, not
            // preflight, storage, generic transport or verifier failures.
            _ = deadline.Limit(TimeSpan.FromSeconds(1));
            var failed = new OrderOperationEvidence(formatter ? 3 : 2, claim.ArchiveHash, reservation,
                formatter ? OrderOperationEvidence.FormatterRejectedObserver : OrderOperationEvidence.RejectedResponseObserver,
                "failed", baselineHash, inputHash, null, DateTime.UtcNow.Ticks);
            var failedCompletion = failed.Completion();
            _ = acknowledged.Complete(failedCompletion);
            OrderCheck.Require(owner.StoreOrderOperationEvidence(failed, accepted: accepted, imported: imported) == failedCompletion,
                "ORDER_MODEL_EVIDENCE_COMPLETION");
            _ = deadline.Limit(TimeSpan.FromSeconds(1));
            return new(null, failedCompletion);
        }

        _ = deadline.Limit(TimeSpan.FromSeconds(1));
        OrderCheck.Require(!string.IsNullOrWhiteSpace(generated) && generated.Length <= OrderCandidateCheckpoint.MaxBytes,
            "ORDER_MODEL_SOURCE_SIZE");
        byte[] bytes = Utf8.GetBytes(generated);
        _ = DecodeSource(bytes);
        var checkpoint = new OrderCandidateCheckpoint(formatter ? 2 : 1, claim.ArchiveHash, reservation.OperationId, step,
            formatter ? DevelopmentAgentContract.PairSecond : DevelopmentAgentContract.PairFirst, baselineHash,
            inputHash, bytes.Length, DevelopmentJobState.Hash(bytes), "Generated",
            DateTime.UtcNow.Ticks);
        var checkpointed = acknowledged.Checkpoint(claim, checkpoint);
        owner.RequireOrderModelDispatch(reservation, accepted, imported);
        _ = deadline.Limit(TimeSpan.FromSeconds(1));
        owner.StoreOrderCandidate(checkpoint, bytes);
        _ = deadline.Limit(TimeSpan.FromSeconds(1));
        var evidence = new OrderOperationEvidence(formatter ? 3 : 2, claim.ArchiveHash, reservation,
            formatter ? OrderOperationEvidence.FormatterGeneratedObserver : OrderOperationEvidence.GeneratedObserver,
            "succeeded", checkpoint.BaselineHash,
            checkpoint.InputHash, checkpoint.ArtifactHash, DateTime.UtcNow.Ticks);
        var completion = evidence.Completion();
        _ = checkpointed.Complete(completion);
        _ = deadline.Limit(TimeSpan.FromSeconds(1));
        OrderCheck.Require(owner.StoreOrderOperationEvidence(evidence, checkpoint, accepted, imported) == completion,
            "ORDER_MODEL_EVIDENCE_COMPLETION");
        _ = deadline.Limit(TimeSpan.FromSeconds(1));
        // Caller must persist checkpoint then completion under the same
        // lease. A crash before those acknowledgements is still pending.
        return new(checkpoint, completion);
    }

    // The offline and real status entries share the same reservation and
    // evidence path. Only the authorized live host uses the native client.
    internal static Task<OrderModelDispatchResult> RunStatusOfflineAsync(
        DevelopmentJobStateStore.Lease owner, OrderStatusVerificationContext context,
        DevelopmentOrderOperationLedger acknowledged, OrderOperationReservation reservation,
        DevelopmentAiGenerator generator, CancellationToken cancellationToken) =>
        RunStatusCoreAsync(owner, context, acknowledged, reservation, generator, false, cancellationToken);

    internal static async Task<OrderModelDispatchResult> RunStatusReservedAsync(
        DevelopmentJobStateStore.Lease owner, OrderStatusVerificationContext context,
        DevelopmentOrderOperationLedger acknowledged, OrderOperationReservation reservation,
        string apiKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var client = DevelopmentAiGenerator.CreateReservedClient(apiKey);
        var generator = new DevelopmentAiGenerator(client, OrderStatusAuthority.Model);
        return await RunStatusCoreAsync(owner, context, acknowledged, reservation, generator, true, cancellationToken);
    }

    private static async Task<OrderModelDispatchResult> RunStatusCoreAsync(
        DevelopmentJobStateStore.Lease owner, OrderStatusVerificationContext context,
        DevelopmentOrderOperationLedger acknowledged, OrderOperationReservation reservation,
        DevelopmentAiGenerator generator, bool live, CancellationToken cancellationToken)
    {
        using var deadline = DevelopmentOrderDispatchDeadline.Start(acknowledged, reservation, cancellationToken);
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var assignment = OrderStatusVerifier.RequireGenerationOrigin(owner, context, reservation.Step);
        var expected = context.Before.Propose(claim.JobId, reservation.Step, "model", 90,
            reservation.ObservedUtcTicks, OrderOperationAgentBinding.FromAssignment(assignment));
        var admission = DevelopmentOrderAdmission.Decide(claim, context.Before, expected,
            OrderStatusVerifier.RequiredAfter(reservation.Step, "model"));
        OrderCheck.Require(reservation == expected && acknowledged == admission.Ledger && acknowledged.Pending == reservation
            && generator.ModelId == assignment.Agent.Model, "ORDER_STATUS_MODEL_ACK");
        bool first = reservation.Step == "S01";
        var accepted = first ? null : context.Before.AcceptedS01 ?? throw new InvalidOperationException("ORDER_STATUS_PROJECTION_HISTORY");
        string? predecessor = accepted is null ? null : DecodeSource(owner.RequireOrderCandidate(accepted.Candidate));
        string baseline = first ? claim.Binding.CalculatorBaselineHash : claim.Binding.FormatterBaselineHash;
        string input = accepted is null ? baseline : OrderCandidateCheckpoint.FormatterInputHash(claim, accepted);
        _ = deadline.Limit(TimeSpan.FromSeconds(1));
        owner.ConsumeFreshStatusDispatch(acknowledged, reservation);
        string generated;
        if (first && context.Before.StatusContinuation is { } correction)
        {
            string failed = DecodeSource(owner.RequireOrderCandidate(correction.Candidate));
            generated = await (live
                ? generator.GenerateStatusProjectionCorrectionReservedAsync(context.Approval.Order, context.Catalog,
                    assignment.Agent, failed, correction.Candidate.ArtifactHash, correction.Grant.VerifierLine, deadline.Token)
                : generator.GenerateStatusProjectionCorrectionOfflineAsync(context.Approval.Order, context.Catalog,
                    assignment.Agent, failed, correction.Candidate.ArtifactHash, correction.Grant.VerifierLine, deadline.Token)).WaitAsync(deadline.Token);
        }
        else
            generated = await (live
                ? generator.GenerateStatusReservedAsync(context.Approval.Order, reservation.Step, context.Catalog,
                    assignment.Agent, predecessor, deadline.Token)
                : generator.GenerateStatusOfflineAsync(context.Approval.Order, reservation.Step, context.Catalog,
                    assignment.Agent, predecessor, deadline.Token)).WaitAsync(deadline.Token);
        _ = deadline.Limit(TimeSpan.FromSeconds(1));
        byte[] bytes = Utf8.GetBytes(generated);
        _ = DecodeSource(bytes);
        var candidate = new OrderCandidateCheckpoint(first ? 1 : 2, claim.ArchiveHash, reservation.OperationId,
            reservation.Step, first ? OrderStatusContract.ProjectionPath : OrderStatusContract.FormatterPath,
            baseline, input, bytes.Length, DevelopmentJobState.Hash(bytes), "Generated", DateTime.UtcNow.Ticks);
        var checkpointed = acknowledged.Checkpoint(claim, candidate);
        owner.RequireOrderModelDispatch(reservation, accepted);
        owner.StoreOrderCandidate(candidate, bytes);
        _ = deadline.Limit(TimeSpan.FromSeconds(1));
        var evidence = new OrderOperationEvidence(first ? 2 : 3, claim.ArchiveHash, reservation,
            first ? OrderOperationEvidence.GeneratedObserver : OrderOperationEvidence.FormatterGeneratedObserver,
            "succeeded", baseline, input, candidate.ArtifactHash, DateTime.UtcNow.Ticks);
        var completion = evidence.Completion();
        _ = checkpointed.Complete(completion);
        OrderCheck.Require(owner.StoreOrderOperationEvidence(evidence, candidate, accepted) == completion,
            "ORDER_STATUS_MODEL_EVIDENCE");
        _ = deadline.Limit(TimeSpan.FromSeconds(1));
        return new(candidate, completion);
    }

    private static string DecodeSource(byte[] bytes)
    {
        OrderCheck.Require(bytes.Length is > 0 and <= OrderCandidateCheckpoint.MaxBytes
            && !bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }), "ORDER_MODEL_SOURCE_SIZE");
        string source = Utf8.GetString(bytes);
        OrderCheck.Require(!string.IsNullOrWhiteSpace(source)
            && !source.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')),
            "ORDER_MODEL_SOURCE_TEXT");
        return source;
    }
}
