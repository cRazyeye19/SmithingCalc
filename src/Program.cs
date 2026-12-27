using System;
using System.IO;
using System.Reflection;

namespace SmithingCalc;

// Entry point. Deliberately free of TaleWorlds types so the assembly resolver
// below is in place before any game assembly has to be loaded.
internal static class Program
{
    internal const string DefaultGameFolder = @"D:\GAMES\Mount & Blade 2 - Bannerlord";
    private static string _gameBin;

    private static int Main(string[] args)
    {
        string game = FindGameFolder(args);
        _gameBin = Path.Combine(game, "bin", "Win64_Shipping_Client");
        if (!File.Exists(Path.Combine(_gameBin, "TaleWorlds.Core.dll")))
        {
            Console.Error.WriteLine($"Game not found at \"{game}\". Pass --game <folder> or set BANNERLORD_GAME.");
            return 2;
        }
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        try
        {
            return Cli.Run(args, game);
        }
        catch (TargetInvocationException e) when (e.InnerException != null)
        {
            Console.Error.WriteLine("Error: " + e.InnerException.Message);
            return 1;
        }
    }

    private static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string path = Path.Combine(_gameBin, new AssemblyName(e.Name).Name + ".dll");
        return File.Exists(path) ? Assembly.LoadFrom(path) : null;
    }

    private static string FindGameFolder(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "--game") return args[i + 1];
        string env = Environment.GetEnvironmentVariable("BANNERLORD_GAME");
        return string.IsNullOrEmpty(env) ? DefaultGameFolder : env;
    }
}
