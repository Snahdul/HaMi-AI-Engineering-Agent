using System.Globalization;

namespace HaMi.Agentic.Verification;

// Supplemental advisory diagnosis. The original verifier remains the only
// acceptance check. Never return arbitrary candidate output or exceptions.
internal static class PairFormatterDiagnostic
{
    internal const string CultureMinus = "HAMI_FORMATTER_CULTURE_MINUS_V1";

    internal static int Verify(Func<int, int, int, string> format, TextWriter output, TextWriter error)
    {
        try
        {
            PairFormatterVerifier.Verify(format);
        }
        catch (InvalidOperationException ex) when (ex.Message == "Formatter failed a reviewed boundary case.")
        {
            if (ObserveCultureMinus(format))
                error.WriteLine(CultureMinus);
            return 1;
        }

        output.WriteLine("HaMi formatter acceptance passed");
        return 0;
    }

    private static bool ObserveCultureMinus(Func<int, int, int, string> format)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        var alternate = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        alternate.NumberFormat.NegativeSign = "~";
        try
        {
            CultureInfo.CurrentCulture = alternate;
            // Fixed reviewed input and two fixed strings. No raw value leaves
            // the harness, even if a candidate returns arbitrary text.
            return string.Equals(format(-1, -2, 3), "~1 [~2,3]", StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
