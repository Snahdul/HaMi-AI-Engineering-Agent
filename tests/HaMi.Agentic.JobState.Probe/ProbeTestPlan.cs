using System.Diagnostics;

internal static class ProbeTestPlan
{
    internal const string ProfileContract = "profile-contract";
    internal const string BudgetRules = "budget-rules";
    internal const string ApplicationStatus = "application-status";
    internal const string Profile = "profile-abandonment";
    internal const string SelectionJournal = "selection-journal";
    internal const string SelectionPair = "selection-pair";
    internal const string StatusAuthority = "status-authority";
    internal const string StatusJournal = "status-journal";
    internal const string StatusVerifier = "status-verifier";
    internal const string StatusExecution = "status-execution";
    internal const string StatusCorrection = "status-correction";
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
        ProfileContract, BudgetRules, ApplicationStatus, Profile, SelectionJournal, SelectionPair, StatusAuthority, StatusJournal,
        StatusVerifier, StatusExecution, StatusCorrection, Ownership, ModelDispatch, GuestCapture, JournalCore, JournalModel,
        JournalFormatter, JournalFinal, JournalAdmission, JournalEfficiency
    ];

    internal static bool Includes(string? selected, string group) => selected is null || selected == group;

    internal static async Task RunGroupAsync(string group, Func<Task> run)
    {
        Console.WriteLine("PROBE_GROUP_START: " + group);
        var elapsed = Stopwatch.StartNew();
        await run();
        Console.WriteLine(FormattableString.Invariant($"PROBE_GROUP_PASS: {group}; elapsedMs={elapsed.ElapsedMilliseconds}"));
    }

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
