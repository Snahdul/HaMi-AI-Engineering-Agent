using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HaMi.Agentic.Cli.Features.Development;

/// <summary>
/// Read-only M5b order observation. A validated plan is not approval,
/// a runtime capability or authorization to execute a step.
/// </summary>
internal sealed class DevelopmentOrder
{
    private const string Fence = "```hami-order-json";
    private const string SchemaResource = "HaMi.DevelopmentOrder.Schema";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Lazy<DevelopmentOrderSchema> Schema = new(() => LoadSchema(status: false));
    private static readonly Lazy<DevelopmentOrderSchema> StatusSchema = new(() => LoadSchema(status: true));

    private DevelopmentOrder(string plan, JsonElement document)
    {
        Plan = plan;
        Document = document;
        Sha256 = DevelopmentJobState.Hash(Utf8.GetBytes(plan));
    }

    internal string Plan { get; }
    internal JsonElement Document { get; }
    internal string Sha256 { get; }
    internal bool ImportsAcceptedCalculator => Document.TryGetProperty("acceptedPredecessor", out _);

    internal static DevelopmentOrder ParseIssueBody(ReadOnlySpan<byte> body) => ParseIssueBody(body, status: false);

    // Deliberately separate read-only entry point. The existing approval/claim
    // path continues to parse only Pair plans until the live host is reviewed.
    internal static DevelopmentOrder ParseStatusIssueBody(ReadOnlySpan<byte> body) => ParseIssueBody(body, status: true);

    internal sealed record ReviewedStepBinding(IReadOnlySet<string> Competencies,
        IReadOnlySet<string> WritePaths, IReadOnlySet<string> BaselineInputs);

    internal sealed record ReviewedBinding(string Repository, int IssueNumber, int Revision,
        string Title, string BaseCommit, string ContractId,
        IReadOnlyDictionary<string, ReviewedStepBinding> StepVerifiers, IReadOnlySet<string> FinalVerifiers);

    private static readonly Lazy<DevelopmentOrderSchema> ContractSchema = new(LoadContractSchema);

    internal static DevelopmentOrder ParseContractIssueBody(ReadOnlySpan<byte> body, ReviewedBinding binding)
    {
        if (binding is null)
            throw new InvalidOperationException("ORDER_REVIEWED_BINDING");
        return ParseCore(body, status: false, binding: binding);
    }

    private static DevelopmentOrder ParseIssueBody(ReadOnlySpan<byte> body, bool status) =>
        ParseCore(body, status, binding: null);

    private static DevelopmentOrder ParseCore(ReadOnlySpan<byte> body, bool status, ReviewedBinding? binding)
    {
        Require(body.Length is > 0 and <= 64 * 1024, "ORDER_BODY_SIZE");
        Require(!body.StartsWith(new byte[] { 0xef, 0xbb, 0xbf }), "ORDER_BODY_BOM");
        string text;
        try
        {
            text = Utf8.GetString(body).Replace("\r\n", "\n", StringComparison.Ordinal);
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidOperationException("ORDER_BODY_ENCODING");
        }

        Require(!text.Any(c => char.IsControl(c) && c is not ('\n' or '\t')), "ORDER_BODY_CONTROL");
        string[] lines = text.Split('\n');
        int start = Array.IndexOf(lines, Fence);
        Require(start >= 0 && Array.LastIndexOf(lines, Fence) == start, "ORDER_FENCE_COUNT");
        int end = Array.IndexOf(lines, "```", start + 1);
        Require(end > start + 1, "ORDER_FENCE_END");
        string plan = string.Join('\n', lines[(start + 1)..end]) + "\n";
        Require(Utf8.GetByteCount(plan) <= 32 * 1024, "ORDER_PLAN_SIZE");

        using JsonDocument json = JsonDocument.Parse(plan, new JsonDocumentOptions { MaxDepth = 16 });
        JsonElement root = json.RootElement;
        ValidateJson(root);
        if (binding is not null)
        {
            Require(ContractSchema.Value.Validate(root), "ORDER_SCHEMA");
            OrderStepDependencies.Validate(root.GetProperty("steps"));
            ValidateReviewedContract(root, binding);
        }
        else
        {
            Require((status ? StatusSchema.Value : Schema.Value).Validate(root), "ORDER_SCHEMA");
            if (status)
                ValidateStatusProfile(root);
            else
                ValidateProfile(root);
        }
        return new DevelopmentOrder(plan, root.Clone());
    }

