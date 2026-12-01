using System.Reflection;
using HaMi.Agentic.Cli.Features.Development;
using HaMi.Agentic.Cli.Runtime;

// Explicit test-executable entry only. It is not a production CLI command.
// The human must approve both the exact successor order and the exact host
// revision after CI/build and exclusive local backend preflight.
internal static class PairAcceptanceEntry
{
    internal static async Task RequireHostAsync(string hostRepository, string hostCommit)
    {
        OrderCheck.Require(OperatingSystem.IsWindows() && OrderCheck.Commit(hostCommit), "ACCEPTANCE_HOST_COMMIT");
        string repo = Path.GetFullPath(hostRepository);
        for (DirectoryInfo? directory = new(repo); directory is not null; directory = directory.Parent)
            OrderCheck.Require(directory.Exists && directory.LinkTarget is null
                && (directory.Attributes & FileAttributes.ReparsePoint) == 0, "ACCEPTANCE_HOST_LINK");
        await DevelopmentIssueWorkflow.VerifyOriginAsync(repo);
        string root = (await DevelopmentWorktreeGuard.GitAsync(repo, "--no-replace-objects",
            "rev-parse", "--show-toplevel")).Trim();
        string actual = (await DevelopmentWorktreeGuard.GitAsync(repo, "--no-replace-objects",
            "rev-parse", "--verify", "HEAD")).Trim();
        string status = await DevelopmentWorktreeGuard.GitAsync(repo, "--no-optional-locks", "-c",
            "core.fsmonitor=false", "status", "--porcelain=v1", "-z", "--untracked-files=all", "--ignore-submodules=none");
        string tracked = await DevelopmentWorktreeGuard.GitAsync(repo, "ls-files", "-v", "-z");
        OrderCheck.Require(string.Equals(Path.GetFullPath(root), repo, StringComparison.OrdinalIgnoreCase)
            && actual == hostCommit && status.Length == 0 && tracked.Length > 0 && tracked.EndsWith('\0')
            && tracked.Split('\0')[..^1].All(item => item.StartsWith("H ", StringComparison.Ordinal)),
            "ACCEPTANCE_HOST_CHECKOUT");
        string output = Path.Combine(repo, "tests", "HaMi.Agentic.JobState.Probe", "bin", "Release", "net11.0");
        for (DirectoryInfo? directory = new(output); directory is not null; directory = directory.Parent)
            OrderCheck.Require(directory.Exists && directory.LinkTarget is null
                && (directory.Attributes & FileAttributes.ReparsePoint) == 0, "ACCEPTANCE_HOST_LINK");
        foreach (Assembly assembly in new[] { typeof(PairAcceptanceEntry).Assembly, typeof(DevelopmentAiGenerator).Assembly })
        {
            OrderCheck.Require(string.Equals(Path.GetDirectoryName(assembly.Location), output,
                    StringComparison.OrdinalIgnoreCase)
                && File.Exists(assembly.Location) && (File.GetAttributes(assembly.Location) & FileAttributes.ReparsePoint) == 0,
                "ACCEPTANCE_HOST_ASSEMBLY");
        }
        // This verifies the checked-out revision and expected Release
        // assembly location, not a cryptographic attestation of the binary.
        // The operator must build the reviewed clean revision before release.
    }

