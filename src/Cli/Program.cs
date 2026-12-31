using System.Globalization;
using Cli.Probe;
using Garmin.Api;
using Microsoft.Extensions.Configuration;

if (args is ["probe"])
{
    var configuration = new ConfigurationBuilder()
        .AddUserSecrets(typeof(ProbeRunner).Assembly, optional: true)
        .AddEnvironmentVariables()
        .Build();
    var defaults = new GarminApiOptions();
    var options = new GarminApiOptions
    {
        BaseUrl = configuration["Garmin:BaseUrl"] is string url ? new Uri(url) : defaults.BaseUrl,
        RequestsPerSecond = configuration["Garmin:RequestsPerSecond"] is string rate
            ? double.Parse(rate, CultureInfo.InvariantCulture)
            : defaults.RequestsPerSecond
    };

    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cancellation.Cancel();
    };

    var stats = new RequestStats();
    using var http = GarminApiClient.CreateHttpClient(options, stats);
    var tokens = new GarminTokenProvider(http, configuration);
    var runner = new ProbeRunner(new GarminApiClient(http, tokens), tokens, stats, options, RepositoryRoot());
    return await runner.RunAsync(cancellation.Token);
}

Console.WriteLine("Usage: dotnet run --project src/Cli -- probe");
return 2;

static string RepositoryRoot()
{
    for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir is not null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, "Ppi.sln")))
        {
            return dir.FullName;
        }
    }
    throw new InvalidOperationException("Run the command inside the repository (Ppi.sln was not found).");
}
