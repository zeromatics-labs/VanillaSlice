using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace VanillaSlice.Tests;

/// <summary>
/// Runs one already-built host project of a generated solution (`dotnet run --no-build
/// --no-launch-profile`) on a loopback port and waits until its <c>/health</c> endpoint answers 200.
///
/// Disposing kills the whole process tree: `dotnet run` starts the app as a child process, and a
/// surviving child would keep its port and lock the generated bin/ folder.
/// </summary>
public sealed class GeneratedAppHost : IAsyncDisposable
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(60);
    // Large enough for a Trace-level test run: "no secret in the log" checks must see the whole log.
    private const int MaxCapturedChars = 8 * 1024 * 1024;

    private readonly Process _process;
    private readonly StringBuilder _output = new();
    private readonly object _outputLock = new();
    private int _disposed;

    private GeneratedAppHost(Process process, Uri baseAddress, string contentRoot)
    {
        _process = process;
        BaseAddress = baseAddress;
        ContentRoot = contentRoot;
    }

    public Uri BaseAddress { get; }

    /// <summary>The project directory the host runs from (its content root).</summary>
    public string ContentRoot { get; }

    /// <summary>Captured stdout + stderr so far (tail only, if the host was chatty).</summary>
    public string Output
    {
        get { lock (_outputLock) return _output.ToString(); }
    }

    /// <summary>
    /// Picks a free loopback port and returns an <c>http://127.0.0.1:{port}</c> URL for
    /// <c>ASPNETCORE_URLS</c>. The port is released before the host binds it; the window is small.
    /// </summary>
    public static string FreeLoopbackUrl()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}"; }
        finally { listener.Stop(); }
    }

    public static async Task<GeneratedAppHost> StartAsync(string projectDir, string urls,
        IDictionary<string, string> env, CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo("dotnet", "run --no-build --no-launch-profile")
        {
            WorkingDirectory = projectDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        startInfo.Environment["ASPNETCORE_URLS"] = urls;
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        foreach (var (key, value) in env)
            startInfo.Environment[key] = value;

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var host = new GeneratedAppHost(process, new Uri(urls.Split(';')[0].TrimEnd('/') + "/"), projectDir);
        process.OutputDataReceived += (_, e) => host.Append(e.Data);
        process.ErrorDataReceived += (_, e) => host.Append(e.Data);

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await host.WaitForHealthyAsync(ct);
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private async Task WaitForHealthyAsync(CancellationToken ct)
    {
        using var client = new HttpClient { BaseAddress = BaseAddress, Timeout = TimeSpan.FromSeconds(5) };
        var deadline = Stopwatch.StartNew();
        string lastProblem = "no response yet";

        while (deadline.Elapsed < StartupTimeout)
        {
            ct.ThrowIfCancellationRequested();
            if (_process.HasExited)
                throw new InvalidOperationException(
                    $"{Path.GetFileName(ContentRoot)} exited with code {_process.ExitCode} before /health answered.{Environment.NewLine}{Output}");

            try
            {
                using var response = await client.GetAsync("health", ct);
                if (response.StatusCode == HttpStatusCode.OK) return;
                lastProblem = $"/health returned {(int)response.StatusCode}";
            }
            catch (HttpRequestException ex) { lastProblem = ex.Message; }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { lastProblem = "/health timed out"; }

            await Task.Delay(250, ct);
        }

        throw new TimeoutException(
            $"{Path.GetFileName(ContentRoot)} at {BaseAddress} was not healthy within {StartupTimeout.TotalSeconds:0}s ({lastProblem}).{Environment.NewLine}{Output}");
    }

    private void Append(string? line)
    {
        if (line is null) return;
        lock (_outputLock)
        {
            _output.AppendLine(line);
            if (_output.Length > MaxCapturedChars)
                _output.Remove(0, _output.Length - MaxCapturedChars);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try { await _process.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { }
            }
        }
        catch (InvalidOperationException) { /* already gone */ }
        finally
        {
            _process.Dispose();
        }
    }
}
