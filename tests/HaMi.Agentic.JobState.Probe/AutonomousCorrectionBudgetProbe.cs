using System.Text;
using HaMi.Agentic.Cli.Features.Development;

internal static class AutonomousCorrectionBudgetProbe
{
    internal static void Run()
    {
        var legacy = FailedPairImport.ReviewedPolicy();
        var policy = FailedPairImport.ReviewedAutonomousPolicy();
        var expected = new OrderOperationLimits(2, 3, 1800, 0, 0, 2, 2, 1);
        Require(legacy.Sha256 == "ACBF250B346C4EB35E1D9EB1D64A8C511D339CAD5B9CFFB484D8D3CBDE3C46D2"
            && legacy.Defaults == new OrderOperationLimits(1, 2, 1200, 0, 0, 1, 1, 1)
            && legacy.Maximums == legacy.Defaults
            && FailedPairImport.IsCorrectionBudget(legacy.Defaults)
            && !FailedPairImport.IsAutonomousCorrectionBudget(legacy.Defaults));
        Require(policy.Sha256 != legacy.Sha256 && policy.Defaults == expected && policy.Maximums == expected
            && policy.FinalVerificationSeconds == 420 && policy.SafetyReserveSeconds == 150
            && !FailedPairImport.IsCorrectionBudget(expected) && FailedPairImport.IsAutonomousCorrectionBudget(expected));
        policy.ValidateEffective(expected);
        Require(2 * (90 + 420) + policy.FinalVerificationSeconds == 1440
            && expected.Seconds - 1440 == 360);

        Reject(() => legacy.ValidateEffective(expected));
        Reject(() => policy.ValidateEffective(legacy.Defaults));
        Reject(() => policy.ValidateEffective(expected with { Seconds = 1801 }));
        Reject(() => policy.ValidateEffective(expected with { S01Models = 1 }));
        Reject(() => ParseMutation("\"finalVerificationSeconds\":420", "\"finalVerificationSeconds\":419"));
        Reject(() => ParseMutation("\"safetyReserveSeconds\":150", "\"safetyReserveSeconds\":149"));
        Reject(() => ParseMutation("\"elapsedSeconds\":1800", "\"elapsedSeconds\":1799"));
        Reject(() => ParseMutation("\"s02ModelCalls\":2", "\"s02ModelCalls\":3"));
        Reject(() => ParseMutation("\"finalSandboxRuns\":1", "\"finalSandboxRuns\":0"));
        // Pure synthetic replay-state estimates: no claim, reservation or dispatch.
        long start = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc).Ticks;
        var ledger = new DevelopmentOrderOperationLedger(S02Models: 1, S02Guests: 1,
            Sequence: 2, ReservedSeconds: 510, StartedUtcTicks: start, LastUtcTicks: start,
            CurrentLimits: expected, FinalReserveSeconds: 420);
        OrderRequiredOperation[] correction = [new("S02", "model", 90), .. ImportedPairVerification.RequiredAfter("S02", "model")];
        long At(int seconds) => start + (long)seconds * TimeSpan.TicksPerSecond;
        Require(ledger.RemainingWorkDenial(expected, At(870), correction) is null);
        Require(ledger.RemainingWorkDenial(expected, At(871), correction) == "time");
        Require((ledger with { ReservedSeconds = 871 }).RemainingWorkDenial(expected, start, correction) == "time");
        Require((ledger with { S02Guests = 2 }).RemainingWorkDenial(expected, start, correction) == "count");
        Require((ledger with { S02Models = 2 }).RemainingWorkDenial(expected, start, correction) == "count");
        Require((ledger with { FinalGuests = 1 }).RemainingWorkDenial(expected, start, correction) == "count");
        var request = new OrderOperationReservation(4, "offline-budget:3", "S02", "model", 90, At(870), null);
        var pendingModel = ledger with
        {
            Sequence = 3,
            S02Models = 2,
            ReservedSeconds = 600,
            LastUtcTicks = At(870),
            Pending = request
        };
        Require(pendingModel.DispatchAllowance(expected, request.OperationId, At(870)) == TimeSpan.FromSeconds(90));
        Require(pendingModel.DispatchAllowance(expected, request.OperationId, At(901)) == TimeSpan.FromSeconds(59));
        Reject(() => pendingModel.DispatchAllowance(expected, request.OperationId, At(960)));
        var afterModel = pendingModel with { Pending = null };
        OrderRequiredOperation[] verification = [new("S02", "guest", 420), .. ImportedPairVerification.RequiredAfter("S02", "guest")];
        Require(afterModel.RemainingWorkDenial(expected, At(960), verification) is null);
        Require(afterModel.RemainingWorkDenial(expected, At(961), verification) == "time");
        Reject(() => afterModel.RemainingWorkDenial(expected, At(869), verification));
        Reject(() => ledger.RemainingWorkDenial(expected, start, [new("S02", "model", 90)]));
        Reject(() => ledger.RemainingWorkDenial(expected, start, [new("FINAL", "guest", 419)]));
        Reject(() => ledger.RemainingWorkDenial(legacy.Defaults, start, correction));
        Require(ledger.ReservedSeconds == 510 && ledger.Sequence == 2 && ledger.Pending is null);
        AutonomousCorrectionAdmissionProbe.Run();
        Console.WriteLine("PASS: autonomous correction policy and shared remaining-work budget; prior charge, elapsed time, coupled counts and FINAL reserve enforced; no dispatch.");

        void ParseMutation(string before, string after)
        {
            Require(policy.Source.Contains(before, StringComparison.Ordinal));
            _ = DevelopmentOrderBudgetPolicy.Parse(Encoding.UTF8.GetBytes(policy.Source.Replace(before, after, StringComparison.Ordinal)));
        }
    }

    private static void Require(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Autonomous correction budget assertion failed.");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Invalid autonomous correction budget accepted.");
    }
}
