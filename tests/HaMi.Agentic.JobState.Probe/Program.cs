using System.Diagnostics;
using System.Reflection;
using HaMi.Agentic.Cli.Features.Development;
using HaMi.Agentic.Verification;

internal static class Program
{
    private const int Issue = 62;
    private const string Prefix = "hami-job-probe-";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);

    private static byte[] ReadIssue86Asset(string path, string expected)
    {
        byte[] bytes = DevelopmentJobEvidence.ReadBoundedFile(path, 32 * 1024);
        OrderCheck.Require(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) == expected,
            "ORDER86_BOOTSTRAP_ASSET_HASH");
        return bytes;
    }

    private static async Task<int> Main(string[] args)
    {
        // Temporary one-shot operator invocation, not the approved order runtime.
        if (args.Length == 3 && args[0] == "issue86-s01-generate" && args[2] == "OWNER-APPROVED-ONE-MODEL-CALL")
        {
            string root = Path.GetFullPath(args[1]);
            string snapshot = Path.Combine(root, "snapshot");
            byte[] task = ReadIssue86Asset(Path.Combine(root, "OrderStepDependencies.task.txt"),
                "0F2BFC8EEA6574D1CB15BE2DDDE43054A8EE49498EFDA588253036AF65A33F87");
            _ = ReadIssue86Asset(Path.Combine(snapshot, "Program.cs"),
                "23B17395DF16657BD007387BB99F4E632C4589B1E0EB382E5CCFD4542819D450");
            _ = ReadIssue86Asset(Path.Combine(snapshot, "Demo.csproj"),
                "02A4A5427978876A0DDF169C5E02EC2FAF8CA07D6E769D5561FF225DFE3613B9");
            string destination = Path.Combine(snapshot, "OrderStepDependencies.cs");
            OrderCheck.Require(!File.Exists(destination) && Directory.GetFiles(snapshot).Length == 2
                && Directory.GetDirectories(snapshot).Length == 0, "ORDER86_BOOTSTRAP_SCOPE");
            string key = HaMi.Agentic.Cli.Runtime.RuntimeSettings.GetApiKey()
                ?? throw new InvalidOperationException("ORDER86_BOOTSTRAP_CREDENTIAL");
            // Refuse a second dispatch under this local preparation, even after unknown outcome.
            using (var marker = new FileStream(Path.Combine(root, "dispatch.started"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                marker.Flush(flushToDisk: true);
            }
            using var client = DevelopmentAiGenerator.CreateReservedClient(key);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            string source = await new DevelopmentAiGenerator(client, OrderStatusAuthority.Model)
                .GenerateIssue86BootstrapAsync(new System.Text.UTF8Encoding(false, true).GetString(task), deadline.Token);
            byte[] bytes = new System.Text.UTF8Encoding(false, true).GetBytes(source);
            OrderCheck.Require(bytes.Length <= OrderCandidateCheckpoint.MaxBytes, "ORDER86_BOOTSTRAP_SOURCE_SIZE");
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            Console.WriteLine($"ORDER86_CANDIDATE: bytes={bytes.Length}; sha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))}");
            return 0;
        }

        if (args.Length == 3 && args[0] == "issue86-s01-correct" && args[2] == "OWNER-APPROVED-ONE-CORRECTION")
        {
            string root = Path.GetFullPath(args[1]);
            string original = Path.Combine(root, "snapshot");
            string target = Path.Combine(root, "correction-snapshot");
            var encoding = new System.Text.UTF8Encoding(false, true);
            byte[] task = ReadIssue86Asset(Path.Combine(root, "OrderStepDependencies.task.txt"),
                "0F2BFC8EEA6574D1CB15BE2DDDE43054A8EE49498EFDA588253036AF65A33F87");
            byte[] failed = ReadIssue86Asset(Path.Combine(original, "OrderStepDependencies.cs"),
                "3941B402B1A7361326A6F7DD6B789C5E4682FBB12A62E086B60C1929D6E92790");
            byte[] checks = ReadIssue86Asset(Path.Combine(original, "Program.cs"),
                "23B17395DF16657BD007387BB99F4E632C4589B1E0EB382E5CCFD4542819D450");
            byte[] project = ReadIssue86Asset(Path.Combine(original, "Demo.csproj"),
                "02A4A5427978876A0DDF169C5E02EC2FAF8CA07D6E769D5561FF225DFE3613B9");
            OrderCheck.Require(!Directory.Exists(target) && File.Exists(Path.Combine(root, "dispatch.started")), "ORDER86_CORRECTION_SCOPE");
            string key = HaMi.Agentic.Cli.Runtime.RuntimeSettings.GetApiKey()
                ?? throw new InvalidOperationException("ORDER86_BOOTSTRAP_CREDENTIAL");
            using (var marker = new FileStream(Path.Combine(root, "correction.dispatch.started"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                marker.Flush(flushToDisk: true);
            }
            using var client = DevelopmentAiGenerator.CreateReservedClient(key);
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
            string source;
            Console.CancelKeyPress += cancel;
            try
            {
                source = await new DevelopmentAiGenerator(client, OrderStatusAuthority.Model)
                    .CorrectIssue86BootstrapAsync(encoding.GetString(task), encoding.GetString(failed),
                        "Independent check failed: duplicate output across steps", cancellation.Token);
            }
            finally { Console.CancelKeyPress -= cancel; }
            byte[] bytes = encoding.GetBytes(source);
            OrderCheck.Require(bytes.Length <= OrderCandidateCheckpoint.MaxBytes, "ORDER86_BOOTSTRAP_SOURCE_SIZE");
            Directory.CreateDirectory(target);
            foreach (var item in new (string Name, byte[] Bytes)[]
                { ("Demo.csproj", project), ("Program.cs", checks), ("OrderStepDependencies.cs", bytes) })
            {
                using var output = new FileStream(Path.Combine(target, item.Name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                output.Write(item.Bytes);
                output.Flush(flushToDisk: true);
            }
            Console.WriteLine($"ORDER86_CORRECTED: bytes={bytes.Length}; sha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))}");
            return 0;
        }

        if (args.Length == 5 && args[0] == "issue86-s02-mini" && args[4] == "OWNER-APPROVED-S02-MINI")
        {
            string root = Path.GetFullPath(args[1]);
            OrderCheck.Require(args[2] is "5" or "6", "ORDER86_S02_ATTEMPT");
            string attempt = args[2];
            var encoding = new System.Text.UTF8Encoding(false, true);
            string request = Path.Combine(root, "request-" + attempt + ".json");
            byte[] requestBytes = File.ReadAllBytes(request);
            OrderCheck.Require(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(requestBytes)) == args[3],
                "ORDER86_S02_REQUEST_HASH");
            using var json = System.Text.Json.JsonDocument.Parse(requestBytes);
            var data = json.RootElement;
            string? prior = data.GetProperty("previousRegion").GetString();
            string? diagnostic = data.GetProperty("diagnostic").GetString();
            OrderCheck.Require(attempt == "1" ? prior is null && diagnostic is null
                : !string.IsNullOrWhiteSpace(prior) && !string.IsNullOrWhiteSpace(diagnostic)
                    && File.Exists(Path.Combine(root, "dispatch-1.started")) && File.Exists(Path.Combine(root, "dispatch-2.started")) && File.Exists(Path.Combine(root, "dispatch-3.started")) && File.Exists(Path.Combine(root, "dispatch-4.started")) && (attempt == "5" || File.Exists(Path.Combine(root, "confirmed-failure-5.txt"))), "ORDER86_S02_REQUEST");
            string key = HaMi.Agentic.Cli.Runtime.RuntimeSettings.GetApiKey()
                ?? throw new InvalidOperationException("ORDER86_BOOTSTRAP_CREDENTIAL");
            using (var marker = new FileStream(Path.Combine(root, "dispatch-" + attempt + ".started"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { marker.Flush(flushToDisk: true); }
            using var client = DevelopmentAiGenerator.CreateReservedClient(key);
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
            Console.CancelKeyPress += cancel;
            string region;
            try
            {
                region = await new DevelopmentAiGenerator(client, "gpt-5.4-mini").GenerateIssue86S02Async(
                    data.GetProperty("task").GetString()!, data.GetProperty("context").GetString()!, prior, diagnostic, cancellation.Token);
            }
            finally { Console.CancelKeyPress -= cancel; }
            byte[] bytes = encoding.GetBytes(region);
            OrderCheck.Require(bytes.Length > 0 && bytes.Length <= OrderCandidateCheckpoint.MaxBytes, "ORDER86_S02_REGION_SIZE");
            using (var output = new FileStream(Path.Combine(root, "region-" + attempt + ".cs.txt"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { output.Write(bytes); output.Flush(flushToDisk: true); }
            Console.WriteLine($"ORDER86_S02_GENERATED: attempt={attempt}; bytes={bytes.Length}; sha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))}");
            return 0;
        }

        if (args.Length == 3 && args[0] == "execution-status-registry-check")
            return await PersistenceBridgeProbe.VerifyStatusRegistryAsync(args[1], args[2]);

        if (args.Length == 4 && args[0] == "autonomous-terminal-inspect")
            return await PersistenceBridgeProbe.InspectCompletedAutonomousAsync(args[1], args[2], args[3]);

        if (args.Length == 4 && args[0] == "execution-status-profile")
        {
            await PersistenceBridgeProbe.InspectStatusProfileAsync(Path.GetFullPath(args[1]), args[2], Path.GetFullPath(args[3]));
            return 0;
        }

        if (args.Length == 2 && args[0] == "execution-status-continuation-marker")
        {
            OrderCheck.Require(OrderCheck.Commit(args[1]) && args[1] != OrderStatusContinuationGrant.LivePreviousHost,
                "ORDER_STATUS_CONTINUATION_HOST");
            // Preview only; the native host still requires an authentic owner comment.
            var preview = OrderStatusContinuationGrant.Reviewed(args[1], new(0, 0, "", "", default, default));
            Console.WriteLine(preview.Marker(OrderStatusContinuationGrant.LivePlan));
            return 0;
        }

        if (args.Length == 6 && args[0] == "execution-status-start"
            || args.Length == 7 && args[0] is "execution-status-resume" or "execution-status-continue")
            return await PersistenceBridgeProbe.RunStatusAcceptanceAsync(args);

        if (args.Length == 2 && args[0] is "execution-status-execution-self-test" or "execution-status-correction-self-test")
        {
            await PersistenceBridgeProbe.SelfTestStatusExecutionAsync(Path.GetFullPath(args[1]),
                correction: args[0] == "execution-status-correction-self-test");
            return 0;
        }

        if (args.Length == 2 && args[0] == "execution-status-verifier-self-test")
        {
            await OrderStatusVerifierTests.SelfTestAsync(Path.GetFullPath(args[1]));
            return 0;
        }

        if (args.Length == 2 && args[0] == "execution-status-selection-journal-self-test")
        {
            await PersistenceBridgeProbe.SelfTestStatusSelectionJournalAsync(Path.GetFullPath(args[1]));
            return 0;
        }

        if (args.Length == 2 && args[0] == "execution-status-authority-self-test")
        {
            await OrderStatusAuthorityTests.SelfTestAsync(Path.GetFullPath(args[1]));
            return 0;
        }

        if (args.Length == 2 && args[0] == "execution-status-specialist-self-test")
        {
            await OrderStatusSpecialistTests.SelfTestAsync(Path.GetFullPath(args[1]));
            return 0;
        }

        if (args.Length == 2 && args[0] == "execution-status-contract-self-test")
        {
            OrderStatusContractTests.SelfTest(Path.GetFullPath(args[1]));
            return 0;
        }

        if (args.Length == 1 && args[0] == "agent-selection-pair-self-test")
        {
            await PersistenceBridgeProbe.SelfTestSelectionPairAsync();
            return 0;
        }

        if (args.Length == 2 && args[0] == "agent-selection-journal-self-test")
        {
            await PersistenceBridgeProbe.SelfTestSelectionJournalAsync(Path.GetFullPath(args[1]));
            return 0;
        }

        if (args.Length == 2 && args[0] == "agent-selection-ledger-self-test")
        {
            OrderSelectionLedgerTests.SelfTest(Path.GetFullPath(args[1]));
            return 0;
        }

        if (args.Length == 2 && args[0] == "agent-selection-self-test")
        {
            await OrderAgentSelectionTests.SelfTestAsync(Path.GetFullPath(args[1]));
            return 0;
        }

        if (args.Length == 4 && args[0] == "pair-acceptance-74-start"
            || args.Length == 5 && args[0] == "pair-acceptance-74-resume")
            return await PairAcceptanceEntry.RunAsync(args);

        if (args.Length == 3 && args[0] == "pair-acceptance-74-handover")
            return await PairAcceptanceEntry.InspectHandoverAsync(args[1], args[2]);

        if (args.Length == 6 && args[0] is "pair-correction-start" or "autonomous-correction-start"
            || args.Length == 7 && args[0] is "pair-correction-resume" or "autonomous-correction-resume")
            return await PersistenceBridgeProbe.RunImportedAcceptanceAsync(args);

        if (args.Length == 4 && args[0] is "pair-acceptance-74-import-self-test" or "pair-acceptance-74-import-failure-self-test")
            return await PairAcceptanceEntry.TestImportStorageAsync(args[1], args[2], args[3],
                knownFailure: args[0] == "pair-acceptance-74-import-failure-self-test");

        if (args.Length == 4 && args[0] is "autonomous-correction-journal-success" or "autonomous-correction-journal-abort")
            return await PairAcceptanceEntry.TestImportStorageAsync(args[1], args[2], args[3], true, true,
                args[0] == "autonomous-correction-journal-abort");

        // Inspect only the historical, interrupted Issue #73 acceptance.
        if (args.Length == 5 && args[0] is "pair-acceptance-73-inspect" or "pair-acceptance-73-abandon")
            return await PersistenceBridgeProbe.InspectInterruptedPairAsync(args[1], args[2], args[3], args[4],
                abandon: args[0] == "pair-acceptance-73-abandon");

        if (args.Length == 5 && args[0] is "pair-acceptance-74-inspect" or "pair-acceptance-74-abandon")
            return await PersistenceBridgeProbe.InspectFailedFormatterAsync(args[1], args[2], args[3], args[4],
                abandon: args[0] == "pair-acceptance-74-abandon");

        if (args.Length == 5 && args[0] is "pair-correction-inspect" or "pair-correction-terminate")
            return await PersistenceBridgeProbe.InspectFailedCorrectionAsync(args[1], args[2], args[3], args[4],
                terminate: args[0] == "pair-correction-terminate");

        if (args.Length == 3 && args[0] == "pair-correction-registry-check")
            return await PersistenceBridgeProbe.VerifyCorrectionRegistryAsync(args[1], args[2]);

        if (args.Length == 2 && args[0] == "autonomous-correction-plan-check")
        {
            var order = DevelopmentOrder.ParseIssueBody(File.ReadAllBytes(args[1]));
            var policy = FailedPairImport.ReviewedAutonomousPolicy();
            OrderCheck.Require(order.Sha256 == FailedPairImport.AutonomousLivePlanHash
                && order.Document.GetProperty("issueNumber").GetInt32() == FailedPairImport.AutonomousLiveIssue
                && policy.Resolve(order) == policy.Defaults, "ORDER_AUTONOMOUS_LIVE_PLAN");
            // The same valid JSON with changed whitespace is not the reviewed plan.
            var altered = DevelopmentOrder.ParseIssueBody(System.Text.Encoding.UTF8.GetBytes(
                "\x60\x60\x60hami-order-json\n" + order.Plan + " \n\x60\x60\x60\n"));
            OrderCheck.Require(altered.Sha256 != order.Sha256, "ORDER_AUTONOMOUS_LIVE_PLAN_MUTATION");
            Reject(() => policy.Resolve(altered));
            Console.WriteLine("PASS: pinned #80 plan and autonomous budget; changed plan rejected; no claim or dispatch.");
            return 0;
        }

        if (args.Length == 1 && args[0] == "autonomous-correction-model-self-test")
        {
            AutonomousCorrectionModelProbe.Run();
            await DevelopmentAiGenerator.SelfTestS02CorrectionAsync();
            return 0;
        }

        if (args.Length == 1 && args[0] == "autonomous-correction-budget-self-test")
        {
            AutonomousCorrectionBudgetProbe.Run();
            return 0;
        }

        if (args.Length == 1 && args[0] == "pair-acceptance-profile-self-test")
        {
            PairAcceptanceProfile.SelfTest();
            return 0;
        }

        if (args.Length == 1 && args[0] == "reserved-guest-result-self-test")
        {
            await PersistenceBridgeProbe.TestLiveGuestCaptureAsync(Prefix);
            return 0;
        }

        if (args.Length == 1 && args[0] == "order-abandonment-self-test")
        {
            await PersistenceBridgeProbe.SelfTestAbandonmentAsync();
            return 0;
        }

        // Focused offline preflight: real SDK over in-memory HTTP fixtures only.
        if (args.Length == 1 && args[0] == "reserved-model-response-self-test")
        {
            await DevelopmentAiGenerator.SelfTestS01Async();
            await DevelopmentAiGenerator.SelfTestS02Async();
            return 0;
        }

        // Explicit operator acceptance only. The default CI probe stays
        // entirely offline and never accesses the real account state root.
        if (args.Length == 5 && args[0] == "host-check")
        {
            string repo = Path.GetFullPath(args[1]);
            string results = Path.GetFullPath(args[2]);
            string[] runIds = args[3..];
            if (runIds.Any(id => !DevelopmentPublicationPolicy.IsSha(id, 32)
                || id != id.ToLowerInvariant())
                || runIds[0][..12] == runIds[1][..12])
                throw new InvalidOperationException("Two distinct historical sandbox identities required.");

            await DevelopmentIssueWorkflow.VerifyOriginAsync(repo);
            DevelopmentIsolatedRunner.ValidateStoragePaths(repo,
                Path.Combine(repo, "samples", "RetryBudget"), results);
            _ = DevelopmentJobStateRoot.Open(repo, results);
            Console.WriteLine("PASS: actual private account recovery root validated.");
            foreach (string id in runIds)
            {
                await DevelopmentSandboxRunner.RequireRemovedAsync(id);
                Console.WriteLine("PASS: read-only absence check hami-code-" + id[..12]);
            }
            Console.WriteLine("PASS: HaMi11 recovery host prerequisites; no claim, model, guest or GitHub write.");
            return 0;
        }

        if (args.Length == 2 && args[0] is "transport-parent" or "transport-leaf")
        {
            string root = args[1];
            string name = Path.GetFileName(root);
            if (!name.StartsWith(Prefix, StringComparison.Ordinal)
                || !Guid.TryParseExact(name[Prefix.Length..], "N", out _)
                || Path.Combine(Path.GetTempPath(), name) != root || !Directory.Exists(root))
                throw new InvalidOperationException("Transport probe root rejected.");

            if (args[0] == "transport-leaf")
            {
                Console.WriteLine("TRANSPORT_LEAF_READY");
                Console.Out.Flush();
                await Task.Delay(Timeout.InfiniteTimeSpan);
                return 1;
            }

            using var leaf = Start("transport-leaf", root);
            try
            {
                if (await leaf.StandardOutput.ReadLineAsync().WaitAsync(Deadline) != "TRANSPORT_LEAF_READY"
                    || leaf.HasExited)
                    throw new InvalidOperationException("Transport leaf did not become ready.");
                Console.WriteLine("TRANSPORT_READY:" + leaf.Id);
                Console.Out.Flush();
                await Task.Delay(Timeout.InfiniteTimeSpan);
                return 1;
            }
            finally
            {
                if (!leaf.HasExited)
                    leaf.Kill(entireProcessTree: true);
                await leaf.WaitForExitAsync().WaitAsync(Deadline);
            }
        }

        if (args.Length == 2 && args[0] is "backend-hold" or "backend-probe")
        {
            var backendStore = DevelopmentJobStateRoot.OpenOrderProbeFixture(args[1], create: false);
            FileStream backend;
            try { backend = backendStore.AcquireSandboxBackend(); }
            catch (IOException) when (args[0] == "backend-probe")
            {
                Console.WriteLine("BUSY");
                return 0;
            }
            using (backend)
            {
                Console.WriteLine("BACKEND_ACQUIRED");
                Console.Out.Flush();
                if (args[0] == "backend-probe")
                    return 0;
                await Task.Delay(Timeout.InfiniteTimeSpan);
                return 1;
            }
        }

        if (args.Length == 2 && args[0] is "hold" or "probe" or "bridge-hold" or "bridge-unknown" or "bridge-resume" or "bridge-blocked" or "bridge-failed" or "bridge-retry" or "bridge-guest" or "bridge-guest-resume" or "bridge-guest-unknown" or "bridge-guest-blocked" or "bridge-guest-orphan" or "bridge-guest-orphan-resume" or "bridge-probe"
            or "bridge-model-receipt" or "bridge-model-orphan" or "bridge-model-checkpoint"
            or "bridge-model-generated" or "bridge-model-rejected" or "bridge-model-rejected-orphan"
            or "bridge-model-resume-blocked" or "bridge-model-resume-generated" or "bridge-model-resume-rejected"
            or "bridge-soft-stop" or "bridge-soft-resume" or "bridge-model-accepted" or "bridge-model-resume-accepted"
            or "bridge-model-verified" or "bridge-model-resume-verified"
            or "bridge-model-resume-formatter-receipt" or "bridge-model-resume-formatter-orphan"
            or "bridge-model-resume-formatter-checkpoint" or "bridge-model-resume-formatter-rejected"
            or "bridge-model-resume-formatter-rejected-orphan"
            or "bridge-model-resume-formatter-budget-hard" or "bridge-model-resume-formatter-budget-soft"
            or "bridge-model-resume-formatter-budget-hard-generated"
            or "bridge-model-continuous" or "bridge-model-resume-continuous"
            or "bridge-model-pair-stop-s01-model" or "bridge-model-pair-stop-s01-guest"
            or "bridge-model-resume-pair-stop-s01-model" or "bridge-model-resume-pair-stop-s01-guest"
            or "bridge-model-resume-pair-stop-s02-guest" or "bridge-model-resume-pair-stop-final"
            or "bridge-model-resume-final-pre-dispatch" or "bridge-model-resume-final-wrong-output"
            or "bridge-model-resume-final-orphan")
        {
            string root = args[1];
            string name = Path.GetFileName(root);
            if (!name.StartsWith(Prefix, StringComparison.Ordinal)
                || !Guid.TryParseExact(name[Prefix.Length..], "N", out _)
                || Path.Combine(Path.GetTempPath(), name) != root)
                throw new InvalidOperationException("Probe root rejected.");
            var store = new DevelopmentJobStateStore(root);
            if (args[0].StartsWith("bridge-", StringComparison.Ordinal))
            {
                var orderStore = DevelopmentJobStateRoot.OpenOrderProbeFixture(root, create: false);
                DevelopmentJobStateStore.Lease owner;
                try { owner = orderStore.AcquireOrder(PersistenceBridgeProbe.Issue); }
                catch (IOException) when (args[0] == "bridge-probe")
                {
                    Console.WriteLine("BUSY");
                    return 0;
                }
                using (owner)
                {
                    if (args[0] == "bridge-probe")
                    {
                        Console.WriteLine(owner.CurrentOrder is null ? "ACQUIRED:none" : "ACQUIRED:order");
                        return 0;
                    }
                    if (args[0] is "bridge-hold" or "bridge-unknown" or "bridge-failed" or "bridge-guest"
                        or "bridge-guest-unknown" or "bridge-guest-orphan"
                        or "bridge-model-receipt" or "bridge-model-orphan" or "bridge-model-checkpoint"
                        or "bridge-model-generated" or "bridge-model-rejected" or "bridge-model-rejected-orphan"
                        or "bridge-soft-stop" or "bridge-model-accepted" or "bridge-model-verified"
                        or "bridge-model-pair-stop-s01-model" or "bridge-model-pair-stop-s01-guest" or "bridge-model-continuous")
                        owner.ClaimOrder(Guid.NewGuid().ToString("N"), args[0] is "bridge-model-accepted" or "bridge-model-verified"
                            or "bridge-model-pair-stop-s01-model" or "bridge-model-pair-stop-s01-guest" or "bridge-model-continuous"
                            ? await PersistenceBridgeProbe.CalculatorRecoveryApprovalAsync(root) : PersistenceBridgeProbe.FixtureApproval());
                    _ = owner.RequireArchivedOrder();
                    return await PersistenceBridgeProbe.RunChildAsync(args[0], root, owner);
                }
            }

            if (args[0] == "probe")
            {
                DevelopmentJobStateStore.Lease owner;
                try { owner = store.Acquire(Issue); }
                catch (IOException)
                {
                    Console.WriteLine("BUSY");
                    return 0;
                }
                using (owner)
                    Console.WriteLine("ACQUIRED:" + (owner.Current?.Stage ?? "none"));
                return 0;
            }
            using var held = store.Acquire(Issue);
            held.Claim(Initial(root));
            held.Commit(held.Current!.Start());
            Console.WriteLine("CLAIMED");
            Console.Out.Flush();
            await Task.Delay(Timeout.InfiniteTimeSpan);
            return 1;
        }

        // A separate offline platform-contract pilot, not a full regression
        // or a permission to omit any existing CI gate.
        if (args.Length == 1 && args[0] == "--platform-contract-self-test")
        {
            await RunPlatformContractAsync();
            return 0;
        }

        if (args.Length == 1 && args[0] == "--platform-additional-cases")
        {
            await RunPlatformContractAsync(additionalOnly: true);
            return 0;
        }

        if (args.Length == 1 && args[0] == "--list-groups")
        {
            foreach (string group in ProbeTestPlan.Groups)
                Console.WriteLine(group);
            return 0;
        }

        string? selected = null;
        if (args.Length != 0)
        {
            if (args.Length != 2 || args[0] != "--group"
                || !ProbeTestPlan.Groups.Contains(args[1], StringComparer.Ordinal))
                return 2;
            selected = args[1];
        }

        var elapsed = Stopwatch.StartNew();
        Console.WriteLine("PROBE_START: " + (selected ?? "full"));
        if (ProbeTestPlan.Includes(selected, ProbeTestPlan.ProfileContract))
        {
            await ProbeTestPlan.RunGroupAsync(ProbeTestPlan.ProfileContract, () =>
            {
                PairAcceptanceProfile.SelfTest();
                return Task.CompletedTask;
            });
        }
        if (ProbeTestPlan.Includes(selected, ProbeTestPlan.BudgetRules))
        {
            await ProbeTestPlan.RunGroupAsync(ProbeTestPlan.BudgetRules, () =>
            {
                AutonomousCorrectionBudgetProbe.Run();
                return Task.CompletedTask;
            });
        }
        if (ProbeTestPlan.Includes(selected, ProbeTestPlan.ApplicationStatus))
        {
            await ProbeTestPlan.RunGroupAsync(ProbeTestPlan.ApplicationStatus, () =>
            {
                StatusProjectionChecks.Verify();
                StatusFormatterChecks.Verify();
                Console.WriteLine("PASS: actual execution-status projection and formatter satisfy the reviewed application checks.");
                return Task.CompletedTask;
            });
        }
        if (ProbeTestPlan.Includes(selected, ProbeTestPlan.Profile))
            await ProbeTestPlan.RunGroupAsync(ProbeTestPlan.Profile, PersistenceBridgeProbe.SelfTestAbandonmentAsync);
        if (ProbeTestPlan.Includes(selected, ProbeTestPlan.SelectionJournal))
            await ProbeTestPlan.RunGroupAsync(ProbeTestPlan.SelectionJournal, () =>
                PersistenceBridgeProbe.SelfTestSelectionJournalAsync());
        if (ProbeTestPlan.Includes(selected, ProbeTestPlan.SelectionPair))
            await ProbeTestPlan.RunGroupAsync(ProbeTestPlan.SelectionPair, () =>
                PersistenceBridgeProbe.SelfTestSelectionPairAsync());
        if (ProbeTestPlan.Includes(selected, ProbeTestPlan.StatusAuthority))
            await ProbeTestPlan.RunGroupAsync(ProbeTestPlan.StatusAuthority, () =>
                OrderStatusAuthorityTests.SelfTestAsync(Directory.GetCurrentDirectory()));
        if (ProbeTestPlan.Includes(selected, ProbeTestPlan.StatusJournal))
            await ProbeTestPlan.RunGroupAsync(ProbeTestPlan.StatusJournal, () =>
                PersistenceBridgeProbe.SelfTestStatusSelectionJournalAsync(Directory.GetCurrentDirectory()));
        if (ProbeTestPlan.Includes(selected, ProbeTestPlan.StatusVerifier))
            await ProbeTestPlan.RunGroupAsync(ProbeTestPlan.StatusVerifier, () =>
                OrderStatusVerifierTests.SelfTestAsync(Directory.GetCurrentDirectory()));
        if (ProbeTestPlan.Includes(selected, ProbeTestPlan.StatusExecution))
            await ProbeTestPlan.RunGroupAsync(ProbeTestPlan.StatusExecution, () =>
                PersistenceBridgeProbe.SelfTestStatusExecutionAsync(Directory.GetCurrentDirectory()));
        if (ProbeTestPlan.Includes(selected, ProbeTestPlan.StatusCorrection))
            await ProbeTestPlan.RunGroupAsync(ProbeTestPlan.StatusCorrection, () =>
                PersistenceBridgeProbe.SelfTestStatusExecutionAsync(Directory.GetCurrentDirectory(), correction: true));
        if (ProbeTestPlan.Includes(selected, ProbeTestPlan.Ownership))
            await ProbeTestPlan.RunGroupAsync(ProbeTestPlan.Ownership, RunOwnershipAsync);
        if (selected is null or ProbeTestPlan.ModelDispatch or ProbeTestPlan.GuestCapture
            or ProbeTestPlan.JournalCore or ProbeTestPlan.JournalModel or ProbeTestPlan.JournalFormatter
            or ProbeTestPlan.JournalFinal or ProbeTestPlan.JournalAdmission or ProbeTestPlan.JournalEfficiency)
            await PersistenceBridgeProbe.RunAsync(Prefix, Start,
                (root, expected) => ExpectProbeAsync(root, expected, "bridge-probe"), selected);
        Console.WriteLine(FormattableString.Invariant($"PROBE_PASS: {selected ?? "full"}; elapsedMs={elapsed.ElapsedMilliseconds}"));
        return 0;
    }

    private static async Task RunPlatformContractAsync(bool additionalOnly = false)
    {
        string platform = OperatingSystem.IsWindows() ? "windows"
            : OperatingSystem.IsLinux() ? "linux"
            : throw new PlatformNotSupportedException("Platform contract requires Windows or Linux.");
        var total = Stopwatch.StartNew();
        Console.WriteLine((additionalOnly ? "PLATFORM_ADDITIONAL_START: " : "PLATFORM_START: ") + platform);

        await RunCaseAsync("private-storage", () =>
        {
            DevelopmentJobStateRoot.SelfTest();
            return Task.CompletedTask;
        });
        await RunCaseAsync("child-environment", () =>
        {
            TestPlatformChildEnvironment();
            return Task.CompletedTask;
        });
        if (!additionalOnly)
        {
            await RunCaseAsync("ownership-and-process-cleanup", RunOwnershipAsync);
            await RunCaseAsync("native-journal-recovery", () => PersistenceBridgeProbe.RunAsync(
                Prefix, Start, (root, expected) => ExpectProbeAsync(root, expected, "bridge-probe"),
                ProbeTestPlan.JournalCore));
            Console.WriteLine(FormattableString.Invariant($"PLATFORM_PASS: {platform}; elapsedMs={total.ElapsedMilliseconds}; cases=4"));
        }
        else
        {
            Console.WriteLine(FormattableString.Invariant($"PLATFORM_ADDITIONAL_PASS: {platform}; elapsedMs={total.ElapsedMilliseconds}; cases=2"));
        }

        static async Task RunCaseAsync(string name, Func<Task> run)
        {
            Console.WriteLine("PLATFORM_CASE_START: " + name);
            var elapsed = Stopwatch.StartNew();
            await run();
            Console.WriteLine(FormattableString.Invariant($"PLATFORM_CASE_PASS: {name}; elapsedMs={elapsed.ElapsedMilliseconds}"));
        }
    }

    private static void TestPlatformChildEnvironment()
    {
        // Use synthetic values in a non-launched child only. Do not modify the
        // current process environment or inspect real credentials.
        var start = new ProcessStartInfo { UseShellExecute = false };
        start.Environment.Clear();
        start.Environment["PATH"] = "fixture-path";
        start.Environment["SystemRoot"] = "fixture-windows";
        start.Environment["HOME"] = "fixture-linux";
        start.Environment["OPENAI_API_KEY"] = "fixture-secret";
        start.Environment["GITHUB_TOKEN"] = "fixture-secret";
        start.Environment["HAMI_UNREVIEWED_ENV"] = "fixture-secret";

        DevelopmentChildEnvironment.RestrictSandboxProcess(start);
        string platformName = OperatingSystem.IsWindows() ? "SystemRoot" : "HOME";
        string platformValue = OperatingSystem.IsWindows() ? "fixture-windows" : "fixture-linux";
        if (start.Environment.Count != 2
            || !start.Environment.TryGetValue("PATH", out string? path) || path != "fixture-path"
            || !start.Environment.TryGetValue(platformName, out string? value) || value != platformValue)
            throw new InvalidOperationException("Platform child environment allowlist rejected.");
    }

    private static async Task RunOwnershipAsync()
    {
        string fixture = Path.Combine(Path.GetTempPath(), Prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        try
        {
            var store = new DevelopmentJobStateStore(fixture);
            using (var child = Start("hold", fixture))
            {
                try
                {
                    string? ready = await child.StandardOutput.ReadLineAsync().WaitAsync(Deadline);
                    if (ready != "CLAIMED" || child.HasExited)
                        throw new InvalidOperationException("Owner subprocess did not claim.");
                    await ExpectProbeAsync(fixture, "BUSY");
                    Reject(() => store.Acquire(Issue).Dispose());
                }
                finally
                {
                    // Simulate abrupt process termination; no Dispose/cleanup
                    // from the owning process can release the durable claim.
                    if (!child.HasExited)
                        child.Kill(entireProcessTree: true);
                    await child.WaitForExitAsync().WaitAsync(Deadline);
                }
                if (child.ExitCode == 0)
                    throw new InvalidOperationException("Owner process did not terminate abnormally.");
            }

            await ExpectProbeAsync(fixture, "ACQUIRED:executing");
            using (var owner = store.Acquire(Issue))
            {
                if (owner.Current?.Stage != DevelopmentJobState.Executing
                    || owner.Current.Identity.JobId != Initial(fixture).Identity.JobId)
                    throw new InvalidOperationException("Crash lost the original claim.");
                Reject(() => owner.Claim(Initial(fixture)));
                owner.Commit(owner.Current.BlockUnknownExecution());
                await ExpectProbeAsync(fixture, "BUSY");
            }
            await ExpectProbeAsync(fixture, "ACQUIRED:recovery-blocked");
            Console.WriteLine("PASS: cross-process exclusive ownership and abrupt termination retain claim.");
            await RunReservedTransportProbeAsync(fixture);
            await RunBackendLeaseProbeAsync();
        }
        finally
        {
            Directory.Delete(fixture, recursive: true);
        }
    }

    private static async Task RunReservedTransportProbeAsync(string root)
    {
        foreach (bool callerCancellation in new[] { false, true })
        {
            using var parent = Start("transport-parent", root);
            Process? leaf = null;
            try
            {
                const string marker = "TRANSPORT_READY:";
                string? ready = await parent.StandardOutput.ReadLineAsync().WaitAsync(Deadline);
                if (ready is null || !ready.StartsWith(marker, StringComparison.Ordinal)
                    || !int.TryParse(ready[marker.Length..], out int pid) || pid <= 0 || pid == parent.Id
                    || pid == Environment.ProcessId || parent.HasExited)
                    throw new InvalidOperationException("Transport parent did not become ready.");
                leaf = Process.GetProcessById(pid);
                if (NoLongerExecuting(leaf))
                    throw new InvalidOperationException("Transport leaf exited before cancellation.");

                using var caller = new CancellationTokenSource();
                using var safety = new DevelopmentOrderSafetyWindow(TimeSpan.FromSeconds(10));
                TimeSpan phaseLimit = callerCancellation ? Deadline : TimeSpan.FromMilliseconds(250);
                Task<DevelopmentSandboxRunner.SandboxProcess> operation =
                    DevelopmentSandboxRunner.ObserveReservedProcessForProbeAsync(parent, phaseLimit, caller.Token, safety);
                if (callerCancellation)
                    caller.Cancel();

                bool expected = false;
                try { _ = await operation.WaitAsync(Deadline); }
                catch (OperationCanceledException ex) when (callerCancellation && ex.CancellationToken == caller.Token)
                { expected = true; }
                catch (TimeoutException ex) when (!callerCancellation && ex.Message == "sbx operation timed out: offline-probe")
                { expected = true; }
                if (!expected || !parent.HasExited || parent.ExitCode == 0)
                    throw new InvalidOperationException("Reserved transport did not terminate with the expected outcome.");
                // The cleanup token remains independent of the cancelled
                // business token, and uses the already-started safety window.
                safety.Check();
                if (safety.Token.IsCancellationRequested)
                    throw new InvalidOperationException("Safety token inherited business cancellation.");

                // A killed Linux grandchild can briefly remain as a zombie
                // until the OS reaps it. A zombie cannot execute instructions.
                var observation = Stopwatch.StartNew();
                while (!NoLongerExecuting(leaf) && observation.Elapsed < TimeSpan.FromSeconds(5))
                    await Task.Delay(25);
                if (!NoLongerExecuting(leaf))
                    throw new InvalidOperationException("Controlled transport descendant still executing.");
                Console.WriteLine("PASS: reserved transport " + (callerCancellation ? "caller cancellation" : "phase timer")
                    + " terminated the controlled process and descendant.");
            }
            finally
            {
                // A failing regression must not leave the controlled fixture
                // running. This fallback does not count towards test success.
                try
                {
                    if (!parent.HasExited)
                        parent.Kill(entireProcessTree: true);
                    await parent.WaitForExitAsync().WaitAsync(Deadline);
                    if (leaf is not null && !NoLongerExecuting(leaf))
                    {
                        leaf.Kill(entireProcessTree: true);
                        var fallback = Stopwatch.StartNew();
                        while (!NoLongerExecuting(leaf) && fallback.Elapsed < Deadline)
                            await Task.Delay(25);
                        if (!NoLongerExecuting(leaf))
                            throw new InvalidOperationException("Transport fixture cleanup failed.");
                    }
                }
                finally
                {
                    leaf?.Dispose();
                }
            }
        }

        // Exercise the real safety timer as well as deterministic clock
        // exhaustion in the existing reserved runner self-tests.
        using var window = new DevelopmentOrderSafetyWindow(TimeSpan.FromSeconds(1));
        CancellationToken safetyToken = window.Token;
        bool expired = false;
        try { await Task.Delay(Timeout.InfiniteTimeSpan, safetyToken).WaitAsync(Deadline); }
        catch (OperationCanceledException ex) when (ex.CancellationToken == safetyToken) { expired = true; }
        if (!expired || !safetyToken.IsCancellationRequested)
            throw new InvalidOperationException("Safety timer did not cancel.");
        try
        {
            window.Check();
            throw new InvalidOperationException("Expired safety window restarted.");
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            Console.WriteLine("PASS: real safety timer cancels without restarting its window.");
        }
    }

    private static bool NoLongerExecuting(Process process)
    {
        if (process.HasExited)
            return true;
        if (!OperatingSystem.IsLinux())
            return false;
        try
        {
            string stat = File.ReadAllText("/proc/" + process.Id + "/stat");
            int nameEnd = stat.LastIndexOf(')');
            return nameEnd >= 0 && stat.Length > nameEnd + 2 && stat[nameEnd + 2] is 'Z' or 'X';
        }
        catch (FileNotFoundException) { return process.HasExited; }
        catch (DirectoryNotFoundException) { return process.HasExited; }
    }

    private static async Task RunBackendLeaseProbeAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), Prefix + Guid.NewGuid().ToString("N"));
        var store = DevelopmentJobStateRoot.OpenOrderProbeFixture(root, create: true);
        try
        {
            string path = Path.Combine(root, "sandbox-backend.lock");
            using (var child = Start("backend-hold", root))
            {
                try
                {
                    if (await child.StandardOutput.ReadLineAsync().WaitAsync(Deadline) != "BACKEND_ACQUIRED"
                        || child.HasExited)
                        throw new InvalidOperationException("Backend owner did not acquire.");
                    await ExpectProbeAsync(root, "BUSY", "backend-probe");
                    Reject(() => store.AcquireSandboxBackend().Dispose());
                    if (!File.Exists(path))
                        throw new InvalidOperationException("Backend lock missing.");
                }
                finally
                {
                    if (!child.HasExited)
                        child.Kill(entireProcessTree: true);
                    await child.WaitForExitAsync().WaitAsync(Deadline);
                }
                if (child.ExitCode == 0)
                    throw new InvalidOperationException("Backend owner did not terminate abnormally.");
            }

            // Do not unlink the lock to recover. The OS releases the handle.
            if (!File.Exists(path))
                throw new InvalidOperationException("Backend lock lost after crash.");
            await ExpectProbeAsync(root, "BACKEND_ACQUIRED", "backend-probe");
            using (var backend = store.AcquireSandboxBackend())
            {
                await ExpectProbeAsync(root, "BUSY", "backend-probe");
            }
            await ExpectProbeAsync(root, "BACKEND_ACQUIRED", "backend-probe");
            store.RequireAcceptanceBackendIdle(PairAcceptanceProfile.IssueNumber);
            using (var competing = store.Acquire(Issue))
            {
                competing.Claim(Initial(root));
                competing.Commit(competing.Current!.Start());
                Reject(() => store.RequireAcceptanceBackendIdle(PairAcceptanceProfile.IssueNumber));
                competing.Commit(competing.Current!.BlockUnknownExecution());
                Reject(() => store.RequireAcceptanceBackendIdle(PairAcceptanceProfile.IssueNumber));
            }
            File.WriteAllText(path, "unexpected");
            Reject(() => store.AcquireSandboxBackend().Dispose());
            Reject(() => new DevelopmentJobStateStore(root).AcquireSandboxBackend().Dispose());
            Console.WriteLine("PASS: private account-wide sandbox backend lease excludes cooperating processes and releases on process kill without unlink.");
            Console.WriteLine("PASS: isolated acceptance registry gate rejects executing and unknown competing issue claims.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static DevelopmentJobState Initial(string root)
    {
        string hash = new('A', 64);
        return DevelopmentJobState.Create(new DevelopmentJobIdentity(new string('a', 32),
            GitHubIssueGateway.Repository, Issue, new string('b', 40),
            hash, hash, hash, hash, Path.Combine(root, "results"),
            "offline-scripted", 2, DevelopmentJobState.PublicationLimit,
            "production-retry-budget", "main", true, false, false));
    }

    private static Process Start(string mode, string root)
    {
        string executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("Test process executable unavailable.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        // The dedicated test executable is not part of production CLI dispatch.
        // Preserve only host runtime location hints needed to launch a child.
        var runtime = start.Environment.Where(x => x.Key is
            "DOTNET_ROOT" or "DOTNET_ROOT_X64" or "DOTNET_ROOT_ARM64" or "DOTNET_ROOT(x86)")
            .ToArray();
        DevelopmentChildEnvironment.RestrictSandboxProcess(start);
        foreach (var item in runtime)
            start.Environment[item.Key] = item.Value;
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add(mode);
        start.ArgumentList.Add(root);
        return Process.Start(start) ?? throw new InvalidOperationException("Probe launch failed.");
    }

    private static async Task ExpectProbeAsync(string root, string expected, string mode = "probe")
    {
        using var child = Start(mode, root);
        Task<string> stdout = child.StandardOutput.ReadToEndAsync();
        Task<string> stderr = child.StandardError.ReadToEndAsync();
        try
        {
            await child.WaitForExitAsync().WaitAsync(Deadline);
            if (child.ExitCode != 0 || (await stdout).Trim() != expected
                || (await stderr).Length != 0)
                throw new InvalidOperationException("Cross-process ownership outcome differs: " + expected);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync().WaitAsync(Deadline);
            }
        }
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (IOException) { return; }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Conflicting owner or claim was accepted.");
    }
}
