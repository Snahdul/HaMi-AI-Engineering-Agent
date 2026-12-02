namespace HaMi.Agentic.Cli.Features.Development;

internal static class OrderAgentCatalogTests
{
    internal static void SelfTest(DevelopmentOrderApproval approval)
    {
        const string model = "gpt-5.4-mini";
        var reviewed = OrderAgentCatalog.CreatePair(model);
        var calculator = reviewed.Eligible(approval, "S01").Single();
        var formatter = reviewed.Eligible(approval, "S02").Single();
        var repair = reviewed.Eligible(approval, "S02", correction: true).Single();
        OrderCheck.Require(calculator.Profile.Identity.Id == "pair-calculator"
            && formatter.Profile.Identity.Id == "pair-formatter"
            && repair.Profile.Identity.Id == "pair-formatter-repair"
            && calculator.Profile.Identity.ConfigurationHash == DevelopmentAiGenerator.ReservedConfigurationHash("S01", model)
            && formatter.Profile.Identity.ConfigurationHash == DevelopmentAiGenerator.ReservedConfigurationHash("S02", model)
            && repair.Profile.Identity.ConfigurationHash == DevelopmentAiGenerator.ReservedConfigurationHash("S02-correction", model)
            && calculator.Profile.Identity.ProfileHash != formatter.Profile.Identity.ProfileHash
            && formatter.Profile.Identity.ProfileHash != repair.Profile.Identity.ProfileHash,
            "ORDER_CATALOG_TEST_ROLES");
        OrderCheck.Require(reviewed.Sha256 == new OrderAgentCatalog([repair, formatter, calculator]).Sha256,
            "ORDER_CATALOG_TEST_IDENTITY");

        // Synthetic restrictions only; never use these profiles for live dispatch.
        var disabled = formatter with { Profile = formatter.Profile with { Enabled = false } };
        var incompatible = formatter with { Profile = formatter.Profile with { Competencies = ["documentation"] } };
        var wrongConfiguration = formatter with
        {
            Profile = formatter.Profile with
            {
                Identity = formatter.Profile.Identity with { ConfigurationHash = calculator.Profile.Identity.ConfigurationHash }
            }
        };
        var wrongProvider = formatter with
        {
            Profile = formatter.Profile with { Identity = formatter.Profile.Identity with { Provider = "other" } }
        };
        OrderCheck.Require(new OrderAgentCatalog([calculator, disabled, repair]).Eligible(approval, "S02").Length == 0
            && new OrderAgentCatalog([calculator, incompatible, repair]).Eligible(approval, "S02").Length == 0
            && new OrderAgentCatalog([calculator, wrongConfiguration, repair]).Eligible(approval, "S02").Length == 0
            && new OrderAgentCatalog([calculator, wrongProvider, repair]).Eligible(approval, "S02").Length == 0
            && reviewed.Sha256 != new OrderAgentCatalog([calculator, disabled, repair]).Sha256,
            "ORDER_CATALOG_TEST_ELIGIBILITY");

        var snapshot = new OrderAgentCatalog([calculator, formatter, repair]);
        string digest = snapshot.Sha256;
        formatter.Profile.Competencies[0] = "mutated";
        var result = snapshot.Eligible(approval, "S02").Single();
        result.Profile.Competencies[0] = "mutated again";
        OrderCheck.Require(snapshot.Eligible(approval, "S02").Single().Profile.Competencies.Single() == "csharp"
            && snapshot.Sha256 == digest && digest == reviewed.Sha256, "ORDER_CATALOG_TEST_SNAPSHOT");

        void Reject(Action action, string reason)
        {
            try
            {
                action();
            }
            catch (InvalidOperationException ex) when (ex.Message == reason)
            {
                return;
            }

            throw new InvalidOperationException("Expected rejection: " + reason);
        }

        Reject(() => new OrderAgentCatalog([]), "ORDER_CATALOG_SIZE");
        Reject(() => new OrderAgentCatalog([calculator, calculator]), "ORDER_CATALOG_IDENTITY");
        Reject(() => new OrderAgentCatalog([calculator with { Role = "unknown" }]), "ORDER_CATALOG_ROLE");
        Reject(() => new OrderAgentCatalog([calculator with { Profile = calculator.Profile with { Competencies = ["csharp", "csharp"] } }]),
            "ORDER_CATALOG_COMPETENCIES");
        Reject(() => reviewed.Eligible(approval, "FINAL"), "ORDER_CATALOG_STEP");
        Reject(() => reviewed.Eligible(approval, "S01", correction: true), "ORDER_CATALOG_STEP");
        Console.WriteLine("PASS: reviewed Pair catalog roles, configuration identity, immutable snapshot and eligibility; no dispatch.");
    }
}
