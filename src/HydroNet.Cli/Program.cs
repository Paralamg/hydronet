using System.Text;
using HydroNet.Cli;

Console.OutputEncoding = Encoding.UTF8;
using var source = new CancellationTokenSource();
Console.CancelKeyPress += (_, press) =>
{
    press.Cancel = true;
    source.Cancel();
};
return CommandLine.Run(args, Console.Out, Console.Error, source.Token);
