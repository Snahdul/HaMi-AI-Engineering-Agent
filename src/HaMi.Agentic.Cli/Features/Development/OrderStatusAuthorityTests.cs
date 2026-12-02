using System.Text;
using System.Text.Json.Nodes;

namespace HaMi.Agentic.Cli.Features.Development;

internal static class OrderStatusAuthorityTests
{
    internal static async Task SelfTestAsync(string repo)
    {
        string plan = File.ReadAllText(Path.Combine(repo, "samples/DevelopmentOrder/execution-status-order.fixture.json"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        byte[] Body(string json) => Encoding.UTF8.GetBytes("```hami-order-json\n" + json + "```\n");
        var order = DevelopmentOrder.ParseStatusIssueBody(Body(plan));
        string commit = order.Document.GetProperty("baseCommit").GetString()!;
        var authority = await OrderStatusAuthority.InspectAsync(repo, commit, order.Sha256, CancellationToken.None);
        var second = await OrderStatusAuthority.InspectAsync(repo, commit, order.Sha256, CancellationToken.None);
        OrderCheck.Require(authority.Profile == second.Profile && authority.Tree == second.Tree
            && authority.CatalogHash == OrderAgentCatalog.CreateStatus(OrderStatusAuthority.Model).Sha256
            && authority.VerifierHash == OrderStatusAuthority.VerifierDigest()
            && authority.Policy.Resolve(order) == OrderStatusAuthority.Limits && authority.Policy.AgentSelectionEnabled
            && authority.Profile.CalculatorBaselineHash != authority.Profile.FormatterBaselineHash,
            "ORDER_STATUS_AUTHORITY_FIXTURE");
        // Synthetic observation only. No account, registry, API or live host.
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var marker = new OrderCommentObservation(1, OrderStatusAuthority.OwnerId, OrderStatusAuthority.OwnerLogin,
            $"HaMi-Order-Approval: v1 1 {order.Sha256} {commit}", now.AddMinutes(-1), now.AddMinutes(-1));
        var issue = new OrderIssueObservation(GitHubIssueGateway.Repository, OrderStatusAuthority.IssueId,
            OrderStatusContract.Issue, OrderStatusContract.Title, OrderStatusAuthority.OwnerId, OrderStatusAuthority.OwnerLogin,
            true, true, Body(plan), now, true, [marker]);
        var approval = DevelopmentOrderApproval.ObserveStatus(issue, authority);
        var archive = DevelopmentOrderArchive.From(approval);
        byte[] bytes = archive.Serialize();
        var claim = DevelopmentOrderClaim.Create(Guid.NewGuid().ToString("N"), approval.Binding, DevelopmentJobState.Hash(bytes));
        OrderCheck.Require(DevelopmentOrderArchive.Parse(bytes, claim) == archive
            && approval.Binding.ContractHash == authority.Profile.ContractHash, "ORDER_STATUS_ARCHIVE_FIXTURE");
        Reject(() => DevelopmentOrderApproval.Observe(issue, authority.Profile, authority.Policy));
        Reject(() => DevelopmentOrderApproval.ObserveStatus(issue with { IsActive = false }, authority));
        Reject(() => DevelopmentOrderApproval.ObserveStatus(issue with { IssueId = 1 }, authority));
        Reject(() => DevelopmentOrderApproval.ObserveStatus(issue with { AuthorId = 42 }, authority));
        Reject(() => DevelopmentOrderApproval.ObserveStatus(issue with { CompleteHistory = false }, authority));
        Reject(() => DevelopmentOrderApproval.ObserveStatus(issue with { Comments = [] }, authority));
        Reject(() => DevelopmentOrderApproval.ObserveStatus(issue with { Comments = [marker with { UpdatedAt = now }] }, authority));
        var changed = JsonNode.Parse(plan)!.AsObject();
        changed["goal"] = "Different but structurally valid goal";
        var changedBody = Body(changed.ToJsonString() + "\n");
        var changedOrder = DevelopmentOrder.ParseStatusIssueBody(changedBody);
        Reject(() => DevelopmentOrderApproval.ObserveStatus(issue with
        {
            Body = changedBody,
            Comments = [marker with { Body = $"HaMi-Order-Approval: v1 1 {changedOrder.Sha256} {commit}" }]
        }, authority));
        var different = await OrderStatusAuthority.InspectAsync(repo, commit, changedOrder.Sha256, CancellationToken.None);
        OrderCheck.Require(different.Profile.ContractHash != authority.Profile.ContractHash, "ORDER_STATUS_PLAN_DIGEST");
        Reject(() => DevelopmentOrderArchive.Parse(bytes, claim with { Binding = claim.Binding with { IssueId = 1 } }));
        Reject(() => OrderStatusAuthority.RequireIdentity(claim.Binding with { OwnerId = 42 }));
        Reject(() => OrderStatusAuthority.ReadVerifier("../Other.cs"));
        var legacy = DevelopmentOrderBudgetPolicy.Parse(File.ReadAllBytes(Path.Combine(repo, "policies/development/pair-budget.fixture.policy.json")));
        Reject(() => legacy.Resolve(order));
        Reject(() => authority.Policy.Resolve(DevelopmentOrder.ParseIssueBody(Body(File.ReadAllText(Path.Combine(repo,
            "samples/DevelopmentOrder/pair-order.json")).Replace("\r\n", "\n", StringComparison.Ordinal)))));
        var policy = JsonNode.Parse(authority.Policy.Source)!.AsObject();
        policy["safetyReserveSeconds"] = 149;
        Reject(() => DevelopmentOrderBudgetPolicy.Parse(Encoding.UTF8.GetBytes(policy.ToJsonString())));
        string tree = await DevelopmentWorktreeGuard.GitAsync(repo, "--no-replace-objects", "ls-tree", "-r", "-t", "-z", authority.Tree);
        string blob = "100644 blob " + new string('a', 40) + "\t";
        Reject(() => OrderStatusAuthority.RequireAbsentPaths(tree + blob + OrderStatusContract.ProjectionPath + "\0"));
        Reject(() => OrderStatusAuthority.RequireAbsentPaths(tree + blob + OrderStatusContract.FormatterPath.ToUpperInvariant() + "\0"));
        Reject(() => OrderStatusAuthority.RequireAbsentPaths(tree + blob + "src/HaMi.Agentic.Cli/Features/DEVELOPMENT\0"));
        Console.WriteLine("PASS: #83 reviewed profile, exact Git absence, verifier/catalog/plan digest, owner approval and historical archive; legacy separation; no dispatch.");
    }

    private static void Reject(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException)
        {
            return;
        }
        throw new InvalidOperationException("ORDER_STATUS_AUTHORITY_INVALID_ACCEPTED");
    }
}