    private static DevelopmentOrderSchema LoadContractSchema()
    {
        // Use only the host-embedded, reviewed schema. Issue data cannot select a schema.
        using Stream stream = typeof(DevelopmentOrder).Assembly.GetManifestResourceStream(SchemaResource)
            ?? throw new InvalidOperationException("ORDER_SCHEMA_MISSING");
        using var reader = new StreamReader(stream, Utf8);
        JsonNode node = JsonNode.Parse(reader.ReadToEnd())
            ?? throw new InvalidOperationException("ORDER_SCHEMA_MISSING");
        JsonObject properties = node["properties"]!.AsObject();
        properties["repository"] = new JsonObject
        {
            ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 200
        };
        properties["contractId"] = new JsonObject
        {
            ["type"] = "string", ["pattern"] = "^[a-z][a-z0-9-]{0,63}$"
        };
        JsonObject steps = properties["steps"]!.AsObject();
        steps["minItems"] = 1;
        steps["maxItems"] = 4;
        properties.Remove("acceptedPredecessor");
        return DevelopmentOrderSchema.Parse(node.ToJsonString());
    }

    private static void ValidateReviewedContract(JsonElement root, ReviewedBinding binding)
    {
        Require(Text(root, "repository") == binding.Repository, "ORDER_REPOSITORY");
        Require(Number(root, "issueNumber") == binding.IssueNumber, "ORDER_ISSUE_NUMBER");
        Require(Number(root, "revision") == binding.Revision, "ORDER_REVISION");
        Require(Text(root, "title") == binding.Title, "ORDER_TITLE");
        Require(Text(root, "baseCommit") == binding.BaseCommit, "ORDER_BASE_COMMIT");
        Require(Text(root, "contractId") == binding.ContractId, "ORDER_CONTRACT_ID");

        JsonElement[] steps = root.GetProperty("steps").EnumerateArray().ToArray();
        JsonElement final = root.GetProperty("finalVerification");
        RequireDistinct(root.GetProperty("decisions").EnumerateArray().Select(x => Text(x, "id")),
            "ORDER_DECISION_IDS");
        RequireDistinct(steps.Append(final).SelectMany(s => s.GetProperty("criteria").EnumerateArray()
            .Select(x => Text(x, "id"))), "ORDER_CRITERION_IDS");

        int explicitModelBudget = 0;
        int explicitSandboxBudget = 0;
        foreach (JsonElement step in steps)
        {
            string verifier = Text(step, "verifier");
            // Do not inherit the comparer of a supplied dictionary or set.
            ReviewedStepBinding? reviewedStep = binding.StepVerifiers
                .Where(entry => string.Equals(entry.Key, verifier, StringComparison.Ordinal))
                .Select(entry => entry.Value).SingleOrDefault();
            if (reviewedStep is null)
                throw new InvalidOperationException("ORDER_VERIFIER");

            Require(StringSetEqual(Strings(step, "competencies"), reviewedStep.Competencies), "ORDER_COMPETENCIES");
            string[] paths = Strings(step, "allowedWritePaths");
            Require(StringSetEqual(paths, reviewedStep.WritePaths), "ORDER_SCOPE");
            Require(UnsafePathFree(paths), "ORDER_SCOPE_PATH");
            Require(StringSetEqual(BaselineInputIds(step), reviewedStep.BaselineInputs), "ORDER_BASELINE_INPUTS");

            if (step.TryGetProperty("maxModelCalls", out JsonElement models))
            {
                int count = models.GetInt32();
                Require(count > 0, "ORDER_BUDGET");
                explicitModelBudget += count;
            }
            if (step.TryGetProperty("maxSandboxRuns", out JsonElement guests))
            {
                int count = guests.GetInt32();
                Require(count > 0, "ORDER_BUDGET");
                explicitSandboxBudget += count;
            }
        }

        string finalVerifier = Text(final, "verifier");
        Require(binding.FinalVerifiers.Any(v => string.Equals(v, finalVerifier, StringComparison.Ordinal)),
            "ORDER_FINAL_VERIFIER");
        if (final.TryGetProperty("maxSandboxRuns", out JsonElement finalGuests))
            explicitSandboxBudget += finalGuests.GetInt32();

        // Missing reservations are resolved only at approval. Known reservations
        // must never already exceed the stated total, even if others are missing.
        if (root.TryGetProperty("limits", out JsonElement limits))
        {
            Require(explicitModelBudget <= Number(limits, "modelCalls"), "ORDER_BUDGET");
            Require(explicitSandboxBudget <= Number(limits, "sandboxRuns"), "ORDER_BUDGET");
        }
    }

