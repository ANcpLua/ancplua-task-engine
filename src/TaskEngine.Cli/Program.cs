using Ancplua.TaskEngine.Cli;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};
return await CommandLine.RunAsync(args, CliEnvironment.Process(), cancellation.Token);
