using System.Globalization;
using Akka.Actor;
using Akka.Pattern;
using HaMi.Agentic.Cli.Features.Development;
using HaMi.Agentic.Cli.Runtime;

internal static partial class PersistenceBridgeProbe
{
    private static OrderAssignment CorrectionAssignment(DevelopmentOrderClaim claim,
        DevelopmentOrderOperationLedger before, long now)
    {
        bool autonomous = FailedPairImport.IsAutonomousLiveBinding(claim.Binding);
        OrderCheck.Require(autonomous || claim.Binding.IssueNumber == FailedPairImport.CorrectionIssue
            && claim.Binding.IssueId == FailedPairImport.CorrectionIssueId
            && claim.Binding.OrderHash == FailedPairImport.CorrectionPlanHash, "ORDER_CORRECTION_ASSIGNMENT");
        if (autonomous && before.KnownFormatterFailure is { } known)
        {
            var imported = before.ImportedS01 ?? throw new InvalidOperationException("Import missing.");
            var correction = new OrderFormatterCorrection(before.LatestCandidate
                ?? throw new InvalidOperationException("First candidate missing."), known);
            string correctionModel = PairAcceptanceProfile.Model;
            var correctionAgent = new OrderAgentIdentity("pair-correction-S02-repair", "1",
                DevelopmentJobState.Hash(System.Text.Encoding.UTF8.GetBytes(claim.Binding.OrderHash)),
                "openai", correctionModel, DevelopmentAiGenerator.ReservedConfigurationHash("S02-correction", correctionModel));
            return correction.Assignment(claim, imported, correctionAgent, now);
        }
        const string model = PairAcceptanceProfile.Model;
        var agent = new OrderAgentIdentity("pair-correction-S02", "1",
            DevelopmentJobState.Hash(System.Text.Encoding.UTF8.GetBytes(claim.Binding.OrderHash)),
            "openai", model, DevelopmentAiGenerator.ReservedConfigurationHash("S02", model));
        return new(claim.Binding, Guid.ParseExact(claim.JobId, "N"), "S02", 1,
            agent, "Reviewed imported pair formatter assignment.", new DateTimeOffset(now, TimeSpan.Zero));
    }

    private static void RequireCorrectionAssignment(DevelopmentOrderClaim claim,
        DevelopmentOrderOperationLedger before, OrderOperationReservation request)
    {
        OrderCheck.Require(request is { Step: "S02", Kind: "model" }, "ORDER_CORRECTION_ASSIGNMENT");
        (request.Assignment ?? throw new InvalidOperationException("Correction assignment missing."))
            .RequireAssignment(CorrectionAssignment(claim, before, request.ObservedUtcTicks));
    }

