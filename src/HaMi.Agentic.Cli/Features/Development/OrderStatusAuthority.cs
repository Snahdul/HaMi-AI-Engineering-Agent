using System.Text;

namespace HaMi.Agentic.Cli.Features.Development;

// A specific reviewed profile for #83, not an authorization to dispatch.
// The future live host must pin the profile digest independently, observe the
// real owner approval and bind its own reviewed revision before any effect.
internal sealed class OrderStatusAuthority
{
    internal const long IssueId = 6726167842;
    internal const long OwnerId = 55017501;
    internal const string OwnerLogin = "Snahdul";
    internal const string Model = "gpt-5.4-mini";
    internal static readonly OrderOperationLimits Limits = new(4, 3, 1800, 2, 1, 2, 1, 1);
    private static readonly string[] Assets = ["Status.csproj.txt", "StatusFinalProgram.cs.txt",
        "StatusFormatterChecks.cs.txt", "StatusFormatterProgram.cs.txt", "StatusProjectionChecks.cs.txt",
        "StatusProjectionProgram.cs.txt"];

    private OrderStatusAuthority(string planHash, string tree, string catalogHash, string verifierHash,
        string selectorHash, OrderReviewedProfile profile, DevelopmentOrderBudgetPolicy policy)
    {
        PlanHash = planHash;
        Tree = tree;
        CatalogHash = catalogHash;
        VerifierHash = verifierHash;
        SelectorHash = selectorHash;
        Profile = profile;
        Policy = policy;
    }

    internal string PlanHash { get; }
    internal string Tree { get; }
    internal string CatalogHash { get; }
    internal string VerifierHash { get; }
    internal string SelectorHash { get; }
    internal OrderReviewedProfile Profile { get; }
    internal DevelopmentOrderBudgetPolicy Policy { get; }

    internal static DevelopmentOrderBudgetPolicy ReviewedPolicy() => DevelopmentOrderBudgetPolicy.Parse(Encoding.UTF8.GetBytes("""
        {"version":4,"defaults":{"modelCalls":4,"sandboxRuns":3,"elapsedSeconds":1800,"s01ModelCalls":2,"s01SandboxRuns":1,"s02ModelCalls":2,"s02SandboxRuns":1,"finalSandboxRuns":1},"maximums":{"modelCalls":4,"sandboxRuns":3,"elapsedSeconds":1800,"s01ModelCalls":2,"s01SandboxRuns":1,"s02ModelCalls":2,"s02SandboxRuns":1,"finalSandboxRuns":1},"finalVerificationSeconds":420,"safetyReserveSeconds":150}
        """));

