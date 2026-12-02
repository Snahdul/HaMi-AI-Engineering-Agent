using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using OpenAI.Responses;

namespace HaMi.Agentic.Cli.Features.Development;

internal static class OrderAgentSelectionTests
{
    internal static DevelopmentOrderApproval CreateFixtureApproval(string repo, bool selectionBudget = false) =>
        CreateFixtureApproval(File.ReadAllText(Path.Combine(repo, "samples/DevelopmentOrder/pair-order.json")),
            File.ReadAllBytes(Path.Combine(repo, "policies/development/pair-budget.fixture.policy.json")), selectionBudget);

    internal static DevelopmentOrderApproval CreateFixtureApproval(string plan, byte[] policyBytes, bool selectionBudget)
    {
        // Same reviewed synthetic plan as the order/handover tests; no account or GitHub access.
        plan = plan.Replace("\r\n", "\n", StringComparison.Ordinal);
        byte[] body = Encoding.UTF8.GetBytes("\x60\x60\x60hami-order-json\n" + plan + "\x60\x60\x60\n");
        var order = DevelopmentOrder.ParseIssueBody(body);
        if (selectionBudget)
        {
            var json = JsonNode.Parse(Encoding.UTF8.GetString(policyBytes))!.AsObject();
            json["version"] = 3;
            policyBytes = Encoding.UTF8.GetBytes(json.ToJsonString());
        }
        var policy = DevelopmentOrderBudgetPolicy.Parse(policyBytes);
        string hash = DevelopmentJobState.Hash(Encoding.UTF8.GetBytes("selection fixture only"));
        var document = order.Document;
        string repository = document.GetProperty("repository").GetString()!;
        string baseCommit = document.GetProperty("baseCommit").GetString()!;
        DateTimeOffset time = DateTimeOffset.UtcNow.AddMinutes(-2);
        var profile = new OrderReviewedProfile(repository, 42, "fixture-owner", baseCommit, hash, hash,
            policy.Sha256, hash, hash);
        var marker = new OrderCommentObservation(1, 42, "fixture-owner",
            $"HaMi-Order-Approval: v1 1 {order.Sha256} {baseCommit}", time, time);
        return DevelopmentOrderApproval.Observe(new(repository, 901, document.GetProperty("issueNumber").GetInt32(),
            document.GetProperty("title").GetString()!, 42, "fixture-owner", true, true, body,
            time.AddMinutes(1), true, [marker]), profile, policy);
    }

