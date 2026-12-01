namespace HaMi.Agentic.Cli.Features.Development;

// A host-supplied catalog, not a model response or an authorization source.
// Role identifies a concrete supported execution configuration, not a new tool.
internal sealed record OrderAgentCatalogEntry(OrderAgentProfile Profile, string Role, string Specialization);

internal sealed class OrderAgentCatalog
{
    private readonly OrderAgentCatalogEntry[] entries;

    internal OrderAgentCatalog(IReadOnlyList<OrderAgentCatalogEntry> reviewedEntries)
    {
        OrderCheck.Require(reviewedEntries.Count is > 0 and <= 16, "ORDER_CATALOG_SIZE");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (OrderAgentCatalogEntry entry in reviewedEntries)
        {
            var profile = entry.Profile;
            var agent = profile.Identity;
            OrderCheck.Require(OrderCheck.Text(agent.Id, 100) && OrderCheck.Text(agent.Version, 100)
                && OrderCheck.Text(agent.Provider, 100) && OrderCheck.Text(agent.Model, 100)
                && OrderCheck.Hash(agent.ProfileHash) && OrderCheck.Hash(agent.ConfigurationHash)
                && ids.Add(agent.Id), "ORDER_CATALOG_IDENTITY");
            OrderCheck.Require(entry.Role is "S01" or "S02" or "S02-correction"
                && OrderCheck.Text(entry.Specialization, 500), "ORDER_CATALOG_ROLE");
            OrderCheck.Require(profile.Competencies.Length is > 0 and <= 16
                && profile.Competencies.All(c => OrderCheck.Text(c, 100))
                && profile.Competencies.Distinct(StringComparer.Ordinal).Count() == profile.Competencies.Length,
                "ORDER_CATALOG_COMPETENCIES");
        }

        entries = reviewedEntries.Select(Copy).OrderBy(e => e.Profile.Identity.Id, StringComparer.Ordinal).ToArray();
        Sha256 = DevelopmentJobState.Hash(OrderStorageJson.Encode(entries, DevelopmentJobState.MaxBytes));
    }

    internal string Sha256 { get; }

    internal byte[] Snapshot() => OrderStorageJson.Encode(entries, DevelopmentJobState.MaxBytes);

    // Only the already-supported Pair execution roles. A future host must
    // independently authorize the supplied model and this catalog before use.
    // These identities do not replace or migrate any historical assignment.
    internal static OrderAgentCatalog CreatePair(string reviewedModel)
    {
        OrderAgentCatalogEntry Entry(string id, string role, string specialization)
        {
            string[] competencies = ["csharp"];
            string configuration = DevelopmentAiGenerator.ReservedConfigurationHash(role, reviewedModel);
            string profileHash = DevelopmentJobState.Hash(OrderStorageJson.Encode(new
            {
                Id = id,
                Version = "1",
                Role = role,
                Specialization = specialization,
                Competencies = competencies,
                Provider = "openai",
                Model = reviewedModel,
                ConfigurationHash = configuration
            }, DevelopmentJobState.MaxBytes));
            var identity = new OrderAgentIdentity(id, "1", profileHash, "openai", reviewedModel, configuration);
            return new(new(identity, true, competencies), role, specialization);
        }

        return new([
            Entry("pair-calculator", "S01", "Implement the reviewed integer clamp calculator."),
            Entry("pair-formatter", "S02", "Implement the reviewed culture-invariant formatter."),
            Entry("pair-formatter-repair", "S02-correction", "Repair a confirmed formatter verification failure.")
        ]);
    }

    internal static OrderAgentCatalog CreateStatus(string reviewedModel) => new(OrderStatusSpecialists.Entries(reviewedModel));

    // Separate status profile until a live approval is reviewed. Require the
    // exact canonical snapshot, not merely a matching claimed competence.
    internal OrderAgentCatalogEntry[] EligibleStatus(DevelopmentOrder order, string stepId, string reviewedModel)
    {
        OrderCheck.Require(order.Document.GetProperty("contractId").GetString() == OrderStatusContract.Id
            && order.Document.GetProperty("issueNumber").GetInt32() == OrderStatusContract.Issue
            && stepId is "S01" or "S02", "ORDER_STATUS_CATALOG_STEP");
        OrderCheck.Require(Sha256 == CreateStatus(reviewedModel).Sha256, "ORDER_STATUS_CATALOG_BINDING");
        var step = order.Document.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("id").GetString() == stepId);
        string[] required = step.GetProperty("competencies").EnumerateArray().Select(c => c.GetString()!).ToArray();
        return entries.Where(e => e.Profile.Enabled && e.Role == stepId
            && required.All(c => e.Profile.Competencies.Contains(c, StringComparer.Ordinal)))
            .Select(Copy).ToArray();
    }

    // Role compatibility is explicit and independent of generic competence.
    // No dispatch, no retry and no authorization are implied by eligibility.
    internal OrderAgentCatalogEntry[] Eligible(DevelopmentOrderApproval approval, string stepId, bool correction = false)
    {
        OrderCheck.Require(stepId is "S01" or "S02" && (!correction || stepId == "S02"), "ORDER_CATALOG_STEP");
        if (approval.BudgetPolicy.StatusProfile)
        {
            OrderStatusAuthority.RequireIdentity(approval.Binding);
            OrderCheck.Require(!correction, "ORDER_STATUS_CATALOG_CORRECTION");
            return EligibleStatus(approval.Order, stepId, OrderStatusAuthority.Model);
        }
        var steps = approval.Order.Document.GetProperty("steps").EnumerateArray()
            .Where(s => s.GetProperty("id").GetString() == stepId).ToArray();
        OrderCheck.Require(steps.Length == 1, "ORDER_CATALOG_STEP");
        string role = correction ? "S02-correction" : stepId;
        string[] required = steps[0].GetProperty("competencies").EnumerateArray().Select(c => c.GetString()!).ToArray();
        return entries.Where(e => e.Profile.Enabled && e.Role == role
            && e.Profile.Identity.Provider == "openai"
            && e.Profile.Identity.ConfigurationHash == DevelopmentAiGenerator.ReservedConfigurationHash(role, e.Profile.Identity.Model)
            && required.All(c => e.Profile.Competencies.Contains(c, StringComparer.Ordinal)))
            .Select(Copy).ToArray();
    }

    private static OrderAgentCatalogEntry Copy(OrderAgentCatalogEntry entry) =>
        entry with { Profile = entry.Profile with { Competencies = [.. entry.Profile.Competencies] } };
}