    // Explicit, owner-approved correction order only. The operator supplies
    // the pinned reviewed issue and plan digest; no discovery or write access.
    internal static async Task<int> RunImportedAcceptanceAsync(string[] args)
    {
        bool autonomous = args[0] is "autonomous-correction-start" or "autonomous-correction-resume";
        bool first = args[0] is "pair-correction-start" or "autonomous-correction-start";
        OrderCheck.Require(first || args[0] is "pair-correction-resume" or "autonomous-correction-resume",
            "ORDER_CORRECTION_COMMAND");
        string hostRepo = Path.GetFullPath(args[1]);
        string baselineRepo = Path.GetFullPath(args[2]);
        string hostCommit = args[3];
        int issue = int.Parse(args[4], NumberStyles.None, CultureInfo.InvariantCulture);
        string planHash = args[5];
        int expectedIssue = autonomous ? FailedPairImport.AutonomousLiveIssue : FailedPairImport.CorrectionIssue;
        long expectedIssueId = autonomous ? FailedPairImport.AutonomousLiveIssueId : FailedPairImport.CorrectionIssueId;
        string expectedPlan = autonomous ? FailedPairImport.AutonomousLivePlanHash : FailedPairImport.CorrectionPlanHash;
        OrderCheck.Require(issue == expectedIssue && planHash == expectedPlan, "ORDER_CORRECTION_IDENTITY");
        string jobId = first ? Guid.NewGuid().ToString("N") : args[6];
        OrderCheck.Require(jobId.Length == 32 && Guid.TryParseExact(jobId, "N", out _)
            && jobId == jobId.ToLowerInvariant(), "ORDER_CORRECTION_JOB");
        await PairAcceptanceEntry.RequireHostAsync(hostRepo, hostCommit);
        var policy = autonomous ? FailedPairImport.ReviewedAutonomousPolicy() : FailedPairImport.ReviewedPolicy();
        using var gateway = new GitHubIssueGateway();
        var profile = new OrderReviewedProfile(GitHubIssueGateway.Repository, 55017501, "Snahdul",
            FailedPairImport.BaselineCommit,
            "5D9C0D4C46FB32F599FE7099108AC32D5383CEBEBC3E7A6F8D5848EB2A08CBFE",
            "AF9D146D246A9B27067891302BF0424943F3CED2F9B3C509B9A2EE942893D065",
            policy.Sha256, "01534C05F2AF110A2D566EDC7732882C913C602A9016449AD17BAF75BC4284A6",
            "A55F72DABF44FF7077D2A71937050F13A2C3105D66C677BBDCF65858593765FD");

        async Task<DevelopmentOrderApproval> AuthorityAsync(DevelopmentOrderClaim? existing)
        {
            await PairAcceptanceEntry.RequireHostAsync(hostRepo, hostCommit);
            var baseline = await DevelopmentWorktreeGuard.ObserveOrderBaselineAsync(baselineRepo);
            var observed = await gateway.ObserveOrderAsync(issue, CancellationToken.None);
            var approval = DevelopmentOrderApproval.Observe(observed, profile, policy);
            var markers = observed.Comments.Where(c => c.AuthorId == profile.OwnerId && c.AuthorLogin == profile.OwnerLogin
                && c.Body.Contains("HaMi-Acceptance-Host", StringComparison.Ordinal)).ToArray();
            OrderCheck.Require(approval.Binding.IssueNumber == issue && approval.Binding.IssueId == expectedIssueId
                && approval.Binding.Revision == 1
                && approval.Binding.OrderHash == planHash && approval.Order.ImportsAcceptedCalculator
                && approval.EffectiveLimits == policy.Defaults
                && (existing is null || existing.Binding == approval.Binding)
                && markers.Length == 1 && markers[0].CreatedAt == markers[0].UpdatedAt
                && markers[0].CreatedAt >= approval.Comment.CreatedAt
                && markers[0].Body == $"HaMi-Acceptance-Host: v1 {hostCommit} {planHash}", "ORDER_CORRECTION_AUTHORITY");
            baseline.RequireBinding(approval.Binding);
            return approval;
        }

        _ = await AuthorityAsync(null);
        string apiKey = RuntimeSettings.GetApiKey() ?? throw new InvalidOperationException("Acceptance model credential missing.");
        OrderCheck.Require(!string.IsNullOrWhiteSpace(apiKey), "ORDER_CORRECTION_CREDENTIAL");
        string workspace = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HaMiPairAcceptance" + issue.ToString(CultureInfo.InvariantCulture) + "-" + jobId);
        DevelopmentIsolatedRunner.ValidateStoragePaths(hostRepo, baselineRepo, workspace);
        var store = DevelopmentJobStateRoot.Open(hostRepo, workspace);
        using var owner = store.AcquireOrder(issue);
        OrderCheck.Require(first ? owner.CurrentOrder is null : owner.CurrentOrder?.JobId == jobId, "ORDER_CORRECTION_CLAIM");
        PairAcceptanceProfile.Load(PairAcceptanceProfile.SuccessorIssueNumber).RequirePriorAbandonment(store);
        var source = store.RequireFailedPairHandover();
        store.RequireAcceptanceBackendIdle(issue);
        var initialApproval = await AuthorityAsync(owner.CurrentOrder);
        if (first)
            owner.ClaimOrder(jobId, initialApproval);
        string root = DevelopmentJobStateRoot.PreparePairAcceptanceWorkspace(jobId, first, issue);
        OrderCheck.Require(root == workspace, "ORDER_CORRECTION_WORKSPACE");
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Claim missing.");
        PairAcceptanceEntry.RequireHostBinding(root, claim, hostCommit, first);
        var archive = owner.RequireArchivedOrder();
        string results = Path.Combine(root, "results");
        if (first)
            Directory.CreateDirectory(results);
        OrderCheck.Require(Directory.Exists(results) && new DirectoryInfo(results).LinkTarget is null
            && (File.GetAttributes(results) & FileAttributes.ReparsePoint) == 0, "ORDER_CORRECTION_RESULTS");
        var initialBaseline = await DevelopmentWorktreeGuard.ObserveOrderBaselineAsync(baselineRepo, claim.Binding);

        using var host = await OrderJournalHost.OpenAsync(owner, first);
        try
        {
            var actor = host.System.ActorOf(Props.Create(() => new BridgeActor(claim, archive, archive.EffectiveLimits,
                policy, owner, false, false, false, root, null, baselineRepo, CancellationToken.None, source,
                initialBaseline, true, false, autonomous)), "bridge");
            async Task<BridgeState> AskAsync(object command)
            {
                Task<BridgeState> pending = actor.Ask<BridgeState>(command, Deadline, CancellationToken.None);
                await host.Guard.AwaitAsync(pending);
                return await pending;
            }

            var current = await AskAsync(new ReadState());
            host.Guard.RequireObserved();
            Console.WriteLine(FormattableString.Invariant($"CORRECTION_HOST_READY: issue={issue}; job={jobId}; stage={current.Stage}"));
            OrderCheck.Require(first ? current.Stage == 0 : current.Stage != 0, "ORDER_CORRECTION_START");
            if (first)
                current = await AskAsync(new Advance(DevelopmentOrderOperationLedger.EncodeStart(
                    new(1, claim.ArchiveHash, DateTime.UtcNow.Ticks))));

            async Task<DevelopmentOrderApproval> CurrentAuthorityAsync()
            {
                _ = DevelopmentJobStateRoot.PreparePairAcceptanceWorkspace(jobId, false, issue);
                PairAcceptanceEntry.RequireHostBinding(root, claim, hostCommit, false);
                store.RequireAcceptanceBackendIdle(issue);
                var actual = store.RequireFailedPairHandover();
                OrderCheck.Require(actual.DispositionHash == source.DispositionHash
                    && actual.CalculatorSource.Span.SequenceEqual(source.CalculatorSource.Span), "ORDER_CORRECTION_SOURCE");
                return await AuthorityAsync(claim);
            }

            DevelopmentOrderOperationLedger View(DevelopmentOrderOperationLedger? ledger) =>
                ledger ?? throw new InvalidOperationException("Correction history missing.");

            async Task AdmitAsync(OrderOperationReservation request, object command, byte[]? manifest = null)
            {
                var decision = DevelopmentOrderAdmission.Decide(claim, current.Ledger, request,
                    ImportedPairVerification.RequiredAfter(request.Step, request.Kind));
                if (manifest is not null && decision.Ledger.Pending is not null)
                    owner.StoreOrderSnapshotManifest(request, manifest);
                current = await AskAsync(command);
                DevelopmentOrderAdmission.RequireAcknowledged(claim, decision, current.Ledger);
                OrderCheck.Require(current.Ledger.Pending == request, "ORDER_CORRECTION_BUDGET_STOP");
            }

            async Task<ImportedGuestVerificationContext> GuestContextAsync(string step)
            {
                var origin = View(current.FormatterInputState);
                var context = new OrderImportedModelContext(current.Ledger.ImportedS01
                    ?? throw new InvalidOperationException("Import missing."), source, autonomous,
                    origin.KnownFormatterFailure is { } failure
                        ? new OrderFormatterCorrection(origin.LatestCandidate
                            ?? throw new InvalidOperationException("First candidate missing."), failure) : null);
                var baseline = await DevelopmentWorktreeGuard.ObserveOrderBaselineAsync(baselineRepo, claim.Binding);
                var model = View(current.FormatterModel);
                if (step == "S02")
                    return new(origin, model, context, baseline);
                var formatter = View(current.FormatterGuest);
                var outcome = formatter.LatestGuestOutcome ?? throw new InvalidOperationException("Formatter guest missing.");
                var observed = await DevelopmentSandboxRunner.RequireProtectedGuestAsync(owner, outcome, CancellationToken.None);
                return new(origin, model, context, baseline, formatter, View(current.PairAcceptance), observed);
            }

            async Task RunGuestAsync(string step)
            {
                await CurrentAuthorityAsync();
                var context = await GuestContextAsync(step);
                var files = context.Prepare(owner, step);
                string stageName = step == "S02" ? "formatter-verification" : "final-verification";
                if (autonomous)
                    stageName += "-" + (current.Ledger.Sequence + 1).ToString(CultureInfo.InvariantCulture);
                string stage = Path.Combine(root, stageName);
                OrderCheck.Require(!Directory.Exists(stage) && !File.Exists(stage)
                    && new DirectoryInfo(stage).LinkTarget is null, "ORDER_CORRECTION_STAGE_EXISTS");
                Directory.CreateDirectory(stage);
                foreach (var file in files)
                {
                    OrderCheck.Require(Path.GetFileName(file.Key) == file.Key, "ORDER_CORRECTION_STAGE_FILE");
                    using var stream = new FileStream(Path.Combine(stage, file.Key), FileMode.CreateNew,
                        FileAccess.Write, FileShare.None);
                    stream.Write(file.Value);
                    stream.Flush(flushToDisk: true);
                }

                var request = ImportedPairVerification.ProposeGuest(claim, current.Ledger, files, step, DateTime.UtcNow.Ticks);
                await AdmitAsync(request, new AdmitPair(request), DevelopmentOrderSnapshot.CaptureBytes(files, "Demo.csproj"));
                await CurrentAuthorityAsync();
                var result = await DevelopmentSandboxRunner.RunImportedReservedAsync(baselineRepo, stage, results, owner,
                    context, current.Ledger, request, (phase, sandbox, elapsed, exit) =>
                        Console.WriteLine(FormattableString.Invariant($"CORRECTION_GUEST_PHASE: {phase}; {sandbox}; elapsedMs={elapsed}; exit={exit}")),
                    CancellationToken.None);
                if (result is GuestRunFailed failed)
                {
                    Console.WriteLine($"CORRECTION_GUEST_FAILED: step={step}; kind={failed.Failure.Kind}; report={failed.Failure.ReportHash}");
                    if (step == "S02")
                    {
                        var candidate = current.Ledger.LatestCandidate ?? throw new InvalidOperationException("Candidate missing.");
                        var known = OrderKnownFormatterFailure.FromProtected(owner, candidate, failed.Failure);
                        var expectedFailure = current.Ledger.CompleteKnownFormatterFailure(claim, known);
                        current = await AskAsync(new RecordFormatterFailure(failed.Failure));
                        OrderCheck.Require(current.Ledger == expectedFailure, "ORDER_KNOWN_FAILURE_ACK");
                        Console.WriteLine("CORRECTION_KNOWN_FAILURE: " + known.Feedback);
                        return;
                    }
                }
                var guest = ReservedGuestResults.RequireSuccess(result);
                var expected = current.Ledger.CompleteGuest(guest);
                current = await AskAsync(step == "S02" ? (object)new RecordFormatterGuest(guest) : new RecordIntegrationGuest(guest));
                OrderCheck.Require(current.Ledger == expected, "ORDER_CORRECTION_GUEST_ACK");
            }

            // Only a freshly acknowledged reservation in this process can
            // dispatch. Unknown pending effects always stop; no blind retry.
            while (true)
            {
                await CurrentAuthorityAsync();
                var action = DevelopmentOrderWorkflow.Select(claim, current.Ledger);
                switch (action)
                {
                    case OrderWorkflowAction.ImportCalculator:
                        string hash = owner.StoreImportedCalculator(source);
                        current = await AskAsync(new ImportCalculator(hash, DateTime.UtcNow.Ticks));
                        Console.WriteLine($"CORRECTION_IMPORTED_S01: job={jobId}; evidence={hash}; charged=0");
                        break;
                    case OrderWorkflowAction.GenerateFormatter:
                    case OrderWorkflowAction.CorrectFormatter:
                        {
                            var approval = await CurrentAuthorityAsync();
                            bool repairing = action == OrderWorkflowAction.CorrectFormatter;
                            var correction = repairing ? new OrderFormatterCorrection(current.Ledger.LatestCandidate
                                ?? throw new InvalidOperationException("First candidate missing."), current.Ledger.KnownFormatterFailure
                                ?? throw new InvalidOperationException("First failure missing.")) : null;
                            OrderCheck.Require(!repairing || autonomous, "ORDER_CORRECTION_PROFILE");
                            var context = new OrderImportedModelContext(current.Ledger.ImportedS01
                                ?? throw new InvalidOperationException("Import missing."), source, autonomous, correction);
                            long now = DateTime.UtcNow.Ticks;
                            var assignment = CorrectionAssignment(claim, current.Ledger, now);
                            OrderAgentProfile[] catalog = [new(assignment.Agent, true, ["csharp"])];
                            DevelopmentOrderHandover.ValidateAssignment(approval, Guid.ParseExact(jobId, "N"), assignment, catalog);
                            var request = current.Ledger.Propose(jobId, "S02", "model", 90, now,
                                OrderOperationAgentBinding.FromAssignment(assignment));
                            await AdmitAsync(request, new AdmitFormatter(request));
                            await CurrentAuthorityAsync();
                            var baseline = await DevelopmentWorktreeGuard.ObserveOrderBaselineAsync(baselineRepo, claim.Binding);
                            var generated = repairing
                                ? await DevelopmentOrderModelDispatch.RunImportedS02CorrectionAsync(owner, current.Ledger, request,
                                    approval, assignment, catalog, context, baseline.Formatter, apiKey, CancellationToken.None)
                                : await DevelopmentOrderModelDispatch.RunImportedS02Async(owner, current.Ledger, request,
                                    approval, assignment, catalog, context, baseline.Formatter, apiKey, CancellationToken.None);
                            if (generated.Candidate is { } candidate)
                                current = await AskAsync(new RecordFormatter(DevelopmentOrderOperationLedger.EncodeCandidate(candidate)));
                            current = await AskAsync(new RecordFormatter(DevelopmentOrderOperationLedger.EncodeCompletion(generated.Completion)));
                            break;
                        }
                    case OrderWorkflowAction.VerifyFormatter:
                        await RunGuestAsync("S02");
                        break;
                    case OrderWorkflowAction.AcceptFormatter:
                        current = await AskAsync(new AcceptFormatter());
                        break;
                    case OrderWorkflowAction.VerifyIntegration:
                        await RunGuestAsync("FINAL");
                        break;
                    case OrderWorkflowAction.AcceptOrder:
                        current = await AskAsync(new AcceptOrder());
                        break;
                    case OrderWorkflowAction.InspectCompletedOrder:
                        current = await AskAsync(new ReadState());
                        owner.ValidateOrderJournalFiles();
                        host.Guard.RequireObserved();
                        Console.WriteLine(FormattableString.Invariant(
                            $"CORRECTION_TERMINAL: job={jobId}; sequence={current.Ledger.Sequence}; models={current.Ledger.Models}; guests={current.Ledger.Guests}; charged={current.Ledger.ReservedSeconds}; historicalCharged={source.Disposition.ReservedSeconds}"));
                        return 0;
                    default:
                        Console.WriteLine(FormattableString.Invariant(
                            $"CORRECTION_STOPPED: job={jobId}; action={action}; sequence={current.Ledger.Sequence}; models={current.Ledger.Models}; guests={current.Ledger.Guests}; charged={current.Ledger.ReservedSeconds}"));
                        throw new InvalidOperationException("Correction stopped: " + action);
                }
            }
        }
        finally
        {
            await host.StopAsync();
        }
    }
}
