using System.Text;
using HaMi.Agentic.Cli.Features.Coding;

namespace HaMi.Agentic.Cli.Features.Development;

// Concrete profiles for #83 only. The caller-supplied model is not authorized
// by this factory. Live admission must independently pin the catalog and model.
internal static class OrderStatusSpecialists
{
    internal const string BoundaryId = "status-projection-boundary";
    internal const string StateId = "status-projection-state";
    internal const string FormatterId = "status-formatter";

    private static readonly Lazy<CodingPromptTemplate> Projection = new(() =>
        Load("StatusProjectionPrompt", "order-status-projection"));
    private static readonly Lazy<CodingPromptTemplate> Formatter = new(() =>
        Load("StatusFormatterPrompt", "order-status-formatter"));

    internal sealed record Specialist(string Id, string Step, string[] Competencies, string Focus,
        CodingPromptTemplate Template);

    internal static Specialist Require(string id) => id switch
    {
        BoundaryId => new(id, "S01", ["csharp", "domain-logic"],
            "Prioritize overflow-safe integer validation, adversarial boundary inputs and reservation accounting; still satisfy the entire state contract.", Projection.Value),
        StateId => new(id, "S01", ["csharp", "domain-logic"],
            "Prioritize immutable state projection, mutually consistent transitions and precedence, including historical and pending states; still satisfy every numerical boundary.", Projection.Value),
        FormatterId => new(id, "S02", ["csharp", "observability"],
            "Prioritize exact invariant operator output, fixed labels and no unintended data exposure.", Formatter.Value),
        _ => throw new InvalidOperationException("ORDER_STATUS_SPECIALIST")
    };

    internal static OrderAgentCatalogEntry[] Entries(string model)
    {
        OrderCheck.Require(OrderCheck.Text(model, 100), "ORDER_STATUS_MODEL");
        return new[] { BoundaryId, StateId, FormatterId }.Select(id =>
        {
            Specialist specialist = Require(id);
            string configuration = DevelopmentAiGenerator.StatusConfigurationHash(specialist.Id, model);
            string profile = DevelopmentJobState.Hash(OrderStorageJson.Encode(new
            {
                specialist.Id,
                Version = "1",
                specialist.Step,
                specialist.Competencies,
                specialist.Focus,
                Provider = "openai",
                Model = model,
                ConfigurationHash = configuration
            }, DevelopmentJobState.MaxBytes));
            var identity = new OrderAgentIdentity(id, "1", profile, "openai", model, configuration);
            return new OrderAgentCatalogEntry(new(identity, true, specialist.Competencies), specialist.Step, specialist.Focus);
        }).ToArray();
    }

    private static CodingPromptTemplate Load(string resource, string name)
    {
        using Stream stream = typeof(OrderStatusSpecialists).Assembly.GetManifestResourceStream("HaMi.DevelopmentOrder." + resource)
            ?? throw new InvalidOperationException("ORDER_STATUS_PROMPT_MISSING");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        return CodingPromptTemplate.Parse(reader.ReadToEnd(), name, "inputs");
    }
}
