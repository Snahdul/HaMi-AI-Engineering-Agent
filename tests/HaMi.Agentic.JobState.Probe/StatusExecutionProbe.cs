using System.Text;
using System.Text.Json;
using Akka.Actor;
using HaMi.Agentic.Cli.Features.Development;

internal static partial class PersistenceBridgeProbe
{
    private sealed record AdmitStatus(OrderOperationReservation Reservation, string? Source = null);
    private sealed record RecordStatus(string Event);
    private sealed record AcceptStatus(string Step);
    private sealed record ContinueStatus(OrderStatusContinuation Continuation);

    private static DevelopmentOrderOperationLedger StatusView(DevelopmentOrderOperationLedger? ledger) =>
        ledger ?? throw new InvalidOperationException("ORDER_STATUS_HISTORY");

    // Controlled absence observation for this offline mode only. A real host
    // must supply actual independent sandbox observations, not this fixture.
    private static OrderGuestOutcome ObserveStatusFixture(DevelopmentJobStateStore.Lease owner,
        DevelopmentOrderOperationLedger completed)
    {
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var outcome = completed.LatestGuestOutcome ?? throw new InvalidOperationException("ORDER_STATUS_GUEST_OUTCOME");
        return ObserveFixtureGuest(claim, outcome.Reservation, owner.RequireOrderGuestReport(outcome, outcome.Reservation))
            ?? throw new InvalidOperationException("ORDER_STATUS_FIXTURE_OBSERVATION");
    }

    private static OrderStatusVerificationContext StatusContext(DevelopmentJobStateStore.Lease owner,
        DevelopmentOrderApproval approval, OrderAgentCatalog catalog, BridgeState view,
        DevelopmentOrderOperationLedger before, string step,
        Func<DevelopmentJobStateStore.Lease, DevelopmentOrderOperationLedger, OrderGuestOutcome>? observer = null)
    {
        observer ??= ObserveStatusFixture;
        OrderStatusStepHistory? first = null;
        OrderStatusStepHistory? second = null;
        if (step is "S02" or "FINAL")
        {
            var guest = StatusView(view.CalculatorGuest);
            first = new(StatusView(view.CalculatorModel), guest,
                StatusView(view.SelectionCalculatorAcceptance), observer(owner, guest));
        }
        if (step == "FINAL")
        {
            var guest = StatusView(view.FormatterGuest);
            second = new(StatusView(view.FormatterModel), guest,
                StatusView(view.PairAcceptance), observer(owner, guest));
        }
        return new(approval, catalog, before, first, second);
    }

    private sealed partial class BridgeActor
    {
        private Func<DevelopmentJobStateStore.Lease, DevelopmentOrderOperationLedger, OrderGuestOutcome> statusObserver = ObserveStatusFixture;
        private readonly OrderStatusContinuationGrant? statusContinuationGrant;

        private OrderStatusVerificationContext StatusContextFor(DevelopmentJobStateStore.Lease owner,
            DevelopmentOrderApproval approval, OrderAgentCatalog catalog, BridgeState view, string step, bool historicalGuest = false)
        {
            var before = historicalGuest ? step switch
            {
                "S01" => StatusView(view.CalculatorModel),
                "S02" => StatusView(view.FormatterModel),
                "FINAL" => StatusView(view.PairAcceptance),
                _ => throw new InvalidOperationException("ORDER_STATUS_HISTORY")
            } : view.Ledger;
            return StatusContext(owner, approval, catalog, view, before, step, statusObserver);
        }

