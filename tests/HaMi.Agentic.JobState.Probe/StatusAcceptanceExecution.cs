using System.Diagnostics;
using System.Text;
using Akka.Actor;
using HaMi.Agentic.Cli.Features.Development;
using HaMi.Agentic.Cli.Runtime;

internal static partial class PersistenceBridgeProbe
{
    // Read-only preview. The reviewed plan is an independent input, not a
    // remote issue body from which we infer permission to execute.
    internal static async Task InspectStatusProfileAsync(string repo, string baseCommit, string planFile)
    {
        byte[] bytes = DevelopmentJobEvidence.ReadBoundedFile(planFile, 32 * 1024);
        var order = DevelopmentOrder.ParseStatusIssueBody(Encoding.UTF8.GetBytes("```hami-order-json\n")
            .Concat(bytes).Concat("```\n"u8.ToArray()).ToArray());
        OrderCheck.Require(bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(order.Plan))
            && order.Document.GetProperty("baseCommit").GetString() == baseCommit, "ORDER_STATUS_BASELINE_COMMIT");
        var profile = await OrderStatusAuthority.InspectAsync(repo, baseCommit, order.Sha256, CancellationToken.None);
        Console.WriteLine($"STATUS_PROFILE: plan={profile.PlanHash}; base={baseCommit}; tree={profile.Tree}; contract={profile.Profile.ContractHash}; catalog={profile.CatalogHash}; verifier={profile.VerifierHash}; selector={profile.SelectorHash}; policy={profile.Policy.Sha256}");
    }

    // Explicit HaMi11 acceptance operator command. No publication, no retry
    // on failure, no synthetic observations. Start stops at accepted S01;
    // resume uses the original job, approved plan and reviewed host revision.
    internal static async Task<int> RunStatusAcceptanceAsync(string[] args)
    {
        try
        {
            return await RunStatusAcceptanceCoreAsync(args);
        }
        catch (Exception ex)
        {
            // Do not expose provider payloads, credentials or arbitrary
            // diagnostics. The protected journal is the recovery authority.
            string reason = ex is InvalidOperationException && ex.Message.Length <= 100
                && (ex.Message.StartsWith("ORDER_", StringComparison.Ordinal) || ex.Message.StartsWith("ACCEPTANCE_", StringComparison.Ordinal))
                && ex.Message.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')
                ? ex.Message : ex.GetType().Name;
            Console.Error.WriteLine("STATUS_HOST_STOPPED: " + reason);
            return 1;
        }
    }

    private static async Task<int> RunStatusAcceptanceCoreAsync(string[] args)
    {
        bool first = args[0] == "execution-status-start";
        bool continuing = args[0] == "execution-status-continue";
        OrderCheck.Require(first ? args.Length == 6 : (args[0] == "execution-status-resume" || continuing) && args.Length == 7,
            "ORDER_STATUS_COMMAND");
        string repo = Path.GetFullPath(args[1]);
        string hostCommit = args[2];
        string baseCommit = args[3];
        string planHash = args[4];
        string contractHash = args[5];
        string jobId = first ? Guid.NewGuid().ToString("N") : args[6];
        const int issue = OrderStatusContract.Issue;
        string boundHost = continuing ? OrderStatusContinuationGrant.LivePreviousHost : hostCommit;
        OrderStatusContinuationGrant? continuationGrant = null;
        OrderCheck.Require(!continuing || jobId == OrderStatusContinuationGrant.LiveJob
            && hostCommit != boundHost && planHash == OrderStatusContinuationGrant.LivePlan, "ORDER_STATUS_CONTINUATION_JOB");
        OrderCheck.Require(OrderCheck.Commit(baseCommit) && OrderCheck.Hash(planHash) && OrderCheck.Hash(contractHash)
            && jobId.Length == 32 && Guid.TryParseExact(jobId, "N", out _) && jobId == jobId.ToLowerInvariant(), "ORDER_STATUS_COMMAND_IDENTITY");
        using var gateway = new GitHubIssueGateway();
        async Task<DevelopmentOrderApproval> AuthorityAsync(DevelopmentOrderClaim? existing)
        {
            await PairAcceptanceEntry.RequireHostAsync(repo, hostCommit);
            var profile = await OrderStatusAuthority.InspectAsync(repo, baseCommit, planHash, CancellationToken.None);
            OrderCheck.Require(profile.Profile.ContractHash == contractHash, "ORDER_STATUS_REVIEW_PROFILE");
            var observed = await gateway.ObserveOrderAsync(issue, CancellationToken.None);
            var approval = DevelopmentOrderApproval.ObserveStatus(observed, profile);
            var markers = observed.Comments.Where(c => c.AuthorId == OrderStatusAuthority.OwnerId
                && c.AuthorLogin == OrderStatusAuthority.OwnerLogin && c.Body.Contains("HaMi-Acceptance-Host", StringComparison.Ordinal)).ToArray();
            OrderCheck.Require((existing is null || existing.Binding == approval.Binding)
                && markers.Length == 1 && markers[0].CreatedAt == markers[0].UpdatedAt
                && markers[0].CreatedAt >= approval.Comment.CreatedAt
                && markers[0].Body == $"HaMi-Acceptance-Host: v1 {boundHost} {planHash} {contractHash}", "ORDER_STATUS_HOST_AUTHORITY");
            if (continuing)
            {
                var decisions = observed.Comments.Where(c => c.AuthorId == OrderStatusAuthority.OwnerId
                    && c.AuthorLogin == OrderStatusAuthority.OwnerLogin && c.Body.Contains("HaMi-Status-Continuation", StringComparison.Ordinal)).ToArray();
                OrderCheck.Require(decisions.Length == 1, "ORDER_STATUS_CONTINUATION_AUTHORITY");
                var decision = decisions[0];
                var grant = OrderStatusContinuationGrant.Reviewed(hostCommit, decision);
                OrderCheck.Require(decision.CreatedAt == decision.UpdatedAt && decision.CreatedAt >= markers[0].CreatedAt
                    && decision.CreatedAt <= observed.ObservedAt && decision.Body == grant.Marker(approval.Binding)
                    && (continuationGrant is null || continuationGrant == grant), "ORDER_STATUS_CONTINUATION_AUTHORITY");
                continuationGrant = grant;
            }
            return approval;
        }

        // Neither the private claim nor a backend effect may precede the
        // independent live approval and existing account-wide registry gate.
        _ = await AuthorityAsync(null);
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HaMiPairAcceptance83-" + jobId);
        DevelopmentIsolatedRunner.ValidateStoragePaths(repo, repo, root);
        var store = DevelopmentJobStateRoot.Open(repo, root);
        using var owner = store.AcquireOrder(issue);
        OrderCheck.Require(first ? owner.CurrentOrder is null : owner.CurrentOrder?.JobId == jobId, "ORDER_STATUS_CLAIM");
        store.RequireAcceptanceBackendIdle(issue);
        var approval = await AuthorityAsync(owner.CurrentOrder);
        string apiKey = RuntimeSettings.GetApiKey() ?? throw new InvalidOperationException("Acceptance model credential missing.");
        OrderCheck.Require(!string.IsNullOrWhiteSpace(apiKey), "ORDER_STATUS_CREDENTIAL");
        if (first)
            owner.ClaimOrder(jobId, approval);
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        var archive = owner.RequireArchivedOrder();
        approval = DevelopmentOrderApproval.RestoreStatus(approval, archive);
        OrderCheck.Require(root == DevelopmentJobStateRoot.PreparePairAcceptanceWorkspace(jobId, first, issue), "ORDER_STATUS_WORKSPACE");
        PairAcceptanceEntry.RequireHostBinding(root, claim, boundHost, first);
        var catalog = OrderAgentCatalog.CreateStatus(OrderStatusAuthority.Model);
        Console.WriteLine($"STATUS_HOST_READY: issue=83; job={jobId}; host={hostCommit}; plan={planHash}");

        async Task RequireCurrentAuthorityAsync()
        {
            _ = DevelopmentJobStateRoot.PreparePairAcceptanceWorkspace(jobId, false, issue);
            PairAcceptanceEntry.RequireHostBinding(root, claim, boundHost, false);
            store.RequireAcceptanceBackendIdle(issue);
            var live = await AuthorityAsync(claim);
            _ = DevelopmentOrderApproval.RestoreStatus(live, archive);
        }

        // Only independent real sbx inspect observations, scoped to this host
        // opening under the exclusive lease. Re-read protected report bytes on
        // each use. A new process/open must observe absence again.
        var observations = new Dictionary<string, (OrderGuestOutcome Recorded, OrderGuestOutcome Observed)>(StringComparer.Ordinal);
        OrderGuestOutcome Observe(DevelopmentJobStateStore.Lease lease, DevelopmentOrderOperationLedger completed)
        {
            OrderCheck.Require(ReferenceEquals(lease, owner), "ORDER_STATUS_OBSERVATION_LEASE");
            var outcome = completed.LatestGuestOutcome ?? throw new InvalidOperationException("ORDER_STATUS_GUEST_OUTCOME");
            lock (observations)
            {
                _ = owner.RequireOrderGuestReport(outcome, outcome.Reservation);
                if (!observations.TryGetValue(outcome.Reservation.OperationId, out var cached))
                {
                    var actual = DevelopmentSandboxRunner.RequireProtectedGuestAsync(owner, outcome, CancellationToken.None).GetAwaiter().GetResult();
                    cached = (outcome, actual);
                    observations.Add(outcome.Reservation.OperationId, cached);
                }
                OrderCheck.Require(cached.Recorded == outcome, "ORDER_STATUS_OBSERVATION_CHANGED");
                DevelopmentOrderGuestReconciliation.RequireObserved(outcome, cached.Observed);
                return cached.Observed;
            }
        }

        var watch = Stopwatch.StartNew();
        using var host = await OrderJournalHost.OpenAsync(owner, first);
        try
        {
            if (first)
                owner.StoreOrderSelectionCatalog(approval, catalog);
            else
                owner.RequireOrderSelectionCatalog(approval, catalog);
            Func<DevelopmentJobStateStore.Lease, DevelopmentOrderOperationLedger, OrderGuestOutcome> observer = Observe;
            var actor = host.System.ActorOf(Props.Create(() => new BridgeActor(claim, archive, archive.EffectiveLimits,
                approval.BudgetPolicy, owner, false, false, false, root, null, null, CancellationToken.None,
                null, null, false, false, false, approval, catalog, true, observer, continuationGrant)), "bridge");
            Task<BridgeState> Ask(object command) => AskImportAsync(host, actor, command);
            var current = await Ask(new ReadState());
            host.Guard.RequireObserved();
            OrderCheck.Require(first ? current.Stage == 0 : current.Stage != 0, "ORDER_STATUS_START");
            if (first)
                current = await Ask(new Advance(DevelopmentOrderOperationLedger.EncodeStart(new(1, claim.ArchiveHash, DateTime.UtcNow.Ticks))));
            if (continuing)
            {
                var grant = continuationGrant ?? throw new InvalidOperationException("ORDER_STATUS_CONTINUATION_AUTHORITY");
                await RequireCurrentAuthorityAsync();
                var existing = current.Ledger.StatusContinuation;
                if (existing is null)
                {
                    var continuation = OrderStatusContinuation.Create(owner, current.Ledger, grant, DateTime.UtcNow.Ticks);
                    _ = current.Ledger.ResumeStatusProjection(claim, approval, continuation);
                    await DevelopmentSandboxRunner.RequireProtectedGuestFailureAsync(owner, continuation.Failure, CancellationToken.None);
                    await RequireCurrentAuthorityAsync();
                    var expected = current.Ledger.ResumeStatusProjection(claim, approval, continuation);
                    current = await Ask(new ContinueStatus(continuation));
                    OrderCheck.Require(current.Ledger == expected, "ORDER_STATUS_CONTINUATION_ACK");
                    Console.WriteLine(FormattableString.Invariant($"STATUS_CONTINUATION: job={jobId}; sequence={current.Ledger.Sequence}; models={current.Ledger.Models}; guests={current.Ledger.Guests}; reservedSeconds={current.Ledger.ReservedSeconds}; budgetRevision={current.Ledger.BudgetRevision}"));
                }
                else
                {
                    OrderCheck.Require(existing.Grant == grant, "ORDER_STATUS_CONTINUATION_AUTHORITY");
                    await DevelopmentSandboxRunner.RequireProtectedGuestFailureAsync(owner, existing.Failure, CancellationToken.None);
                }
            }
            OrderStatusVerificationContext ContextFor(string step) => StatusContext(owner, approval, catalog,
                current, current.Ledger, step, Observe);

            async Task ChooseAsync(string step)
            {
                var intent = OrderSelectionIntent.Create(claim, approval, step, catalog, OrderStatusAuthority.Model);
                OrderOperationReservation? request = null;
                if (intent.SelectorModel is not null)
                {
                    request = current.Ledger.Propose(claim.JobId, step, "selection", 90, DateTime.UtcNow.Ticks, null, intent.Digest());
                    var admission = DevelopmentOrderAdmission.Decide(claim, current.Ledger, request, SelectionRequiredAfter(approval.BudgetPolicy, step));
                    current = await Ask(new AdmitSelection(request, intent));
                    DevelopmentOrderAdmission.RequireAcknowledged(claim, admission, current.Ledger);
                    OrderCheck.Require(current.Ledger.Pending == request, "ORDER_STATUS_BUDGET_STOP");
                }
                await RequireCurrentAuthorityAsync();
                var chosen = await OrderAgentSelection.SelectStatusReservedAsync(owner, approval, catalog, current.Ledger,
                    intent, request, apiKey, CancellationToken.None);
                var record = new OrderSelectionRecord(1, intent, request, chosen, DateTime.UtcNow.Ticks);
                var expected = current.Ledger.RecordSelection(claim, approval, catalog, record);
                owner.StoreOrderSelectionRecord(approval, catalog, current.Ledger, record);
                current = await Ask(new CommitSelection(record));
                OrderCheck.Require(current.Ledger == expected, "ORDER_STATUS_SELECTION_ACK");
                Console.WriteLine($"STATUS_SELECTED: step={step}; agent={chosen.Assignment.Agent.Id}; reservedSelection={(request is not null ? 1 : 0)}");
            }

            async Task GenerateAsync(string step)
            {
                if (current.Ledger.SelectionFor(step) is null)
                    await ChooseAsync(step);
                var context = ContextFor(step);
                var assignment = OrderStatusVerifier.RequireGenerationOrigin(owner, context, step);
                var request = current.Ledger.Propose(claim.JobId, step, "model", 90, DateTime.UtcNow.Ticks,
                    OrderOperationAgentBinding.FromAssignment(assignment));
                var admission = DevelopmentOrderAdmission.Decide(claim, current.Ledger, request, OrderStatusVerifier.RequiredAfter(step, "model"));
                current = await Ask(new AdmitStatus(request));
                DevelopmentOrderAdmission.RequireAcknowledged(claim, admission, current.Ledger);
                OrderCheck.Require(current.Ledger.Pending == request, "ORDER_STATUS_BUDGET_STOP");
                await RequireCurrentAuthorityAsync();
                var result = await DevelopmentOrderModelDispatch.RunStatusReservedAsync(owner, context, current.Ledger, request, apiKey, CancellationToken.None);
                var candidate = result.Candidate ?? throw new InvalidOperationException("ORDER_STATUS_CANDIDATE_MISSING");
                var checkpointed = current.Ledger.Checkpoint(claim, candidate);
                current = await Ask(new RecordStatus(DevelopmentOrderOperationLedger.EncodeCandidate(candidate)));
                OrderCheck.Require(current.Ledger == checkpointed, "ORDER_STATUS_CANDIDATE_ACK");
                current = await Ask(new RecordStatus(DevelopmentOrderOperationLedger.EncodeCompletion(result.Completion)));
                OrderCheck.Require(current.Ledger == checkpointed.Complete(result.Completion), "ORDER_STATUS_MODEL_ACK");
                Console.WriteLine($"STATUS_GENERATED: step={step}; hash={candidate.ArtifactHash}; bytes={candidate.ByteCount}");
            }

            async Task VerifyAsync(string step)
            {
                var context = ContextFor(step);
                var files = OrderStatusVerifier.Prepare(owner, context, step);
                var request = OrderStatusVerifier.ProposeGuest(owner, context, step, DateTime.UtcNow.Ticks);
                var admission = DevelopmentOrderAdmission.Decide(claim, current.Ledger, request, OrderStatusVerifier.RequiredAfter(step, "guest"));
                string suffix = step == "S01" && current.Ledger.StatusContinuation is not null ? "S01-correction" : step;
                string source = Path.Combine(root, "status-source-" + suffix);
                string results = Path.Combine(root, "status-results-" + suffix);
                foreach (string dir in new[] { source, results })
                {
                    OrderCheck.Require(!Directory.Exists(dir) && !File.Exists(dir) && new DirectoryInfo(dir).LinkTarget is null,
                        "ORDER_STATUS_STAGE_EXISTS");
                    Directory.CreateDirectory(dir);
                }
                foreach (var file in files)
                {
                    OrderCheck.Require(Path.GetFileName(file.Key) == file.Key, "ORDER_STATUS_STAGE_FILE");
                    using var stream = new FileStream(Path.Combine(source, file.Key), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    stream.Write(file.Value);
                    stream.Flush(flushToDisk: true);
                }
                current = await Ask(new AdmitStatus(request, source));
                DevelopmentOrderAdmission.RequireAcknowledged(claim, admission, current.Ledger);
                OrderCheck.Require(current.Ledger.Pending == request, "ORDER_STATUS_BUDGET_STOP");
                await RequireCurrentAuthorityAsync();
                var result = await DevelopmentSandboxRunner.RunStatusReservedAsync(repo, source, results, owner, context,
                    current.Ledger, request, (phase, sandbox, elapsed, exit) => Console.WriteLine(FormattableString.Invariant(
                        $"STATUS_GUEST_PHASE: {phase}; {sandbox}; elapsedMs={elapsed}; exit={exit}")), CancellationToken.None);
                if (result is GuestRunFailed failed)
                {
                    Console.WriteLine($"STATUS_GUEST_FAILED: step={step}; kind={failed.Failure.Kind}; report={failed.Failure.ReportHash}");
                    throw new InvalidOperationException("ORDER_STATUS_KNOWN_GUEST_FAILURE_REVIEW");
                }
                var outcome = ReservedGuestResults.RequireSuccess(result);
                var expected = current.Ledger.CompleteGuest(outcome);
                current = await Ask(new RecordStatus(DevelopmentOrderOperationLedger.EncodeGuestOutcome(outcome)));
                OrderCheck.Require(current.Ledger == expected, "ORDER_STATUS_GUEST_ACK");
            }

            while (true)
            {
                await RequireCurrentAuthorityAsync();
                var action = DevelopmentOrderWorkflow.Select(claim, current.Ledger);
                switch (action)
                {
                    case OrderWorkflowAction.GenerateCalculator:
                        await GenerateAsync("S01");
                        break;
                    case OrderWorkflowAction.VerifyCalculator:
                        await VerifyAsync("S01");
                        break;
                    case OrderWorkflowAction.AcceptCalculator:
                        current = await Ask(new AcceptStatus("S01"));
                        // Deliberate safe boundary; no paid duplicate run and
                        // no forced interruption of an unknown external effect.
                        if (first)
                        {
                            owner.ValidateOrderJournalFiles();
                            host.Guard.RequireObserved();
                            Console.WriteLine(FormattableString.Invariant($"STATUS_S01_PAUSED: job={jobId}; sequence={current.Ledger.Sequence}; models={current.Ledger.Models}; guests={current.Ledger.Guests}; reservedSeconds={current.Ledger.ReservedSeconds}; elapsedMs={watch.ElapsedMilliseconds}"));
                            return 0;
                        }
                        break;
                    case OrderWorkflowAction.GenerateFormatter:
                        await GenerateAsync("S02");
                        break;
                    case OrderWorkflowAction.VerifyFormatter:
                        await VerifyAsync("S02");
                        break;
                    case OrderWorkflowAction.AcceptFormatter:
                        current = await Ask(new AcceptStatus("S02"));
                        break;
                    case OrderWorkflowAction.VerifyIntegration:
                        await VerifyAsync("FINAL");
                        break;
                    case OrderWorkflowAction.AcceptOrder:
                        current = await Ask(new AcceptStatus("FINAL"));
                        break;
                    case OrderWorkflowAction.InspectCompletedOrder:
                        current = await Ask(new ReadState());
                        owner.ValidateOrderJournalFiles();
                        host.Guard.RequireObserved();
                        Console.WriteLine(FormattableString.Invariant($"STATUS_TERMINAL: job={jobId}; sequence={current.Ledger.Sequence}; models={current.Ledger.Models}; guests={current.Ledger.Guests}; reservedSeconds={current.Ledger.ReservedSeconds}; elapsedMs={watch.ElapsedMilliseconds}"));
                        return 0;
                    default:
                        Console.WriteLine($"STATUS_STOPPED: job={jobId}; action={action}; sequence={current.Ledger.Sequence}");
                        throw new InvalidOperationException("ORDER_STATUS_STOPPED");
                }
            }
        }
        finally
        {
            await host.StopAsync();
        }
    }
}
