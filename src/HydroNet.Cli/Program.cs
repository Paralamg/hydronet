using System.Text;
using HydroNet.Cli;

Console.OutputEncoding = Encoding.UTF8;
using var source = new CancellationTokenSource();
Console.CancelKeyPress += (_, press) =>
{
    // The first press stops at the next safe point, the second one ends the process at once.
    press.Cancel = !source.IsCancellationRequested;
    source.Cancel();
};
return CommandLine.Run(args, Console.Out, Console.Error, source.Token);
