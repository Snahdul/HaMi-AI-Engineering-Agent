using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HaMi.Agentic.Cli.Features.Development;

internal static class DevelopmentOrderTests
{
    internal static void SelfTest(string repo)
    {
        DevelopmentOrderSchemaTests.SelfTest();
        DevelopmentOrderCalculatorVerifier.SelfTest();
        DevelopmentOrderFormatterVerifier.SelfTest();
        string plan = File.ReadAllText(Path.Combine(repo, "samples/DevelopmentOrder/pair-order.json"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!plan.EndsWith('\n'))
            throw new InvalidOperationException("Reference order must end with LF.");

        string Body(string json) => "### Approved plan\n\n```hami-order-json\n" + json + "```\n";
        DevelopmentOrder Parse(string body) => DevelopmentOrder.ParseIssueBody(Encoding.UTF8.GetBytes(body));
        DevelopmentOrder order = Parse(Body(plan));
        if (order.Plan != plan || order.Sha256 != DevelopmentJobState.Hash(Encoding.UTF8.GetBytes(plan))
            || Parse(Body(plan).Replace("\n", "\r\n", StringComparison.Ordinal)).Sha256 != order.Sha256
            || Parse("Discussion\n" + Body(plan) + "\nProgress").Sha256 != order.Sha256
            || Parse(Body(" " + plan)).Sha256 == order.Sha256)
            throw new InvalidOperationException("Order exact-byte identity regression.");

        void Reject(string body) => ExpectRejected(() => Parse(body));

        void RejectMutation(Action<JsonObject> mutate)
        {
            JsonObject node = JsonNode.Parse(plan)!.AsObject();
            mutate(node);
            Reject(Body(node.ToJsonString() + "\n"));
        }

        Reject(plan);
        Reject(Body(plan) + Body(plan));
        Reject(Body(plan).Replace("```\n", "", StringComparison.Ordinal));
        Reject(Body(plan).Replace("\n", "\r", StringComparison.Ordinal));
        Reject(Body(plan.Replace("\"schemaVersion\": 1,", "\"schemaVersion\": 1, \"schemaVersion\": 1,", StringComparison.Ordinal)));
        Reject(Body(plan.Replace("\"source\": \"baseline\",", "\"source\": \"baseline\", \"source\": \"baseline\",", StringComparison.Ordinal)));
        ExpectRejected(() => DevelopmentOrder.ParseIssueBody([0xff]));
        ExpectRejected(() => DevelopmentOrder.ParseIssueBody([0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes(Body(plan))]));
        Reject(new string('x', 64 * 1024) + Body(plan));
        Reject(Body(new string(' ', 32 * 1024) + plan));
        RejectMutation(x => x["schemaVersion"] = 2);
        RejectMutation(x => x["unknown"] = true);
        RejectMutation(x => x.Remove("goal"));
        RejectMutation(x => x["goal"] = " ");
        RejectMutation(x => x["goal"] = "bad\u0000text");
        RejectMutation(x => x["repository"] = "other/repo");
        RejectMutation(x => x["baseCommit"] = "not-a-commit");
        RejectMutation(x => x["steps"]![1]!["unknown"] = 1);
        RejectMutation(x => x["steps"]![1]!["id"] = "S01");
        RejectMutation(x => x["steps"]![0]!["dependsOn"] = new JsonArray("S02"));
        RejectMutation(x => x["steps"]![1]!["dependsOn"] = new JsonArray("S99"));
        RejectMutation(x => x["steps"]![1]!["inputs"]![1]!["id"] = "missing-output");
        RejectMutation(x => x["steps"]![1]!["inputs"]![1]!["stepId"] = "S02");
        RejectMutation(x => x["steps"]![0]!["competencies"] = new JsonArray("shell"));
        RejectMutation(x => x["steps"]![1]!["allowedWritePaths"] = new JsonArray(DevelopmentAgentContract.PairFirst));
        RejectMutation(x => x["steps"]![0]!["allowedWritePaths"] = new JsonArray("src/HaMi.Agentic.Cli/../Outside.cs"));
        RejectMutation(x => x["steps"]![1]!["verifier"] = "model-claims-success");
        RejectMutation(x => x["finalVerification"]!["verifier"] = "skip");
        RejectMutation(x => x["steps"]![1]!["criteria"]![0]!["id"] = "C01");
        RejectMutation(x => x["limits"]!["modelCalls"] = 3);
        RejectMutation(x => x["limits"]!["sandboxRuns"] = 4);
        RejectMutation(x => x["limits"]!["elapsedSeconds"] = 1801);
        RejectMutation(x => x["steps"]![0]!["maxModelCalls"] = 0);
        RejectMutation(x => x["steps"]![0]!["maxSandboxRuns"] = 0);
        RejectMutation(x => x["steps"]![1]!["maxModelCalls"] = 0);
        var correction = CorrectionFixture(plan);
        var imported = Parse(Body(correction.ToJsonString() + "\n"));
        if (!imported.ImportsAcceptedCalculator)
            throw new InvalidOperationException("Imported predecessor lost.");
        var originalPredecessor = correction["acceptedPredecessor"]!.DeepClone();
        correction["acceptedPredecessor"]!["dispositionHash"] = new string('0', 64);
        Reject(Body(correction.ToJsonString() + "\n"));
        correction["acceptedPredecessor"] = originalPredecessor;
        correction["steps"]![0]!["maxModelCalls"] = 1;
        Reject(Body(correction.ToJsonString() + "\n"));
        correction["steps"]![0]!["maxModelCalls"] = 0;
        correction["issueNumber"] = 74;
        Reject(Body(correction.ToJsonString() + "\n"));
        var correctionPolicy = CorrectionPolicy();
        if (correctionPolicy.Resolve(imported) != new OrderOperationLimits(1, 2, 1200, 0, 0, 1, 1, 1))
            throw new InvalidOperationException("Imported budget regression.");
        ExpectRejected(() => correctionPolicy.Resolve(order));
        Console.WriteLine("PASS: fixed #74 predecessor plan, zero S01 effects, three-operation budget and tamper rejection.");
        Console.WriteLine("Development order schema, scope, dependencies, budgets and exact-byte identity self-test passed.");
        var policy = DevelopmentOrderBudgetPolicy.Parse(File.ReadAllBytes(Path.Combine(repo,
            "policies/development/pair-budget.fixture.policy.json")));
        DevelopmentOrderHandoverTests.SelfTest(plan, policy);
    }

    // Test fixture only; not a reviewed or authenticated successor order.
    internal static JsonObject CorrectionFixture(string plan)
    {
        var correction = JsonNode.Parse(plan)!.AsObject();
        correction["baseCommit"] = FailedPairImport.BaselineCommit;
        correction["acceptedPredecessor"] = JsonNode.Parse("""
            {"issueNumber":74,"jobId":"00565f56e7a24728bfe4866273a5d6ab","archiveHash":"616FD2DC5A862E98F73C8DF2E184F9511DB971714C42851218F4B1FD1B8BA2D4","evidenceHash":"6B0373123E8652AD1F1ED25AEE6F4274B80148F5BB5E550712256EC6B3353E93","dispositionHash":"A8F49E175F0C9CD574FB2C236105F781A0B1FB00AD89DD1CC927907FD04D740F","calculatorHash":"0BE8565E821C90C5BEB74C7CA8ED07030E38F9F8B481F0C5F85E5497FC7A6C69","byteCount":390,"reservedSeconds":1020,"approvalCommentId":"7255565818"}
            """);
        correction["limits"] = new JsonObject { ["modelCalls"] = 1, ["sandboxRuns"] = 2, ["elapsedSeconds"] = 1200 };
        correction["steps"]![0]!["maxModelCalls"] = 0;
        correction["steps"]![0]!["maxSandboxRuns"] = 0;
        correction["steps"]![1]!["maxModelCalls"] = 1;
        correction["steps"]![1]!["maxSandboxRuns"] = 1;
        return correction;
    }

    internal static DevelopmentOrderBudgetPolicy CorrectionPolicy()
    {
        var correctionPolicy = DevelopmentOrderBudgetPolicy.Parse(Encoding.UTF8.GetBytes("""
            {"version":2,"defaults":{"modelCalls":1,"sandboxRuns":2,"elapsedSeconds":1200,"s01ModelCalls":0,"s01SandboxRuns":0,"s02ModelCalls":1,"s02SandboxRuns":1,"finalSandboxRuns":1},"maximums":{"modelCalls":1,"sandboxRuns":2,"elapsedSeconds":1200,"s01ModelCalls":0,"s01SandboxRuns":0,"s02ModelCalls":1,"s02SandboxRuns":1,"finalSandboxRuns":1},"finalVerificationSeconds":420,"safetyReserveSeconds":150}
            """));
        return correctionPolicy;
    }

    private static void ExpectRejected(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            return;
        }

        throw new InvalidOperationException("Invalid development order was accepted.");
    }
}
