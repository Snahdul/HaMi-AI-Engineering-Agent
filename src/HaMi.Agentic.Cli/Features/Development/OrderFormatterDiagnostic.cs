using HaMi.Agentic.Verification;

namespace HaMi.Agentic.Cli.Features.Development;

// Guest output is untrusted. Only a fixed advisory code is retained. It can
// neither establish an accepted step nor authorize a correction or dispatch.
internal static class OrderFormatterDiagnostic
{
    internal const string CultureMinus = PairFormatterDiagnostic.CultureMinus;

    internal static string? Observe(int exitCode, string output, string error) =>
        exitCode == 1 && output.Length == 0
        && (error == CultureMinus + "\n" || error == CultureMinus + "\r\n") ? CultureMinus : null;

    internal static bool IsValidReport(OrderOperationReservation reservation, DevelopmentSandboxRunner.SandboxRunReport report) =>
        report.SchemaVersion == 6 && reservation.Step == "S02" && report.FormatterDiagnostic == CultureMinus
        && report.RestoreExitCode == 0 && report.BuildExitCode == 0 && report.ExecutionExitCode == 1
        && report.Error is null;

    internal const string CultureFeedback = "S02 formatter diagnostic (advisory): alternate culture negative sign ~; "
        + "input value=-1, min=-2, max=3; expected '-1 [-2,3]'; reported '~1 [~2,3]'. Use culture-invariant formatting.";
}
