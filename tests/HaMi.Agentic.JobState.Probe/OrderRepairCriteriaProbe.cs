using HaMi.Agentic.Cli.Features.Development;

internal static class OrderRepairCriteriaProbe
{
    internal static void Run(OrderKnownFormatterFailure known)
    {
        var culture = OrderRepairCriteria.FormatterIdentity(known)
            ?? throw new InvalidOperationException("Missing trusted formatter diagnostic.");
        var compiler = new OrderRepairFailureIdentity("CSharpCompiler", "CS0103", "PairFormatter.cs", "Format", new string('A', 64));
        var otherSymbol = compiler with { Symbol = "Other" };
        var otherArgument = compiler with { ParameterFingerprint = new string('B', 64) };
        var otherComponent = compiler with { Component = "PairCalculator.cs" };
        var analyzer = new OrderRepairFailureIdentity("RoslynAnalyzer", "CA2016", "PairFormatter.cs", "Format");
        IReadOnlyList<IReadOnlyCollection<OrderRepairFailureIdentity>> history =
            [[compiler, compiler], [analyzer], [compiler]];
        OrderCheck.Require(OrderRepairCriteria.MayRepair(compiler, [], 2)
            && OrderRepairCriteria.MayRepair(compiler, [history[0]], 2)
            && !OrderRepairCriteria.MayRepair(compiler, history, 2)
            && OrderRepairCriteria.MayRepair(otherSymbol, history, 2)
            && OrderRepairCriteria.MayRepair(otherArgument, history, 2)
            && OrderRepairCriteria.MayRepair(otherComponent, history, 2)
            && OrderRepairCriteria.MayRepair(analyzer, history, 2)
            && OrderRepairCriteria.MayRepair(culture, history, 2)
            && !OrderRepairCriteria.MayRepair(culture, [], 0), "ORDER_REPAIR_IDENTITY_COUNTS");
        OrderCheck.Require(OrderRepairCriteria.FormatterIdentity(known with { Feedback = "untrusted" }) is null
            && OrderRepairCriteria.FormatterIdentity(known with { Version = 1, Diagnostic = null }) is null
            && OrderRepairCriteria.IsPreviouslyRejectedFormatter(known, known.CandidateHash)
            && !OrderRepairCriteria.IsPreviouslyRejectedFormatter(known, new string('B', 64)), "ORDER_REPAIR_DETERMINISM");
        Console.WriteLine("PASS: diagnostic identity, per-error limit, regression history, distinct .NET diagnostic locations and arguments, unchanged candidate rejected; no dispatch.");
    }
}