        private void RequireStatusReadback(DevelopmentJobStateStore.Lease owner, DevelopmentOrderApproval approval,
            OrderAgentCatalog catalog, BridgeState view)
        {
            var ledger = view.Ledger;
            if (ledger.AcceptedS01 is { } first)
            {
                var guest = StatusView(view.CalculatorGuest);
                var context = StatusContextFor(owner, approval, catalog, view, "S01", historicalGuest: true);
                _ = OrderStatusVerifier.RequireCompletedGuest(owner, context, "S01", guest, statusObserver(owner, guest));
                OrderCheck.Require(view.SelectionCalculatorAcceptance == guest.AcceptS01(claim, first), "ORDER_STATUS_HISTORY");
            }
            if (ledger.AcceptedS02 is { } second)
            {
                var guest = StatusView(view.FormatterGuest);
                var context = StatusContextFor(owner, approval, catalog, view, "S02", historicalGuest: true);
                _ = OrderStatusVerifier.RequireCompletedGuest(owner, context, "S02", guest, statusObserver(owner, guest));
                OrderCheck.Require(view.PairAcceptance == guest.AcceptS02(claim, second), "ORDER_STATUS_HISTORY");
            }
            if (ledger.AcceptedOrder is { } terminal)
            {
                var completed = StatusView(view.FinalCompletion);
                var context = StatusContextFor(owner, approval, catalog, view, "FINAL", historicalGuest: true);
                _ = OrderStatusVerifier.RequireCompletedGuest(owner, context, "FINAL", completed, statusObserver(owner, completed));
                OrderCheck.Require(ledger == completed.AcceptOrder(claim, terminal), "ORDER_STATUS_HISTORY");
                return;
            }
            if (ledger.Pending is { Kind: "model" })
                _ = DevelopmentOrderModelReconciliation.Observe(owner, ledger);
            else if (ledger.Pending is { Kind: "guest" } pending)
            {
                var context = StatusContextFor(owner, approval, catalog, view, pending.Step, historicalGuest: true);
                byte[] expected = DevelopmentOrderSnapshot.CaptureBytes(OrderStatusVerifier.Prepare(owner, context, pending.Step), OrderStatusVerifier.Project);
                OrderCheck.Require(owner.RequireOrderSnapshotManifest(pending).AsSpan().SequenceEqual(expected), "ORDER_STATUS_VERIFIER_MANIFEST");
            }
            else if (ledger.Pending is null && ledger.BudgetStop is null)
            {
                var action = DevelopmentOrderWorkflow.Select(claim, ledger);
                if (action is OrderWorkflowAction.VerifyCalculator or OrderWorkflowAction.VerifyFormatter)
                    _ = OrderStatusVerifier.Prepare(owner, StatusContextFor(owner, approval, catalog, view,
                        action == OrderWorkflowAction.VerifyCalculator ? "S01" : "S02"),
                        action == OrderWorkflowAction.VerifyCalculator ? "S01" : "S02");
                else if (action is OrderWorkflowAction.AcceptCalculator or OrderWorkflowAction.AcceptFormatter or OrderWorkflowAction.AcceptOrder)
                {
                    string step = action == OrderWorkflowAction.AcceptCalculator ? "S01" : action == OrderWorkflowAction.AcceptFormatter ? "S02" : "FINAL";
                    _ = OrderStatusVerifier.RequireCompletedGuest(owner, StatusContextFor(owner, approval, catalog, view, step,
                        historicalGuest: true), step, ledger, statusObserver(owner, ledger));
                }
            }
        }

        private OrderAdmissionDecision StatusAdmission(DevelopmentJobStateStore.Lease owner, DevelopmentOrderApproval approval,
            OrderAgentCatalog catalog, BridgeState before, OrderOperationReservation request)
        {
            var context = StatusContextFor(owner, approval, catalog, before, request.Step);
            if (request.Kind == "model")
            {
                var assignment = OrderStatusVerifier.RequireGenerationOrigin(owner, context, request.Step);
                OrderCheck.Require(request == before.Ledger.Propose(claim.JobId, request.Step, "model", 90,
                    request.ObservedUtcTicks, OrderOperationAgentBinding.FromAssignment(assignment)), "ORDER_STATUS_MODEL_RESERVATION");
            }
            else
            {
                OrderCheck.Require(request.Kind == "guest" && request == OrderStatusVerifier.ProposeGuest(owner, context,
                    request.Step, request.ObservedUtcTicks), "ORDER_STATUS_GUEST_RESERVATION");
                byte[] expected = DevelopmentOrderSnapshot.CaptureBytes(OrderStatusVerifier.Prepare(owner, context, request.Step), OrderStatusVerifier.Project);
                OrderCheck.Require(owner.RequireOrderSnapshotManifest(request).AsSpan().SequenceEqual(expected), "ORDER_STATUS_VERIFIER_MANIFEST");
            }
            return DevelopmentOrderAdmission.Decide(claim, before.Ledger, request, OrderStatusVerifier.RequiredAfter(request.Step, request.Kind));
        }

