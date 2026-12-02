using System.Text;
using System.Text.Json;

namespace HaMi.Agentic.Cli.Features.Development;

// Reviewed pair-profile budget policy, not an instruction from the model
// or Issue. The caller supplies independently trusted policy bytes/digest.
internal sealed class DevelopmentOrderBudgetPolicy
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private DevelopmentOrderBudgetPolicy(string source, string hash,
        OrderOperationLimits defaults, OrderOperationLimits maximums, int finalVerificationSeconds, int safetyReserveSeconds,
        bool agentSelectionEnabled, bool statusProfile)
    {
        AgentSelectionEnabled = agentSelectionEnabled;
        StatusProfile = statusProfile;
        FinalVerificationSeconds = finalVerificationSeconds;
        SafetyReserveSeconds = safetyReserveSeconds;
        Source = source;
        Sha256 = hash;
        Defaults = defaults;
        Maximums = maximums;
    }

    internal string Source { get; }
    internal string Sha256 { get; }
    internal OrderOperationLimits Defaults { get; }
    internal OrderOperationLimits Maximums { get; }
    internal bool AgentSelectionEnabled { get; }
    internal bool StatusProfile { get; }
    internal int FinalVerificationSeconds { get; }
    internal int SafetyReserveSeconds { get; }

    internal static DevelopmentOrderBudgetPolicy Parse(byte[] bytes)
    {
        OrderCheck.Require(bytes.Length is > 0 and <= 4096
            && !bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }), "ORDER_BUDGET_POLICY_SIZE");
        string source = Utf8.GetString(bytes);
        using var json = JsonDocument.Parse(source, new JsonDocumentOptions { MaxDepth = 4 });
        var root = json.RootElement;
        RequireFields(root, ["version", "defaults", "maximums", "finalVerificationSeconds", "safetyReserveSeconds"]);
        int version = Read(root, "version");
        OrderCheck.Require(version is 2 or 3 or 4, "ORDER_BUDGET_POLICY_VERSION");
        OrderOperationLimits defaults = ReadLimits(root.GetProperty("defaults"));
        OrderOperationLimits maximums = ReadLimits(root.GetProperty("maximums"));
        // Existing reviewed pair contract is still the outer safety envelope.
        // This slice cannot expand it by loading a different budget policy.
        Validate(maximums, new(4, 5, 1800, 2, 2, 2, 2, 1));
        Validate(defaults, maximums);
        bool autonomous = FailedPairImport.IsAutonomousCorrectionBudget(defaults);
        // Version 3 is an explicit opt-in to the bounded synthetic selection slice.
        // It reuses the same model/step/time ceilings; no imported predecessor profile.
        OrderCheck.Require(version != 3 || defaults.S01Models > 0 && maximums.S01Models > 0,
            "ORDER_SELECTION_POLICY_PROFILE");
        if (defaults.S01Models == 0 || maximums.S01Models == 0)
            OrderCheck.Require(defaults == maximums && (FailedPairImport.IsCorrectionBudget(defaults) || autonomous),
                "ORDER_IMPORTED_PREDECESSOR_POLICY");
        int finalSeconds = Read(root, "finalVerificationSeconds");
        OrderCheck.Require(finalSeconds > 0 && finalSeconds <= defaults.Seconds, "ORDER_BUDGET_FINAL_TIME");
        // Fixture ceiling: existing reserved inspect/remove/inspect caps (30+90+30).
        // This is a separate safety-only envelope, not extra execution time.
        int safetySeconds = Read(root, "safetyReserveSeconds");
        OrderCheck.Require(safetySeconds is > 0 and <= 150, "ORDER_BUDGET_SAFETY_TIME");
        OrderCheck.Require(!autonomous || finalSeconds == 420 && safetySeconds == 150,
            "ORDER_AUTONOMOUS_CORRECTION_RESERVE");
        OrderCheck.Require(version != 4 || defaults == OrderStatusAuthority.Limits && maximums == defaults
            && finalSeconds == 420 && safetySeconds == 150, "ORDER_STATUS_POLICY_PROFILE");
        return new(source, DevelopmentJobState.Hash(bytes), defaults, maximums, finalSeconds, safetySeconds,
            version is 3 or 4, version == 4);
    }

    internal OrderOperationLimits Resolve(DevelopmentOrder order)
    {
        var root = order.Document;
        bool status = root.GetProperty("contractId").GetString() == OrderStatusContract.Id;
        OrderCheck.Require(status == StatusProfile, "ORDER_STATUS_POLICY_PROFILE");
        OrderCheck.Require(!AgentSelectionEnabled || (StatusProfile
                ? root.GetProperty("issueNumber").GetInt32() == OrderStatusContract.Issue
                : root.GetProperty("issueNumber").GetInt32() == 900001)
            && !order.ImportsAcceptedCalculator, "ORDER_SELECTION_POLICY_OFFLINE_ONLY");
        var steps = root.GetProperty("steps");
        bool explicitTotal = root.TryGetProperty("limits", out var total);
        var result = new OrderOperationLimits(
            explicitTotal ? Read(total, "modelCalls") : Defaults.Models,
            explicitTotal ? Read(total, "sandboxRuns") : Defaults.Guests,
            explicitTotal ? Read(total, "elapsedSeconds") : Defaults.Seconds,
            Optional(steps[0], "maxModelCalls", Defaults.S01Models),
            Optional(steps[0], "maxSandboxRuns", Defaults.S01Guests),
            Optional(steps[1], "maxModelCalls", Defaults.S02Models),
            Optional(steps[1], "maxSandboxRuns", Defaults.S02Guests),
            Optional(root.GetProperty("finalVerification"), "maxSandboxRuns", Defaults.FinalGuests));
        ValidateEffective(result);
        OrderCheck.Require(!StatusProfile || result == Defaults, "ORDER_STATUS_POLICY_LIMITS");
        OrderCheck.Require(order.ImportsAcceptedCalculator == (result.S01Models == 0)
            && (result.S01Models != 0 || Defaults == Maximums && result == Defaults
                && (FailedPairImport.IsCorrectionBudget(result)
                    || (root.GetProperty("issueNumber").GetInt32() == FailedPairImport.AutonomousFixtureIssue
                        || root.GetProperty("issueNumber").GetInt32() == FailedPairImport.AutonomousLiveIssue
                            && order.Sha256 == FailedPairImport.AutonomousLivePlanHash)
                        && FailedPairImport.IsAutonomousCorrectionBudget(result)
                        && Sha256 == FailedPairImport.ReviewedAutonomousPolicy().Sha256)
                && FinalVerificationSeconds == 420
                && SafetyReserveSeconds == 150), "ORDER_IMPORTED_PREDECESSOR_POLICY");
        return result;
    }

    internal void ValidateEffective(OrderOperationLimits value)
    {
        Validate(value, Maximums);
        OrderCheck.Require(!FailedPairImport.IsAutonomousCorrectionBudget(Maximums) || value == Maximums,
            "ORDER_AUTONOMOUS_CORRECTION_LIMITS");
        OrderCheck.Require(value.Seconds >= FinalVerificationSeconds, "ORDER_BUDGET_FINAL_TIME");
    }

    private static int Optional(JsonElement element, string name, int fallback) =>
        element.TryGetProperty(name, out _) ? Read(element, name) : fallback;

    private static int Read(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out int number))
            throw new InvalidOperationException("ORDER_BUDGET_POLICY_INTEGER");
        return number;
    }

    private static void RequireFields(JsonElement element, string[] expected)
    {
        OrderCheck.Require(element.ValueKind == JsonValueKind.Object, "ORDER_BUDGET_POLICY_FIELDS");
        string[] actual = element.EnumerateObject().Select(p => p.Name).ToArray();
        OrderCheck.Require(actual.Length == expected.Length
            && actual.ToHashSet(StringComparer.Ordinal).SetEquals(expected), "ORDER_BUDGET_POLICY_FIELDS");
    }

    private static OrderOperationLimits ReadLimits(JsonElement element)
    {
        RequireFields(element, ["modelCalls", "sandboxRuns", "elapsedSeconds", "s01ModelCalls",
            "s01SandboxRuns", "s02ModelCalls", "s02SandboxRuns", "finalSandboxRuns"]);
        return new(Read(element, "modelCalls"), Read(element, "sandboxRuns"), Read(element, "elapsedSeconds"),
            Read(element, "s01ModelCalls"), Read(element, "s01SandboxRuns"),
            Read(element, "s02ModelCalls"), Read(element, "s02SandboxRuns"), Read(element, "finalSandboxRuns"));
    }

    private static void Validate(OrderOperationLimits value, OrderOperationLimits maximum)
    {
        OrderCheck.Require(value.Models > 0 && value.Models <= maximum.Models
            && value.Guests > 0 && value.Guests <= maximum.Guests
            && value.Seconds > 0 && value.Seconds <= maximum.Seconds
            && value.S01Models >= 0 && value.S01Models <= maximum.S01Models
            && value.S01Guests >= 0 && value.S01Guests <= maximum.S01Guests
            && (value.S01Models > 0 && value.S01Guests > 0 || FailedPairImport.IsCorrectionBudget(value)
                || FailedPairImport.IsAutonomousCorrectionBudget(value))
            && value.S02Models > 0 && value.S02Models <= maximum.S02Models
            && value.S02Guests > 0 && value.S02Guests <= maximum.S02Guests
            && value.FinalGuests == 1 && value.FinalGuests <= maximum.FinalGuests,
            "ORDER_BUDGET_MAXIMUM");
        OrderCheck.Require(value.S01Models + value.S02Models <= value.Models
            && value.S01Guests + value.S02Guests + value.FinalGuests <= value.Guests,
            "ORDER_BUDGET_TOTAL");
    }
}
