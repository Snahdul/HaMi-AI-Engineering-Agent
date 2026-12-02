using System.Text;
using System.Text.Json;
using HaMi.Agentic.Cli.Features.Coding;
using Microsoft.Extensions.AI;
using OpenAI.Responses;

namespace HaMi.Agentic.Cli.Features.Development;

// A proposed assignment, not a reservation or permission to dispatch.
internal sealed record OrderAgentSelectionDecision(string CatalogHash, OrderAssignment Assignment,
    string? SelectorModel, string? SelectorConfigurationHash);

internal static class OrderAgentSelection
{
    private const int MaxOutputTokens = 300;
    private static readonly Lazy<CodingPromptTemplate> Prompt = new(() =>
    {
        using Stream stream = typeof(OrderAgentSelection).Assembly.GetManifestResourceStream("HaMi.DevelopmentOrder.AgentSelectionPrompt")
            ?? throw new InvalidOperationException("Agent selection prompt asset missing.");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        return CodingPromptTemplate.Parse(reader.ReadToEnd(), "order-agent-selection", "inputs");
    });

    // Synthetic approvals and injected clients remain isolated from live
    // provider composition; the live entry consumes a fresh reservation.
    internal static Task<OrderAgentSelectionDecision> SelectOfflineAsync(DevelopmentOrderApproval approval,
        Guid jobId, string stepId, int revision, OrderAgentCatalog catalog, IChatClient client,
        string selectorModel, CancellationToken cancellationToken) =>
        SelectCoreAsync(approval, jobId, stepId, revision, catalog, client, selectorModel, false, cancellationToken);

    // Called only by the separately authorized host. A paid selection must
    // consume the existing fresh ACK and write its protected dispatch receipt.
    internal static async Task<OrderAgentSelectionDecision> SelectStatusReservedAsync(DevelopmentJobStateStore.Lease owner,
        DevelopmentOrderApproval approval, OrderAgentCatalog catalog, DevelopmentOrderOperationLedger acknowledged,
        OrderSelectionIntent intent, OrderOperationReservation? reservation, string apiKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var claim = owner.CurrentOrder ?? throw new InvalidOperationException("Order claim missing.");
        OrderSelectionIntent.RequireProfile(approval);
        OrderCheck.Require(approval.BudgetPolicy.StatusProfile && claim.Binding == approval.Binding
            && owner.RequireArchivedOrder() == DevelopmentOrderArchive.From(approval)
            && intent == OrderSelectionIntent.Create(claim, approval, intent.StepId, catalog, OrderStatusAuthority.Model),
            "ORDER_STATUS_SELECTOR_AUTHORITY");
        owner.RequireOrderSelectionCatalog(approval, catalog);
        using var client = DevelopmentAiGenerator.CreateReservedClient(apiKey);
        if (intent.SelectorModel is null)
        {
            OrderCheck.Require(reservation is null && acknowledged.Pending is null, "ORDER_STATUS_SELECTOR_ACK");
            return await SelectCoreAsync(approval, Guid.ParseExact(claim.JobId, "N"), intent.StepId, intent.Revision,
                catalog, client, OrderStatusAuthority.Model, true, cancellationToken);
        }
        var reserved = reservation ?? throw new InvalidOperationException("ORDER_STATUS_SELECTOR_RESERVATION");
        OrderCheck.Require(acknowledged.Pending == reserved && reserved.Kind == "selection"
            && reserved.SnapshotHash == intent.Digest() && reserved.Step == intent.StepId,
            "ORDER_STATUS_SELECTOR_ACK");
        using var deadline = DevelopmentOrderDispatchDeadline.Start(acknowledged, reserved, cancellationToken);
        _ = deadline.Limit(TimeSpan.FromSeconds(1));
        owner.ConsumeOrderSelectionDispatch(approval, catalog, acknowledged, reserved);
        return await SelectCoreAsync(approval, Guid.ParseExact(claim.JobId, "N"), intent.StepId, intent.Revision,
            catalog, client, OrderStatusAuthority.Model, true, deadline.Token).WaitAsync(deadline.Token);
    }