        // Same actor, journal and event encodings as the existing pair path.
        // No recovery branch issues a fresh dispatch permit.
        private BridgeState FoldStatus(DevelopmentJobStateStore.Lease owner, DevelopmentOrderApproval approval,
            OrderAgentCatalog catalog, BridgeState previous, string evt)
        {
            var ledger = previous.Ledger;
            if (OrderStatusContinuation.IsEvent(evt))
            {
                var continuation = OrderStatusContinuation.Decode(evt);
                OrderCheck.Require(previous.Stage == 5 && continuation.Grant == statusContinuationGrant,
                    "ORDER_STATUS_CONTINUATION_EVENT_AUTHORITY");
                var original = StatusContextFor(owner, approval, catalog, previous, "S01", historicalGuest: true);
                byte[] manifest = DevelopmentOrderSnapshot.CaptureBytes(OrderStatusVerifier.Prepare(owner, original, "S01"), OrderStatusVerifier.Project);
                OrderCheck.Require(owner.RequireOrderSnapshotManifest(continuation.Failure.Reservation).AsSpan().SequenceEqual(manifest),
                    "ORDER_STATUS_CONTINUATION_SNAPSHOT");
                _ = owner.RequireOrderGuestFailure(continuation.Failure);
                return previous with { Stage = 1, Ledger = ledger.ResumeStatusProjection(claim, approval, continuation) };
            }
            if (evt.StartsWith("reserve-v4:", StringComparison.Ordinal) || evt.StartsWith("budget-stop-v1:", StringComparison.Ordinal))
            {
                var request = evt.StartsWith("reserve-v4:", StringComparison.Ordinal)
                    ? DevelopmentOrderOperationLedger.DecodeReservation(evt) : DevelopmentOrderOperationLedger.DecodeBudgetStop(evt).Request;
                var admission = StatusAdmission(owner, approval, catalog, previous, request);
                OrderCheck.Require(admission.Event == evt, "ORDER_STATUS_ADMISSION_REPLAY");
                if (admission.Ledger.Pending is null)
                    return previous with { Ledger = admission.Ledger };
                return (request.Step, request.Kind) switch
                {
                    ("S01", "model") => previous with { Stage = 2, Ledger = admission.Ledger },
                    ("S02", "model") => previous with { Stage = 9, Ledger = admission.Ledger, FormatterInputState = ledger },
                    ("S01", "guest") => previous with { Stage = 5, Ledger = admission.Ledger, CalculatorModel = ledger },
                    ("S02", "guest") => previous with { Stage = 11, Ledger = admission.Ledger, FormatterModel = ledger },
                    ("FINAL", "guest") => previous with { Stage = 14, Ledger = admission.Ledger, PairAcceptance = ledger },
                    _ => throw new InvalidOperationException("ORDER_STATUS_ADMISSION_STAGE")
                };
            }
            if (evt.StartsWith("candidate-v1:", StringComparison.Ordinal) || evt.StartsWith("candidate-v2:", StringComparison.Ordinal))
            {
                OrderCheck.Require(previous.Stage is 2 or 9, "ORDER_STATUS_MODEL_STAGE");
                var next = ledger.Checkpoint(claim, DevelopmentOrderOperationLedger.DecodeCandidate(evt));
                _ = DevelopmentOrderModelReconciliation.Observe(owner, next);
                return previous with { Ledger = next };
            }
            if (evt.StartsWith("complete-v2:", StringComparison.Ordinal))
            {
                OrderCheck.Require(previous.Stage is 2 or 9, "ORDER_STATUS_MODEL_STAGE");
                var next = ledger.Complete(DevelopmentOrderOperationLedger.DecodeCompletion(evt));
                OrderCheck.Require(DevelopmentOrderCompletion.ObserveModel(owner, next).Status == OrderModelRecoveryStatus.Generated,
                    "ORDER_STATUS_MODEL_OUTCOME");
                return previous with { Stage = previous.Stage == 2 ? 7 : 10, Ledger = next };
            }
            if (evt.StartsWith("guest-outcome-v1:", StringComparison.Ordinal))
            {
                var outcome = DevelopmentOrderOperationLedger.DecodeGuestOutcome(evt);
                string step = previous.Stage switch { 5 => "S01", 11 => "S02", 14 => "FINAL", _ => throw new InvalidOperationException("ORDER_STATUS_GUEST_STAGE") };
                var next = ledger.CompleteGuest(outcome);
                _ = OrderStatusVerifier.RequireCompletedGuest(owner, StatusContextFor(owner, approval, catalog, previous, step,
                    historicalGuest: true), step, next, statusObserver(owner, next));
                return previous with { Stage = previous.Stage + 1, Ledger = next };
            }
            if (evt.StartsWith("s01-accepted-v1:", StringComparison.Ordinal) && previous.Stage == 6)
            {
                var accepted = ledger.AcceptS01(claim, DevelopmentOrderOperationLedger.DecodeS01Accepted(evt));
                return previous with { Stage = 8, CalculatorGuest = ledger, Ledger = accepted, SelectionCalculatorAcceptance = accepted };
            }
            if (evt.StartsWith("s02-accepted-v1:", StringComparison.Ordinal) && previous.Stage == 12)
            {
                var accepted = ledger.AcceptS02(claim, DevelopmentOrderOperationLedger.DecodeS02Accepted(evt));
                return previous with { Stage = 13, FormatterGuest = ledger, Ledger = accepted, PairAcceptance = accepted };
            }
            if (evt.StartsWith("order-accepted-v1:", StringComparison.Ordinal) && previous.Stage == 15)
                return previous with { Stage = 16, FinalCompletion = ledger, Ledger = ledger.AcceptOrder(claim, DevelopmentOrderOperationLedger.DecodeOrderAccepted(evt)) };
            throw new InvalidOperationException("ORDER_STATUS_EVENT");
        }

