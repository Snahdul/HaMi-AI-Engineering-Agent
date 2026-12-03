using System.Globalization;
using System.Text.Json;

namespace HaMi.Agentic.Cli.Features.Development;

// Read-only observations supplied by the offline fixture. These records are not
// an authenticated GitHub client, a durable archive or runtime capabilities.
internal sealed record OrderIssueObservation(
    string Repository, long IssueId, int Number, string Title, long AuthorId, string AuthorLogin,
    bool IsOpen, bool IsActive, byte[] Body, DateTimeOffset ObservedAt,
    bool CompleteHistory, OrderCommentObservation[] Comments);

internal sealed record OrderCommentObservation(
    long Id, long AuthorId, string AuthorLogin, string Body, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

internal sealed record OrderReviewedProfile(
    string Repository, long OwnerId, string OwnerLogin, string BaseCommit,
    string ContractHash, string ScopeHash, string PolicyHash,
    string CalculatorBaselineHash, string FormatterBaselineHash);

internal sealed record OrderBinding(
    string Repository, long IssueId, int IssueNumber, int Revision, string OrderHash,
    string BaseCommit, long ApprovalCommentId, long OwnerId, string OwnerLogin,
    string ContractHash, string ScopeHash, string PolicyHash,
    string CalculatorBaselineHash, string FormatterBaselineHash);

internal sealed class DevelopmentOrderApproval
{
    private DevelopmentOrderApproval(DevelopmentOrder order, OrderBinding binding,
        string title, DateTimeOffset observedAt, OrderCommentObservation comment,
        DevelopmentOrderBudgetPolicy budgetPolicy, OrderOperationLimits effectiveLimits)
    {
        BudgetPolicy = budgetPolicy;
        EffectiveLimits = effectiveLimits;
        Order = order;
        Binding = binding;
        Title = title;
        ObservedAt = observedAt;
        Comment = comment;
    }

    internal DevelopmentOrder Order { get; }
    internal OrderBinding Binding { get; }
    internal string Title { get; }
    internal DateTimeOffset ObservedAt { get; }
    internal OrderCommentObservation Comment { get; }
    internal DevelopmentOrderBudgetPolicy BudgetPolicy { get; }
    internal OrderOperationLimits EffectiveLimits { get; }

    internal static DevelopmentOrderApproval Observe(OrderIssueObservation issue, OrderReviewedProfile profile,
        DevelopmentOrderBudgetPolicy budgetPolicy) => ObserveCore(issue, profile, budgetPolicy, status: null);

    // Explicit entry point, separate from the historical Pair path. A reviewed
    // profile is supplied by the host, never inferred from the issue being read.
    internal static DevelopmentOrderApproval ObserveStatus(OrderIssueObservation issue, OrderStatusAuthority status) =>
        ObserveCore(issue, status.Profile, status.Policy, status);

    // Current authority is still independently re-observed before every
    // effect. Only the original historical observation supplies the replay
    // timestamp, so an already accepted assignment does not become invalid.
    internal static DevelopmentOrderApproval RestoreStatus(DevelopmentOrderApproval current, DevelopmentOrderArchive archive)
    {
        OrderStatusAuthority.RequireIdentity(current.Binding);
        OrderCheck.Require(current.BudgetPolicy.StatusProfile && current.Binding == archive.Binding
            && current.Order.Plan == archive.Plan && current.Comment == archive.Comment
            && current.Title == archive.Title && current.BudgetPolicy.Source == archive.BudgetPolicy
            && current.EffectiveLimits == archive.EffectiveLimits && current.ObservedAt >= archive.ObservedAt,
            "ORDER_STATUS_REENTRY_AUTHORITY");
        var restored = new DevelopmentOrderApproval(current.Order, current.Binding, current.Title,
            archive.ObservedAt, current.Comment, current.BudgetPolicy, current.EffectiveLimits);
        OrderCheck.Require(DevelopmentOrderArchive.From(restored) == archive, "ORDER_STATUS_REENTRY_ARCHIVE");
        return restored;
    }

    // Read-only approval evidence. No budget resolution, claim or runtime capability.
    internal sealed record ApprovedContractObservation(DevelopmentOrder Order, long IssueId,
        long OwnerId, string OwnerLogin, DateTimeOffset ObservedAt, OrderCommentObservation Comment);

    internal static ApprovedContractObservation ObserveContract(OrderIssueObservation issue,
        DevelopmentOrder.ReviewedBinding binding, long reviewedIssueId, long ownerId, string ownerLogin)
    {
        ArgumentNullException.ThrowIfNull(binding);
        RequireIssueAuthority(issue, binding.Repository, ownerId, ownerLogin);
        OrderCheck.Require(reviewedIssueId > 0 && issue.IssueId == reviewedIssueId
            && issue.Number == binding.IssueNumber && issue.Title == binding.Title
            && OrderCheck.Commit(binding.BaseCommit), "ORDER_OBSERVATION_BINDING");
        DevelopmentOrder order = DevelopmentOrder.ParseContractIssueBody(issue.Body, binding);
        OrderCommentObservation latest = RequireApproval(issue, order, ownerId, ownerLogin, binding.BaseCommit);
        return new(order, issue.IssueId, ownerId, ownerLogin, issue.ObservedAt, latest);
    }

    // Pins are supplied by reviewed host configuration, never by the issue or model.
    // The host must inspect actual assets independently before supplying observedAssets.
    internal sealed record ContractExecutionAssets(string BaseTree, string CatalogHash,
        string VerifierHash, string BaselineManifestHash);
    internal sealed record ReviewedContractExecution(DevelopmentOrder.ReviewedBinding Binding,
        long IssueId, long OwnerId, string OwnerLogin, string PlanHash, string PolicyHash,
        ContractExecutionAssets Assets);
    internal sealed record AuthorizedContractObservation(ApprovedContractObservation Approval,
        string ScopeHash, string ContractHash, DevelopmentOrderBudgetPolicy Policy,
        ContractOperationLimits EffectiveLimits, ContractExecutionAssets Assets);

    // Produces the identity and allocation for the future claim/ledger binding.
    // No dispatch, file access or bypass of reservation/approval checks occurs here.
    internal static AuthorizedContractObservation AuthorizeContract(OrderIssueObservation issue,
        ReviewedContractExecution reviewed, DevelopmentOrderBudgetPolicy policy, ContractExecutionAssets observedAssets)
    {
        ArgumentNullException.ThrowIfNull(reviewed);
        ArgumentNullException.ThrowIfNull(policy);
        OrderCheck.Require(OrderCheck.Hash(reviewed.PlanHash), "ORDER_CONTRACT_PLAN_BINDING");
        OrderCheck.Require(OrderCheck.Hash(reviewed.PolicyHash) && policy.Sha256 == reviewed.PolicyHash,
            "ORDER_CONTRACT_POLICY_BINDING");
        var assets = reviewed.Assets;
        OrderCheck.Require(assets is not null && OrderCheck.Commit(assets.BaseTree)
            && OrderCheck.Hash(assets.CatalogHash) && OrderCheck.Hash(assets.VerifierHash)
            && OrderCheck.Hash(assets.BaselineManifestHash) && assets == observedAssets,
            "ORDER_CONTRACT_ASSET_BINDING");

        ApprovedContractObservation approved = ObserveContract(issue, reviewed.Binding, reviewed.IssueId,
            reviewed.OwnerId, reviewed.OwnerLogin);
        OrderCheck.Require(approved.Order.Sha256 == reviewed.PlanHash, "ORDER_CONTRACT_PLAN_BINDING");
        ContractOperationLimits limits = policy.ResolveContract(approved.Order);
        JsonElement plan = approved.Order.Document;
        string scopeHash = DevelopmentJobState.Hash(OrderStorageJson.Encode(new
        {
            Version = 1,
            Steps = plan.GetProperty("steps").EnumerateArray().Select(step => new
            {
                Id = step.GetProperty("id").GetString(),
                Competencies = step.GetProperty("competencies"),
                Paths = step.GetProperty("allowedWritePaths"),
                Inputs = step.GetProperty("inputs"),
                Outputs = step.GetProperty("outputs"),
                Verifier = step.GetProperty("verifier").GetString()
            }).ToArray(),
            FinalVerifier = plan.GetProperty("finalVerification").GetProperty("verifier").GetString()
        }, DevelopmentJobState.MaxBytes));
        string contractHash = DevelopmentJobState.Hash(OrderStorageJson.Encode(new
        {
            Version = 1,
            reviewed.Binding.Repository,
            reviewed.IssueId,
            reviewed.Binding.IssueNumber,
            reviewed.Binding.Revision,
            reviewed.OwnerId,
            reviewed.OwnerLogin,
            reviewed.Binding.BaseCommit,
            reviewed.Binding.ContractId,
            reviewed.PlanHash,
            ScopeHash = scopeHash,
            reviewed.PolicyHash,
            Assets = observedAssets,
            Limits = limits
        }, DevelopmentJobState.MaxBytes));
        return new(approved, scopeHash, contractHash, policy, limits, observedAssets);
    }

    private static void RequireIssueAuthority(OrderIssueObservation issue, string repository,
        long ownerId, string ownerLogin)
    {
        OrderCheck.Require(issue.Repository == repository && issue.IssueId > 0
            && issue.Number > 0 && ownerId > 0 && OrderCheck.Text(ownerLogin, 100)
            && issue.AuthorId == ownerId && issue.AuthorLogin == ownerLogin
            && issue.IsOpen && issue.IsActive && issue.ObservedAt != default, "ORDER_ISSUE_AUTHORITY");
    }

    private static OrderCommentObservation RequireApproval(OrderIssueObservation issue, DevelopmentOrder order,
        long approvedOwnerId, string approvedOwnerLogin, string baseCommit)
    {
        int revision = order.Document.GetProperty("revision").GetInt32();
        OrderCheck.Require(issue.CompleteHistory && issue.Comments.Length <= 256, "ORDER_APPROVAL_HISTORY");
        var ids = new HashSet<long>();
        var decisions = new List<OrderCommentObservation>();
        foreach (OrderCommentObservation comment in issue.Comments)
        {
            OrderCheck.Require(comment.Id > 0 && ids.Add(comment.Id) && comment.AuthorId > 0
                && OrderCheck.Text(comment.AuthorLogin, 100) && comment.Body.Length <= 64 * 1024
                && comment.CreatedAt != default && comment.CreatedAt <= comment.UpdatedAt
                && comment.UpdatedAt <= issue.ObservedAt, "ORDER_COMMENT_OBSERVATION");
            bool ownerId = comment.AuthorId == approvedOwnerId;
            bool ownerLogin = comment.AuthorLogin == approvedOwnerLogin;
            OrderCheck.Require(ownerId == ownerLogin, "ORDER_COMMENT_AUTHORITY");
            if (!ownerId)
                continue;
            if (!comment.Body.Contains("HaMi-Order-Approval", StringComparison.Ordinal)
                && !comment.Body.Contains("HaMi-Order-Revoke", StringComparison.Ordinal))
                continue;

            // Owner decision markers are whole, immutable, canonical comment bodies.
            // Malformed or edited owner decisions stop the observation, even if older.
            string[] parts = comment.Body.Split(' ');
            bool approval = parts[0] == "HaMi-Order-Approval:";
            bool revoke = parts[0] == "HaMi-Order-Revoke:";
            OrderCheck.Require(((approval && parts.Length == 5) || (revoke && parts.Length == 4))
                && parts[1] == "v1"
                && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                && number is >= 1 and <= 1000 && parts[2] == number.ToString(CultureInfo.InvariantCulture)
                && OrderCheck.Hash(parts[3]) && (!approval || OrderCheck.Commit(parts[4]))
                && comment.UpdatedAt == comment.CreatedAt, "ORDER_APPROVAL_MARKER");
            decisions.Add(comment);
        }

        OrderCheck.Require(decisions.Count > 0
            && decisions.Select(c => c.CreatedAt).Distinct().Count() == decisions.Count, "ORDER_APPROVAL_AMBIGUOUS");
        OrderCommentObservation latest = decisions.OrderBy(c => c.CreatedAt).Last();
        string expected = FormattableString.Invariant($"HaMi-Order-Approval: v1 {revision} {order.Sha256} {baseCommit}");
        OrderCheck.Require(latest.Body == expected, "ORDER_APPROVAL_STALE_OR_REVOKED");
        return latest;
    }

    private static DevelopmentOrderApproval ObserveCore(OrderIssueObservation issue, OrderReviewedProfile profile,
        DevelopmentOrderBudgetPolicy budgetPolicy, OrderStatusAuthority? status)
    {
        RequireIssueAuthority(issue, profile.Repository, profile.OwnerId, profile.OwnerLogin);
        OrderCheck.Require(OrderCheck.Commit(profile.BaseCommit) && OrderCheck.Hash(profile.ContractHash)
            && OrderCheck.Hash(profile.ScopeHash) && OrderCheck.Hash(profile.PolicyHash)
            && OrderCheck.Hash(profile.CalculatorBaselineHash) && OrderCheck.Hash(profile.FormatterBaselineHash),
            "ORDER_REVIEW_PROFILE");

        OrderCheck.Require(budgetPolicy.Sha256 == profile.PolicyHash, "ORDER_BUDGET_POLICY_BINDING");
        DevelopmentOrder order = status is null ? DevelopmentOrder.ParseIssueBody(issue.Body)
            : DevelopmentOrder.ParseStatusIssueBody(issue.Body);
        status?.RequireObservation(issue, order);
        OrderOperationLimits effectiveLimits = budgetPolicy.Resolve(order);
        JsonElement plan = order.Document;
        int revision = plan.GetProperty("revision").GetInt32();
        OrderCheck.Require(plan.GetProperty("repository").GetString() == issue.Repository
            && plan.GetProperty("issueNumber").GetInt32() == issue.Number
            && plan.GetProperty("title").GetString() == issue.Title
            && plan.GetProperty("baseCommit").GetString() == profile.BaseCommit, "ORDER_OBSERVATION_BINDING");

        OrderCommentObservation latest = RequireApproval(issue, order, profile.OwnerId, profile.OwnerLogin, profile.BaseCommit);

        return new DevelopmentOrderApproval(order, new OrderBinding(issue.Repository, issue.IssueId, issue.Number,
            revision, order.Sha256, profile.BaseCommit, latest.Id, profile.OwnerId, profile.OwnerLogin,
            profile.ContractHash, profile.ScopeHash, profile.PolicyHash, profile.CalculatorBaselineHash,
            profile.FormatterBaselineHash), issue.Title, issue.ObservedAt, latest, budgetPolicy, effectiveLimits);
    }
}

internal static class OrderCheck
{
    internal static bool Hash(string? value) =>
        value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    internal static bool Commit(string? value) =>
        value is { Length: 40 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static bool Text(string? value, int max) =>
        value is not null && value.Length <= max && !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);

    internal static void Require(bool condition, string reason)
    {
        if (!condition)
            throw new InvalidOperationException(reason);
    }
}