    private static IReadOnlySet<string> BaselineInputIds(JsonElement step)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement input in step.GetProperty("inputs").EnumerateArray())
        {
            if (Text(input, "source") == "baseline")
                ids.Add(Text(input, "id"));
        }
        return ids;
    }

    private static bool UnsafePathFree(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            if (!DevelopmentContract.IsAllowedSourcePath(path) || !seen.Add(path))
                return false;
        }
        return true;
    }

    private static bool StringSetEqual(IEnumerable<string> actual, IReadOnlySet<string> expected) =>
        new HashSet<string>(actual, StringComparer.Ordinal).SetEquals(expected);

    private static DevelopmentOrderSchema LoadSchema(bool status)
    {
        // The schema is compiled into the reviewed host assembly, never
        // selected by an issue or fetched from a caller-controlled URL.
        using Stream stream = typeof(DevelopmentOrder).Assembly.GetManifestResourceStream(SchemaResource)
            ?? throw new InvalidOperationException("ORDER_SCHEMA_MISSING");
        using var reader = new StreamReader(stream, Utf8);
        string schema = reader.ReadToEnd();
        if (!status)
            return DevelopmentOrderSchema.Parse(schema);

        // Reuse the reviewed structural grammar without changing the historical
        // embedded schema bytes or admitting a caller-controlled schema.
        JsonNode node = JsonNode.Parse(schema)!;
        JsonNode contract = node["properties"]!["contractId"]!;
        Require(contract["const"]?.GetValue<string>() == "sandbox-pair", "ORDER_STATUS_SCHEMA_BASE");
        contract["const"] = OrderStatusContract.Id;
        return DevelopmentOrderSchema.Parse(node.ToJsonString());
    }

    private static void ValidateJson(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    Require(names.Add(property.Name), "ORDER_DUPLICATE_FIELD");
                    ValidateText(property.Name);
                    ValidateJson(property.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                    ValidateJson(item);
                break;
            case JsonValueKind.String:
                ValidateText(element.GetString()!);
                break;
            case JsonValueKind.Number:
                Require(element.TryGetInt32(out _), "ORDER_INTEGER");
                break;
        }
    }

    private static void ValidateText(string value)
    {
        Require(!string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl), "ORDER_TEXT");
        // Reject malformed UTF-16 after JSON unescaping.
        _ = Utf8.GetByteCount(value);
    }

    private static void ValidateProfile(JsonElement root)
    {
        // Structural validation alone does not establish capability or scope.
        // This first profile recognizes only the reviewed two-file fixture.
        JsonElement[] steps = root.GetProperty("steps").EnumerateArray().ToArray();
        JsonElement first = steps[0];
        JsonElement second = steps[1];
        RequireStep(first, "S01", [], DevelopmentAgentContract.PairFirst,
            "calculator-source", "pair-calculator");
        RequireStep(second, "S02", ["S01"], DevelopmentAgentContract.PairSecond,
            "formatter-source", "pair-formatter");

        RequireInputs(first, [("baseline", "calculator-baseline", null)]);
        RequireInputs(second, [("baseline", "formatter-baseline", null),
            ("step", "calculator-source", "S01")]);

        JsonElement final = root.GetProperty("finalVerification");
        Require(Text(final, "verifier") == "pair-integration", "ORDER_FINAL_VERIFIER");
        RequireDistinct(root.GetProperty("decisions").EnumerateArray().Select(x => Text(x, "id")),
            "ORDER_DECISION_IDS");
        RequireDistinct(steps.Append(final).SelectMany(s => s.GetProperty("criteria").EnumerateArray()
            .Select(x => Text(x, "id"))), "ORDER_CRITERION_IDS");

        bool imports = root.TryGetProperty("acceptedPredecessor", out _);
        if (imports)
        {
            Require(Number(root, "issueNumber") > FailedPairDisposition.Issue
                && Text(root, "baseCommit") == FailedPairImport.BaselineCommit
                && root.TryGetProperty("limits", out var correctionLimits)
                && first.TryGetProperty("maxModelCalls", out var firstModels) && firstModels.GetInt32() == 0
                && first.TryGetProperty("maxSandboxRuns", out var firstGuests) && firstGuests.GetInt32() == 0
                && second.TryGetProperty("maxModelCalls", out var secondModels)
                && second.TryGetProperty("maxSandboxRuns", out var secondGuests)
                && final.TryGetProperty("maxSandboxRuns", out var finalGuests) && finalGuests.GetInt32() == 1
                && (Number(correctionLimits, "modelCalls") == 1
                    && Number(correctionLimits, "sandboxRuns") == 2
                    && Number(correctionLimits, "elapsedSeconds") >= FailedPairImport.MinimumSeconds
                    && secondModels.GetInt32() == 1 && secondGuests.GetInt32() == 1
                    || FailedPairImport.IsAutonomousIssue(Number(root, "issueNumber"))
                    && FailedPairImport.IsAutonomousCorrectionBudget(new(
                        Number(correctionLimits, "modelCalls"), Number(correctionLimits, "sandboxRuns"),
                        Number(correctionLimits, "elapsedSeconds"), 0, 0,
                        secondModels.GetInt32(), secondGuests.GetInt32(), finalGuests.GetInt32()))),
                "ORDER_IMPORTED_PREDECESSOR_PLAN");
        }
        else
        {
            Require(!first.TryGetProperty("maxModelCalls", out var models) || models.GetInt32() > 0,
                "ORDER_IMPORTED_PREDECESSOR_REQUIRED");
            Require(!first.TryGetProperty("maxSandboxRuns", out var guests) || guests.GetInt32() > 0,
                "ORDER_IMPORTED_PREDECESSOR_REQUIRED");
        }
        Require(!second.TryGetProperty("maxModelCalls", out var formatterModels) || formatterModels.GetInt32() > 0,
            "ORDER_FORMATTER_BUDGET");
        Require(!second.TryGetProperty("maxSandboxRuns", out var formatterGuests) || formatterGuests.GetInt32() > 0,
            "ORDER_FORMATTER_BUDGET");

        // Preserve the existing explicit-budget checks. Missing fields are
        // resolved against the separately trusted policy at approval.
        if (root.TryGetProperty("limits", out JsonElement limits))
        {
            if (steps.All(s => s.TryGetProperty("maxModelCalls", out _)))
                Require(steps.Sum(s => Number(s, "maxModelCalls")) <= Number(limits, "modelCalls"), "ORDER_BUDGET");
            if (steps.All(s => s.TryGetProperty("maxSandboxRuns", out _))
                && final.TryGetProperty("maxSandboxRuns", out _))
                Require(steps.Sum(s => Number(s, "maxSandboxRuns")) + Number(final, "maxSandboxRuns")
                    <= Number(limits, "sandboxRuns"), "ORDER_BUDGET");
        }
    }

    private static void ValidateStatusProfile(JsonElement root)
    {
        Require(Number(root, "issueNumber") == OrderStatusContract.Issue
            && Number(root, "revision") == 1 && Text(root, "title") == OrderStatusContract.Title
            && !root.TryGetProperty("acceptedPredecessor", out _), "ORDER_STATUS_IDENTITY");
        JsonElement[] steps = root.GetProperty("steps").EnumerateArray().ToArray();
        RequireStep(steps[0], "S01", [], OrderStatusContract.ProjectionPath,
            "status-projection-source", "status-projection", ["csharp", "domain-logic"]);
        RequireStep(steps[1], "S02", ["S01"], OrderStatusContract.FormatterPath,
            "status-formatter-source", "status-formatter", ["csharp", "observability"]);
        RequireInputs(steps[0], [("baseline", "status-projection-baseline", null)]);
        RequireInputs(steps[1], [("baseline", "status-formatter-baseline", null),
            ("step", "status-projection-source", "S01")]);
        JsonElement final = root.GetProperty("finalVerification");
        Require(Text(final, "verifier") == "status-final", "ORDER_FINAL_VERIFIER");
        RequireDistinct(root.GetProperty("decisions").EnumerateArray().Select(x => Text(x, "id")),
            "ORDER_DECISION_IDS");
        Require(steps.Append(final).SelectMany(s => s.GetProperty("criteria").EnumerateArray()
            .Select(x => Text(x, "id"))).SequenceEqual(["C01", "C02", "C03"])
            && steps.All(s => s.GetProperty("criteria").GetArrayLength() == 1)
            && final.GetProperty("criteria").GetArrayLength() == 1, "ORDER_STATUS_CRITERIA");

        // Explicit proposal for this one read-only profile. These are not
        // runtime permissions or a new general budget policy.
        Require(root.TryGetProperty("limits", out var limits)
            && Number(limits, "modelCalls") == 4 && Number(limits, "sandboxRuns") == 3
            && Number(limits, "elapsedSeconds") == 1800
            && steps.All(s => s.TryGetProperty("maxModelCalls", out var models) && models.GetInt32() == 2
                && s.TryGetProperty("maxSandboxRuns", out var guests) && guests.GetInt32() == 1)
            && final.TryGetProperty("maxSandboxRuns", out var finalGuests) && finalGuests.GetInt32() == 1,
            "ORDER_STATUS_BUDGET");
    }

    private static void RequireStep(JsonElement step, string id, string[] dependencies,
        string path, string output, string verifier, string[]? competencies = null)
    {
        Require(Text(step, "id") == id, "ORDER_STEP_ID");
        Require(Strings(step, "dependsOn").SequenceEqual(dependencies), "ORDER_DEPENDENCY");
        Require(Strings(step, "competencies").SequenceEqual(competencies ?? ["csharp"]), "ORDER_COMPETENCY");
        Require(DevelopmentContract.IsAllowedSourcePath(path)
            && Strings(step, "allowedWritePaths").SequenceEqual([path]), "ORDER_SCOPE");
        Require(Strings(step, "outputs").SequenceEqual([output]), "ORDER_OUTPUT");
        Require(Text(step, "verifier") == verifier, "ORDER_VERIFIER");
    }

    private static void RequireInputs(JsonElement step, (string Source, string Id, string? StepId)[] expected)
    {
        var actual = step.GetProperty("inputs").EnumerateArray().Select(x =>
            (Text(x, "source"), Text(x, "id"), x.GetProperty("stepId").GetString()));
        Require(actual.SequenceEqual(expected), "ORDER_INPUT");
    }

    private static void RequireDistinct(IEnumerable<string> values, string reason)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Require(values.All(seen.Add), reason);
    }

    private static string[] Strings(JsonElement element, string name) =>
        element.GetProperty(name).EnumerateArray().Select(x => x.GetString()!).ToArray();

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;
    private static int Number(JsonElement element, string name) => element.GetProperty(name).GetInt32();

    private static void Require(bool condition, string reason)
    {
        if (!condition)
            throw new InvalidOperationException(reason);
    }
}
