using NUnitLite;

internal static class Program
{
    private static int Main(string[] args) =>
        args.Length == 2 && args[0] == "--syntax-root"
            ? StaticSyntaxChecks.Run(args[1])
            : args.Length == 1 && args[0] == "--memory-benchmark"
                ? MemoryLookupBenchmark.Run()
                : new AutoRun().Execute(args);
}