    // Immutable host metadata only, never a second workflow checkpoint.
    // Reentry must not switch to a different host even if another valid
    // current issue decision names that revision.
    internal static void RequireHostBinding(string root, DevelopmentOrderClaim claim, string hostCommit, bool create)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Pair acceptance is restricted to HaMi11.");
        OrderCheck.Require(OrderCheck.Commit(hostCommit), "ACCEPTANCE_HOST_COMMIT");
        string path = Path.Combine(root, "host-binding.json");
        byte[] expected = OrderStorageJson.Encode(new
        {
            Version = 1,
            claim.JobId,
            claim.ArchiveHash,
            claim.Binding.OrderHash,
            HostCommit = hostCommit
        }, DevelopmentJobState.MaxBytes);
        if (create)
        {
            using var stream = DevelopmentJobStateRoot.CreateWindowsPrivateFile(path, FileOptions.WriteThrough);
            stream.Write(expected);
            stream.Flush(flushToDisk: true);
        }
        byte[] actual = DevelopmentJobEvidence.ReadBoundedFile(path, DevelopmentJobState.MaxBytes);
        OrderCheck.Require(actual.AsSpan().SequenceEqual(expected), "ACCEPTANCE_HOST_BINDING");
    }

    internal static async Task<int> InspectHandoverAsync(string hostRepository, string hostCommit)
    {
        hostRepository = Path.GetFullPath(hostRepository);
        await RequireHostAsync(hostRepository, hostCommit);
        var store = DevelopmentJobStateRoot.Open(hostRepository, null);
        var handover = store.RequireFailedPairHandover();
        var disposition = handover.Disposition;
        Console.WriteLine(FormattableString.Invariant(
            $"ACCEPTANCE_PAIR_HANDOVER_VERIFIED: issue=74; job={disposition.JobId}; archive={disposition.ArchiveHash}; evidence={disposition.EvidenceHash}; disposition={handover.DispositionHash}; calculator={disposition.CalculatorHash}; bytes={handover.CalculatorSource.Length}; charged={disposition.ReservedSeconds}; approval={disposition.Approval.Id}"));
        return 0;
    }

    // Explicit HaMi11-only storage proof with real historical bytes and a
    // disposable synthetic successor. Never writes the account order registry.
    internal static async Task<int> TestImportStorageAsync(string hostRepository, string baselineRepository, string hostCommit,
        bool knownFailure = false, bool autonomous = false, bool abortCorrection = false)
    {
        OrderCheck.Require(!autonomous || knownFailure, "ORDER_AUTONOMOUS_FIXTURE_MODE");
        OrderCheck.Require(!abortCorrection || autonomous, "ORDER_AUTONOMOUS_FIXTURE_ABORT_MODE");
        hostRepository = Path.GetFullPath(hostRepository);
        await RequireHostAsync(hostRepository, hostCommit);
        var accountStore = DevelopmentJobStateRoot.Open(hostRepository, null);
        var source = accountStore.RequireFailedPairHandover();
        string sample = File.ReadAllText(Path.Combine(hostRepository, "samples", "DevelopmentOrder", "pair-order.json"));
        var plan = DevelopmentOrderTests.CorrectionFixture(sample);
        const int fixtureIssue = FailedPairImport.AutonomousFixtureIssue;
        const string fixtureTitle = "[Synthetic] Historical calculator import storage only";
        plan["issueNumber"] = fixtureIssue;
        plan["title"] = fixtureTitle;
        if (autonomous)
        {
            plan["limits"]!["modelCalls"] = 2;
            plan["limits"]!["sandboxRuns"] = 3;
            plan["limits"]!["elapsedSeconds"] = 1800;
            plan["steps"]![1]!["maxModelCalls"] = 2;
            plan["steps"]![1]!["maxSandboxRuns"] = 2;
        }
        byte[] body = System.Text.Encoding.UTF8.GetBytes(
            "\x60\x60\x60hami-order-json\n" + plan.ToJsonString() + "\n\x60\x60\x60\n");
        var order = DevelopmentOrder.ParseIssueBody(body);
        var policy = autonomous ? FailedPairImport.ReviewedAutonomousPolicy() : DevelopmentOrderTests.CorrectionPolicy();
        var profile = new OrderReviewedProfile(GitHubIssueGateway.Repository, 55017501, "Snahdul",
            FailedPairImport.BaselineCommit,
            "5D9C0D4C46FB32F599FE7099108AC32D5383CEBEBC3E7A6F8D5848EB2A08CBFE",
            "AF9D146D246A9B27067891302BF0424943F3CED2F9B3C509B9A2EE942893D065",
            policy.Sha256, "01534C05F2AF110A2D566EDC7732882C913C602A9016449AD17BAF75BC4284A6",
            "A55F72DABF44FF7077D2A71937050F13A2C3105D66C677BBDCF65858593765FD");
        // Synthetic authority exists ONLY inside the private temporary fixture.
        var time = DateTimeOffset.UtcNow;
        var comment = new OrderCommentObservation(1, profile.OwnerId, profile.OwnerLogin,
            $"HaMi-Order-Approval: v1 1 {order.Sha256} {profile.BaseCommit}", time, time);
        var observed = new OrderIssueObservation(profile.Repository, fixtureIssue, fixtureIssue, fixtureTitle,
            profile.OwnerId, profile.OwnerLogin, true, true, body, time, true, [comment]);
        var approval = DevelopmentOrderApproval.Observe(observed, profile, policy);
        // The reviewed baseline is a separate local four-file repository,
        // not an object in the host repository. Reuse its exact-byte gate.
        baselineRepository = Path.GetFullPath(baselineRepository);
        OrderCheck.Require(!string.Equals(hostRepository, baselineRepository, StringComparison.OrdinalIgnoreCase),
            "ORDER_IMPORTED_BASELINE_SEPARATE");
        var baseline = await DevelopmentWorktreeGuard.ObserveOrderBaselineAsync(baselineRepository, approval.Binding);
        string tree = (await DevelopmentWorktreeGuard.GitAsync(baselineRepository, "--no-replace-objects",
            "rev-parse", FailedPairImport.BaselineCommit + "^{tree}")).Trim();
        OrderCheck.Require(tree == "211f8e007c5d76b1a09d665a2e364345d16d9f34", "ORDER_IMPORTED_BASELINE_TREE");
        Console.WriteLine("PASS: reviewed isolated baseline commit, tree and four exact byte hashes.");
        string root = Path.Combine(Path.GetTempPath(), "hami-job-probe-" + Guid.NewGuid().ToString("N"));
        var store = DevelopmentJobStateRoot.OpenOrderProbeFixture(root, create: true);
        try
        {
            string job = Guid.NewGuid().ToString("N");
            string evidenceHash;
            string evidencePath;
            DevelopmentOrderOperationLedger journaled;
            using (var owner = store.AcquireOrder(fixtureIssue))
            {
                owner.ClaimOrder(job, approval);
                using (var host = await OrderJournalHost.OpenAsync(owner, first: true))
                {
                    evidencePath = host.Database + FailedPairImport.Suffix;
                    (evidenceHash, journaled) = await PersistenceBridgeProbe.RecordImportFixtureAsync(
                        host, owner, root, source, approval, baseline, baselineRepository, knownFailure, abortCorrection);
                    Reject(() => owner.StoreImportedCalculator(source));
                    await host.StopAsync();
                }
            }

            // New store and lease; no reuse of the prior in-memory import.
            store = DevelopmentJobStateRoot.OpenOrderProbeFixture(root, create: false);
            using (var owner = store.AcquireOrder(fixtureIssue))
            {
                var rereadSource = accountStore.RequireFailedPairHandover();
                var imported = owner.RequireImportedCalculator(evidenceHash, rereadSource);
                OrderCheck.Require(imported.SuccessorJob == job
                    && imported.SourceJob == FailedPairDisposition.HistoricalJob
                    && imported.HistoricalCharge == FailedPairDisposition.HistoricalCharge
                    && imported.Calculator.AsSpan().SequenceEqual(rereadSource.CalculatorSource.Span),
                    "ORDER_IMPORTED_PREDECESSOR_FIXTURE");
                Reject(() => owner.RequireImportedCalculator(new string('0', 64), rereadSource));
                Reject(() => owner.RequireImportedCalculator(evidenceHash,
                    rereadSource with { CalculatorSource = new byte[390] }));
                using var host = await OrderJournalHost.OpenAsync(owner, first: false);
                await PersistenceBridgeProbe.ReplayImportFixtureAsync(host, owner, root, rereadSource,
                    journaled, evidencePath, baseline, knownFailure);
                await host.StopAsync();
                Reject(() => owner.RequireImportedCalculator(evidenceHash, rereadSource));
            }

            Console.WriteLine("PASS: real historical S01 persisted in isolated synthetic successor; reopened lease readback, duplicate and tamper rejection; no external dispatch.");
            Console.WriteLine(autonomous
                ? abortCorrection
                    ? "PASS: correction provider abort survives reopened Akka journal and lease; sequence 3, 600 s charged, no redispatch."
                    : "PASS: autonomous correction plus FINAL survives reopened Akka journal and lease; sequence 5, 1440 s charged; original failure retained."
                : knownFailure
                    ? "PASS: S02 known failure Akka replay, sequence 2, 510 s charged, FINAL reserve retained, no external dispatch; tampered evidence rejected."
                    : "PASS: imported S01, offline S02 model and two controlled guest receipts; terminal Akka replay, sequence 3, 930 s charged, no external dispatch; tampered evidence rejected.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        return 0;

        static void Reject(Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { return; }
            throw new InvalidOperationException("Invalid import storage operation accepted.");
        }
    }

    internal static async Task<int> RunAsync(string[] args)
    {
        bool first = args[0] == "pair-acceptance-74-start";
        OrderCheck.Require(first || args[0] == "pair-acceptance-74-resume", "ACCEPTANCE_HISTORICAL_ONLY");
        string hostRepository = Path.GetFullPath(args[1]);
        string baselineRepository = Path.GetFullPath(args[2]);
        string hostCommit = args[3];
        await RequireHostAsync(hostRepository, hostCommit);
        string jobId = first ? Guid.NewGuid().ToString("N") : args[4];
        OrderCheck.Require(jobId.Length == 32 && jobId.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'),
            "ACCEPTANCE_JOB_ID");
        using var gateway = new GitHubIssueGateway();
        var profile = PairAcceptanceProfile.Load(PairAcceptanceProfile.SuccessorIssueNumber);
        // No claim, local journal or guest before current authenticated
        // authority and exact reviewed baseline have been checked.
        _ = await profile.ObserveApprovalAsync(baselineRepository, gateway, null, hostCommit, CancellationToken.None);
        string? apiKey = RuntimeSettings.GetApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Acceptance model credential missing.");
        string workspace = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HaMiPairAcceptance74-" + jobId);
        DevelopmentIsolatedRunner.ValidateStoragePaths(hostRepository, baselineRepository, workspace);
        var store = DevelopmentJobStateRoot.Open(hostRepository, workspace);
        using var owner = store.AcquireOrder(profile.Number);
        OrderCheck.Require(first ? owner.CurrentOrder is null : owner.CurrentOrder?.JobId == jobId,
            "ACCEPTANCE_EXISTING_CLAIM");
        profile.RequirePriorAbandonment(store);
        store.RequireAcceptanceBackendIdle(profile.Number);
        var approval = await profile.ObserveApprovalAsync(baselineRepository, gateway, owner.CurrentOrder,
            hostCommit, CancellationToken.None);
        if (first)
            owner.ClaimOrder(jobId, approval);
        string root = DevelopmentJobStateRoot.PreparePairAcceptanceWorkspace(jobId, first, profile.Number);
        OrderCheck.Require(root == workspace, "ACCEPTANCE_WORKSPACE_IDENTITY");
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Acceptance claim missing.");
        RequireHostBinding(root, claim, hostCommit, create: first);
        return await PersistenceBridgeProbe.RunPairAcceptanceAsync(hostRepository, hostCommit, baselineRepository,
            root, store, owner, gateway, apiKey, first, CancellationToken.None);
    }
}