    internal static async Task SelfTestAsync(string repo)
    {
        var approval = CreateFixtureApproval(repo);
        Guid jobId = Guid.NewGuid();
        var standard = OrderAgentCatalog.CreatePair("fixture-standard");
        var first = standard.Eligible(approval, "S02").Single();
        // Distinct synthetic model/configuration and specialization, never live profiles.
        var alternate = OrderAgentCatalog.CreatePair("fixture-boundaries").Eligible(approval, "S02").Single();
        alternate = alternate with
        {
            Specialization = "Synthetic specialist for integer boundary and culture formatting cases.",
            Profile = alternate.Profile with
            {
                Identity = alternate.Profile.Identity with
                {
                    Id = "fixture-boundaries",
                    ProfileHash = DevelopmentJobState.Hash(Encoding.UTF8.GetBytes("synthetic boundary specialist"))
                }
            }
        };
        var disabled = alternate with
        {
            Profile = alternate.Profile with { Enabled = false, Identity = alternate.Profile.Identity with { Id = "disabled" } }
        };
        var calculator = standard.Eligible(approval, "S01").Single();
        var catalog = new OrderAgentCatalog([calculator, first, alternate, disabled]);
        Task<OrderAgentSelectionDecision> Select(DevelopmentAiGenerator.ScriptedChatClient client, OrderAgentCatalog source,
            CancellationToken token = default) => OrderAgentSelection.SelectOfflineAsync(approval, jobId, "S02", 1,
                source, client, "fixture-selector", token);

        using var fake = new DevelopmentAiGenerator.ScriptedChatClient(
            """{"agentId":"fixture-boundaries","rationale":"Matches the culture and integer boundary criteria."}""");
        var decision = await Select(fake, catalog);
#pragma warning disable OPENAI001
        OrderCheck.Require(decision.Assignment.Agent == alternate.Profile.Identity && decision.Assignment.Binding == approval.Binding
            && decision.Assignment.JobId == jobId && decision.Assignment.StepId == "S02" && decision.Assignment.Revision == 1
            && decision.CatalogHash == catalog.Sha256 && decision.SelectorModel == "fixture-selector"
            && OrderCheck.Hash(decision.SelectorConfigurationHash) && fake.Calls == 1
            && fake.Options?.ModelId == "fixture-selector" && fake.Options.MaxOutputTokens == 300
            && fake.Options.ResponseFormat is ChatResponseFormatJson && fake.Options.ToolMode is NoneChatToolMode
            && fake.Options.Tools?.Count == 0 && fake.Options.AllowBackgroundResponses == false
            && fake.Options.RawRepresentationFactory?.Invoke(fake) is CreateResponseOptions { StoredOutputEnabled: false }
            && fake.UserText is not null && fake.UserText.Contains("fixture-boundaries", StringComparison.Ordinal)
            && fake.UserText.Contains("pair-formatter", StringComparison.Ordinal)
            && !fake.UserText.Contains("disabled", StringComparison.Ordinal)
            && !fake.UserText.Contains("pair-calculator", StringComparison.Ordinal), "ORDER_SELECTION_TEST_DECISION");
#pragma warning restore OPENAI001
        using var other = new DevelopmentAiGenerator.ScriptedChatClient(
            """{"agentId":"pair-formatter","rationale":"Matches the formatter step."}""");
        var second = await Select(other, catalog);
        OrderCheck.Require(second.Assignment.Agent == first.Profile.Identity && other.Calls == 1
            && second.SelectorConfigurationHash == decision.SelectorConfigurationHash, "ORDER_SELECTION_TEST_ALTERNATIVE");

        using var unused = new DevelopmentAiGenerator.ScriptedChatClient("not a response");
        var unique = await Select(unused, standard);
        OrderCheck.Require(unique.Assignment.Agent == first.Profile.Identity && unique.SelectorModel is null
            && unique.SelectorConfigurationHash is null && unused.Calls == 0, "ORDER_SELECTION_TEST_UNIQUE");
        async Task RejectAsync(Func<Task> action, string reason)
        {
            try
            {
                await action();
            }
            catch (InvalidOperationException ex) when (ex.Message == reason)
            {
                return;
            }

            throw new InvalidOperationException("Expected rejection: " + reason);
        }

        await RejectAsync(() => Select(unused, new OrderAgentCatalog([calculator, disabled])), "ORDER_SELECTION_NO_CANDIDATE");
        OrderCheck.Require(unused.Calls == 0, "ORDER_SELECTION_TEST_NO_CANDIDATE");
        foreach (string invalid in new[]
        {
            """{"agentId":"invented","rationale":"x"}""",
            """{"agentId":"disabled","rationale":"x"}""",
            """{"agentId":"pair-calculator","rationale":"x"}"""
        })
        {
            using var invalidAgent = new DevelopmentAiGenerator.ScriptedChatClient(invalid);
            await RejectAsync(() => Select(invalidAgent, catalog), "ORDER_SELECTION_AGENT");
            OrderCheck.Require(invalidAgent.Calls == 1, "ORDER_SELECTION_TEST_NO_RETRY");
        }

        foreach (string invalid in new[]
        {
            "not JSON", "[]", """{"agentId":"fixture-boundaries","agentId":"pair-formatter"}""",
            """{"agentId":"fixture-boundaries","rationale":"x","provider":"other"}""",
            """{"agentId":"fixture-boundaries","rationale":" "}""",
            """{"agentId":"fixture-boundaries","rationale":42}"""
        })
        {
            using var invalidResponse = new DevelopmentAiGenerator.ScriptedChatClient(invalid);
            await RejectAsync(() => Select(invalidResponse, catalog), "ORDER_SELECTION_RESPONSE");
            OrderCheck.Require(invalidResponse.Calls == 1, "ORDER_SELECTION_TEST_NO_RETRY");
        }

        using var incomplete = new DevelopmentAiGenerator.ScriptedChatClient(
            """{"agentId":"fixture-boundaries","rationale":"x"}""", ChatFinishReason.Length);
        await RejectAsync(() => Select(incomplete, catalog), "ORDER_MODEL_RESPONSE_INCOMPLETE");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            _ = await Select(unused, catalog, cancellation.Token);
            throw new InvalidOperationException("Expected cancellation.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            OrderCheck.Require(unused.Calls == 0, "ORDER_SELECTION_TEST_CANCELLATION");
        }

        Console.WriteLine("PASS: offline structured specialist selection, catalog/assignment binding, unique/no-candidate paths, invalid/incomplete rejection and cancellation; no live dispatch.");
    }
}