        private void ConfigureStatusCommands(DevelopmentJobStateStore.Lease owner, DevelopmentOrderApproval approval,
            OrderAgentCatalog catalog, Action<Action> handle, Func<BridgeState, string, BridgeState> fold)
        {
            void Append(string evt, bool freshDispatch = false)
            {
                var next = fold(state, evt);
                IActorRef reply = Sender;
                Persist(evt, _ =>
                {
                    state = next;
                    if (freshDispatch && state.Ledger.Pending is { } pending)
                        owner.AuthorizeFreshStatusDispatch(state.Ledger, pending);
                    reply.Tell(state);
                });
            }
            Command<ContinueStatus>(command => handle(() =>
            {
                OrderCheck.Require(command.Continuation.Grant == statusContinuationGrant,
                    "ORDER_STATUS_CONTINUATION_EVENT_AUTHORITY");
                Append(command.Continuation.Encode());
            }));
            Command<AdmitStatus>(command => handle(() =>
            {
                var request = command.Reservation;
                if (request.Kind == "guest")
                    OrderStatusVerifier.StoreGuestSnapshot(owner, StatusContextFor(owner, approval, catalog, state, request.Step), request,
                        command.Source ?? throw new InvalidOperationException("ORDER_STATUS_STAGE"));
                else
                    OrderCheck.Require(command.Source is null && request.Kind == "model", "ORDER_STATUS_ADMISSION_KIND");
                var decision = StatusAdmission(owner, approval, catalog, state, request);
                Append(decision.Event, freshDispatch: true);
            }));
            Command<RecordStatus>(command => handle(() =>
            {
                OrderCheck.Require(command.Event.StartsWith("candidate-v1:", StringComparison.Ordinal)
                    || command.Event.StartsWith("candidate-v2:", StringComparison.Ordinal)
                    || command.Event.StartsWith("complete-v2:", StringComparison.Ordinal)
                    || command.Event.StartsWith("guest-outcome-v1:", StringComparison.Ordinal), "ORDER_STATUS_RECORD_KIND");
                Append(command.Event);
            }));
            Command<AcceptStatus>(command => handle(() =>
            {
                var context = StatusContextFor(owner, approval, catalog, state, command.Step, historicalGuest: true);
                var observed = statusObserver(owner, state.Ledger);
                long now = DateTime.UtcNow.Ticks;
                string evt = (command.Step, state.Stage) switch
                {
                    ("S01", 6) => DevelopmentOrderOperationLedger.EncodeS01Accepted(OrderStatusVerifier.ProposeProjectionAcceptance(owner, context, state.Ledger, observed, now)),
                    ("S02", 12) => DevelopmentOrderOperationLedger.EncodeS02Accepted(OrderStatusVerifier.ProposeFormatterAcceptance(owner, context, state.Ledger, observed, now)),
                    ("FINAL", 15) => DevelopmentOrderOperationLedger.EncodeOrderAccepted(OrderStatusVerifier.ProposeFinalAcceptance(owner, context, state.Ledger, observed, now)),
                    _ => throw new InvalidOperationException("ORDER_STATUS_ACCEPTANCE_STAGE")
                };
                Append(evt);
            }));
        }
    }

