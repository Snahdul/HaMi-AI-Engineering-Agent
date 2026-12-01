using System.Text;
using System.Text.Json;
using HaMi.Agentic.Cli.Features.Development;

// Synthetic folds and controlled observation receipts in a private disposable
// root. No actual provider, MicroVM, actor acknowledgement or candidate
// execution; that orchestration is a separate integration test.
internal static class OrderStatusVerifierTests
{
    internal static async Task SelfTestAsync(string repo)
    {
        string plan = File.ReadAllText(Path.Combine(repo, "samples/DevelopmentOrder/execution-status-order.fixture.json"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        byte[] body = Encoding.UTF8.GetBytes("```hami-order-json\n" + plan + "```\n");
        var order = DevelopmentOrder.ParseStatusIssueBody(body);
        string commit = order.Document.GetProperty("baseCommit").GetString()!;
        var authority = await OrderStatusAuthority.InspectAsync(repo, commit, order.Sha256, CancellationToken.None);
        var observedAt = DateTimeOffset.UtcNow;
        var marker = new OrderCommentObservation(1, OrderStatusAuthority.OwnerId, OrderStatusAuthority.OwnerLogin,
            $"HaMi-Order-Approval: v1 1 {order.Sha256} {commit}", observedAt.AddMinutes(-1), observedAt.AddMinutes(-1));
        var issue = new OrderIssueObservation(GitHubIssueGateway.Repository, OrderStatusAuthority.IssueId,
            OrderStatusContract.Issue, OrderStatusContract.Title, OrderStatusAuthority.OwnerId, OrderStatusAuthority.OwnerLogin,
            true, true, body, observedAt, true, [marker]);
        var approval = DevelopmentOrderApproval.ObserveStatus(issue, authority);
        var catalog = OrderAgentCatalog.CreateStatus(OrderStatusAuthority.Model);
        string root = Path.Combine(Path.GetTempPath(), "hami-job-probe-" + Guid.NewGuid().ToString("N"));
        var store = DevelopmentJobStateRoot.OpenOrderProbeFixture(root, create: true);
        try
        {
            using var owner = store.AcquireOrder(approval.Binding.IssueNumber);
            owner.ClaimOrder(Guid.NewGuid().ToString("N"), approval);
            string journal = owner.CreateOrderJournal();
            var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            owner.StoreOrderSelectionCatalog(approval, catalog);
            var limits = approval.EffectiveLimits;
            var initial = new DevelopmentOrderOperationLedger().Start(new(1, claim.ArchiveHash, DateTime.UtcNow.Ticks),
                claim.ArchiveHash, limits, approval.BudgetPolicy);
            // Deliberately non-compilable placeholders; never the solution.
            byte[] projection = "// controlled projection candidate, never compiled\n"u8.ToArray();
            byte[] formatter = "// controlled formatter candidate, never compiled\n"u8.ToArray();

            DevelopmentOrderOperationLedger Choose(DevelopmentOrderOperationLedger origin, string step, string id)
            {
                var intent = OrderSelectionIntent.Create(claim, approval, step, catalog, OrderStatusAuthority.Model);
                var eligible = catalog.Eligible(approval, step).Single(e => e.Profile.Identity.Id == id);
                var pending = origin;
                OrderOperationReservation? reservation = null;
                if (intent.SelectorModel is not null)
                {
                    reservation = origin.Propose(claim.JobId, step, "selection", 90, DateTime.UtcNow.Ticks, null, intent.Digest());
                    pending = origin.Reserve(claim.JobId, limits, reservation);
                    owner.StoreOrderSelectionIntent(approval, catalog, reservation, intent);
                    // Fixture-only synthetic ACK, not an actor or a live effect.
                    owner.AuthorizeFreshOrderSelectionDispatch(approval, catalog, pending, reservation);
                    owner.ConsumeOrderSelectionDispatch(approval, catalog, pending, reservation);
                }
                long now = DateTime.UtcNow.Ticks;
                var assignment = new OrderAssignment(claim.Binding, Guid.ParseExact(claim.JobId, "N"), step, 1,
                    eligible.Profile.Identity, reservation is null ? "Only eligible reviewed specialist." : "Controlled fixture selection.",
                    new DateTimeOffset(now, TimeSpan.Zero));
                var record = new OrderSelectionRecord(1, intent, reservation,
                    new(catalog.Sha256, assignment, intent.SelectorModel, intent.SelectorConfigurationHash), now);
                owner.StoreOrderSelectionRecord(approval, catalog, pending, record);
                return pending.RecordSelection(claim, approval, catalog, record);
            }

            DevelopmentOrderOperationLedger Model(DevelopmentOrderOperationLedger selected, string step, byte[] bytes)
            {
                bool first = step == "S01";
                var assignment = selected.SelectionFor(step)?.Decision.Assignment ?? throw new InvalidOperationException("Selection missing.");
                var request = selected.Propose(claim.JobId, step, "model", 90, DateTime.UtcNow.Ticks,
                    OrderOperationAgentBinding.FromAssignment(assignment));
                var pending = selected.Reserve(claim.JobId, limits, request);
                var accepted = first ? null : selected.AcceptedS01 ?? throw new InvalidOperationException("Predecessor missing.");
                string baseline = first ? claim.Binding.CalculatorBaselineHash : claim.Binding.FormatterBaselineHash;
                string input = first ? baseline : OrderCandidateCheckpoint.FormatterInputHash(claim, accepted!);
                // The controlled fixture creates the normal protected receipt
                // and source bytes, without invoking any model client.
                owner.ConsumeOrderModelDispatch(pending, request);
                var candidate = new OrderCandidateCheckpoint(first ? 1 : 2, claim.ArchiveHash, request.OperationId, step,
                    first ? OrderStatusContract.ProjectionPath : OrderStatusContract.FormatterPath, baseline, input,
                    bytes.Length, DevelopmentJobState.Hash(bytes), "Generated", DateTime.UtcNow.Ticks);
                Reject(() => owner.StoreOrderCandidate(candidate with
                {
                    SourcePath = first ? DevelopmentAgentContract.PairFirst : DevelopmentAgentContract.PairSecond
                }, bytes));
                owner.StoreOrderCandidate(candidate, bytes);
                var checkpointed = pending.Checkpoint(claim, candidate);
                var evidence = new OrderOperationEvidence(first ? 2 : 3, claim.ArchiveHash, request,
                    first ? OrderOperationEvidence.GeneratedObserver : OrderOperationEvidence.FormatterGeneratedObserver,
                    "succeeded", baseline, input, candidate.ArtifactHash, DateTime.UtcNow.Ticks);
                var completion = owner.StoreOrderOperationEvidence(evidence, candidate, accepted);
                return checkpointed.Complete(completion);
            }

            (DevelopmentOrderOperationLedger Ledger, OrderGuestOutcome Observation) Guest(OrderStatusVerificationContext context,
                string step, string[] expectedNames)
            {
                var files = OrderStatusVerifier.Prepare(owner, context, step);
                OrderCheck.Require(files.Keys.Order(StringComparer.Ordinal).SequenceEqual(expectedNames.Order(StringComparer.Ordinal))
                    && files["OrderExecutionStatus.cs"].AsSpan().SequenceEqual(projection)
                    && files[OrderStatusVerifier.Project].AsSpan().SequenceEqual(OrderStatusAuthority.ReadVerifier("Status.csproj.txt"))
                    && (step == "S01" || files["OrderExecutionStatusFormatter.cs"].AsSpan().SequenceEqual(formatter)),
                    "ORDER_STATUS_FIXTURE_STAGE");
                string source = Path.Combine(root, "source-" + step);
                Directory.CreateDirectory(source);
                foreach (var file in files)
                    File.WriteAllBytes(Path.Combine(source, file.Key), file.Value);
                var reservation = OrderStatusVerifier.ProposeGuest(owner, context, step, DateTime.UtcNow.Ticks);
                string extra = Path.Combine(source, "Unapproved.cs");
                File.WriteAllText(extra, "// unexpected");
                Reject(() => OrderStatusVerifier.StoreGuestSnapshot(owner, context, reservation, source));
                File.Delete(extra);
                string program = Path.Combine(source, "Program.cs");
                byte[] original = File.ReadAllBytes(program);
                File.WriteAllBytes(program, [.. original, 0x20]);
                Reject(() => OrderStatusVerifier.StoreGuestSnapshot(owner, context, reservation, source));
                File.WriteAllBytes(program, original);
                Reject(() => OrderStatusVerifier.StoreGuestSnapshot(owner, context, reservation with { ReservedSeconds = 419 }, source));
                OrderStatusVerifier.StoreGuestSnapshot(owner, context, reservation, source);
                var pending = context.Before.Reserve(claim.JobId, limits, reservation);
                owner.ConsumeOrderGuestDispatch(pending, reservation);
                string id = DevelopmentOrderGuestReconciliation.RunId(reservation);
                var report = new DevelopmentSandboxRunner.SandboxRunReport(5, id, OrderStatusVerifier.Project, "run",
                    0, 0, 0, false, 1, 1, 1, 1, 1, 1, 6, true, null, reservation.SnapshotHash, OrderStatusVerifier.Id(step));
                byte[] Encode(DevelopmentSandboxRunner.SandboxRunReport value) => JsonSerializer.SerializeToUtf8Bytes(value,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
                OrderGuestOutcome Observe(byte[] bytes) => DevelopmentOrderGuestReconciliation.Observe(claim.ArchiveHash,
                    reservation, bytes, 1, "", "error: sandbox 'hami-code-" + id[..12] + "' not found", DateTime.UtcNow.Ticks)
                    ?? throw new InvalidOperationException("Controlled observation missing.");
                byte[] wrong = Encode(report with
                {
                    VerifiedBy = step switch
                    {
                        "S01" => DevelopmentOrderCalculatorVerifier.Id,
                        "S02" => DevelopmentOrderFormatterVerifier.Id,
                        _ => DevelopmentOrderIntegrationVerifier.Id
                    }
                });
                OrderCheck.Require(!DevelopmentOrderGuestReconciliation.IsStatusReport(reservation, wrong), "ORDER_STATUS_FIXTURE_WRONG_VERIFIER");
                Reject(() => owner.StoreOrderGuestReport(Observe(wrong), reservation, wrong));
                byte[] correct = Encode(report);
                var outcome = Observe(correct);
                owner.StoreOrderGuestReport(outcome, reservation, correct);
                var completed = pending.CompleteGuest(outcome);
                var observed = Observe(correct);
                OrderCheck.Require(OrderStatusVerifier.RequireCompletedGuest(owner, context, step, completed, observed) == outcome,
                    "ORDER_STATUS_FIXTURE_GUEST");
                Reject(() => OrderStatusVerifier.RequireCompletedGuest(owner, context, step, completed, null));
                Reject(() => OrderStatusVerifier.RequireCompletedGuest(owner, context, step, completed with { ReservedSeconds = 0 }, observed));
                string expected = OrderStatusVerifier.ExpectedStdout(step);
                OrderCheck.Require(OrderStatusVerifier.MatchesOutput(step, expected + "\n", "")
                    && OrderStatusVerifier.MatchesOutput(step, expected + "\r\n", "")
                    && !OrderStatusVerifier.MatchesOutput(step, expected, "")
                    && !OrderStatusVerifier.MatchesOutput(step, expected + "\n", "diagnostic")
                    && !OrderStatusVerifier.MatchesOutput(step, "HaMi pair acceptance passed\n", "")
                    && !OrderStatusVerifier.MatchesOutput(step, expected + "\n\n", ""), "ORDER_STATUS_FIXTURE_STDOUT");
                return (completed, observed);
            }

            var firstModel = Model(Choose(initial, "S01", OrderStatusSpecialists.BoundaryId), "S01", projection);
            var firstContext = new OrderStatusVerificationContext(approval, catalog, firstModel);
            var firstGuest = Guest(firstContext, "S01", ["Demo.csproj", "Program.cs", "OrderExecutionStatus.cs", "StatusProjectionChecks.cs"]);
            var firstAccepted = firstGuest.Ledger.AcceptS01(claim, OrderStatusVerifier.ProposeProjectionAcceptance(owner,
                firstContext, firstGuest.Ledger, firstGuest.Observation, DateTime.UtcNow.Ticks));
            var projectionHistory = new OrderStatusStepHistory(firstModel, firstGuest.Ledger, firstAccepted, firstGuest.Observation);
            var secondModel = Model(Choose(firstAccepted, "S02", OrderStatusSpecialists.FormatterId), "S02", formatter);
            var secondContext = new OrderStatusVerificationContext(approval, catalog, secondModel, projectionHistory);
            Reject(() => OrderStatusVerifier.Prepare(owner, secondContext with { Projection = null }, "S02"));
            Reject(() => OrderStatusVerifier.Prepare(owner, secondContext with
            {
                Projection = projectionHistory with { Accepted = firstAccepted with { ReservedSeconds = 0 } }
            }, "S02"));
            var secondGuest = Guest(secondContext, "S02", ["Demo.csproj", "Program.cs", "OrderExecutionStatus.cs",
                "OrderExecutionStatusFormatter.cs", "StatusFormatterChecks.cs"]);
            var secondAccepted = secondGuest.Ledger.AcceptS02(claim, OrderStatusVerifier.ProposeFormatterAcceptance(owner,
                secondContext, secondGuest.Ledger, secondGuest.Observation, DateTime.UtcNow.Ticks));
            var finalContext = new OrderStatusVerificationContext(approval, catalog, secondAccepted, projectionHistory,
                new(secondModel, secondGuest.Ledger, secondAccepted, secondGuest.Observation));
            Reject(() => OrderStatusVerifier.Prepare(owner, finalContext with { Formatter = null }, "FINAL"));
            string firstPath = journal + ".candidate-2";
            File.WriteAllBytes(firstPath, [.. projection, 0x20]);
            try { Reject(() => OrderStatusVerifier.Prepare(owner, finalContext, "FINAL")); }
            finally { File.WriteAllBytes(firstPath, projection); }
            var finalGuest = Guest(finalContext, "FINAL", ["Demo.csproj", "Program.cs", "OrderExecutionStatus.cs",
                "OrderExecutionStatusFormatter.cs", "StatusProjectionChecks.cs", "StatusFormatterChecks.cs"]);
            var terminal = finalGuest.Ledger.AcceptOrder(claim, OrderStatusVerifier.ProposeFinalAcceptance(owner,
                finalContext, finalGuest.Ledger, finalGuest.Observation, DateTime.UtcNow.Ticks));
            OrderCheck.Require(terminal is { Sequence: 6, Models: 3, Guests: 3, ReservedSeconds: 1530, Pending: null }
                && terminal.S02Selection is { Reservation: null } && terminal.AcceptedOrder is not null
                && DevelopmentOrderWorkflow.Select(claim, terminal) == OrderWorkflowAction.InspectCompletedOrder,
                "ORDER_STATUS_FIXTURE_TERMINAL");
            Console.WriteLine("PASS: #83 exact add-only candidate paths, protected model receipts, three independent verifier snapshots and acceptance history; 3 model/3 guest reservations; controlled evidence only, no dispatch.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("ORDER_STATUS_VERIFIER_INVALID_ACCEPTED");
    }
}
