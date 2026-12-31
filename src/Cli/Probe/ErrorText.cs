namespace Cli.Probe;

public static class ErrorText
{
    /// <summary>Type and message of the exception and all its inner exceptions, one per line.</summary>
    public static string Describe(Exception exception, Func<string, string> redact) =>
        string.Join(Environment.NewLine, Chain(exception).Select(e => $"   {e.GetType().FullName}: {redact(e.Message)}"));

    /// <summary>Type names only, for the report that is shared.</summary>
    public static string Types(Exception exception) =>
        string.Join(" > ", Chain(exception).Select(e => e.GetType().Name));

    private static IEnumerable<Exception> Chain(Exception exception) =>
        exception is AggregateException aggregate
            ? aggregate.InnerExceptions.SelectMany(Chain).Prepend(exception)
            : exception.InnerException is Exception inner ? Chain(inner).Prepend(exception) : [exception];
}