    internal static byte[] ReadVerifier(string name)
    {
        OrderCheck.Require(Assets.Contains(name, StringComparer.Ordinal), "ORDER_STATUS_VERIFIER_ASSET");
        using Stream stream = typeof(OrderStatusAuthority).Assembly.GetManifestResourceStream("HaMi.DevelopmentOrder.StatusVerifier." + name)
            ?? throw new InvalidOperationException("ORDER_STATUS_VERIFIER_MISSING");
        OrderCheck.Require(stream.Length is > 0 and <= DevelopmentJobState.MaxBytes, "ORDER_STATUS_VERIFIER_SIZE");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    internal static string VerifierDigest() => Digest(Assets.Select(name => new
    {
        Name = name,
        Hash = DevelopmentJobState.Hash(ReadVerifier(name))
    }).ToArray());

    // Inspect the immutable commit tree, not the current worktree. No
    // checkout, worktree creation, mutation, credential or model operation.
    internal static async Task<OrderStatusAuthority> InspectAsync(string repository, string baseCommit, string reviewedPlanHash,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        OrderCheck.Require(OrderCheck.Commit(baseCommit) && OrderCheck.Hash(reviewedPlanHash), "ORDER_STATUS_REVIEW_PIN");
        string repo = Path.GetFullPath(repository);
        string actual = (await DevelopmentWorktreeGuard.GitAsync(repo, "--no-replace-objects", "rev-parse", "--verify",
            baseCommit + "^{commit}")).Trim();
        string tree = (await DevelopmentWorktreeGuard.GitAsync(repo, "--no-replace-objects", "rev-parse", "--verify",
            baseCommit + "^{tree}")).Trim();
        OrderCheck.Require(actual == baseCommit && OrderCheck.Commit(tree), "ORDER_STATUS_BASELINE_COMMIT");
        string entries = await DevelopmentWorktreeGuard.GitAsync(repo, "--no-replace-objects", "ls-tree", "-r", "-t", "-z", tree);
        cancellationToken.ThrowIfCancellationRequested();
        RequireAbsentPaths(entries);
        return Bind(baseCommit, tree, reviewedPlanHash);
    }

    internal static void RequireAbsentPaths(string entries)
    {
        OrderCheck.Require(entries.Length is > 0 and <= 2 * 1024 * 1024 && entries.EndsWith('\0'), "ORDER_STATUS_BASELINE_TREE");
        var paths = entries.Split('\0')[..^1].Select(entry =>
        {
            int tab = entry.IndexOf('\t');
            OrderCheck.Require(tab > 0 && tab < entry.Length - 1, "ORDER_STATUS_BASELINE_TREE");
            return (Header: entry[..tab], Path: entry[(tab + 1)..]);
        }).ToArray();
        foreach (string target in new[] { OrderStatusContract.ProjectionPath, OrderStatusContract.FormatterPath })
        {
            OrderCheck.Require(!paths.Any(p => string.Equals(p.Path, target, StringComparison.OrdinalIgnoreCase)
                || p.Path.StartsWith(target + "/", StringComparison.OrdinalIgnoreCase)), "ORDER_STATUS_BASELINE_PRESENT");
            for (int slash = target.IndexOf('/'); slash >= 0; slash = target.IndexOf('/', slash + 1))
            {
                string parent = target[..slash];
                var matches = paths.Where(p => string.Equals(p.Path, parent, StringComparison.OrdinalIgnoreCase)).ToArray();
                OrderCheck.Require(matches.Length == 1 && matches[0].Path == parent
                    && matches[0].Header.StartsWith("040000 tree ", StringComparison.Ordinal)
                    && OrderCheck.Commit(matches[0].Header[12..]), "ORDER_STATUS_BASELINE_PARENT");
            }
        }
    }

    private static OrderStatusAuthority Bind(string baseCommit, string tree, string planHash)
    {
        var policy = ReviewedPolicy();
        var catalog = OrderAgentCatalog.CreateStatus(Model);
        var entries = OrderStatusSpecialists.Entries(Model).Where(e => e.Role == "S01")
            .OrderBy(e => e.Profile.Identity.Id, StringComparer.Ordinal).ToArray();
        string selector = OrderAgentSelection.ConfigurationHash(entries, Model);
        string verifier = VerifierDigest();
        string scope = Digest(new { Version = 1, Mode = "add-only", Paths = new[] { OrderStatusContract.ProjectionPath, OrderStatusContract.FormatterPath } });
        string Absent(string path) => Digest(new { Version = 1, BaseCommit = baseCommit, Tree = tree, Path = path, Absent = true });
        string contract = Digest(new
        {
            Version = 1,
            IssueId,
            Issue = OrderStatusContract.Issue,
            OwnerId,
            OwnerLogin,
            BaseCommit = baseCommit,
            Tree = tree,
            PlanHash = planHash,
            ScopeHash = scope,
            PolicyHash = policy.Sha256,
            Model,
            CatalogHash = catalog.Sha256,
            SelectorHash = selector,
            VerifierHash = verifier
        });
        var profile = new OrderReviewedProfile(GitHubIssueGateway.Repository, OwnerId, OwnerLogin, baseCommit, contract,
            scope, policy.Sha256, Absent(OrderStatusContract.ProjectionPath), Absent(OrderStatusContract.FormatterPath));
        return new(planHash, tree, catalog.Sha256, verifier, selector, profile, policy);
    }

    internal void RequireObservation(OrderIssueObservation issue, DevelopmentOrder order)
    {
        OrderCheck.Require(issue.Number == OrderStatusContract.Issue && issue.IssueId == IssueId
            && issue.Title == OrderStatusContract.Title && issue.AuthorId == OwnerId && issue.AuthorLogin == OwnerLogin
            && order.Sha256 == PlanHash, "ORDER_STATUS_REVIEW_BINDING");
    }

    internal static void RequireIdentity(OrderBinding binding) => OrderCheck.Require(
        binding.Repository == GitHubIssueGateway.Repository && binding.IssueId == IssueId
        && binding.IssueNumber == OrderStatusContract.Issue && binding.Revision == 1
        && binding.OwnerId == OwnerId && binding.OwnerLogin == OwnerLogin
        && binding.PolicyHash == ReviewedPolicy().Sha256, "ORDER_STATUS_ARCHIVE_IDENTITY");

    private static string Digest<T>(T value) => DevelopmentJobState.Hash(OrderStorageJson.Encode(value, DevelopmentJobState.MaxBytes));
}
