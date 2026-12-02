using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HaMi.Agentic.Cli.Features.Development;

internal static class OrderStatusContractTests
{
    internal static void SelfTest(string repo)
    {
        string plan = File.ReadAllText(Path.Combine(repo, "samples/DevelopmentOrder/execution-status-order.fixture.json"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        byte[] Body(string json) => Encoding.UTF8.GetBytes("```hami-order-json\n" + json + "```\n");
        var parsed = DevelopmentOrder.ParseStatusIssueBody(Body(plan));
        OrderCheck.Require(parsed.Plan == plan && parsed.Sha256 == DevelopmentJobState.Hash(Encoding.UTF8.GetBytes(plan))
            && !parsed.ImportsAcceptedCalculator, "ORDER_STATUS_FIXTURE");
        Reject(() => DevelopmentOrder.ParseIssueBody(Body(plan)));
        string pair = File.ReadAllText(Path.Combine(repo, "samples/DevelopmentOrder/pair-order.json"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        _ = DevelopmentOrder.ParseIssueBody(Body(pair));
        Reject(() => DevelopmentOrder.ParseStatusIssueBody(Body(pair)));

        void Mutation(Action<JsonObject> change)
        {
            var node = JsonNode.Parse(plan)!.AsObject();
            change(node);
            Reject(() => DevelopmentOrder.ParseStatusIssueBody(Body(node.ToJsonString() + "\n")));
        }

        Mutation(x => x["issueNumber"] = 84);
        Mutation(x => x["revision"] = 2);
        Mutation(x => x["title"] = "Different task");
        Mutation(x => x["contractId"] = "sandbox-pair");
        Mutation(x => x["steps"]![0]!["allowedWritePaths"] = new JsonArray(DevelopmentAgentContract.PairFirst));
        Mutation(x => x["steps"]![1]!["allowedWritePaths"] = new JsonArray(OrderStatusContract.ProjectionPath));
        Mutation(x => x["steps"]![0]!["allowedWritePaths"] = new JsonArray(OrderStatusContract.ProjectionPath, "src/HaMi.Agentic.Cli/Extra.cs"));
        Mutation(x => x["steps"]![1]!["dependsOn"] = new JsonArray());
        Mutation(x => x["steps"]![1]!["inputs"]![1]!["id"] = "unaccepted-source");
        Mutation(x => x["steps"]![0]!["inputs"]![0]!["id"] = "calculator-baseline");
        Mutation(x => x["steps"]![0]!["competencies"] = new JsonArray("csharp"));
        Mutation(x => x["steps"]![1]!["competencies"] = new JsonArray("csharp", "shell"));
        Mutation(x => x["steps"]![0]!["verifier"] = "pair-calculator");
        Mutation(x => x["finalVerification"]!["verifier"] = "pair-integration");
        Mutation(x => x["steps"]![1]!["criteria"]![0]!["id"] = "C01");
        Mutation(x => x["limits"]!["modelCalls"] = 3);
        Mutation(x => x["limits"]!["sandboxRuns"] = 5);
        Mutation(x => x["limits"]!["elapsedSeconds"] = 1799);
        Mutation(x => x["steps"]![0]!.AsObject().Remove("maxModelCalls"));
        Mutation(x => x["steps"]![1]!["maxSandboxRuns"] = 2);
        Mutation(x => x["finalVerification"]!.AsObject().Remove("maxSandboxRuns"));
        Mutation(x => x["acceptedPredecessor"] = DevelopmentOrderTests.CorrectionFixture(pair)["acceptedPredecessor"]!.DeepClone());
        Console.WriteLine("PASS: read-only #83 contract, exact scope, dependencies, competencies, verifiers and budget proposal; legacy approval parser rejects; no dispatch.");
    }

    private static void Reject(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            return;
        }
        throw new InvalidOperationException("ORDER_STATUS_INVALID_ACCEPTED");
    }
}
