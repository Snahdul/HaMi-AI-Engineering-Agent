namespace HaMi.Agentic.Cli.Features.Development;

// Only the specific, reviewed production task; never a general write grant.
// The two baseline references mean absent files, to be independently proved
// by the future host against the pinned Git tree. No placeholder code.
internal static class OrderStatusContract
{
    internal const int Issue = 83;
    internal const string Id = "execution-status";
    internal const string Title = "[Task] Developer – read-only execution status projection and operator report";
    internal const string ProjectionPath = "src/HaMi.Agentic.Cli/Features/Development/OrderExecutionStatus.cs";
    internal const string FormatterPath = "src/HaMi.Agentic.Cli/Features/Development/OrderExecutionStatusFormatter.cs";
}
