using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Automation;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Cli;

/// <summary>
/// mio: controls the windows of Jo3ba by commands.
/// </summary>
internal static class Program
{
    private const int Success = 0;
    private const int Failure = 1;
    private const int NotRunning = 2;

    private static AppClient Client() => new();

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;

        var remaining = args.ToList();
        if (remaining.Count >= 2 && remaining[0] == "--data")
        {
            Environment.SetEnvironmentVariable(AppPaths.DataRootVariable, Path.GetFullPath(remaining[1]));
            remaining.RemoveRange(0, 2);
        }

        try
        {
            return await RunAsync(remaining.ToArray());
        }
        catch (AutomationException ex)
        {
            await Console.Error.WriteLineAsync(ex.Message);
            return Failure;
        }
    }

    private static async Task<int> RunAsync(string[] args)
    {
        switch (args.FirstOrDefault())
        {
            case null or "--help" or "-h":
                PrintUsage();
                return Success;

            case "start":
                Console.WriteLine(await Client().StartAsync(args.Contains("--headless")));
                return Success;

            case "stop":
                Console.WriteLine(await Client().StopAsync());
                return Success;

            case "run":
                return await RunScriptAsync(args);

            case "shell":
                return await RunLinesAsync(Console.In, isInteractive: !Console.IsInputRedirected);

            default:
                return await SendAsync(args);
        }
    }

    private static async Task<int> SendAsync(string[] args)
    {
        var response = await Client().SendAsync(args);
        if (response == null)
        {
            if (args[0] == "exit")
            {
                return Success;
            }

            await Console.Error.WriteLineAsync("Jo3ba is not running. Start it with: mio start");
            return NotRunning;
        }

        await (response.Ok ? Console.Out : Console.Error).WriteLineAsync(response.Message);
        return response.Ok ? Success : Failure;
    }

    private static async Task<int> RunScriptAsync(string[] args)
    {
        if (args.Length < 2)
        {
            throw new AutomationException("Use: mio run <file>");
        }

        if (!File.Exists(args[1]))
        {
            throw new AutomationException($"There is no file {args[1]}");
        }

        using var reader = new StreamReader(args[1]);
        return await RunLinesAsync(reader, isInteractive: false);
    }

    /// <summary>
    /// Run one command per line. A script stops at the first command that fails.
    /// </summary>
    private static async Task<int> RunLinesAsync(TextReader reader, bool isInteractive)
    {
        var number = 0;
        while (true)
        {
            if (isInteractive)
            {
                Console.Write("mio> ");
            }

            var line = await reader.ReadLineAsync();
            if (line == null)
            {
                return Success;
            }

            number++;
            var command = CommandLine.Split(line);
            if (command.Length == 0)
            {
                continue;
            }

            if (isInteractive && command[0] is "quit" or "q")
            {
                return Success;
            }

            if (!isInteractive)
            {
                Console.WriteLine($"> {line.Trim()}");
            }

            var result = await RunLineAsync(command);
            if (result != Success && !isInteractive)
            {
                await Console.Error.WriteLineAsync($"Stopped at line {number}");
                return result;
            }
        }
    }

    private static async Task<int> RunLineAsync(string[] command)
    {
        try
        {
            return await RunAsync(command);
        }
        catch (AutomationException ex)
        {
            await Console.Error.WriteLineAsync(ex.Message);
            return Failure;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            mio controls the windows of Jo3ba by commands.

              mio start [--headless]   Start the application, with or without visible windows
              mio stop                 Close it
              mio help                 All commands (the application must be running)
              mio <command> ...        Run a command, for example:

                mio open subscriptions
                mio click "+ Add"
                mio type "textbox:Enter channel or playlist URL" https://www.youtube.com/@example
                mio check "Auto-download new videos"
                mio click "Add Subscription"
                mio rows
                mio screenshot result.png

              mio run <file>           Run commands from a file, one per line
              mio shell                Type commands one after another
              mio --data <folder> ...  Use the application with this data folder

            Exit code: 0 done, 1 could not be done, 2 not running
            """);
    }
}
