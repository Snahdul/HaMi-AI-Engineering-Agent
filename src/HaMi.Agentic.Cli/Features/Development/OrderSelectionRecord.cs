namespace HaMi.Agentic.Cli.Features.Development;

// Host-reviewed intent before a selection operation. The reservation binds its
// digest in SnapshotHash. The actual catalog must be available, not only a hash.
internal sealed record OrderSelectionIntent(int Version, string ArchiveHash, string JobId, string StepId,
    int Revision, string CatalogHash, string? SelectorModel, string? SelectorConfigurationHash)
{
    internal string Digest() => DevelopmentJobState.Hash(OrderStorageJson.Encode(this, DevelopmentOrderOperationLedger.EventMaxBytes));

    // This is a profile check for journal/evidence correlation, not live
    // authority. Real dispatch still requires independent current observation.
    internal static void RequireProfile(DevelopmentOrderApproval approval)
    {
        OrderCheck.Require(approval.BudgetPolicy.AgentSelectionEnabled, "ORDER_SELECTION_DISABLED");
        if (approval.BudgetPolicy.StatusProfile)
        {
            OrderStatusAuthority.RequireIdentity(approval.Binding);
            OrderCheck.Require(approval.BudgetPolicy.Sha256 == OrderStatusAuthority.ReviewedPolicy().Sha256
                && approval.EffectiveLimits == OrderStatusAuthority.Limits
                && approval.Order.Sha256 == approval.Binding.OrderHash, "ORDER_STATUS_SELECTION_PROFILE");
            return;
        }
        OrderCheck.Require(approval.Binding.IssueNumber == 900001 && approval.Binding.OwnerId == 42
            && approval.Binding.OwnerLogin == "fixture-owner", "ORDER_SELECTION_OFFLINE_ONLY");
    }

    internal static OrderSelectionIntent Create(DevelopmentOrderClaim claim, DevelopmentOrderApproval approval,
        string stepId, OrderAgentCatalog catalog, string? selectorModel)
    {
        OrderCheck.Require(claim.Binding == approval.Binding, "ORDER_SELECTION_BINDING");
        RequireProfile(approval);
        if (approval.BudgetPolicy.StatusProfile)
            OrderCheck.Require(selectorModel is null || selectorModel == OrderStatusAuthority.Model,
                "ORDER_STATUS_SELECTOR_MODEL");
        var eligible = catalog.Eligible(approval, stepId);
        OrderCheck.Require(eligible.Length > 0, "ORDER_SELECTION_NO_CANDIDATE");
        if (eligible.Length == 1)
            return new(1, claim.ArchiveHash, claim.JobId, stepId, 1, catalog.Sha256, null, null);
        OrderCheck.Require(OrderCheck.Text(selectorModel, 100), "ORDER_SELECTION_CONFIGURATION");
        return new(1, claim.ArchiveHash, claim.JobId, stepId, 1, catalog.Sha256, selectorModel,
            OrderAgentSelection.ConfigurationHash(eligible, selectorModel!));
    }
}

// Journal event: either a charged successful selection or a deterministic
// unique-candidate assignment. Not a source checkpoint or verifier acceptance.
internal sealed record OrderSelectionRecord(int Version, OrderSelectionIntent Intent,
    OrderOperationReservation? Reservation, OrderAgentSelectionDecision Decision, long ObservedUtcTicks)
{
    internal void Validate(DevelopmentOrderClaim claim, DevelopmentOrderApproval approval, OrderAgentCatalog catalog)
    {
        OrderCheck.Require(Version == 1 && Intent == OrderSelectionIntent.Create(claim, approval,
            Intent.StepId, catalog, Intent.SelectorModel), "ORDER_SELECTION_INTENT");
        var assignment = Decision.Assignment;
        var eligible = catalog.Eligible(approval, Intent.StepId);
        OrderCheck.Require(Decision.CatalogHash == Intent.CatalogHash
            && Decision.SelectorModel == Intent.SelectorModel
            && Decision.SelectorConfigurationHash == Intent.SelectorConfigurationHash
            && assignment.StepId == Intent.StepId && assignment.Revision == Intent.Revision
            && assignment.DecidedAt.UtcTicks <= ObservedUtcTicks
            && OrderCheck.Text(assignment.Rationale, 500), "ORDER_SELECTION_DECISION");
        DevelopmentOrderHandover.ValidateAssignment(approval, Guid.ParseExact(claim.JobId, "N"), assignment,
            eligible.Select(e => e.Profile).ToArray());
        if (eligible.Length == 1)
        {
            OrderCheck.Require(Reservation is null && assignment.Rationale == "Only eligible reviewed specialist.",
                "ORDER_SELECTION_UNIQUE");
            return;
        }
        OrderCheck.Require(Reservation is { Kind: "selection", Assignment: null } reserved
            && reserved.Step == Intent.StepId && reserved.SnapshotHash == Intent.Digest()
            && assignment.DecidedAt.UtcTicks >= reserved.ObservedUtcTicks,
            "ORDER_SELECTION_RESERVATION");
    }

    internal string Digest() => DevelopmentJobState.Hash(OrderStorageJson.Encode(this, DevelopmentOrderOperationLedger.EventMaxBytes));
}
