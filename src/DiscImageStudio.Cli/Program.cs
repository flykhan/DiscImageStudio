using DiscImageStudio.Core;

namespace DiscImageStudio.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0 || (args.Length == 1 && args[0] is "--help" or "-h" or "help"))
        {
            ConsoleModuleRunner.WriteGlobalUsage(Console.Out);
            return 0;
        }

        if (ConsoleModuleRunner.TryHandleMetaArguments(args, Console.Out, Console.Error) is int metaExit)
        {
            return metaExit;
        }

        try
        {
            return ConsoleModuleRunner.Run(args);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Cancelled.");
            return 130;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"error: {error.Message}");
            return 1;
        }
    }
}