    private static async Task<OrderAgentSelectionDecision> SelectCoreAsync(DevelopmentOrderApproval approval,
        Guid jobId, string stepId, int revision, OrderAgentCatalog catalog, IChatClient client,
        string selectorModel, bool liveStatus, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (approval.BudgetPolicy.StatusProfile)
        {
            OrderSelectionIntent.RequireProfile(approval);
            OrderCheck.Require((liveStatus ? client is not DevelopmentAiGenerator.ScriptedChatClient
                : client is DevelopmentAiGenerator.ScriptedChatClient)
                && selectorModel == OrderStatusAuthority.Model, "ORDER_STATUS_SELECTOR_MODE");
        }
        else
            OrderCheck.Require(!liveStatus && approval.Binding.IssueNumber == 900001 && approval.Binding.OwnerId == 42
                && approval.Binding.OwnerLogin == "fixture-owner", "ORDER_SELECTION_OFFLINE_ONLY");
        OrderCheck.Require(jobId != Guid.Empty && revision > 0 && OrderCheck.Text(selectorModel, 100),
            "ORDER_SELECTION_BINDING");
        var eligible = catalog.Eligible(approval, stepId);
        OrderCheck.Require(eligible.Length > 0, "ORDER_SELECTION_NO_CANDIDATE");
        OrderAgentSelectionDecision Bind(string agentId, string rationale, string? selectedBy, string? configuration)
        {
            var matches = eligible.Where(e => e.Profile.Identity.Id == agentId).ToArray();
            OrderCheck.Require(matches.Length == 1, "ORDER_SELECTION_AGENT");
            var assignment = new OrderAssignment(approval.Binding, jobId, stepId, revision,
                matches[0].Profile.Identity, rationale, DateTimeOffset.UtcNow);
            DevelopmentOrderHandover.ValidateAssignment(approval, jobId, assignment,
                eligible.Select(e => e.Profile).ToArray());
            return new(catalog.Sha256, assignment, selectedBy, configuration);
        }

        // A unique eligible specialist is not a model decision. No request.
        if (eligible.Length == 1)
            return Bind(eligible[0].Profile.Identity.Id, "Only eligible reviewed specialist.", null, null);

        var step = approval.Order.Document.GetProperty("steps").EnumerateArray()
            .Single(s => s.GetProperty("id").GetString() == stepId);
        var schema = SelectionSchema(eligible);
        string inputs = JsonSerializer.Serialize(new
        {
            stepId,
            objective = step.GetProperty("objective"),
            competencies = step.GetProperty("competencies"),
            criteria = step.GetProperty("criteria"),
            candidates = eligible.Select(e => new
            {
                agentId = e.Profile.Identity.Id,
                version = e.Profile.Identity.Version,
                model = e.Profile.Identity.Model,
                specialization = e.Specialization,
                competencies = e.Profile.Competencies
            })
        });
        CodingPrompt prompt = Prompt.Value.RenderJsonInput("inputs", inputs);
        string configurationHash = ConfigurationHash(eligible, selectorModel);
#pragma warning disable OPENAI001
        var options = new ChatOptions
        {
            ModelId = selectorModel,
            Instructions = prompt.System,
            MaxOutputTokens = MaxOutputTokens,
            ResponseFormat = ChatResponseFormat.ForJsonSchema(schema, "hami_order_agent_selection"),
            ToolMode = ChatToolMode.None,
            Tools = [],
            AllowBackgroundResponses = false,
            RawRepresentationFactory = _ => new CreateResponseOptions { StoredOutputEnabled = false }
        };
#pragma warning restore OPENAI001
        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, prompt.User)],
            options, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        ReservedModelResponse.RequireCompleted(response, requireNativeResponse: liveStatus);
        var selection = Parse(response.Text);
        return Bind(selection.AgentId, selection.Rationale, selectorModel, configurationHash);
    }

    private static JsonElement SelectionSchema(OrderAgentCatalogEntry[] eligible) =>
        JsonSerializer.SerializeToElement(new
        {
            type = "object",
            additionalProperties = false,
            properties = new
            {
                agentId = new { type = "string", @enum = eligible.Select(e => e.Profile.Identity.Id).ToArray() },
                rationale = new { type = "string" }
            },
            required = new[] { "agentId", "rationale" }
        });

    internal static string ConfigurationHash(OrderAgentCatalogEntry[] eligible, string selectorModel)
    {
        OrderCheck.Require(eligible.Length > 1 && OrderCheck.Text(selectorModel, 100), "ORDER_SELECTION_CONFIGURATION");
        var schema = SelectionSchema(eligible);
        return DevelopmentJobState.Hash(OrderStorageJson.Encode(new
        {
            Version = 1,
            Provider = "openai",
            Model = selectorModel,
            PromptHash = Prompt.Value.Sha256,
            MaxOutputTokens,
            Store = false,
            Background = false,
            Tools = false,
            Schema = schema
        }, DevelopmentJobState.MaxBytes));
    }

    private static (string AgentId, string Rationale) Parse(string text)
    {
        OrderCheck.Require(!string.IsNullOrWhiteSpace(text) && text.Length <= 4096, "ORDER_SELECTION_RESPONSE");
        try
        {
            using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            OrderCheck.Require(root.ValueKind == JsonValueKind.Object, "ORDER_SELECTION_RESPONSE");
            var fields = root.EnumerateObject().ToArray();
            OrderCheck.Require(fields.Length == 2 && fields.Count(f => f.Name == "agentId") == 1
                && fields.Count(f => f.Name == "rationale") == 1
                && fields.All(f => f.Value.ValueKind == JsonValueKind.String), "ORDER_SELECTION_RESPONSE");
            string agent = root.GetProperty("agentId").GetString()!;
            string rationale = root.GetProperty("rationale").GetString()!;
            OrderCheck.Require(OrderCheck.Text(agent, 100) && OrderCheck.Text(rationale, 500), "ORDER_SELECTION_RESPONSE");
            return (agent, rationale);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("ORDER_SELECTION_RESPONSE");
        }
    }
}
