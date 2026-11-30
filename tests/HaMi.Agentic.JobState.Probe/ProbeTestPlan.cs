internal static class ProbeTestPlan
{
    internal const string Profile = "profile-abandonment";
    internal const string Ownership = "ownership";
    internal const string ModelDispatch = "model-dispatch";
    internal const string GuestCapture = "guest-capture";
    internal const string JournalCore = "journal-core";
    internal const string JournalModel = "journal-model";
    internal const string JournalFormatter = "journal-formatter";
    internal const string JournalFinal = "journal-final";
    internal const string JournalAdmission = "journal-admission";
    internal const string JournalEfficiency = "journal-efficiency";

    internal static IReadOnlyList<string> Groups { get; } =
    [
        Profile, Ownership, ModelDispatch, GuestCapture, JournalCore, JournalModel,
        JournalFormatter, JournalFinal, JournalAdmission, JournalEfficiency
    ];

    internal static bool Includes(string? selected, string group) => selected is null || selected == group;

    internal static string ScenarioGroup(string scenario) => scenario switch
    {
        "accepted" or "unknown" or "failed" or "guest" or "guest-unknown" or "guest-orphan" => JournalCore,
        "model-receipt" or "model-orphan" or "model-checkpoint" or "model-generated"
            or "model-rejected" or "model-rejected-orphan" => JournalModel,
        "model-verified" or "model-formatter-receipt" or "model-formatter-orphan"
            or "model-formatter-checkpoint" or "model-formatter-rejected"
            or "model-formatter-rejected-orphan" => JournalFormatter,
        "model-accepted" or "model-final-pre-dispatch" or "model-final-wrong-output"
            or "model-final-orphan" => JournalFinal,
        "soft-stop" or "model-formatter-budget-hard" or "model-formatter-budget-soft"
            or "model-formatter-budget-hard-generated" => JournalAdmission,
        _ => throw new InvalidOperationException("Unclassified bridge scenario: " + scenario)
    };
}
