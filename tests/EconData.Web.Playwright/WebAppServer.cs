using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Playwright;

namespace EconData.Web.Playwright;

/// <summary>
/// Starts a real Kestrel instance of the Web app against a seeded scratch database and
/// launches Chromium. Shared by every browser test in the assembly's class fixture.
/// </summary>
public sealed class WebAppServer : IAsyncLifetime
{
    private readonly StringBuilder _output = new();
    private Process? _server;
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private string _tempDir = string.Empty;

    public IBrowser Browser => _browser ?? throw new InvalidOperationException("Browser is not started.");
    public string BaseUrl { get; private set; } = string.Empty;

    public string ServerLogs => Logs();

    public async Task InitializeAsync()
    {
        var root = FindRepoRoot();
        _tempDir = Path.Combine(Path.GetTempPath(), "econdata-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "econdata.db");

        await RunAsync(
            "python3",
            [
                Path.Combine(root, "scripts", "perf", "seed.py"),
                "--db-path", dbPath,
                "--observations", "4000",
                "--entities", "200",
                "--metrics", "4",
            ],
            root);

        var port = FreePort();
        BaseUrl = $"http://127.0.0.1:{port}";
        _server = StartServer(root, dbPath, BaseUrl);
        await WaitForReadyAsync();

        _playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
    }

    private Process StartServer(string root, string dbPath, string baseUrl)
    {
        var info = new ProcessStartInfo(DotnetPath())
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[]
                 {
                     "run", "--project", Path.Combine(root, "src", "EconData.Web"), "--no-build", "--no-launch-profile",
                 })
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment["ECONDATA_SQLITE_PATH"] = dbPath;
        info.Environment["ECONDATA_SERVING_STORE"] = "sqlite";
        info.Environment["ECONDATA_LAKE_DIR"] = Path.Combine(_tempDir, "lake");
        info.Environment["OUTPUT_DIR"] = Path.Combine(_tempDir, "output");
        info.Environment["ECONDATA_LOG_DIR"] = Path.Combine(_tempDir, "logs");
        info.Environment["ASPNETCORE_URLS"] = baseUrl;
        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";

        var process = Process.Start(info) ?? throw new InvalidOperationException("Failed to start the web app.");
        _ = PumpAsync(process.StandardOutput);
        _ = PumpAsync(process.StandardError);
        return process;
    }

    private async Task PumpAsync(StreamReader reader)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            lock (_output)
            {
                _output.AppendLine(line);
            }
        }
    }

    private async Task WaitForReadyAsync()
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(90);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (_server?.HasExited == true)
            {
                throw new InvalidOperationException($"Web app exited before it was ready.\n{Logs()}");
            }

            try
            {
                using var response = await client.GetAsync($"{BaseUrl}/api/overview");
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // Still starting.
            }

            await Task.Delay(250);
        }

        throw new TimeoutException($"Web app did not become ready at {BaseUrl}.\n{Logs()}");
    }

    private string Logs()
    {
        lock (_output)
        {
            return _output.ToString();
        }
    }

    private static async Task RunAsync(string fileName, IReadOnlyList<string> arguments, string workingDirectory)
    {
        var info = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Failed to start {fileName}.");
        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{fileName} exited {process.ExitCode}.\n{stdout}\n{stderr}");
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string DotnetPath()
    {
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrEmpty(host) && File.Exists(host))
        {
            return host;
        }

        var onPath = Environment.GetEnvironmentVariable("PATH")?
            .Split(Path.PathSeparator)
            .Select(directory => Path.Combine(directory, "dotnet"))
            .FirstOrDefault(File.Exists);
        if (onPath is not null)
        {
            return onPath;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".dotnet", "dotnet");
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "EconData.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the repository root (EconData.slnx).");
    }

    public async Task DisposeAsync()
    {
        if (_server is { HasExited: false })
        {
            _server.Kill(entireProcessTree: true);
            await _server.WaitForExitAsync();
        }

        _server?.Dispose();

        if (_browser is not null)
        {
            await _browser.DisposeAsync();
        }

        _playwright?.Dispose();

        for (var attempt = 0; attempt < 5 && Directory.Exists(_tempDir); attempt++)
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch (IOException)
            {
                await Task.Delay(100);
            }
        }
    }
}
