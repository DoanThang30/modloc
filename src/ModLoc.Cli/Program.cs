using ModLoc.Cli;
using ModLoc.Core.Pipeline;

int exitCode = await CliRunner.RunAsync(args, Console.Out, Console.Error, stdin: Console.In);

bool isInteractiveLaunch = (args.Length == 0
    || (args.Length == 1 && IsExistingPath(args[0])))
    && !Console.IsInputRedirected
    && !Console.IsOutputRedirected;

if (isInteractiveLaunch)
{
    Console.WriteLine();
    Console.Write("Press Enter to exit...");
    Console.ReadLine();
}

return exitCode;

static bool IsExistingPath(string raw)
{
    string normalized = ModInputResolver.NormalizeUserInputPath(raw);
    return !string.IsNullOrWhiteSpace(normalized)
        && (File.Exists(normalized) || Directory.Exists(normalized));
}
