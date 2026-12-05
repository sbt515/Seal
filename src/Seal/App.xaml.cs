using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Seal.Models;
using Seal.Services;

namespace Seal;

public partial class App : Application
{
    public static string? ScreenshotDirectory { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (Has(e.Args, "--dump"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            _ = DumpAsync(e.Args);
            return;
        }

        ScreenshotDirectory = Arg(e.Args, "--screenshot");
        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    async Task DumpAsync(string[] args)
    {
        var code = 0;
        try
        {
            HookConsole();
            var path = Arg(args, "--dump") ?? "seal-dump.txt";
            var snapshot = await NetworkCensus.CollectAsync(CancellationToken.None, null);
            SpeedTestReport? speed = null;
            if (Has(args, "--with-speed"))
            {
                var options = Has(args, "--quick") ? SpeedOptions.Quick : SpeedOptions.Standard;
                speed = await SpeedTest.RunAsync(options, null, CancellationToken.None);
                var speedPath = Path.ChangeExtension(path, ".speed.json");
                await File.WriteAllTextAsync(speedPath, JsonSerializer.Serialize(speed, new JsonSerializerOptions { WriteIndented = true }));
            }

            var text = SummaryWriter.Write(snapshot, speed, OsInfo.Label());
            await File.WriteAllTextAsync(path, text);
            Console.WriteLine(text);
        }
        catch (Exception ex)
        {
            try { Console.Error.WriteLine(ex); } catch { /* no console attached */ }
            try { await File.WriteAllTextAsync("seal-dump-error.txt", ex.ToString()); } catch { /* ignore */ }
            code = 1;
        }

        Shutdown(code);
    }

    static void HookConsole()
    {
        if (!AttachConsole(-1))
            return;
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
        Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
    }

    static bool Has(string[] args, string name) => args.Any(arg => arg.Equals(name, StringComparison.OrdinalIgnoreCase));

    static string? Arg(string[] args, string name)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index].Equals(name, StringComparison.OrdinalIgnoreCase) && index + 1 < args.Length)
                return args[index + 1];
            var prefix = name + "=";
            if (args[index].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return args[index][prefix.Length..];
        }

        return null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AttachConsole(int processId);
}
