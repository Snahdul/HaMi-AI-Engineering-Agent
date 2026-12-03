using System.Globalization;
using System.Text.Json;

namespace HaMi.Agentic.Cli.Features.Development;

// The caller must provide a host-controlled private local root. Do not expose
// this constructor as a CLI path override. Production root/ACL policy is a
// separate integration gate; this primitive is also used by offline fixtures.
internal sealed class DevelopmentJobStateStore(string trustedRoot,
    Action<string, bool>? validatePrivateEntry = null,
    Action<string>? validateNativeRollback = null)
{
    private readonly string root = ValidateRoot(trustedRoot);

    internal Lease Acquire(int issue) => AcquireCore(issue, orderClaim: false);

    internal Lease AcquireOrder(int issue) => AcquireCore(issue, orderClaim: true);

    internal Lease AcquireContractOrder(string jobId,
        DevelopmentOrderApproval.AuthorizedContractObservation authorization, bool create)
    {
        JsonElement plan = authorization.Approval.Order.Document;
        OrderCheck.Require(plan.GetProperty("repository").GetString() == GitHubIssueGateway.Repository,
            "ORDER_CONTRACT_STORAGE_REPOSITORY");
        return AcquireCore(plan.GetProperty("issueNumber").GetInt32(), orderClaim: true,
            contract: new(jobId, authorization, create));
    }

    internal sealed record ContractAcquisition(string JobId,
        DevelopmentOrderApproval.AuthorizedContractObservation Authorization, bool Create);

    // One account-scoped coordinator for cooperating reserved runners, not
    // a daemon-wide security boundary. Do not select a lock by job or path.
    internal FileStream AcquireSandboxBackend() =>
        AcquireSandboxBackendCore(root, validatePrivateEntry);

    private static FileStream AcquireSandboxBackendCore(string root, Action<string, bool>? validatePrivateEntry)
    {
        if (validatePrivateEntry is null)
            throw new InvalidOperationException("Private sandbox backend lease required.");
        _ = ValidateRoot(root);
        validatePrivateEntry(root, true);
        string path = Path.Combine(root, "sandbox-backend.lock");
        bool exists = RegularFileExists(path);
        if (exists)
            validatePrivateEntry(path, false);

        FileStream handle;
        if (!exists && OperatingSystem.IsWindows())
            handle = DevelopmentJobStateRoot.CreateWindowsPrivateFile(path, FileOptions.None);
        else
        {
            var options = new FileStreamOptions
            {
                Mode = exists ? FileMode.Open : FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None
            };
            if (!exists && !OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            handle = new FileStream(path, options);
        }

        try
        {
            _ = RegularFileExists(path);
            if (!OperatingSystem.IsWindows())
                validatePrivateEntry(path, false);
            if (handle.Length != 0)
                throw new InvalidOperationException("Sandbox backend lock contents rejected.");
            // Keep the lock file permanently. Dispose releases the handle;
            // it is never evidence of successful guest cleanup.
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private Lease AcquireCore(int issue, bool orderClaim, ContractAcquisition? contract = null)
    {
        if (issue <= 0)
            throw new InvalidOperationException("Recovery issue identity rejected.");
        _ = ValidateRoot(root);
        validatePrivateEntry?.Invoke(root, true);
        // One canonical repository is supported by this vertical slice.
        // The key deliberately excludes checkout, base, task and results path.
        string prefix = Path.Combine(root, "issue-" + issue.ToString(CultureInfo.InvariantCulture));
        return new Lease(prefix, issue, validatePrivateEntry, orderClaim, validateNativeRollback, contract);
    }

    // Narrow read-only registry gate for the isolated real acceptance.
    // The backend lease excludes cooperating reserved operations while we
    // observe the registry; the operator must exclude V1/direct sbx/other
    // account processes for the entire acceptance window.
    internal void RequireAcceptanceBackendIdle(int ownIssue)
    {
        OrderCheck.Require(ownIssue > 0, "ACCEPTANCE_REGISTRY_ISSUE");
        RequireAcceptanceRegistryIdle(ownIssue);
    }

    internal void RequireCorrectionRegistryIdle() => RequireAcceptanceRegistryIdle(0);

    // Preflight before a claim exists: do not skip any #83 state. No new
    // claim, disposition file, replay or dispatch is performed here.
    internal void RequireStatusRegistryBeforeStart() =>
        RequireAcceptanceRegistryIdle(OrderStatusContract.Issue, skipOwnIssue: false);

    private void RequireAcceptanceRegistryIdle(int ownIssue, bool skipOwnIssue = true)
    {
        using var backend = AcquireSandboxBackend();
        int count = 0;
        var abandoned = new HashSet<int>();
        bool completedAutonomous = false;
        foreach (string path in Directory.EnumerateFileSystemEntries(root))
        {
            OrderCheck.Require(++count <= 8192, "ACCEPTANCE_REGISTRY_SIZE");
            string name = Path.GetFileName(path);
            if (!name.StartsWith("issue-", StringComparison.Ordinal))
                continue;
            int separator = name.IndexOf('.', 6);
            if (separator <= 6 || !int.TryParse(name.AsSpan(6, separator - 6),
                    NumberStyles.None, CultureInfo.InvariantCulture, out int issue)
                || issue <= 0 || name[..separator] != "issue-" + issue.ToString(CultureInfo.InvariantCulture))
                throw new InvalidOperationException("ACCEPTANCE_REGISTRY_ENTRY");
            if (issue == ownIssue && skipOwnIssue)
                continue; // Caller holds the exact issue lease.
            string suffix = name[separator..];
            OrderCheck.Require(RegularFileExists(path), "ACCEPTANCE_REGISTRY_ENTRY");
            validatePrivateEntry!(path, false);
            if (suffix == ".lock")
                continue;
            OrderCheck.Require(issue != ownIssue, "ORDER_STATUS_EXISTING_CLAIM");
            string prefix = Path.Combine(root, "issue-" + issue.ToString(CultureInfo.InvariantCulture));
            // #82 S05.4b: only the exact independently inspected terminal
            // #80 bytes may be treated as settled for successor #83. This
            // is not a general V2 disposition or a dispatch grant.
            if (ownIssue == OrderStatusContract.Issue && issue == FailedPairImport.AutonomousLiveIssue)
            {
                if (!completedAutonomous)
                {
                    string lockPath = prefix + ".lock";
                    OrderCheck.Require(RegularFileExists(lockPath), "ORDER_AUTONOMOUS_TERMINAL_LOCK");
                    validatePrivateEntry!(lockPath, false);
                    using var historical = new FileStream(lockPath, FileMode.Open,
                        FileAccess.ReadWrite, FileShare.None);
                    OrderCheck.Require(historical.Length == 0, "ORDER_AUTONOMOUS_TERMINAL_LOCK");
                    var files = Lease.ReadCompletedAutonomousFiles(prefix, validatePrivateEntry!);
                    RequireReviewedCompletedAutonomous(files);
                    completedAutonomous = true;
                }

                continue;
            }
            bool firstAbandoned = RegularFileExists(prefix + OrderAbandonment.Suffix);
            bool pairAbandoned = RegularFileExists(prefix + FailedPairDisposition.Suffix);
            bool correctionFailed = RegularFileExists(prefix + FailedCorrectionDisposition.Suffix);
            OrderCheck.Require((firstAbandoned ? 1 : 0) + (pairAbandoned ? 1 : 0) + (correctionFailed ? 1 : 0) <= 1,
                "ORDER_ABANDONMENT_CONFLICT");
            if (firstAbandoned || pairAbandoned || correctionFailed)
            {
                if (abandoned.Add(issue))
                {
                    // Backend lock is already held; a busy historical issue
                    // fails closed instead of waiting for its lease.
                    string lockPath = prefix + ".lock";
                    OrderCheck.Require(RegularFileExists(lockPath), "ORDER_ABANDONMENT_LOCK");
                    validatePrivateEntry!(lockPath, false);
                    using var historical = new FileStream(lockPath, FileMode.Open,
                        FileAccess.ReadWrite, FileShare.None);
                    if (firstAbandoned)
                        _ = ReadAbandonedOrder(prefix, issue, validatePrivateEntry!);
                    else if (pairAbandoned)
                        _ = ReadFailedPairDisposition(prefix, issue, validatePrivateEntry!);
                    else
                        _ = ReadFailedCorrectionDisposition(prefix, issue, validatePrivateEntry!);
                }

                continue;
            }

            // Any other V2 claim, legacy marker, incomplete claim or orphan
            // evidence is conservatively blocked; never clear it here.
            OrderCheck.Require(suffix == ".json", "ACCEPTANCE_OTHER_EFFECT_UNKNOWN");
            byte[] bytes = ReadClaimBytes(path);
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
            OrderCheck.Require(document.RootElement.GetProperty("schemaVersion").GetInt32() == DevelopmentJobState.Version,
                "ACCEPTANCE_OTHER_EFFECT_UNKNOWN");
            var state = ParseState(bytes, issue);
            OrderCheck.Require(state.Stage is DevelopmentJobState.Published or DevelopmentJobState.CandidateVerified
                or DevelopmentJobState.Exhausted, "ACCEPTANCE_OTHER_EFFECT_UNKNOWN");
        }
        if (ownIssue is 0 or FailedPairImport.AutonomousLiveIssue or OrderStatusContract.Issue)
            OrderCheck.Require(abandoned.Contains(FailedPairImport.CorrectionIssue), "ORDER_CORRECTION_TERMINAL_MISSING");
        if (ownIssue == OrderStatusContract.Issue)
            OrderCheck.Require(completedAutonomous && abandoned.Contains(FailedPairDisposition.Issue),
                "ORDER_STATUS_PREDECESSOR_TERMINAL_MISSING");
    }

    // Immutable reviewed evidence from #82 comment 7320867361, based on
    // actual terminal replay, independent guest absence and byte equality.
    // No new state is written, and an altered/missing inventory fails closed.
    private static void RequireReviewedCompletedAutonomous(IReadOnlyDictionary<string, byte[]> files)
    {
        OrderCheck.Require(files.Count == 19
            && FailedPairDisposition.HashEvidence(files) == "15CAFEB2AFD1B034D661F2A2303F66EBC1A23D8C78C60F4973B2DA31C61FDAF2"
            && DevelopmentJobState.Hash(files["issue-80.order.db"]) == "991CA55FFDBBC4C1EBEE3763889A03092078C0C57E8C401E2243E17062963B9C",
            "ORDER_AUTONOMOUS_TERMINAL_EVIDENCE");
        var claim = DevelopmentOrderClaim.Parse(files["issue-80.json"], FailedPairImport.AutonomousLiveIssue);
        var archive = DevelopmentOrderArchive.Parse(files["issue-80.order-approval"], claim);
        var policy = FailedPairImport.ReviewedAutonomousPolicy();
        OrderCheck.Require(claim.JobId == "61b2c43039c14d9d9c2dfcdfad6875f9"
            && claim.ArchiveHash == "840C3829D1AE4F0C1321C86F9671749BA7EF3117ADB070F420D76784FBC5291E"
            && FailedPairImport.IsAutonomousLiveBinding(claim.Binding)
            && claim.Binding.OwnerId == 55017501 && claim.Binding.OwnerLogin == "Snahdul"
            && claim.Binding.ApprovalCommentId == 7312023407
            && claim.Binding.PolicyHash == policy.Sha256 && archive.EffectiveLimits == policy.Defaults,
            "ORDER_AUTONOMOUS_TERMINAL_BINDING");
    }

    // A successor must positively prove the exact predecessor disposition,
    // not merely pass a registry scan in which the old claim is absent.
    internal void RequireAbandonedOrder(int issue, string jobId, string archiveHash,
        string journalHash, string dispatchHash)
    {
        OrderCheck.Require(issue > 0, "ORDER_ABANDONMENT_ISSUE");
        using var backend = AcquireSandboxBackend();
        string prefix = Path.Combine(root, "issue-" + issue.ToString(CultureInfo.InvariantCulture));
        string lockPath = prefix + ".lock";
        OrderCheck.Require(RegularFileExists(lockPath), "ORDER_ABANDONMENT_LOCK");
        validatePrivateEntry!(lockPath, false);
        using var historical = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var disposition = ReadAbandonedOrder(prefix, issue, validatePrivateEntry!);
        OrderCheck.Require(disposition.JobId == jobId && disposition.ArchiveHash == archiveHash
            && disposition.JournalHash == journalHash && disposition.DispatchHash == dispatchHash,
            "ORDER_ABANDONMENT_PREDECESSOR");
    }

    // Positive predecessor gate for the bounded #74 handover. Never acquire
    // an executable order lease or open the historical journal read/write.
    internal FailedPairHandover RequireFailedPairHandover()
    {
        if (validatePrivateEntry is null)
            throw new InvalidOperationException("Private order storage policy required.");
        _ = ValidateRoot(root);
        validatePrivateEntry(root, true);
        string prefix = Path.Combine(root, "issue-74");
        string lockPath = prefix + ".lock";
        OrderCheck.Require(RegularFileExists(lockPath)
            && RegularFileExists(Path.Combine(root, "sandbox-backend.lock")),
            "ORDER_PAIR_HANDOVER_LOCK");
        using var backend = AcquireSandboxBackend();
        validatePrivateEntry(lockPath, false);
        using var historical = new FileStream(lockPath, FileMode.Open,
            FileAccess.ReadWrite, FileShare.None);
        OrderCheck.Require(historical.Length == 0, "ORDER_PAIR_HANDOVER_LOCK");
        var disposition = ReadFailedPairDisposition(prefix, FailedPairDisposition.Issue,
            validatePrivateEntry, out var files, out byte[] receipt);
        disposition.RequireHandoverIdentity();
        OrderCheck.Require(DevelopmentJobState.Hash(receipt) == FailedPairDisposition.HistoricalDisposition,
            "ORDER_PAIR_HANDOVER_RECEIPT_HASH");
        byte[] source = files["issue-74.order.db.candidate-1"];
        disposition.RequireHandoverCalculator(source);
        return new FailedPairHandover(disposition, DevelopmentJobState.Hash(receipt), source);
    }

    // Locate the original issue through the private registry only. The
    // scan is not authorization: acquire the canonical issue lock and
    // re-read the selected state under that lock before using it.
    internal Lease AcquireJob(string jobId)
    {
        if (!DevelopmentPublicationPolicy.IsSha(jobId, 32)
            || jobId != jobId.ToLowerInvariant())
            throw new InvalidOperationException("Recovery job ID rejected.");
        _ = ValidateRoot(root);
        validatePrivateEntry?.Invoke(root, true);
        int? selected = null;
        int count = 0;
        foreach (string path in Directory.EnumerateFiles(root, "issue-*.json"))
        {
            if (++count > 1024)
                throw new InvalidOperationException("Recovery registry scan limit exceeded.");
            string name = Path.GetFileNameWithoutExtension(path);
            if (!int.TryParse(name.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out int issue)
                || issue <= 0 || name != "issue-" + issue.ToString(CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Recovery registry entry name rejected.");
            if (!RegularFileExists(path))
                throw new InvalidOperationException("Recovery registry entry disappeared.");
            validatePrivateEntry?.Invoke(path, false);
            byte[] bytes = ReadClaimBytes(path);
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
            int version = document.RootElement.GetProperty("schemaVersion").GetInt32();
            if (version == ContractOrderClaim.Version)
            {
                var claim = OrderStorageJson.Decode<ContractOrderClaim>(bytes, DevelopmentJobState.MaxBytes);
                OrderCheck.Require(claim.IssueNumber == issue && claim.Repository == GitHubIssueGateway.Repository,
                    "ORDER_CONTRACT_CLAIM_BINDING");
                if (claim.JobId == jobId)
                    throw new InvalidOperationException("Contract order requires contract recovery.");
                continue;
            }

            if (version == DevelopmentOrderClaim.Version)
            {
                DevelopmentOrderClaim order = DevelopmentOrderClaim.Parse(bytes, issue);
                if (order.JobId == jobId)
                    throw new InvalidOperationException("Mehrschrittauftrag requires order recovery, not V1 recovery.");
                continue;
            }
            var state = ParseState(bytes, issue);
            if (state.Identity.JobId != jobId)
                continue;
            if (selected is not null)
                throw new InvalidOperationException("Ambiguous recovery job identity.");
            selected = issue;
        }
        if (selected is null)
            throw new InvalidOperationException("Recovery job not found.");
        var owner = Acquire(selected.Value);
        if (owner.Current?.Identity.JobId == jobId)
            return owner;
        owner.Dispose();
        throw new InvalidOperationException("Recovery job identity changed during acquisition.");
    }

    private static DevelopmentJobState ReadState(string path, int issue) => ParseState(ReadClaimBytes(path), issue);

    private static byte[] ReadClaimBytes(string path)
    {
        // Atomic replacement can occur while scanning other issues. The
        // open handle observes a complete old or new checkpoint, not a mix.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete);
        if (stream.Length is < 1 or > DevelopmentJobState.MaxBytes)
            throw new InvalidOperationException("Recovery state size rejected.");
        byte[] bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
            throw new InvalidOperationException("Recovery state changed during read.");
        return bytes;
    }

    private static DevelopmentJobState ParseState(byte[] bytes, int issue)
    {
        var state = DevelopmentJobState.Parse(bytes);
        if (state.Identity.IssueNumber != issue)
            throw new InvalidOperationException("Recovery state belongs to a different issue.");
        return state;
    }

    private static string ValidateRoot(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("Recovery root must be absolute.");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full != path || !Directory.Exists(full))
            throw new InvalidOperationException("Recovery root must be an existing canonical directory.");
        for (DirectoryInfo? directory = new(full); directory is not null; directory = directory.Parent)
        {
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0 || directory.LinkTarget is not null)
                throw new InvalidOperationException("Recovery root traverses a link.");
        }
        return full;
    }

    private static bool RegularFileExists(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget is not null)
            throw new InvalidOperationException("Recovery file is a link.");
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return false; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidOperationException("Recovery file is not a regular file.");
        return true;
    }

    private sealed record GuestDispatchReceipt(int Version, string ArchiveHash,
        OrderOperationReservation Reservation, string RunId);

    private sealed record ModelDispatchReceipt(int Version, string ArchiveHash,
        OrderOperationReservation Reservation, string InputHash);

    private sealed record AbandonmentInputs(DevelopmentOrderClaim Claim, string ClaimHash,
        string JournalHash, string DispatchHash, byte[] DispatchBytes);

    // Only the first-model/no-guest layout is supported. Anything extra,
    // incomplete, linked, or altered blocks the terminal disposition.
    private static AbandonmentInputs ReadAbandonmentInputs(string prefix, int issue,
        Action<string, bool> validate, bool terminal)
    {
        string directory = Path.GetDirectoryName(prefix)!;
        string name = Path.GetFileName(prefix);
        string[] suffixes = [".json", ".lock", ".order-approval", ".order.db", ".order.db.model-dispatch-1"];
        if (terminal)
            suffixes = [.. suffixes, OrderAbandonment.Suffix];
        OrderCheck.Require(Directory.EnumerateFileSystemEntries(directory, name + ".*")
            .Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal)
            .SetEquals(suffixes.Select(suffix => name + suffix)), "ORDER_ABANDONMENT_SCOPE");

        foreach (string suffix in suffixes)
        {
            string path = prefix + suffix;
            OrderCheck.Require(RegularFileExists(path), "ORDER_ABANDONMENT_FILE");
            // The caller validated the existing lock before opening it.
            if (suffix != ".lock")
                validate(path, false);
        }

        byte[] claimBytes = ReadClaimBytes(prefix + ".json");
        var claim = DevelopmentOrderClaim.Parse(claimBytes, issue);
        _ = DevelopmentOrderArchive.Parse(DevelopmentJobEvidence.ReadBoundedFile(
            prefix + ".order-approval", DevelopmentOrderArchive.MaxBytes), claim);
        byte[] journal = DevelopmentJobEvidence.ReadBoundedFile(prefix + ".order.db", 1024 * 1024);
        OrderCheck.Require(journal.Length >= 100 && journal.AsSpan(0, 16).SequenceEqual("SQLite format 3\0"u8),
            "ORDER_ABANDONMENT_JOURNAL");
        byte[] dispatch = DevelopmentJobEvidence.ReadBoundedFile(prefix + ".order.db.model-dispatch-1",
            DevelopmentOrderOperationLedger.EventMaxBytes);
        return new(claim, DevelopmentJobState.Hash(claimBytes), DevelopmentJobState.Hash(journal),
            DevelopmentJobState.Hash(dispatch), dispatch);
    }

    private static void RequireAbandonmentBinding(OrderAbandonment disposition, AbandonmentInputs inputs)
    {
        disposition.RequireBinding(inputs.Claim, inputs.ClaimHash, inputs.JournalHash, inputs.DispatchHash);
        byte[] expected = OrderStorageJson.Encode(new ModelDispatchReceipt(1, inputs.Claim.ArchiveHash,
            disposition.Reservation, inputs.Claim.Binding.CalculatorBaselineHash), DevelopmentOrderOperationLedger.EventMaxBytes);
        OrderCheck.Require(inputs.DispatchBytes.AsSpan().SequenceEqual(expected), "ORDER_ABANDONMENT_DISPATCH");
    }

    private static OrderAbandonment ReadAbandonedOrder(string prefix, int issue, Action<string, bool> validate)
    {
        var inputs = ReadAbandonmentInputs(prefix, issue, validate, terminal: true);
        var disposition = OrderStorageJson.Decode<OrderAbandonment>(DevelopmentJobEvidence.ReadBoundedFile(
            prefix + OrderAbandonment.Suffix, OrderAbandonment.MaxBytes), OrderAbandonment.MaxBytes);
        RequireAbandonmentBinding(disposition, inputs);
        return disposition;
    }

    private static Dictionary<string, byte[]> ReadInterruptedPairFiles(string prefix, Action<string, bool> validate, bool terminal)
    {
        string root = Path.GetDirectoryName(prefix)!;
        string name = Path.GetFileName(prefix);
        string[] suffixes = [".json", ".order-approval", ".order.db",
            ".order.db.candidate-1", ".order.db.evidence-1", ".order.db.model-dispatch-1",
            ".order.db.snapshot-2", ".order.db.guest-dispatch-2", ".order.db.guest-report-2",
            ".order.db.candidate-3", ".order.db.evidence-3", ".order.db.model-dispatch-3",
            ".order.db.snapshot-4", ".order.db.guest-dispatch-4"];
        var names = suffixes.Select(suffix => name + suffix).ToArray();
        string[] allowed = terminal ? [.. names, name + ".lock", name + FailedPairDisposition.Suffix] : [.. names, name + ".lock"];
        OrderCheck.Require(Directory.EnumerateFileSystemEntries(root, name + ".*")
            .Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal)
            .SetEquals(allowed), "ORDER_PAIR_INSPECTION_SCOPE");
        var snapshot = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string file in names)
        {
            string path = Path.Combine(root, file);
            OrderCheck.Require(RegularFileExists(path), "ORDER_PAIR_INSPECTION_FILE");
            validate(path, false);
            snapshot.Add(file, DevelopmentJobEvidence.ReadBoundedFile(path, 1024 * 1024));
        }

        return snapshot;
    }

    private static FailedPairDisposition ReadFailedPairDisposition(string prefix, int issue, Action<string, bool> validate) =>
        ReadFailedPairDisposition(prefix, issue, validate, out _, out _);

    private static FailedPairDisposition ReadFailedPairDisposition(string prefix, int issue, Action<string, bool> validate,
        out Dictionary<string, byte[]> files, out byte[] receipt)
    {
        OrderCheck.Require(issue == FailedPairDisposition.Issue, "ORDER_PAIR_ABANDONMENT_ISSUE");
        files = ReadInterruptedPairFiles(prefix, validate, terminal: true);
        string name = Path.GetFileName(prefix);
        var claim = DevelopmentOrderClaim.Parse(files[name + ".json"], issue);
        _ = DevelopmentOrderArchive.Parse(files[name + ".order-approval"], claim);
        string path = prefix + FailedPairDisposition.Suffix;
        OrderCheck.Require(RegularFileExists(path), "ORDER_PAIR_ABANDONMENT_MISSING");
        validate(path, false);
        receipt = DevelopmentJobEvidence.ReadBoundedFile(path, FailedPairDisposition.MaxBytes);
        var disposition = OrderStorageJson.Decode<FailedPairDisposition>(receipt, FailedPairDisposition.MaxBytes);
        disposition.RequireBinding(claim, FailedPairDisposition.HashEvidence(files));
        byte[] dispatch = OrderStorageJson.Encode(new GuestDispatchReceipt(1, claim.ArchiveHash,
            disposition.Reservation, DevelopmentOrderGuestReconciliation.RunId(disposition.Reservation)),
            DevelopmentOrderOperationLedger.EventMaxBytes);
        OrderCheck.Require(files[name + ".order.db.guest-dispatch-4"].AsSpan().SequenceEqual(dispatch),
            "ORDER_PAIR_ABANDONMENT_DISPATCH");
        return disposition;
    }

    private static FailedCorrectionDisposition ReadFailedCorrectionDisposition(string prefix, int issue,
        Action<string, bool> validate)
    {
        OrderCheck.Require(issue == FailedPairImport.CorrectionIssue, "ORDER_CORRECTION_TERMINAL_ISSUE");
        var files = Lease.ReadInterruptedCorrectionFiles(prefix, validate, terminal: true);
        var claim = DevelopmentOrderClaim.Parse(files["issue-75.json"], issue);
        _ = DevelopmentOrderArchive.Parse(files["issue-75.order-approval"], claim);
        string path = prefix + FailedCorrectionDisposition.Suffix;
        OrderCheck.Require(RegularFileExists(path), "ORDER_CORRECTION_TERMINAL_MISSING");
        validate(path, false);
        var disposition = OrderStorageJson.Decode<FailedCorrectionDisposition>(
            DevelopmentJobEvidence.ReadBoundedFile(path, FailedCorrectionDisposition.MaxBytes),
            FailedCorrectionDisposition.MaxBytes);
        disposition.RequireBinding(claim, files);
        return disposition;
    }

    // The open file handle provides exclusive sharing across cooperating
    // processes. Keep the lock file permanently; never unlink a live lock.
    // The persisted state remains the claim even after the OS releases the handle.
    internal sealed class Lease : IDisposable
    {
        private readonly FileStream handle;
        private readonly string statePath;
        private readonly string nextPath;
        private readonly string legacyPath;
        private readonly string approvalPath;
        private readonly string journalPath;
        private bool freshOrder;
        private OrderOperationReservation? freshSelectionReservation;
        private OrderOperationReservation? freshStatusReservation;
        private readonly bool orderClaim;
        private readonly bool contractClaim;
        private byte[]? legacyClaim;
        private readonly int issue;
        private readonly Action<string, bool>? validatePrivateEntry;
        private readonly Action<string>? validateNativeRollback;
        private bool disposed;

        internal Lease(string prefix, int issue, Action<string, bool>? validatePrivateEntry, bool orderClaim,
            Action<string>? validateNativeRollback, ContractAcquisition? contract)
        {
            this.validateNativeRollback = validateNativeRollback;
            this.orderClaim = orderClaim;
            contractClaim = contract is not null;
            this.issue = issue;
            this.validatePrivateEntry = validatePrivateEntry;
            statePath = prefix + ".json";
            nextPath = prefix + ".next";
            legacyPath = prefix + ".legacy-active";
            approvalPath = prefix + ".order-approval";
            journalPath = prefix + ".order.db";
            string lockPath = prefix + ".lock";
            bool lockExists = RegularFileExists(lockPath);
            if (lockExists)
                validatePrivateEntry?.Invoke(lockPath, false);
            // A racing creator must not be silently accepted as a newly
            // provisioned private file. Open an existing validated lock, or
            // exclusively create a new one. Never overwrite an existing lock.
            handle = OpenPrivateFile(lockPath, lockExists ? FileMode.Open : FileMode.CreateNew, FileOptions.None);
            try
            {
                _ = RegularFileExists(lockPath);
                if (RegularFileExists(prefix + OrderAbandonment.Suffix)
                    || RegularFileExists(prefix + FailedPairDisposition.Suffix)
                    || RegularFileExists(prefix + FailedCorrectionDisposition.Suffix))
                    throw new InvalidOperationException("ORDER_ABANDONED");
                // Never infer an uncommitted transition from an abandoned temp file.
                // Preserve it for explicit reconciliation; no automatic deletion.
                if (RegularFileExists(nextPath))
                    throw new InvalidOperationException("Uncommitted recovery state requires reconciliation.");
                if (RegularFileExists(legacyPath))
                    throw new InvalidOperationException("Previous non-recoverable issue execution requires reconciliation.");
                if (contract is not null)
                {
                    if (contract.Create)
                        ClaimContractOrder(contract);
                    CurrentContractOrder = ReadContractOrder(contract.JobId, contract.Authorization);
                }
                else if (orderClaim)
                {
                    CurrentOrder = ReadOrder();
                    if (CurrentOrder is not null)
                        _ = RequireArchivedOrder();
                    else if (RegularFileExists(approvalPath) || JournalFilesExist())
                        throw new InvalidOperationException("Order storage exists without its claim.");
                }
                else
                {
                    Current = Read();
                    if (RegularFileExists(approvalPath) || JournalFilesExist())
                        throw new InvalidOperationException("Order storage requires order recovery.");
                }
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        internal DevelopmentJobState? Current { get; private set; }
        internal DevelopmentOrderClaim? CurrentOrder { get; private set; }
        internal ContractOrderClaim? CurrentContractOrder { get; }

        internal ContractOrderClaim RequireCurrentContractOrder(
            DevelopmentOrderApproval.AuthorizedContractObservation authorization)
        {
            CheckOpen();
            var current = CurrentContractOrder
                ?? throw new InvalidOperationException("ORDER_CONTRACT_CLAIM_MISSING");
            var observed = ReadContractOrder(current.JobId, authorization);
            OrderCheck.Require(observed == current, "ORDER_CONTRACT_CLAIM_CHANGED");
            return observed;
        }

        private ContractOrderClaim ReadContractOrder(string jobId,
            DevelopmentOrderApproval.AuthorizedContractObservation authorization)
        {
            OrderCheck.Require(RegularFileExists(statePath) && RegularFileExists(approvalPath),
                "ORDER_CONTRACT_CLAIM_INCOMPLETE");
            validatePrivateEntry?.Invoke(statePath, false);
            validatePrivateEntry?.Invoke(approvalPath, false);
            byte[] archive = DevelopmentJobEvidence.ReadBoundedFile(approvalPath, DevelopmentOrderArchive.MaxBytes);
            var claim = ContractOrderClaim.RequireCurrent(jobId, ReadClaimBytes(statePath), archive, authorization);
            OrderCheck.Require(claim.IssueNumber == issue && claim.Repository == GitHubIssueGateway.Repository,
                "ORDER_CONTRACT_CLAIM_BINDING");
            return claim;
        }

        private void ClaimContractOrder(ContractAcquisition contract)
        {
            OrderCheck.Require(!RegularFileExists(statePath) && !RegularFileExists(approvalPath)
                && !JournalFilesExist(), "ORDER_CONTRACT_STORAGE_EXISTS");
            var (claim, archive) = ContractOrderClaim.Create(contract.JobId, contract.Authorization);
            // Publish the claim first so an interruption blocks reuse of this issue.
            WriteNew(nextPath, claim);
            File.Move(nextPath, statePath, overwrite: false);
            WriteNew(approvalPath, archive);
        }

        private DevelopmentOrderClaim? ReadOrder()
        {
            if (!RegularFileExists(statePath))
                return null;
            validatePrivateEntry?.Invoke(statePath, false);
            return DevelopmentOrderClaim.Parse(ReadClaimBytes(statePath), issue);
        }

        internal DevelopmentOrderArchive RequireArchivedOrder()
        {
            CheckOpen();
            if (!orderClaim || CurrentOrder is null || ReadOrder() != CurrentOrder
                || !RegularFileExists(approvalPath))
                throw new InvalidOperationException("Order claim or archive missing or changed.");
            validatePrivateEntry?.Invoke(approvalPath, false);
            byte[] bytes = DevelopmentJobEvidence.ReadBoundedFile(approvalPath, DevelopmentOrderArchive.MaxBytes);
            return DevelopmentOrderArchive.Parse(bytes, CurrentOrder);
        }

        // Only a genuinely replayed ledger supplied by the reviewed host
        // is accepted here. The terminal receipt is not a journal event and
        // never settles the unknown operation or returns its budget.
        internal OrderAbandonment AbandonFirstModel(DevelopmentOrderOperationLedger replayed,
            string inspectorCommit, string expectedJournalHash, string expectedDispatchHash,
            OrderIssueObservation observed)
        {
            RequireOrderStorage();
            string prefix = statePath[..^5];
            var inputs = ReadAbandonmentInputs(prefix, issue, validatePrivateEntry!, terminal: false);
            var claim = CurrentOrder ?? throw new InvalidOperationException("ORDER_ABANDONMENT_CLAIM");
            OrderCheck.Require(inputs.Claim == claim && inputs.JournalHash == expectedJournalHash
                && inputs.DispatchHash == expectedDispatchHash, "ORDER_ABANDONMENT_INSPECTION_CHANGED");
            var recovery = DevelopmentOrderModelReconciliation.Observe(this, replayed);
            OrderCheck.Require(replayed.Sequence == 1 && replayed.Models == 1 && replayed.Guests == 0
                && replayed.Pending == recovery.Reservation && replayed.ReservedSeconds == recovery.Reservation.ReservedSeconds
                && replayed.LatestCandidate is null && replayed.LatestModelCompletion is null
                && replayed.AcceptedS01 is null && replayed.AcceptedS02 is null && replayed.AcceptedOrder is null
                && replayed.LastOutcome is null && replayed.BudgetRevision == 0
                && recovery.Status == OrderModelRecoveryStatus.PendingBlocked
                && recovery.Candidate is null && recovery.Completion is null
                && DevelopmentOrderWorkflow.Select(claim, replayed) == OrderWorkflowAction.ReconcilePending,
                "ORDER_ABANDONMENT_REPLAY");
            RequireOrderModelDispatch(recovery.Reservation);
            var decision = OrderAbandonment.RequireApproval(claim, inputs.JournalHash, inputs.DispatchHash,
                inspectorCommit, recovery.Reservation, observed);
            var disposition = new OrderAbandonment(1, claim.JobId, claim.ArchiveHash, inputs.ClaimHash,
                inputs.JournalHash, inputs.DispatchHash, inspectorCommit, replayed.StartedUtcTicks,
                recovery.Reservation, decision, observed.ObservedAt);
            RequireAbandonmentBinding(disposition, inputs);
            WriteNew(prefix + OrderAbandonment.Suffix, OrderStorageJson.Encode(disposition, OrderAbandonment.MaxBytes));
            OrderCheck.Require(ReadAbandonedOrder(prefix, issue, validatePrivateEntry!) == disposition,
                "ORDER_ABANDONMENT_READBACK");
            return disposition;
        }

        internal void ClaimOrder(string jobId, DevelopmentOrderApproval approval)
        {
            CheckOpen();
            if (!orderClaim || contractClaim || CurrentOrder is not null || ReadOrder() is not null
                || RegularFileExists(legacyPath) || RegularFileExists(approvalPath)
                || RegularFileExists(nextPath) || JournalFilesExist() || approval.Binding.IssueNumber != issue)
                throw new InvalidOperationException("Existing order claim cannot be replaced.");

            var archive = DevelopmentOrderArchive.From(approval);
            byte[] bytes = archive.Serialize();
            var claim = DevelopmentOrderClaim.Create(jobId, approval.Binding, DevelopmentJobState.Hash(bytes));
            byte[] claimBytes = claim.Serialize();
            // Claim first: a crash before the archive is durable must block
            // this issue, not silently create a new job. No effects here.
            WriteNew(nextPath, claimBytes);
            File.Move(nextPath, statePath, overwrite: false);
            CurrentOrder = ReadOrder();
            if (CurrentOrder != claim)
                throw new InvalidOperationException("Order claim readback failed.");
            WriteNew(approvalPath, bytes);
            _ = RequireArchivedOrder();
            freshOrder = true;
        }

        private bool JournalFilesExist() =>
            new[] { journalPath, journalPath + "-journal", journalPath + "-wal", journalPath + "-shm",
                ArtifactPath("S01"), ArtifactPath("S02"), journalPath + FailedPairImport.Suffix,
                journalPath + ".selection-catalog", journalPath + ".selection-S01", journalPath + ".selection-S02" }.Any(RegularFileExists)
            || Enumerable.Range(1, OrderCandidateCheckpoint.MaxSequence)
                .Any(sequence => RegularFileExists(CandidatePath(sequence)) || RegularFileExists(OperationEvidencePath(sequence))
                    || RegularFileExists(GuestReportPath(sequence)) || RegularFileExists(SnapshotManifestPath(sequence))
                    || RegularFileExists(GuestDispatchPath(sequence)) || RegularFileExists(ModelDispatchPath(sequence))
                    || RegularFileExists(SelectionIntentPath(sequence)) || RegularFileExists(SelectionDispatchPath(sequence))
                    || RegularFileExists(journalPath + ".guest-failure-" + sequence.ToString(CultureInfo.InvariantCulture)));

        // Fixed, host-owned path; only the same lease that made the claim
        // can initialize an empty file. Never recreate a missing journal.
        internal string CreateOrderJournal()
        {
            RequireOrderStorage();
            if (!freshOrder || JournalFilesExist())
                throw new InvalidOperationException("Order journal initialization rejected.");
            freshOrder = false;
            WriteNew(journalPath, []);
            ValidateOrderJournalFiles();
            return journalPath;
        }

        internal string RequireOrderJournal()
        {
            ValidateOrderJournalFiles();
            using var stream = new FileStream(journalPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[16];
            if (stream.Length < 100)
                throw new InvalidOperationException("Order journal is empty or incomplete.");
            stream.ReadExactly(header);
            if (!header.SequenceEqual("SQLite format 3\0"u8))
                throw new InvalidOperationException("Order journal header rejected.");
            return journalPath;
        }

        // Diagnostic snapshot of the exact historical two-step layout.
        // Must be called under the original issue lease; never opens SQLite
        // read/write, repairs an artifact, or confers dispatch authority.
        internal Dictionary<string, byte[]> ReadInterruptedPairSnapshot()
        {
            RequireOrderStorage();
            _ = RequireOrderJournal();
            return ReadInterruptedPairFiles(statePath[..^5], validatePrivateEntry!, terminal: false);
        }

        // Bounded historical #75 snapshot; no journal write or disposition.
        internal Dictionary<string, byte[]> ReadInterruptedCorrectionSnapshot()
        {
            RequireOrderStorage();
            OrderCheck.Require(issue == FailedPairImport.CorrectionIssue, "ORDER_CORRECTION_INSPECTION_ISSUE");
            _ = RequireOrderJournal();
            return ReadInterruptedCorrectionFiles(statePath[..^5], validatePrivateEntry!, terminal: false);
        }

        // Read-only historical #80 inspection. The fixed scope is the actual
        // two-model/three-guest terminal correction, not an arbitrary V2 claim.
        internal Dictionary<string, byte[]> ReadCompletedAutonomousSnapshot()
        {
            RequireOrderStorage();
            OrderCheck.Require(issue == FailedPairImport.AutonomousLiveIssue,
                "ORDER_AUTONOMOUS_TERMINAL_ISSUE");
            _ = RequireOrderJournal();
            return ReadCompletedAutonomousFiles(statePath[..^5], validatePrivateEntry!);
        }

        internal static Dictionary<string, byte[]> ReadCompletedAutonomousFiles(string prefix,
            Action<string, bool> validate)
        {
            string root = Path.GetDirectoryName(prefix)!;
            string name = Path.GetFileName(prefix);
            OrderCheck.Require(name == "issue-80", "ORDER_AUTONOMOUS_TERMINAL_ISSUE");
            string[] suffixes = [".json", ".order-approval", ".order.db", ".order.db.imported-s01",
                ".order.db.candidate-1", ".order.db.evidence-1", ".order.db.model-dispatch-1",
                ".order.db.snapshot-2", ".order.db.guest-dispatch-2", ".order.db.guest-failure-2",
                ".order.db.candidate-3", ".order.db.evidence-3", ".order.db.model-dispatch-3",
                ".order.db.snapshot-4", ".order.db.guest-dispatch-4", ".order.db.guest-report-4",
                ".order.db.snapshot-5", ".order.db.guest-dispatch-5", ".order.db.guest-report-5"];
            string[] names = suffixes.Select(suffix => name + suffix).ToArray();
            string[] allowed = [.. names, name + ".lock"];
            OrderCheck.Require(Directory.EnumerateFileSystemEntries(root, name + ".*")
                .Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal).SetEquals(allowed),
                "ORDER_AUTONOMOUS_TERMINAL_SCOPE");
            var snapshot = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (string file in names)
            {
                string path = Path.Combine(root, file);
                OrderCheck.Require(RegularFileExists(path), "ORDER_AUTONOMOUS_TERMINAL_FILE");
                validate(path, false);
                snapshot.Add(file, DevelopmentJobEvidence.ReadBoundedFile(path, 1024 * 1024));
            }
            return snapshot;
        }

        // Caller holds the original issue and backend leases and has replayed
        // the private copy and confirmed guest absence immediately before this call.
        internal FailedCorrectionDisposition TerminateFailedCorrection(DevelopmentOrderOperationLedger ledger,
            string inspectorCommit, OrderGuestFailure failure, OrderIssueObservation authority)
        {
            var claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            var files = ReadInterruptedCorrectionSnapshot();
            var disposition = FailedCorrectionDisposition.Create(claim, ledger, files, inspectorCommit, failure, authority);
            _ = RequireOrderGuestFailure(failure);
            string prefix = statePath[..^5];
            WriteNew(prefix + FailedCorrectionDisposition.Suffix,
                OrderStorageJson.Encode(disposition, FailedCorrectionDisposition.MaxBytes));
            OrderCheck.Require(ReadFailedCorrectionDisposition(prefix, issue, validatePrivateEntry!) == disposition,
                "ORDER_CORRECTION_TERMINAL_READBACK");
            return disposition;
        }

        internal static Dictionary<string, byte[]> ReadInterruptedCorrectionFiles(string prefix,
            Action<string, bool> validate, bool terminal)
        {
            string root = Path.GetDirectoryName(prefix)!;
            string name = Path.GetFileName(prefix);
            OrderCheck.Require(name == "issue-75", "ORDER_CORRECTION_INSPECTION_ISSUE");
            string[] suffixes = [".json", ".order-approval", ".order.db",
                ".order.db.candidate-1", ".order.db.evidence-1", ".order.db.model-dispatch-1",
                ".order.db.imported-s01", ".order.db.snapshot-2", ".order.db.guest-dispatch-2",
                ".order.db.guest-failure-2"];
            var names = suffixes.Select(suffix => name + suffix).ToArray();
            string[] allowed = terminal ? [.. names, name + ".lock", name + FailedCorrectionDisposition.Suffix]
                : [.. names, name + ".lock"];
            OrderCheck.Require(Directory.EnumerateFileSystemEntries(root, name + ".*")
                .Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal).SetEquals(allowed),
                "ORDER_CORRECTION_INSPECTION_SCOPE");
            var snapshot = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (string file in names)
            {
                string path = Path.Combine(root, file);
                OrderCheck.Require(RegularFileExists(path), "ORDER_CORRECTION_INSPECTION_FILE");
                validate(path, false);
                snapshot.Add(file, DevelopmentJobEvidence.ReadBoundedFile(path, 1024 * 1024));
            }

            return snapshot;
        }

        // Caller holds the issue and backend leases, and has just replayed
        // the private copy and independently checked both guest absences.
        internal FailedPairDisposition AbandonFailedPair(DevelopmentOrderOperationLedger replayed,
            string inspectorCommit, string expectedEvidence, string diagnosticHash, OrderIssueObservation observed)
        {
            RequireOrderStorage();
            string prefix = statePath[..^5];
            var claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            var files = ReadInterruptedPairSnapshot();
            string evidence = FailedPairDisposition.HashEvidence(files);
            OrderCheck.Require(evidence == expectedEvidence, "ORDER_PAIR_ABANDONMENT_EVIDENCE_CHANGED");
            var disposition = FailedPairDisposition.Create(claim, replayed, evidence, diagnosticHash, inspectorCommit, observed);
            RequireOrderGuestDispatch(disposition.Reservation);
            WriteNew(prefix + FailedPairDisposition.Suffix, OrderStorageJson.Encode(disposition, FailedPairDisposition.MaxBytes));
            OrderCheck.Require(ReadFailedPairDisposition(prefix, issue, validatePrivateEntry!) == disposition,
                "ORDER_PAIR_ABANDONMENT_READBACK");
            return disposition;
        }

        internal void ValidateOrderJournalFiles()
        {
            RequireOrderStorage();
            if (!RegularFileExists(journalPath))
                throw new InvalidOperationException("Order journal missing.");
            validatePrivateEntry!(journalPath, false);
            // This increment uses rollback DELETE journaling only. A hot
            // rollback journal is preserved for SQLite to recover; WAL/SHM
            // are outside the reviewed mode and must not be silently removed.
            if (RegularFileExists(journalPath + "-wal") || RegularFileExists(journalPath + "-shm"))
                throw new InvalidOperationException("Unexpected order journal mode.");
            string rollback = journalPath + "-journal";
            if (RegularFileExists(rollback))
            {
                if (validateNativeRollback is not null)
                    validateNativeRollback(rollback);
                else
                    validatePrivateEntry!(rollback, false);
            }
        }

        private string ArtifactPath(string step) => step switch
        {
            "S01" => journalPath + ".s01",
            "S02" => journalPath + ".s02",
            _ => throw new InvalidOperationException("Unknown order artifact slot.")
        };

        internal string StoreOrderArtifact(string step, byte[] bytes)
        {
            RequireOrderStorage();
            OrderCheck.Require(bytes.Length is > 0 and <= 64 * 1024, "ORDER_ARTIFACT_SIZE");
            string path = ArtifactPath(step);
            if (RegularFileExists(path))
                throw new InvalidOperationException("Order artifact already exists.");
            WriteNew(path, bytes);
            string hash = DevelopmentJobState.Hash(bytes);
            _ = RequireOrderArtifact(step, hash);
            return hash;
        }

        internal byte[] RequireOrderArtifact(string step, string hash)
        {
            RequireOrderStorage();
            string path = ArtifactPath(step);
            if (!OrderCheck.Hash(hash) || !RegularFileExists(path))
                throw new InvalidOperationException("Order artifact missing or invalid digest.");
            validatePrivateEntry!(path, false);
            byte[] bytes = DevelopmentJobEvidence.ReadBoundedFile(path, 64 * 1024);
            OrderCheck.Require(DevelopmentJobState.Hash(bytes) == hash, "ORDER_ARTIFACT_HASH");
            return bytes;
        }

        // Evidence only. A future journal import event must separately
        // acknowledge these bytes; neither this file nor its existence is acceptance.
        internal string StoreImportedCalculator(FailedPairHandover source)
        {
            RequireOrderStorage();
            var claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            var archive = RequireArchivedOrder();
            _ = RequireOrderJournal();
            var import = FailedPairImport.Create(claim, archive, source);
            byte[] encoded = OrderStorageJson.Encode(import, FailedPairImport.MaxBytes);
            WriteNew(journalPath + FailedPairImport.Suffix, encoded);
            string hash = DevelopmentJobState.Hash(encoded);
            _ = RequireImportedCalculator(hash, source);
            return hash;
        }

        internal FailedPairImport RequireImportedCalculator(string expectedHash, FailedPairHandover source)
        {
            RequireOrderStorage();
            var claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            string path = journalPath + FailedPairImport.Suffix;
            OrderCheck.Require(RegularFileExists(path) && OrderCheck.Hash(expectedHash),
                "ORDER_IMPORTED_PREDECESSOR_MISSING");
            validatePrivateEntry!(path, false);
            byte[] actual = DevelopmentJobEvidence.ReadBoundedFile(path, FailedPairImport.MaxBytes);
            var expected = FailedPairImport.Create(claim, RequireArchivedOrder(), source);
            OrderCheck.Require(DevelopmentJobState.Hash(actual) == expectedHash
                && actual.AsSpan().SequenceEqual(OrderStorageJson.Encode(expected, FailedPairImport.MaxBytes)),
                "ORDER_IMPORTED_PREDECESSOR_BYTES");
            return expected;
        }

        private string CandidatePath(int sequence)
        {
            OrderCheck.Require(sequence is >= 1 and <= OrderCandidateCheckpoint.MaxSequence, "ORDER_CANDIDATE_SEQUENCE");
            return journalPath + ".candidate-" + sequence.ToString(CultureInfo.InvariantCulture);
        }

        // Host supplies only an extracted, policy-approved source candidate.
        // The journal descriptor is committed after exclusive durable write
        // and exact readback. A file without its event is not a checkpoint.
        internal void StoreOrderCandidate(OrderCandidateCheckpoint candidate, byte[] bytes)
        {
            RequireOrderStorage();
            DevelopmentOrderClaim claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            string path = CandidatePath(candidate.ValidateBinding(claim));
            candidate.ValidateBytes(bytes);
            if (RegularFileExists(path))
                throw new InvalidOperationException("Order candidate already exists.");
            WriteNew(path, bytes);
            _ = RequireOrderCandidate(candidate);
        }

        internal byte[] RequireOrderCandidate(OrderCandidateCheckpoint candidate)
        {
            RequireOrderStorage();
            DevelopmentOrderClaim claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            string path = CandidatePath(candidate.ValidateBinding(claim));
            if (!RegularFileExists(path))
                throw new InvalidOperationException("Order candidate missing.");
            validatePrivateEntry!(path, false);
            byte[] bytes = DevelopmentJobEvidence.ReadBoundedFile(path, OrderCandidateCheckpoint.MaxBytes);
            candidate.ValidateBytes(bytes);
            return bytes;
        }

        private string OperationEvidencePath(int sequence)
        {
            OrderCheck.Require(sequence is >= 1 and <= OrderCandidateCheckpoint.MaxSequence, "ORDER_EVIDENCE_SEQUENCE");
            return journalPath + ".evidence-" + sequence.ToString(CultureInfo.InvariantCulture);
        }

        // Immutable exact host-observation bytes; never a second mutable
        // workflow authority. Persist completion only after readback.
        internal OrderOperationCompletion StoreOrderOperationEvidence(OrderOperationEvidence evidence,
            OrderCandidateCheckpoint? generated = null, OrderS01Accepted? accepted = null, OrderImportedModelContext? imported = null)
        {
            RequireOrderStorage();
            DevelopmentOrderClaim claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            string path = OperationEvidencePath(evidence.ValidateBinding(claim));
            RequireModelEvidenceCandidate(evidence, generated, accepted, imported);
            if (RegularFileExists(path))
                throw new InvalidOperationException("Order operation evidence already exists.");
            byte[] bytes = evidence.Serialize();
            var completion = evidence.Completion();
            WriteNew(path, bytes);
            _ = RequireOrderOperationEvidence(evidence.Reservation, completion, generated, accepted, imported);
            return completion;
        }

        internal OrderOperationEvidence RequireOrderOperationEvidence(OrderOperationReservation reservation,
            OrderOperationCompletion completion, OrderCandidateCheckpoint? generated = null, OrderS01Accepted? accepted = null, OrderImportedModelContext? imported = null)
        {
            RequireOrderStorage();
            DevelopmentOrderClaim claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            string prefix = claim.JobId + ":";
            OrderCheck.Require(reservation.OperationId is not null
                && reservation.OperationId.StartsWith(prefix, StringComparison.Ordinal), "ORDER_EVIDENCE_SEQUENCE");
            string id = reservation.OperationId ?? throw new InvalidOperationException("ORDER_EVIDENCE_SEQUENCE");
            if (!int.TryParse(id.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int sequence)
                || sequence is < 1 or > OrderCandidateCheckpoint.MaxSequence
                || id != prefix + sequence.ToString(CultureInfo.InvariantCulture))
                throw new InvalidOperationException("ORDER_EVIDENCE_SEQUENCE");
            string path = OperationEvidencePath(sequence);
            if (!RegularFileExists(path))
                throw new InvalidOperationException("Order operation evidence missing.");
            validatePrivateEntry!(path, false);
            byte[] bytes = DevelopmentJobEvidence.ReadBoundedFile(path, OrderOperationEvidence.MaxBytes);
            OrderCheck.Require(DevelopmentJobState.Hash(bytes) == completion.EvidenceHash, "ORDER_EVIDENCE_HASH");
            var evidence = OrderStorageJson.Decode<OrderOperationEvidence>(bytes, OrderOperationEvidence.MaxBytes);
            evidence.ValidateCompletion(claim, reservation, completion);
            RequireModelEvidenceCandidate(evidence, generated, accepted, imported);
            return evidence;
        }

        // Real generated evidence requires the matching journal candidate
        // descriptor and exact protected bytes, never a raw orphan report.
        // Old synthetic test receipts cannot substitute for real evidence.
        private void RequireModelEvidenceCandidate(OrderOperationEvidence evidence, OrderCandidateCheckpoint? generated,
            OrderS01Accepted? accepted, OrderImportedModelContext? imported)
        {
            if (evidence.Version == 3)
            {
                var claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
                OrderCheck.Require((accepted is null) != (imported is null), "ORDER_FORMATTER_PREDECESSOR");
                if (imported is not null)
                {
                    imported.Descriptor.RequireEvidence(this, imported.Source);
                    OrderCheck.Require(evidence.InputHash == OrderCandidateCheckpoint.FormatterInputHash(claim, imported.Descriptor),
                        "ORDER_FORMATTER_INPUT_BINDING");
                    generated?.RequireFormatterInput(claim, imported.Descriptor);
                }
                else
                {
                    var predecessor = accepted ?? throw new InvalidOperationException("ORDER_FORMATTER_PREDECESSOR");
                    OrderCheck.Require(evidence.InputHash == OrderCandidateCheckpoint.FormatterInputHash(claim, predecessor),
                        "ORDER_FORMATTER_INPUT_BINDING");
                    _ = RequireOrderCandidate(predecessor.Candidate);
                    generated?.RequireFormatterInput(claim, predecessor);
                }
            }
            else
                OrderCheck.Require(accepted is null && imported is null, "ORDER_MODEL_EVIDENCE_OBSERVER");
            if (evidence.Observer == OrderOperationEvidence.FixtureObserver)
            {
                OrderCheck.Require(generated is null, "ORDER_MODEL_EVIDENCE_OBSERVER");
                return;
            }

            if (evidence.Observer is OrderOperationEvidence.RejectedResponseObserver or OrderOperationEvidence.FormatterRejectedObserver)
            {
                DevelopmentOrderClaim claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
                int sequence = evidence.ValidateBinding(claim);
                OrderCheck.Require(generated is null && !RegularFileExists(CandidatePath(sequence)),
                    "ORDER_MODEL_REJECTED_RESPONSE_CANDIDATE");
                RequireOrderModelDispatch(evidence.Reservation, accepted, imported);
                return;
            }

            OrderCheck.Require(generated is not null, "ORDER_MODEL_EVIDENCE_CANDIDATE");
            var candidate = generated ?? throw new InvalidOperationException("ORDER_MODEL_EVIDENCE_CANDIDATE");
            OrderCheck.Require(candidate.ArchiveHash == evidence.ArchiveHash
                && candidate.OperationId == evidence.Reservation.OperationId
                && candidate.Step == evidence.Reservation.Step && candidate.Quality == "Generated"
                && candidate.BaselineHash == evidence.BaselineHash && candidate.InputHash == evidence.InputHash
                && candidate.ArtifactHash == evidence.OutputHash
                && candidate.ObservedUtcTicks >= evidence.Reservation.ObservedUtcTicks
                && candidate.ObservedUtcTicks <= evidence.ObservedUtcTicks, "ORDER_MODEL_EVIDENCE_CANDIDATE");
            RequireOrderModelDispatch(evidence.Reservation, accepted, imported);
            _ = RequireOrderCandidate(candidate);
        }

        // Selection evidence belongs to the existing order lease and private
        // journal root. These immutable receipts are not workflow state.
        private DevelopmentOrderClaim RequireSelectionArchive(DevelopmentOrderApproval approval)
        {
            RequireOrderStorage();
            var claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            OrderSelectionIntent.RequireProfile(approval);
            OrderCheck.Require(claim.Binding == approval.Binding
                && RequireArchivedOrder() == DevelopmentOrderArchive.From(approval), "ORDER_SELECTION_ARCHIVE_BINDING");
            return claim;
        }

        internal void StoreOrderSelectionCatalog(DevelopmentOrderApproval approval, OrderAgentCatalog catalog)
        {
            _ = RequireSelectionArchive(approval);
            if (approval.BudgetPolicy.StatusProfile)
                _ = catalog.Eligible(approval, "S01");
            ValidateOrderJournalFiles();
            WriteNew(journalPath + ".selection-catalog", catalog.Snapshot());
            RequireOrderSelectionCatalog(approval, catalog);
        }

        internal void RequireOrderSelectionCatalog(DevelopmentOrderApproval approval, OrderAgentCatalog catalog)
        {
            _ = RequireSelectionArchive(approval);
            if (approval.BudgetPolicy.StatusProfile)
                _ = catalog.Eligible(approval, "S01");
            RequireSelectionBytes(journalPath + ".selection-catalog", catalog.Snapshot(), DevelopmentJobState.MaxBytes);
        }

        private byte[] ReadSelectionBytes(string path, int maxBytes)
        {
            OrderCheck.Require(RegularFileExists(path), "ORDER_SELECTION_EVIDENCE_MISSING");
            validatePrivateEntry!(path, false);
            return DevelopmentJobEvidence.ReadBoundedFile(path, maxBytes);
        }

        private void RequireSelectionBytes(string path, byte[] expected, int maxBytes) =>
            OrderCheck.Require(ReadSelectionBytes(path, maxBytes).AsSpan().SequenceEqual(expected),
                "ORDER_SELECTION_EVIDENCE_BYTES");

        private string SelectionIntentPath(int sequence) =>
            journalPath + ".selection-intent-" + sequence.ToString(CultureInfo.InvariantCulture);

        private string SelectionDispatchPath(int sequence) =>
            journalPath + ".selection-dispatch-" + sequence.ToString(CultureInfo.InvariantCulture);

        private string SelectionRecordPath(string step) => step switch
        {
            "S01" => journalPath + ".selection-S01",
            "S02" => journalPath + ".selection-S02",
            _ => throw new InvalidOperationException("ORDER_SELECTION_STEP")
        };

        private static int BoundSelectionSequence(DevelopmentOrderClaim claim, OrderOperationReservation reservation)
        {
            string prefix = claim.JobId + ":";
            string id = reservation.OperationId;
            OrderCheck.Require(reservation is { Version: 4, Kind: "selection", Assignment: null }
                && OrderCheck.Hash(reservation.SnapshotHash) && reservation.ReservedSeconds > 0
                && reservation.ObservedUtcTicks > 0, "ORDER_SELECTION_RESERVATION");
            if (!id.StartsWith(prefix, StringComparison.Ordinal)
                || !int.TryParse(id.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int sequence)
                || sequence is < 1 or > OrderCandidateCheckpoint.MaxSequence
                || id != prefix + sequence.ToString(CultureInfo.InvariantCulture))
                throw new InvalidOperationException("ORDER_SELECTION_SEQUENCE");
            return sequence;
        }

        // Before appending the reservation event. A pre-ack orphan intent
        // never permits dispatch and is not overwritten on recovery.
        internal void StoreOrderSelectionIntent(DevelopmentOrderApproval approval, OrderAgentCatalog catalog,
            OrderOperationReservation reservation, OrderSelectionIntent intent)
        {
            var claim = RequireSelectionArchive(approval);
            RequireOrderSelectionCatalog(approval, catalog);
            int sequence = BoundSelectionSequence(claim, reservation);
            RequireBoundSelectionIntent(claim, approval, catalog, reservation, intent);
            WriteNew(SelectionIntentPath(sequence), OrderStorageJson.Encode(intent, DevelopmentOrderOperationLedger.EventMaxBytes));
            _ = RequireOrderSelectionIntent(approval, catalog, reservation);
        }

        // Invoked only by the live Persist callback of the guarded actor,
        // never by the recovery fold. The permit is intentionally not durable.
        internal void AuthorizeFreshOrderSelectionDispatch(DevelopmentOrderApproval approval, OrderAgentCatalog catalog,
            DevelopmentOrderOperationLedger acknowledged, OrderOperationReservation reservation)
        {
            var claim = RequireSelectionArchive(approval);
            OrderCheck.Require(acknowledged.Pending == reservation && acknowledged.ArchiveHash == claim.ArchiveHash
                && acknowledged.AgentSelectionEnabled, "ORDER_SELECTION_DISPATCH_PENDING");
            var (path, _) = BoundSelectionDispatch(approval, catalog, reservation);
            OrderCheck.Require(!RegularFileExists(path), "ORDER_SELECTION_DISPATCH_ALREADY_CONSUMED");
            OrderCheck.Require(Interlocked.CompareExchange(ref freshSelectionReservation, reservation, null) is null,
                "ORDER_SELECTION_DISPATCH_ALREADY_PREPARED");
        }

        private static void RequireBoundSelectionIntent(DevelopmentOrderClaim claim, DevelopmentOrderApproval approval,
            OrderAgentCatalog catalog, OrderOperationReservation reservation, OrderSelectionIntent intent) =>
            OrderCheck.Require(intent.SelectorModel is not null && intent == OrderSelectionIntent.Create(claim, approval,
                reservation.Step, catalog, intent.SelectorModel) && reservation.SnapshotHash == intent.Digest(),
                "ORDER_SELECTION_INTENT");

        internal OrderSelectionIntent RequireOrderSelectionIntent(DevelopmentOrderApproval approval,
            OrderAgentCatalog catalog, OrderOperationReservation reservation)
        {
            var claim = RequireSelectionArchive(approval);
            RequireOrderSelectionCatalog(approval, catalog);
            int sequence = BoundSelectionSequence(claim, reservation);
            var intent = OrderStorageJson.Decode<OrderSelectionIntent>(ReadSelectionBytes(SelectionIntentPath(sequence),
                DevelopmentOrderOperationLedger.EventMaxBytes), DevelopmentOrderOperationLedger.EventMaxBytes);
            RequireBoundSelectionIntent(claim, approval, catalog, reservation, intent);
            return intent;
        }

        private (string Path, byte[] Bytes) BoundSelectionDispatch(DevelopmentOrderApproval approval,
            OrderAgentCatalog catalog, OrderOperationReservation reservation)
        {
            var claim = RequireSelectionArchive(approval);
            int sequence = BoundSelectionSequence(claim, reservation);
            var intent = RequireOrderSelectionIntent(approval, catalog, reservation);
            return (SelectionDispatchPath(sequence), OrderStorageJson.Encode(new
            {
                Version = 1,
                claim.ArchiveHash,
                Reservation = reservation,
                Intent = intent
            }, DevelopmentOrderOperationLedger.EventMaxBytes));
        }

        // Caller must hold a fresh persist ACK in this process, never just a
        // recovered Pending. CreateNew is the additional once-only effect gate.
        internal void ConsumeOrderSelectionDispatch(DevelopmentOrderApproval approval, OrderAgentCatalog catalog,
            DevelopmentOrderOperationLedger acknowledged, OrderOperationReservation reservation)
        {
            var claim = RequireSelectionArchive(approval);
            OrderCheck.Require(acknowledged.Pending == reservation && acknowledged.ArchiveHash == claim.ArchiveHash
                && acknowledged.AgentSelectionEnabled, "ORDER_SELECTION_DISPATCH_PENDING");
            var limits = acknowledged.CurrentLimits ?? throw new InvalidOperationException("Order budget missing.");
            _ = acknowledged.DispatchAllowance(limits, reservation.OperationId, DateTime.UtcNow.Ticks);
            var (path, bytes) = BoundSelectionDispatch(approval, catalog, reservation);
            // A newly acquired lease has no transient ACK permit,
            // even if the previous process died before writing a receipt.
            OrderCheck.Require(Interlocked.Exchange(ref freshSelectionReservation, null) == reservation,
                "ORDER_SELECTION_DISPATCH_NOT_FRESH");
            OrderCheck.Require(!RegularFileExists(path), "ORDER_SELECTION_DISPATCH_ALREADY_CONSUMED");
            WriteNew(path, bytes);
            RequireOrderSelectionDispatch(approval, catalog, reservation);
        }

        internal void RequireOrderSelectionDispatch(DevelopmentOrderApproval approval, OrderAgentCatalog catalog,
            OrderOperationReservation reservation)
        {
            var (path, bytes) = BoundSelectionDispatch(approval, catalog, reservation);
            RequireSelectionBytes(path, bytes, DevelopmentOrderOperationLedger.EventMaxBytes);
        }

        internal void ValidatePendingOrderSelection(DevelopmentOrderApproval approval, OrderAgentCatalog catalog,
            OrderOperationReservation reservation)
        {
            var (path, bytes) = BoundSelectionDispatch(approval, catalog, reservation);
            if (RegularFileExists(path))
                RequireSelectionBytes(path, bytes, DevelopmentOrderOperationLedger.EventMaxBytes);
        }

        internal void StoreOrderSelectionRecord(DevelopmentOrderApproval approval, OrderAgentCatalog catalog,
            DevelopmentOrderOperationLedger before, OrderSelectionRecord record)
        {
            var claim = RequireSelectionArchive(approval);
            RequireOrderSelectionCatalog(approval, catalog);
            _ = before.RecordSelection(claim, approval, catalog, record);
            if (record.Reservation is { } reserved)
                RequireOrderSelectionDispatch(approval, catalog, reserved);
            WriteNew(SelectionRecordPath(record.Intent.StepId),
                OrderStorageJson.Encode(record, DevelopmentOrderOperationLedger.EventMaxBytes));
            RequireOrderSelectionRecord(approval, catalog, record);
        }

        internal void RequireOrderSelectionRecord(DevelopmentOrderApproval approval, OrderAgentCatalog catalog,
            OrderSelectionRecord record)
        {
            var claim = RequireSelectionArchive(approval);
            RequireOrderSelectionCatalog(approval, catalog);
            record.Validate(claim, approval, catalog);
            if (record.Reservation is { } reserved)
                RequireOrderSelectionDispatch(approval, catalog, reserved);
            RequireSelectionBytes(SelectionRecordPath(record.Intent.StepId),
                OrderStorageJson.Encode(record, DevelopmentOrderOperationLedger.EventMaxBytes),
                DevelopmentOrderOperationLedger.EventMaxBytes);
        }

        private string ModelDispatchPath(int sequence) =>
            journalPath + ".model-dispatch-" + sequence.ToString(CultureInfo.InvariantCulture);

        private (string Path, byte[] Bytes) BoundModelDispatch(OrderOperationReservation reservation, OrderS01Accepted? accepted, OrderImportedModelContext? imported)
        {
            RequireOrderStorage();
            DevelopmentOrderClaim claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            OrderCheck.Require(reservation.Version == 4 && reservation.Kind == "model"
                && reservation.Step == (accepted is null && imported is null ? "S01" : "S02")
                && reservation.SnapshotHash is null && reservation.ReservedSeconds > 0 && reservation.ObservedUtcTicks > 0,
                "ORDER_MODEL_DISPATCH_RESERVATION");
            (reservation.Assignment ?? throw new InvalidOperationException("ORDER_OPERATION_ASSIGNMENT")).Validate();
            string prefix = claim.JobId + ":";
            string id = reservation.OperationId;
            if (!id.StartsWith(prefix, StringComparison.Ordinal)
                || !int.TryParse(id.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int sequence)
                || sequence is < 1 or > OrderCandidateCheckpoint.MaxSequence
                || id != prefix + sequence.ToString(CultureInfo.InvariantCulture))
                throw new InvalidOperationException("ORDER_MODEL_DISPATCH_SEQUENCE");
            OrderCheck.Require(accepted is null || imported is null, "ORDER_FORMATTER_PREDECESSOR");
            if (imported is not null)
            {
                imported.Descriptor.RequireEvidence(this, imported.Source);
                OrderFormatterCorrection.RequireProtectedReservation(this, claim, imported, reservation);
            }
            string inputHash = imported is not null ? OrderCandidateCheckpoint.FormatterInputHash(claim, imported.Descriptor)
                : accepted is null ? claim.Binding.CalculatorBaselineHash : OrderCandidateCheckpoint.FormatterInputHash(claim, accepted);
            byte[] bytes = OrderStorageJson.Encode(new ModelDispatchReceipt(imported is not null ? 3 : accepted is null ? 1 : 2,
                claim.ArchiveHash, reservation, inputHash), DevelopmentOrderOperationLedger.EventMaxBytes);
            return (ModelDispatchPath(sequence), bytes);
        }

        // The status execution host obtains this permit exclusively in a fresh
        // Persist callback. Recovery does not issue it. A private intent file
        // alone cannot establish that a recovered reservation was never sent.
        internal void AuthorizeFreshStatusDispatch(DevelopmentOrderOperationLedger acknowledged,
            OrderOperationReservation reservation)
        {
            var claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            OrderStatusAuthority.RequireIdentity(claim.Binding);
            OrderCheck.Require(acknowledged.Pending == reservation && acknowledged.ArchiveHash == claim.ArchiveHash
                && acknowledged.PolicyHash == claim.Binding.PolicyHash && reservation.Kind is "model" or "guest",
                "ORDER_STATUS_DISPATCH_PENDING");
            OrderCheck.Require(Interlocked.CompareExchange(ref freshStatusReservation, reservation, null) is null,
                "ORDER_STATUS_DISPATCH_PREPARED");
        }

        internal void ConsumeFreshStatusDispatch(DevelopmentOrderOperationLedger acknowledged,
            OrderOperationReservation reservation)
        {
            var claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            OrderStatusAuthority.RequireIdentity(claim.Binding);
            OrderCheck.Require(acknowledged.Pending == reservation && acknowledged.ArchiveHash == claim.ArchiveHash
                && acknowledged.PolicyHash == claim.Binding.PolicyHash && reservation.Kind is "model" or "guest",
                "ORDER_STATUS_DISPATCH_PENDING");
            var prepared = Volatile.Read(ref freshStatusReservation);
            OrderCheck.Require(prepared is not null && prepared == reservation
                && ReferenceEquals(Interlocked.CompareExchange(ref freshStatusReservation, null, prepared), prepared),
                "ORDER_STATUS_DISPATCH_NOT_FRESH");
            if (reservation.Kind == "model")
                ConsumeOrderModelDispatch(acknowledged, reservation);
            else
                ConsumeOrderGuestDispatch(acknowledged, reservation);
        }

        // This is a private once-only intent, not an outcome or fresh ack.
        // Consume before calling the external provider; never on replay.
        internal void ConsumeOrderModelDispatch(DevelopmentOrderOperationLedger acknowledged,
            OrderOperationReservation reservation, OrderImportedModelContext? imported = null)
        {
            OrderCheck.Require(acknowledged.ImportedS01 == imported?.Descriptor, "ORDER_IMPORTED_S02_DISPATCH");
            if (imported?.Correction is not null)
                OrderFormatterCorrection.RequirePending(CurrentOrder ?? throw new InvalidOperationException("Order claim missing."),
                    acknowledged, imported, reservation);
            var accepted = reservation.Step == "S02" && imported is null
                ? acknowledged.AcceptedS01 ?? throw new InvalidOperationException("ORDER_FORMATTER_PREDECESSOR")
                : null;
            var (path, bytes) = BoundModelDispatch(reservation, accepted, imported);
            DevelopmentOrderClaim claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            OrderCheck.Require(acknowledged.Pending == reservation && acknowledged.ArchiveHash == claim.ArchiveHash,
                "ORDER_MODEL_DISPATCH_PENDING");
            if (RegularFileExists(path))
                throw new InvalidOperationException("Order model dispatch already consumed.");
            var limits = acknowledged.CurrentLimits ?? throw new InvalidOperationException("Order budget missing.");
            _ = acknowledged.DispatchAllowance(limits, reservation.OperationId, DateTime.UtcNow.Ticks);
            WriteNew(path, bytes);
            RequireOrderModelDispatch(reservation, accepted, imported);
        }

        internal void RequireOrderModelDispatch(OrderOperationReservation reservation, OrderS01Accepted? accepted = null, OrderImportedModelContext? imported = null)
        {
            var (path, expected) = BoundModelDispatch(reservation, accepted, imported);
            if (!RegularFileExists(path))
                throw new InvalidOperationException("Order model dispatch receipt missing.");
            validatePrivateEntry!(path, false);
            byte[] bytes = DevelopmentJobEvidence.ReadBoundedFile(path, DevelopmentOrderOperationLedger.EventMaxBytes);
            OrderCheck.Require(bytes.AsSpan().SequenceEqual(expected), "ORDER_MODEL_DISPATCH_BYTES");
        }

        private string GuestReportPath(int sequence)
        {
            OrderCheck.Require(sequence is >= 1 and <= OrderCandidateCheckpoint.MaxSequence, "ORDER_GUEST_REPORT_SEQUENCE");
            return journalPath + ".guest-report-" + sequence.ToString(CultureInfo.InvariantCulture);
        }

        private string SnapshotManifestPath(int sequence) =>
            journalPath + ".snapshot-" + sequence.ToString(CultureInfo.InvariantCulture);

        private int BoundGuestSequence(OrderOperationReservation reservation)
        {
            RequireOrderStorage();
            DevelopmentOrderClaim claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            _ = DevelopmentOrderGuestReconciliation.RunId(reservation);
            string prefix = claim.JobId + ":";
            string id = reservation.OperationId;
            if (!id.StartsWith(prefix, StringComparison.Ordinal)
                || !int.TryParse(id.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int sequence)
                || sequence is < 1 or > OrderCandidateCheckpoint.MaxSequence
                || id != prefix + sequence.ToString(CultureInfo.InvariantCulture))
                throw new InvalidOperationException("ORDER_GUEST_REPORT_SEQUENCE");
            return sequence;
        }

        // Store before the fresh reservation is acknowledged. An orphan file
        // is not permission to dispatch or to replace a reserved identity.
        internal void StoreOrderSnapshotManifest(OrderOperationReservation reservation, byte[] bytes)
        {
            string path = SnapshotManifestPath(BoundGuestSequence(reservation));
            DevelopmentOrderSnapshot.ValidateBytes(bytes, "Demo.csproj", reservation.SnapshotHash);
            if (RegularFileExists(path))
                throw new InvalidOperationException("Order snapshot manifest already exists.");
            WriteNew(path, bytes);
            _ = RequireOrderSnapshotManifest(reservation);
        }

        internal byte[] RequireOrderSnapshotManifest(OrderOperationReservation reservation)
        {
            string path = SnapshotManifestPath(BoundGuestSequence(reservation));
            if (!RegularFileExists(path))
                throw new InvalidOperationException("Order snapshot manifest missing.");
            validatePrivateEntry!(path, false);
            byte[] bytes = DevelopmentJobEvidence.ReadBoundedFile(path, DevelopmentOrderSnapshot.MaxManifestBytes);
            DevelopmentOrderSnapshot.ValidateBytes(bytes, "Demo.csproj", reservation.SnapshotHash);
            return bytes;
        }

        private string GuestDispatchPath(int sequence) =>
            journalPath + ".guest-dispatch-" + sequence.ToString(CultureInfo.InvariantCulture);

        private byte[] GuestDispatchBytes(OrderOperationReservation reservation)
        {
            DevelopmentOrderClaim claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            return OrderStorageJson.Encode(new GuestDispatchReceipt(1, claim.ArchiveHash, reservation,
                DevelopmentOrderGuestReconciliation.RunId(reservation)), DevelopmentOrderOperationLedger.EventMaxBytes);
        }

        // A one-shot private intent receipt, not a workflow transition or
        // proof that sbx create succeeded. Only the trusted host may consume
        // it after a fresh journal ack. A recovered ledger is not a fresh ack.
        internal void ConsumeOrderGuestDispatch(DevelopmentOrderOperationLedger acknowledged,
            OrderOperationReservation reservation)
        {
            string path = GuestDispatchPath(BoundGuestSequence(reservation));
            DevelopmentOrderClaim claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            OrderCheck.Require(acknowledged.Pending == reservation && acknowledged.ArchiveHash == claim.ArchiveHash,
                "ORDER_GUEST_DISPATCH_PENDING");
            _ = RequireOrderSnapshotManifest(reservation);
            if (RegularFileExists(path))
                throw new InvalidOperationException("Order guest dispatch already consumed.");
            var limits = acknowledged.CurrentLimits ?? throw new InvalidOperationException("Order budget missing.");
            _ = acknowledged.DispatchAllowance(limits, reservation.OperationId, DateTime.UtcNow.Ticks);
            WriteNew(path, GuestDispatchBytes(reservation));
            RequireOrderGuestDispatch(reservation);
        }

        internal void RequireOrderGuestDispatch(OrderOperationReservation reservation)
        {
            string path = GuestDispatchPath(BoundGuestSequence(reservation));
            if (!RegularFileExists(path))
                throw new InvalidOperationException("Order guest dispatch receipt missing.");
            validatePrivateEntry!(path, false);
            byte[] bytes = DevelopmentJobEvidence.ReadBoundedFile(path, DevelopmentOrderOperationLedger.EventMaxBytes);
            OrderCheck.Require(bytes.AsSpan().SequenceEqual(GuestDispatchBytes(reservation)), "ORDER_GUEST_DISPATCH_BYTES");
        }

        private string BoundGuestReportPath(OrderGuestOutcome outcome, OrderOperationReservation reservation)
        {
            int sequence = BoundGuestSequence(reservation);
            DevelopmentOrderClaim claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            outcome.Validate(claim.ArchiveHash, reservation);
            _ = RequireOrderSnapshotManifest(reservation);
            RequireOrderGuestDispatch(reservation);
            OrderCheck.Require(!RegularFileExists(journalPath + ".guest-failure-" + sequence.ToString(CultureInfo.InvariantCulture)),
                "ORDER_GUEST_FAILURE_EXISTS");
            return GuestReportPath(sequence);
        }

        private void ValidateGuestReportBytes(OrderGuestOutcome outcome, byte[] bytes)
        {
            var claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            bool status = claim.Binding.IssueNumber == OrderStatusContract.Issue;
            if (status)
                OrderStatusAuthority.RequireIdentity(claim.Binding);
            OrderCheck.Require(DevelopmentOrderGuestReconciliation.IsSuccessfulReport(outcome.Reservation, bytes)
                && DevelopmentOrderGuestReconciliation.IsStatusReport(outcome.Reservation, bytes) == status
                && DevelopmentJobState.Hash(bytes) == outcome.ReportHash, "ORDER_GUEST_REPORT_BYTES");
        }

        // Only successful, independently observed reports are retained by
        // this slice. Exact original bytes; no normalization or overwrite.
        // This storage API is not an independent absence observation.
        internal void StoreOrderGuestReport(OrderGuestOutcome outcome, OrderOperationReservation reservation, byte[] bytes)
        {
            string path = BoundGuestReportPath(outcome, reservation);
            ValidateGuestReportBytes(outcome, bytes);
            if (RegularFileExists(path))
                throw new InvalidOperationException("Order guest report already exists.");
            WriteNew(path, bytes);
            _ = RequireOrderGuestReport(outcome, reservation);
        }

        internal byte[] RequireOrderGuestReport(OrderGuestOutcome outcome, OrderOperationReservation reservation)
        {
            string path = BoundGuestReportPath(outcome, reservation);
            if (!RegularFileExists(path))
                throw new InvalidOperationException("Order guest report missing.");
            validatePrivateEntry!(path, false);
            byte[] bytes = DevelopmentJobEvidence.ReadBoundedFile(path, DevelopmentOrderGuestReconciliation.MaxReportBytes);
            ValidateGuestReportBytes(outcome, bytes);
            return bytes;
        }

        // A failure has a separate immutable slot. It cannot be read as a
        // successful report, settle Pending, return budget or grant dispatch.
        internal void StoreOrderGuestFailure(OrderGuestFailure failure, byte[] bytes)
        {
            var reservation = failure.Reservation;
            int sequence = BoundGuestSequence(reservation);
            var claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            _ = RequireOrderSnapshotManifest(reservation);
            RequireOrderGuestDispatch(reservation);
            failure.Validate(claim.ArchiveHash, reservation, bytes);
            string path = journalPath + ".guest-failure-" + sequence.ToString(CultureInfo.InvariantCulture);
            OrderCheck.Require(!RegularFileExists(path) && !RegularFileExists(GuestReportPath(sequence)),
                "ORDER_GUEST_FAILURE_EXISTS");
            WriteNew(path, OrderStorageJson.Encode(new OrderGuestFailureReceipt(failure, bytes),
                OrderGuestFailureReceipt.MaxBytes));
            _ = RequireOrderGuestFailure(failure);
        }

        internal OrderGuestFailure ReadOrderGuestFailure(OrderOperationReservation reservation) =>
            ReadOrderGuestFailureReceipt(reservation).Failure;

        internal byte[] RequireOrderGuestFailure(OrderGuestFailure failure)
        {
            var receipt = ReadOrderGuestFailureReceipt(failure.Reservation);
            OrderCheck.Require(receipt.Failure == failure, "ORDER_GUEST_FAILURE_RECEIPT");
            return receipt.Report;
        }

        private OrderGuestFailureReceipt ReadOrderGuestFailureReceipt(OrderOperationReservation reservation)
        {
            int sequence = BoundGuestSequence(reservation);
            var claim = CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
            _ = RequireOrderSnapshotManifest(reservation);
            RequireOrderGuestDispatch(reservation);
            string path = journalPath + ".guest-failure-" + sequence.ToString(CultureInfo.InvariantCulture);
            OrderCheck.Require(RegularFileExists(path) && !RegularFileExists(GuestReportPath(sequence)),
                "ORDER_GUEST_FAILURE_MISSING");
            validatePrivateEntry!(path, false);
            var receipt = OrderStorageJson.Decode<OrderGuestFailureReceipt>(
                DevelopmentJobEvidence.ReadBoundedFile(path, OrderGuestFailureReceipt.MaxBytes),
                OrderGuestFailureReceipt.MaxBytes);
            byte[] report = receipt.Report ?? throw new InvalidOperationException("ORDER_GUEST_FAILURE_RECEIPT");
            receipt.Failure.Validate(claim.ArchiveHash, reservation, report);
            return receipt;
        }

        internal FileStream AcquireOrderSandboxBackend()
        {
            RequireOrderStorage();
            return AcquireSandboxBackendCore(Path.GetDirectoryName(journalPath)!, validatePrivateEntry);
        }

        private void RequireOrderStorage()
        {
            if (RegularFileExists(statePath[..^5] + OrderAbandonment.Suffix)
                || RegularFileExists(statePath[..^5] + FailedPairDisposition.Suffix))
                throw new InvalidOperationException("ORDER_ABANDONED");
            _ = RequireArchivedOrder();
            if (validatePrivateEntry is null)
                throw new InvalidOperationException("Private order journal policy required.");
            validatePrivateEntry(Path.GetDirectoryName(journalPath)!, true);
        }

        private void RequireV1()
        {
            CheckOpen();
            if (orderClaim)
                throw new InvalidOperationException("V1 operation rejected on an order lease.");
        }

        internal DevelopmentJobState RequireCurrent()
        {
            RequireV1();
            if (Current is null || Read() != Current)
                throw new InvalidOperationException("Recovery claim missing or changed.");
            return Current;
        }

        private DevelopmentJobState? Read()
        {
            if (!RegularFileExists(statePath))
                return null;
            validatePrivateEntry?.Invoke(statePath, false);
            return ReadState(statePath, issue);
        }

        internal void Claim(DevelopmentJobState initial)
        {
            RequireV1();
            initial.Validate();
            if (legacyClaim is not null || RegularFileExists(legacyPath)
                || Current is not null || initial.Stage != DevelopmentJobState.Accepted
                || initial.Identity.IssueNumber != issue || Read() is not null)
                throw new InvalidOperationException("An existing recovery claim cannot be replaced.");
            Write(initial, replace: false);
        }

        // Existing issue-journal/non-publication paths do not acquire recovery
        // authority. They still use the very same issue lease, and leave a
        // durable blocker on interruption rather than bypassing ownership.
        internal void ClaimLegacy(string jobId)
        {
            RequireV1();
            if (!DevelopmentPublicationPolicy.IsSha(jobId, 32)
                || legacyClaim is not null || Current is not null || Read() is not null
                || RegularFileExists(legacyPath))
                throw new InvalidOperationException("Existing issue claim cannot be replaced.");
            byte[] bytes = System.Text.Encoding.ASCII.GetBytes("v1:" + jobId);
            using (var stream = OpenPrivateFile(legacyPath, FileMode.CreateNew, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            validatePrivateEntry?.Invoke(legacyPath, false);
            legacyClaim = bytes;
        }

        internal void CompleteLegacy()
        {
            RequireV1();
            if (legacyClaim is null || !RegularFileExists(legacyPath))
                throw new InvalidOperationException("Non-recoverable issue claim missing.");
            validatePrivateEntry?.Invoke(legacyPath, false);
            if (!legacyClaim.SequenceEqual(DevelopmentJobEvidence.ReadBoundedFile(legacyPath, 64)))
                throw new InvalidOperationException("Non-recoverable issue claim changed.");
            File.Delete(legacyPath);
            legacyClaim = null;
        }

        internal void Commit(DevelopmentJobState next)
        {
            RequireV1();
            if (Current is null || Read() != Current)
                throw new InvalidOperationException("Recovery claim missing or changed.");
            DevelopmentJobState.ValidateTransition(Current, next);
            Write(next, replace: true);
        }

        private void Write(DevelopmentJobState next, bool replace)
        {
            byte[] bytes = next.Serialize();
            if (RegularFileExists(nextPath))
                throw new InvalidOperationException("Uncommitted recovery state requires reconciliation.");
            // Same-directory temporary file, exclusively created. Flush the
            // contents before rename. This is a process-crash checkpoint,
            // not a claim of guaranteed durability through power loss.
            WriteNew(nextPath, bytes);
            File.Move(nextPath, statePath, overwrite: replace);
            Current = Read();
            if (Current != next)
                throw new InvalidOperationException("Recovery checkpoint readback failed.");
        }

        private void WriteNew(string path, byte[] bytes)
        {
            using (var stream = OpenPrivateFile(path, FileMode.CreateNew, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            validatePrivateEntry?.Invoke(path, false);
        }

        private FileStream OpenPrivateFile(string path, FileMode mode, FileOptions options)
        {
            if (OperatingSystem.IsWindows() && mode == FileMode.CreateNew && validatePrivateEntry is not null)
                return DevelopmentJobStateRoot.CreateWindowsPrivateFile(path, options);
            var settings = new FileStreamOptions
            {
                Mode = mode,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                Options = options
            };
            if (!OperatingSystem.IsWindows() && mode == FileMode.CreateNew)
                settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            return new FileStream(path, settings);
        }

        private void CheckOpen()
        {
            ObjectDisposedException.ThrowIf(disposed, this);
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            handle.Dispose();
        }
    }
}