    internal static async Task SelfTestStatusExecutionAsync(string repo, bool correction = false)
    {
        string plan = File.ReadAllText(Path.Combine(repo, "samples/DevelopmentOrder/execution-status-order.fixture.json"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        byte[] body = Encoding.UTF8.GetBytes("```hami-order-json\n" + plan + "```\n");
        var order = DevelopmentOrder.ParseStatusIssueBody(body);
        string commit = order.Document.GetProperty("baseCommit").GetString()!;
        var authority = await OrderStatusAuthority.InspectAsync(repo, commit, order.Sha256, CancellationToken.None);
        var now = DateTimeOffset.UtcNow;
        var marker = new OrderCommentObservation(1, OrderStatusAuthority.OwnerId, OrderStatusAuthority.OwnerLogin,
            $"HaMi-Order-Approval: v1 1 {order.Sha256} {commit}", now.AddMinutes(-1), now.AddMinutes(-1));
        var observation = new OrderIssueObservation(GitHubIssueGateway.Repository, OrderStatusAuthority.IssueId,
            OrderStatusContract.Issue, OrderStatusContract.Title, OrderStatusAuthority.OwnerId, OrderStatusAuthority.OwnerLogin,
            true, true, body, now, true, [marker]);
        var approval = DevelopmentOrderApproval.ObserveStatus(observation, authority);
        var catalog = OrderAgentCatalog.CreateStatus(OrderStatusAuthority.Model);
        string root = Path.Combine(Path.GetTempPath(), "hami-job-probe-" + Guid.NewGuid().ToString("N"));
        var store = DevelopmentJobStateRoot.OpenOrderProbeFixture(root, create: true);
        // Never provide a reference implementation or execute fixture code.
        const string projection = "// controlled projection candidate, never compiled\n";
        const string formatter = "// controlled formatter candidate, never compiled\n";
        using var selector = new DevelopmentAiGenerator.ScriptedChatClient("""{"agentId":"status-projection-boundary","rationale":"Matches the reviewed boundary objective."}""");
        using var generator1 = new DevelopmentAiGenerator.ScriptedChatClient(JsonSerializer.Serialize(new { source = projection }));
        using var generator2 = new DevelopmentAiGenerator.ScriptedChatClient(JsonSerializer.Serialize(new { source = formatter }));
        const string repairedProjection = "// controlled corrected projection candidate, never compiled\n";
        using var repairGenerator = new DevelopmentAiGenerator.ScriptedChatClient(JsonSerializer.Serialize(new { source = repairedProjection }));
        OrderStatusContinuationGrant? grant = null;
        int runs = 0;
        try
        {
            DevelopmentOrderClaim claim;
            BridgeState firstAccepted;
            async Task<BridgeState> Choose(OrderJournalHost host, IActorRef actor, DevelopmentJobStateStore.Lease owner, BridgeState view, string step)
            {
                var activeClaim = owner.CurrentOrder ?? throw new InvalidOperationException("Claim missing.");
                var intent = OrderSelectionIntent.Create(activeClaim, approval, step, catalog, OrderStatusAuthority.Model);
                OrderOperationReservation? request = null;
                OrderAgentSelectionDecision chosen;
                if (intent.SelectorModel is not null)
                {
                    request = view.Ledger.Propose(activeClaim.JobId, step, "selection", 90, DateTime.UtcNow.Ticks, null, intent.Digest());
                    var admission = DevelopmentOrderAdmission.Decide(activeClaim, view.Ledger, request, SelectionRequiredAfter(approval.BudgetPolicy, step));
                    view = await AskImportAsync(host, actor, new AdmitSelection(request, intent));
                    DevelopmentOrderAdmission.RequireAcknowledged(activeClaim, admission, view.Ledger);
                    using var deadline = DevelopmentOrderDispatchDeadline.Start(view.Ledger, request, CancellationToken.None);
                    owner.ConsumeOrderSelectionDispatch(approval, catalog, view.Ledger, request);
                    chosen = await OrderAgentSelection.SelectOfflineAsync(approval, Guid.ParseExact(activeClaim.JobId, "N"), step, 1, catalog,
                        selector, OrderStatusAuthority.Model, deadline.Token);
                }
                else
                    chosen = await OrderAgentSelection.SelectOfflineAsync(approval, Guid.ParseExact(activeClaim.JobId, "N"), step, 1, catalog,
                        selector, OrderStatusAuthority.Model, CancellationToken.None);
                var record = new OrderSelectionRecord(1, intent, request, chosen, DateTime.UtcNow.Ticks);
                owner.StoreOrderSelectionRecord(approval, catalog, view.Ledger, record);
                var next = await AskImportAsync(host, actor, new CommitSelection(record));
                OrderCheck.Require(next.Ledger == view.Ledger.RecordSelection(activeClaim, approval, catalog, record), "ORDER_STATUS_SELECTION_ACK");
                return next;
            }

            async Task<BridgeState> Generate(OrderJournalHost host, IActorRef actor, DevelopmentJobStateStore.Lease owner, BridgeState view,
                string step, DevelopmentAiGenerator.ScriptedChatClient client, string expectedSource)
            {
                var activeClaim = owner.CurrentOrder ?? throw new InvalidOperationException("Claim missing.");
                var context = StatusContext(owner, approval, catalog, view, view.Ledger, step);
                var assignment = OrderStatusVerifier.RequireGenerationOrigin(owner, context, step);
                var request = view.Ledger.Propose(activeClaim.JobId, step, "model", 90, DateTime.UtcNow.Ticks,
                    OrderOperationAgentBinding.FromAssignment(assignment));
                var admission = DevelopmentOrderAdmission.Decide(activeClaim, view.Ledger, request, OrderStatusVerifier.RequiredAfter(step, "model"));
                var pending = await AskImportAsync(host, actor, new AdmitStatus(request));
                DevelopmentOrderAdmission.RequireAcknowledged(activeClaim, admission, pending.Ledger);
                var generator = new DevelopmentAiGenerator(client, assignment.Agent.Model, requireNativeResponse: false);
                var generated = await DevelopmentOrderModelDispatch.RunStatusOfflineAsync(owner, context, pending.Ledger, request,
                    generator, CancellationToken.None);
                var candidate = generated.Candidate ?? throw new InvalidOperationException("Candidate missing.");
                OrderCheck.Require(client.Calls == 1 && owner.RequireOrderCandidate(candidate).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(expectedSource)),
                    "ORDER_STATUS_GENERATED_BYTES");
                await RejectImportAsync(async () =>
                {
                    _ = await DevelopmentOrderModelDispatch.RunStatusOfflineAsync(owner, context, pending.Ledger, request, generator, CancellationToken.None);
                    return pending;
                });
                var checkpointed = await AskImportAsync(host, actor, new RecordStatus(DevelopmentOrderOperationLedger.EncodeCandidate(candidate)));
                var completed = await AskImportAsync(host, actor, new RecordStatus(DevelopmentOrderOperationLedger.EncodeCompletion(generated.Completion)));
                OrderCheck.Require(checkpointed.Ledger == pending.Ledger.Checkpoint(activeClaim, candidate)
                    && completed.Ledger == checkpointed.Ledger.Complete(generated.Completion), "ORDER_STATUS_MODEL_ACK");
                return completed;
            }

            async Task<BridgeState> Verify(OrderJournalHost host, IActorRef actor, DevelopmentJobStateStore.Lease owner, BridgeState view, string step,
                bool fail = false)
            {
                var activeClaim = owner.CurrentOrder ?? throw new InvalidOperationException("Claim missing.");
                var context = StatusContext(owner, approval, catalog, view, view.Ledger, step);
                string suffix = step == "S01" && view.Ledger.StatusContinuation is not null ? "S01-correction" : step;
                string source = Path.Combine(root, "status-source-" + suffix);
                Directory.CreateDirectory(source);
                foreach (var file in OrderStatusVerifier.Prepare(owner, context, step))
                    File.WriteAllBytes(Path.Combine(source, file.Key), file.Value);
                var request = OrderStatusVerifier.ProposeGuest(owner, context, step, DateTime.UtcNow.Ticks);
                var admission = DevelopmentOrderAdmission.Decide(activeClaim, view.Ledger, request, OrderStatusVerifier.RequiredAfter(step, "guest"));
                var pending = await AskImportAsync(host, actor, new AdmitStatus(request, source));
                DevelopmentOrderAdmission.RequireAcknowledged(activeClaim, admission, pending.Ledger);
                string results = Path.Combine(root, "status-results-" + suffix);
                Directory.CreateDirectory(results);
                string id = DevelopmentOrderGuestReconciliation.RunId(request);
                string name = "hami-code-" + id[..12];
                string absent = "error: sandbox '" + name + "' not found";
                string healthy = string.Join('\n', new[]
                {
                    "Name: " + name, "Agent: shell", "Workspace: -", "Clone source: -",
                    "Configured host mounts: none", "Secrets: none", "MCP mode: static",
                    "MCP servers: none", "Ports: none published", "Network policy: global (local policy)",
                    "Auth mode: not configured", "State: running"
                });
                string guestOutput = string.Join('\0', DevelopmentOrderSnapshot.RequireGuestRecords(source, OrderStatusVerifier.Project, request.SnapshotHash))
                    + "\0" + DevelopmentOrderSnapshot.GuestEndMarker + "\0";
                bool created = false, removed = false;
                Task<DevelopmentSandboxRunner.SandboxProcess> Transport(TimeSpan limit, CancellationToken token, string[] args,
                    DevelopmentOrderSafetyWindow? safety)
                {
                    token.ThrowIfCancellationRequested();
                    OrderCheck.Require(safety is not null && limit > TimeSpan.Zero, "ORDER_STATUS_FIXTURE_SAFETY");
                    DevelopmentSandboxRunner.SandboxProcess response = new(0, "", "");
                    switch (args[0])
                    {
                        case "inspect":
                            response = args.Contains("--json", StringComparer.Ordinal)
                                ? new(0, JsonSerializer.Serialize(new { name, id = "status-fixture-backend-id" }), "")
                                : !created || removed ? new(1, "", absent) : new(0, healthy, "");
                            break;
                        case "create": created = true; break;
                        case "rm": removed = true; break;
                        case "policy": response = new(1, "Denied: " + args[^1] + " default deny", ""); break;
                        case "exec":
                            if (args.Any(a => a.Contains("CREDENTIAL_ENV=clean", StringComparison.Ordinal)))
                                response = new(0, "CREDENTIAL_ENV=clean", "");
                            else if (args.Contains("--version", StringComparer.Ordinal))
                                response = new(0, "11.0.100", "");
                            else if (args.Contains("hami-snapshot", StringComparer.Ordinal))
                                response = new(0, guestOutput, "");
                            else if (args.Contains("run", StringComparer.Ordinal))
                            {
                                runs++;
                                response = fail ? new(134, "", "STATUS_INVALID_INPUT_ACCEPTED")
                                    : new(0, OrderStatusVerifier.ExpectedStdout(step) + "\n", "");
                            }
                            break;
                    }
                    return Task.FromResult(response);
                }
                var result = await DevelopmentSandboxRunner.RunReservedCoreAsync(repo, source, results, owner, pending.Ledger,
                    request, Transport, (_, _, _, _) => { }, status: context);
                OrderCheck.Require(created && removed, "ORDER_STATUS_FIXTURE_TRANSPORT");
                if (fail)
                {
                    OrderCheck.Require(result is GuestRunFailed, "ORDER_STATUS_FIXTURE_GUEST_FAILURE");
                    var failure = owner.ReadOrderGuestFailure(request);
                    OrderCheck.Require(failure.Kind == GuestFailureKind.ExecutionNonzero, "ORDER_STATUS_FIXTURE_GUEST_FAILURE");
                    return pending;
                }
                var outcome = result is GuestRunSucceeded success ? success.Outcome : throw new InvalidOperationException("ORDER_STATUS_FIXTURE_GUEST");
                var completed = await AskImportAsync(host, actor, new RecordStatus(DevelopmentOrderOperationLedger.EncodeGuestOutcome(outcome)));
                OrderCheck.Require(completed.Ledger == pending.Ledger.CompleteGuest(outcome), "ORDER_STATUS_GUEST_ACK");
                return await AskImportAsync(host, actor, new AcceptStatus(step));
            }

            using (var owner = store.AcquireOrder(approval.Binding.IssueNumber))
            {
                owner.ClaimOrder(Guid.NewGuid().ToString("N"), approval);
                claim = owner.CurrentOrder ?? throw new InvalidOperationException("Claim missing.");
                using var host = await OrderJournalHost.OpenAsync(owner, first: true);
                try
                {
                    owner.StoreOrderSelectionCatalog(approval, catalog);
                    var actor = SelectionFixtureActor(host, owner, root, approval, catalog, statusExecution: true);
                    _ = await AskImportAsync(host, actor, new ReadState());
                    var view = await AskImportAsync(host, actor, new Advance(DevelopmentOrderOperationLedger.EncodeStart(new(1, claim.ArchiveHash, DateTime.UtcNow.Ticks))));
                    view = await Choose(host, actor, owner, view, "S01");
                    view = await Generate(host, actor, owner, view, "S01", generator1, projection);
                    firstAccepted = await Verify(host, actor, owner, view, "S01", fail: correction);
                    OrderCheck.Require(firstAccepted.Ledger.Sequence == 3 && (correction
                        ? firstAccepted.Ledger.Pending is { Kind: "guest" } && firstAccepted.Ledger.AcceptedS01 is null
                        : firstAccepted.Ledger.AcceptedS01 is not null), "ORDER_STATUS_S01_BOUNDARY");
                    if (correction)
                    {
                        var failure = owner.ReadOrderGuestFailure(firstAccepted.Ledger.Pending!);
                        var agent = firstAccepted.Ledger.S01Selection!.Decision.Assignment.Agent;
                        var commentTime = DateTimeOffset.UtcNow;
                        grant = new(new string('1', 40), new string('2', 40), claim.JobId,
                            firstAccepted.Ledger.LatestCandidate!.ArtifactHash, failure.ReportHash,
                            DevelopmentAiGenerator.StatusProjectionCorrectionConfigurationHash(agent.Id, agent.Model), 46,
                            new(2, OrderStatusAuthority.OwnerId, OrderStatusAuthority.OwnerLogin, "", commentTime, commentTime));
                        grant = grant with { Comment = grant.Comment with { Body = grant.Marker(claim.Binding) } };
                    }
                    host.Guard.RequireObserved();
                }
                finally { await host.StopAsync(); }
            }
            BridgeState terminal;
            using (var owner = store.AcquireOrder(approval.Binding.IssueNumber))
            {
                using var host = await OrderJournalHost.OpenAsync(owner, first: false);
                try
                {
                    var currentApproval = DevelopmentOrderApproval.ObserveStatus(observation with { ObservedAt = now.AddMinutes(1) }, authority);
                    var historical = DevelopmentOrderApproval.RestoreStatus(currentApproval, owner.RequireArchivedOrder());
                    OrderCheck.Require(DevelopmentOrderArchive.From(historical) == DevelopmentOrderArchive.From(approval)
                        && historical.ObservedAt == approval.ObservedAt && currentApproval.ObservedAt > historical.ObservedAt,
                        "ORDER_STATUS_REENTRY_APPROVAL_FIXTURE");
                    RejectImport(() => DevelopmentOrderApproval.RestoreStatus(currentApproval,
                        owner.RequireArchivedOrder() with { ObservedAt = currentApproval.ObservedAt.AddMinutes(1) }));
                    var actor = SelectionFixtureActor(host, owner, root, historical, catalog, statusExecution: true, continuationGrant: grant);
                    var view = await AskImportAsync(host, actor, new ReadState());
                    OrderCheck.Require(view == firstAccepted && selector.Calls == 1 && generator1.Calls == 1 && runs == 1, "ORDER_STATUS_S01_REPLAY");
                    if (correction)
                    {
                        var approved = grant ?? throw new InvalidOperationException("ORDER_STATUS_FIXTURE_CONTINUATION");
                        var continuation = OrderStatusContinuation.Create(owner, view.Ledger, approved, DateTime.UtcNow.Ticks);
                        var original = view.Ledger;
                        RejectImport(() => original.ResumeStatusProjection(claim, historical,
                            continuation with { Grant = approved with { ReportHash = new string('0', 64) } }));
                        view = await AskImportAsync(host, actor, new ContinueStatus(continuation));
                        OrderCheck.Require(view.Ledger == original.ResumeStatusProjection(claim, historical, continuation)
                            && view.Ledger.Pending is null && view.Ledger.StartedUtcTicks == original.StartedUtcTicks
                            && view.Ledger.ReservedSeconds == 600 && view.Ledger.Sequence == 3
                            && view.Ledger.S01Selection == original.S01Selection && view.Ledger.BudgetRevision == 1,
                            "ORDER_STATUS_FIXTURE_CONTINUATION");
                        await RejectImportAsync(async () => await AskImportAsync(host, actor, new ContinueStatus(continuation)));
                        view = await Generate(host, actor, owner, view, "S01", repairGenerator, repairedProjection);
                        view = await Verify(host, actor, owner, view, "S01");
                        OrderCheck.Require(view.Ledger.AcceptedS01 is not null && view.Ledger.Sequence == 5
                            && selector.Calls == 1 && repairGenerator.Calls == 1
                            && owner.RequireOrderCandidate(continuation.Candidate).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(projection)),
                            "ORDER_STATUS_FIXTURE_CORRECTION");
                    }
                    view = await Choose(host, actor, owner, view, "S02");
                    view = await Generate(host, actor, owner, view, "S02", generator2, formatter);
                    view = await Verify(host, actor, owner, view, "S02");
                    terminal = await Verify(host, actor, owner, view, "FINAL");
                    OrderCheck.Require((correction
                        ? terminal.Ledger is { Sequence: 8, Models: 4, Guests: 4, ReservedSeconds: 2040, AcceptedOrder: not null, BudgetRevision: 1 }
                        : terminal.Ledger is { Sequence: 6, Models: 3, Guests: 3, ReservedSeconds: 1530, AcceptedOrder: not null })
                        && selector.Calls == 1 && generator1.Calls == 1 && generator2.Calls == 1
                        && repairGenerator.Calls == (correction ? 1 : 0) && runs == (correction ? 4 : 3), "ORDER_STATUS_TERMINAL");
                    host.Guard.RequireObserved();
                }
                finally { await host.StopAsync(); }
            }
            using (var owner = store.AcquireOrder(approval.Binding.IssueNumber))
            {
                using var host = await OrderJournalHost.OpenAsync(owner, first: false);
                try
                {
                    var actor = SelectionFixtureActor(host, owner, root, approval, catalog, statusExecution: true, continuationGrant: grant);
                    var view = await AskImportAsync(host, actor, new ReadState());
                    OrderCheck.Require(view == terminal && DevelopmentOrderWorkflow.Select(claim, view.Ledger) == OrderWorkflowAction.InspectCompletedOrder
                        && selector.Calls == 1 && generator1.Calls == 1 && generator2.Calls == 1
                        && repairGenerator.Calls == (correction ? 1 : 0) && runs == (correction ? 4 : 3), "ORDER_STATUS_TERMINAL_REPLAY");
                    host.Guard.RequireObserved();
                }
                finally { await host.StopAsync(); }
            }
            if (correction)
            {
                Console.WriteLine("PASS: original failed S01 replay, approved continuation, original selection and source retained, correction, S02 and FINAL, terminal replay; four models/four guests/2040 seconds; no live dispatch.");
                return;
            }
            // A second disposable fixture stops after the actual model
            // reservation ACK, before any dispatch file or provider call.
            string pendingRoot = Path.Combine(Path.GetTempPath(), "hami-job-probe-" + Guid.NewGuid().ToString("N"));
            var pendingStore = DevelopmentJobStateRoot.OpenOrderProbeFixture(pendingRoot, create: true);
            using var unusedClient = new DevelopmentAiGenerator.ScriptedChatClient(JsonSerializer.Serialize(new { source = projection }));
            try
            {
                OrderStatusVerificationContext generationContext;
                OrderOperationReservation modelRequest;
                BridgeState modelPending;
                string journal;
                using (var owner = pendingStore.AcquireOrder(approval.Binding.IssueNumber))
                {
                    owner.ClaimOrder(Guid.NewGuid().ToString("N"), approval);
                    var pendingClaim = owner.CurrentOrder ?? throw new InvalidOperationException("Claim missing.");
                    using var host = await OrderJournalHost.OpenAsync(owner, first: true);
                    journal = host.Database;
                    try
                    {
                        owner.StoreOrderSelectionCatalog(approval, catalog);
                        var actor = SelectionFixtureActor(host, owner, pendingRoot, approval, catalog, statusExecution: true);
                        _ = await AskImportAsync(host, actor, new ReadState());
                        var view = await AskImportAsync(host, actor, new Advance(DevelopmentOrderOperationLedger.EncodeStart(
                            new(1, pendingClaim.ArchiveHash, DateTime.UtcNow.Ticks))));
                        view = await Choose(host, actor, owner, view, "S01");
                        generationContext = StatusContext(owner, approval, catalog, view, view.Ledger, "S01");
                        var assignment = OrderStatusVerifier.RequireGenerationOrigin(owner, generationContext, "S01");
                        modelRequest = view.Ledger.Propose(pendingClaim.JobId, "S01", "model", 90, DateTime.UtcNow.Ticks,
                            OrderOperationAgentBinding.FromAssignment(assignment));
                        modelPending = await AskImportAsync(host, actor, new AdmitStatus(modelRequest));
                        OrderCheck.Require(modelPending.Ledger.Pending == modelRequest && modelPending.Ledger.ReservedSeconds == 180,
                            "ORDER_STATUS_PENDING_FIXTURE");
                        host.Guard.RequireObserved();
                    }
                    finally { await host.StopAsync(); }
                }
                using (var owner = pendingStore.AcquireOrder(approval.Binding.IssueNumber))
                {
                    using var host = await OrderJournalHost.OpenAsync(owner, first: false);
                    try
                    {
                        var actor = SelectionFixtureActor(host, owner, pendingRoot, approval, catalog, statusExecution: true);
                        var view = await AskImportAsync(host, actor, new ReadState());
                        OrderCheck.Require(view == modelPending && !File.Exists(journal + ".model-dispatch-2"), "ORDER_STATUS_PENDING_REPLAY");
                        await RejectImportAsync(async () =>
                        {
                            _ = await DevelopmentOrderModelDispatch.RunStatusOfflineAsync(owner, generationContext, view.Ledger, modelRequest,
                                new DevelopmentAiGenerator(unusedClient, OrderStatusAuthority.Model, requireNativeResponse: false), CancellationToken.None);
                            return view;
                        });
                        OrderCheck.Require(unusedClient.Calls == 0 && !File.Exists(journal + ".model-dispatch-2")
                            && await AskImportAsync(host, actor, new ReadState()) == view, "ORDER_STATUS_PENDING_REDISPATCH");
                        host.Guard.RequireObserved();
                    }
                    finally { await host.StopAsync(); }
                }
            }
            finally { Directory.Delete(pendingRoot, recursive: true); }
            Console.WriteLine("PASS: #83 guarded status execution, one selection, two generations, three controlled guest transports, S01 and terminal replay; recovered pre-dispatch model blocked; restored historical approval; no live dispatch.");
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
