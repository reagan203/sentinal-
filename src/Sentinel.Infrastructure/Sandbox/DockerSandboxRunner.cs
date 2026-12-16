using System.Diagnostics;
using System.Formats.Tar;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.Telemetry.Redaction;
using Sentinel.Infrastructure.Observability;

namespace Sentinel.Infrastructure.Sandbox;

/// <summary>
/// Real <see cref="ISandboxRunner"/> (PL-17, FR-11, NFR-S4, deep-end S1-S4). Each run gets its own internal-only
/// network with a throwaway Postgres, and one locked-down container that runs the fixed script baked into the image.
/// Every container flag below is a constant, and nothing in the request can change the user, the limits or the network
/// (S4); <see cref="SandboxOptions"/> can only lower the limits. The image and the code folder come from the service's stored settings and are checked again here: only a local
/// sentinel-sandbox-* image runs. A service whose tests need no database gets no Postgres. Failing tests and build errors are results, never exceptions (CT-06).
/// </summary>
public sealed partial class DockerSandboxRunner(
    IDockerClient docker,
    IPatchWorkspace workspace,
    ISecretRedactor redactor,
    IOptions<SandboxOptions> options,
    ILogger<DockerSandboxRunner> logger) : ISandboxRunner
{
    public const string SandboxUser = "10001:10001";
    public const int SandboxUid = 10001;
    public const long PidsLimit = 512;
    public const string WorkDir = "/work";
    public const string ResultsDir = "/work/TestResults";
    public const string Script = "/sandbox/run-tests.sh";
    public const string LabelSandbox = "sentinel.sandbox";
    public const string LabelRun = "sentinel.run";
    /// <summary>The throwaway database every service's tests get, whatever the service calls its own.</summary>
    public const string DatabaseName = "sandbox";
    public const int MaxLogBytes = 1024 * 1024;
    private const long BytesPerMb = 1024L * 1024;
    private const double NanosPerCpu = 1_000_000_000;
    // The throwaway database: small, in memory, gone with the run.
    private const long DatabaseMemoryBytes = 512L * 1024 * 1024;
    private const long DatabaseNanoCpus = 1_000_000_000;
    private const int DatabasePidsLimit = 200;
    private static readonly TimeSpan DatabaseCheckInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DatabaseCheckTimeout = TimeSpan.FromSeconds(3);
    private const int DatabaseCheckRetries = 60;
    private static readonly TimeSpan DatabaseReadyPoll = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(60);
    private const int CopyBufferBytes = 80 * 1024;
    private const long MaxUploadBytes = 100L * 1024 * 1024;
    private const long MaxResultsBytes = 64L * 1024 * 1024;
    private static readonly string[] SkippedDirs = ["bin", "obj", ".git", ".vs", "TestResults", "node_modules"];

    /// <summary>What the request asks for, as far as the configured limit allows it; without a request, the limit.</summary>
    internal static TimeSpan TimeoutFor(TimeSpan requested, SandboxOptions options) =>
        requested > TimeSpan.Zero && requested < options.RunTimeout ? requested : options.RunTimeout;

    /// <summary>Test hook (PL-T32): called with the run id once the sandbox container has started.</summary>
    internal Func<string, Task>? RunStarted { get; set; }

    public async Task<SandboxResult> RunAsync(SandboxRequest request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        if (request.TestFilter is { Length: > 0 } f && !FilterPattern().IsMatch(f))
        {
            return Result(ValidationOutcome.Failed, TrxSummary.Empty, $"sandbox: test filter '{f}' contains characters that are not allowed", sw);
        }

        if (request.Project is not { } project)
        {
            return Result(ValidationOutcome.Inconclusive, TrxSummary.Empty, "sandbox: the service has no code folder", sw);
        }

        if (WhyNotRunnable(project) is { } unusable)
        {
            return Result(ValidationOutcome.Inconclusive, TrxSummary.Empty, $"sandbox: {unusable}", sw);
        }

        WorkspaceHandle ws;
        try
        {
            ws = await workspace.CreateAsync(request.RepositoryId, request.BaseSha, request.UnifiedDiff, project.AllowedRoots, ct);
        }
        catch (PatchRejectedException ex)
        {
            return Result(ValidationOutcome.Failed, TrxSummary.Empty, $"sandbox: patch rejected: {ex.Reason}", sw);
        }
        catch (InvalidOperationException ex) when (!ct.IsCancellationRequested)
        {
            return Result(ValidationOutcome.Failed, TrxSummary.Empty, $"sandbox: {ex.Message}", sw);
        }

        await using (ws)
        {
            var source = project.Path == CodeProject.Root ? ws.Path : Path.Combine(ws.Path, project.Path);
            if (!Directory.Exists(source))
            {
                return Result(ValidationOutcome.Inconclusive, TrxSummary.Empty, $"sandbox: the repository has no {project.Path} folder", sw);
            }

            var run = new RunNames(Guid.NewGuid().ToString("N"));
            try
            {
                return await RunInDockerAsync(request, project, source, run, sw, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is DockerApiException or HttpRequestException or IOException or TimeoutException or TarFailure)
            {
                logger.LogWarning(ex, "Sandbox run {RunId} hit an infrastructure error", run.Id);
                return Result(ValidationOutcome.Inconclusive, TrxSummary.Empty, $"sandbox: infrastructure error: {ex.Message}", sw);
            }
            finally
            {
                await CleanupAsync(run);
            }
        }
    }

    /// <summary>The stored settings are validated on write; a row changed by hand must not reach Docker either.</summary>
    internal static string? WhyNotRunnable(CodeProject project)
    {
        if (project.Path != CodeProject.Root && !CodeProject.IsFolder(project.Path))
        {
            return $"'{project.Path}' is not a folder inside the repository";
        }

        if (!SandboxOptions.IsSandboxImage(project.SandboxImage))
        {
            return $"'{project.SandboxImage}' is not a local {SandboxOptions.ImagePrefix}* image";
        }

        return project.DatabaseConnectionName is { } name && !IsConnectionName(name)
            ? $"'{name}' is not a connection string name"
            : null;
    }

    private async Task<SandboxResult> RunInDockerAsync(SandboxRequest request, CodeProject project, string source, RunNames run, Stopwatch sw, CancellationToken ct)
    {
        var labels = new Dictionary<string, string> { [LabelSandbox] = "true", [LabelRun] = run.Id };
        var password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

        // a) Internal network: containers on it reach each other, nothing reaches the internet (S3).
        await docker.Networks.CreateNetworkAsync(new NetworksCreateParameters
        {
            Name = run.Network,
            Driver = "bridge",
            Internal = true,
            Labels = labels,
        }, ct);

        // b) Throwaway Postgres reachable as "db".
        if (project.DatabaseConnectionName is not null)
        {
            await StartDatabaseAsync(run, password, labels, ct);
        }

        // c) The sandbox container: created, not started.
        var env = new List<string> { $"SANDBOX_PROJECT_DIR={project.Path}" };
        if (project.DatabaseConnectionName is { } connectionName)
        {
            env.Add($"ConnectionStrings__{connectionName}=Host=db;Port=5432;Database={DatabaseName};Username=postgres;Password={password}");
            env.Add($"DATABASE_URL=postgresql://postgres:{password}@db:5432/{DatabaseName}");
        }

        if (request.TestFilter is { Length: > 0 } filter)
        {
            env.Add($"SANDBOX_TEST_FILTER={filter}");
        }

        await docker.Volumes.CreateAsync(new VolumesCreateParameters { Name = run.Volume, Labels = labels }, ct);
        await docker.Containers.CreateContainerAsync(new CreateContainerParameters
        {
            Name = run.Sandbox,
            Image = project.SandboxImage!, // WhyNotRunnable refused anything but a local sandbox image
            User = SandboxUser,
            Env = env,
            Labels = labels,
            Cmd = [Script],
            WorkingDir = WorkDir,
            HostConfig = new HostConfig
            {
                NetworkMode = run.Network,
                ReadonlyRootfs = true,
                Tmpfs = new Dictionary<string, string> { ["/tmp"] = "rw,size=512m,mode=1777" },
                Mounts = [new Mount { Type = "volume", Source = run.Volume, Target = WorkDir }],
                Memory = options.Value.MemoryMb * BytesPerMb,
                MemorySwap = options.Value.MemoryMb * BytesPerMb,
                NanoCPUs = (long)(options.Value.Cpus * NanosPerCpu),
                PidsLimit = PidsLimit,
                CapDrop = ["ALL"],
                SecurityOpt = ["no-new-privileges"],
                Privileged = false,
                // No Binds, no Docker socket, no devices, no host namespaces.
            },
        }, ct);

        if (project.DatabaseConnectionName is not null)
        {
            await WaitForDatabaseAsync(run, ct);
        }

        // d) Upload the patched project as a tar stream (no bind mount: paths would refer to the Docker host).
        await using (var tar = await BuildTarAsync(source, project.Path, ct))
        {
            await docker.Containers.ExtractArchiveToContainerAsync(run.Sandbox, new CopyToContainerParameters { Path = WorkDir }, tar, ct);
        }

        // e) Start and wait, bounded by the request timeout.
        var timeout = TimeoutFor(request.Timeout, options.Value);
        logger.LogInformation("Sandbox run {RunId} starting (timeout {TimeoutSeconds} s)", run.Id, timeout.TotalSeconds);
        await docker.Containers.StartContainerAsync(run.Sandbox, new ContainerStartParameters(), ct);
        if (RunStarted is { } started)
        {
            await started(run.Id);
        }

        long exitCode;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            deadline.CancelAfter(timeout);
            try
            {
                exitCode = (await docker.Containers.WaitContainerAsync(run.Sandbox, deadline.Token)).StatusCode;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                await KillQuietlyAsync(run.Sandbox);
                var partial = await ReadLogsAsync(run.Sandbox, CancellationToken.None);
                logger.LogWarning("Sandbox run {RunId} timed out after {TimeoutSeconds} s", run.Id, timeout.TotalSeconds);
                return Result(ValidationOutcome.Inconclusive, TrxSummary.Empty,
                    $"{partial}\nsandbox: timeout after {timeout.TotalSeconds:0} s", sw);
            }
        }

        // f) Logs and results.
        var logs = await ReadLogsAsync(run.Sandbox, ct);
        var state = (await docker.Containers.InspectContainerAsync(run.Sandbox, ct)).State;
        var summary = await ReadResultsAsync(run.Sandbox, ct);
        logger.LogInformation(
            "Sandbox run {RunId} exited {ExitCode}: {Passed} passed, {Failed} failed, {Skipped} skipped in {ElapsedMs} ms",
            run.Id, exitCode, summary.Passed, summary.Failed, summary.Skipped, sw.ElapsedMilliseconds);

        if (state?.OOMKilled == true)
        {
            return Result(ValidationOutcome.Inconclusive, summary, $"{logs}\nsandbox: killed for exceeding the 1 GB memory limit", sw);
        }

        if (exitCode == 0 && summary.Failed == 0 && summary.Total > 0)
        {
            return Result(ValidationOutcome.Passed, summary, logs, sw);
        }

        if (summary.Failed > 0)
        {
            var lines = summary.Failures.Select(x => $"FAILED {x.Name}: {x.Error}");
            return Result(ValidationOutcome.Failed, summary, $"{logs}\n{string.Join('\n', lines)}", sw);
        }

        if (exitCode == 0)
        {
            return Result(ValidationOutcome.Inconclusive, summary, $"{logs}\nsandbox: the run finished but produced no test results", sw);
        }

        var build = BuildError().IsMatch(logs) ? "build failed" : $"exit code {exitCode} before any test result";
        return Result(ValidationOutcome.Failed, summary, $"{logs}\nsandbox: {build}", sw);
    }

    private async Task StartDatabaseAsync(RunNames run, string password, Dictionary<string, string> labels, CancellationToken ct)
    {
        await docker.Containers.CreateContainerAsync(new CreateContainerParameters
        {
            Name = run.Database,
            Image = options.Value.DatabaseImage,
            Env = [$"POSTGRES_PASSWORD={password}", $"POSTGRES_DB={DatabaseName}"],
            Labels = labels,
            Healthcheck = new HealthcheckConfig
            {
                // TCP, not the unix socket: the entrypoint's temporary init server only listens on the socket.
                Test = ["CMD", "pg_isready", "-h", "127.0.0.1", "-U", "postgres", "-d", DatabaseName],
                Interval = DatabaseCheckInterval,
                Timeout = DatabaseCheckTimeout,
                Retries = DatabaseCheckRetries,
            },
            HostConfig = new HostConfig
            {
                NetworkMode = run.Network,
                Tmpfs = new Dictionary<string, string> { ["/var/lib/postgresql/data"] = "rw,size=256m" },
                Memory = DatabaseMemoryBytes,
                NanoCPUs = DatabaseNanoCpus,
                PidsLimit = DatabasePidsLimit,
                SecurityOpt = ["no-new-privileges"],
            },
            NetworkingConfig = new NetworkingConfig
            {
                EndpointsConfig = new Dictionary<string, EndpointSettings> { [run.Network] = new() { Aliases = ["db"] } },
            },
        }, ct);
        await docker.Containers.StartContainerAsync(run.Database, new ContainerStartParameters(), ct);
    }

    private async Task WaitForDatabaseAsync(RunNames run, CancellationToken ct)
    {
        var until = Stopwatch.StartNew();
        while (until.Elapsed < options.Value.DatabaseReadyTimeout)
        {
            var inspect = await docker.Containers.InspectContainerAsync(run.Database, ct);
            var health = inspect.State?.Health?.Status;
            if (health == "healthy")
            {
                return;
            }

            if (inspect.State is { Running: false })
            {
                throw new TimeoutException($"the sandbox database stopped (exit {inspect.State.ExitCode})");
            }

            await Task.Delay(DatabaseReadyPoll, ct);
        }

        throw new TimeoutException($"the sandbox database was not ready after {options.Value.DatabaseReadyTimeout.TotalSeconds:0} s");
    }

    /// <summary>A tar of the project folder, owned by the sandbox user, under its own repository path.</summary>
    private static async Task<Stream> BuildTarAsync(string source, string projectPath, CancellationToken ct)
    {
        var file = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, CopyBufferBytes, FileOptions.DeleteOnClose);
        try
        {
            long total = 0;
            await using (var writer = new TarWriter(file, TarEntryFormat.Pax, leaveOpen: true))
            {
                var prefix = projectPath == CodeProject.Root ? string.Empty : projectPath + "/";
                var parts = prefix.Split('/', StringSplitOptions.RemoveEmptyEntries);
                for (var i = 1; i <= parts.Length; i++)
                {
                    await writer.WriteEntryAsync(Entry(TarEntryType.Directory, string.Join('/', parts[..i]) + "/"), ct);
                }

                foreach (var (path, isDir) in Walk(source))
                {
                    var name = prefix + Path.GetRelativePath(source, path).Replace('\\', '/');
                    if (isDir)
                    {
                        await writer.WriteEntryAsync(Entry(TarEntryType.Directory, name + "/"), ct);
                        continue;
                    }

                    var info = new FileInfo(path);
                    total += info.Length;
                    if (total > MaxUploadBytes)
                    {
                        throw new TarFailure($"the project is larger than {MaxUploadBytes / 1024 / 1024} MB");
                    }

                    var entry = Entry(TarEntryType.RegularFile, name);
                    await using var content = info.OpenRead();
                    entry.DataStream = content;
                    await writer.WriteEntryAsync(entry, ct);
                }
            }

            file.Position = 0;
            return file;
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }

        static PaxTarEntry Entry(TarEntryType type, string name) => new(type, name)
        {
            Uid = SandboxUid,
            Gid = SandboxUid,
            Mode = type == TarEntryType.Directory
                ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute
                : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
            ModificationTime = DateTimeOffset.UnixEpoch.AddYears(30),
        };
    }

    /// <summary>Directories before their contents; skips build output and VCS folders; never follows links.</summary>
    private static IEnumerable<(string Path, bool IsDir)> Walk(string root)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                if (entry.LinkTarget is not null)
                {
                    continue;
                }

                if (entry is DirectoryInfo d)
                {
                    if (SkippedDirs.Contains(d.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    yield return (d.FullName, true);
                    stack.Push(d.FullName);
                }
                else if (entry.Name != ".git") // a worktree's .git is a file that names a folder on this host
                {
                    yield return (entry.FullName, false);
                }
            }
        }
    }

    private async Task<string> ReadLogsAsync(string container, CancellationToken ct)
    {
        using var stream = await docker.Containers.GetContainerLogsAsync(container, new ContainerLogsParameters
        {
            ShowStdout = true,
            ShowStderr = true,
        }, ct);

        var buffer = new byte[CopyBufferBytes];
        using var output = new MemoryStream();
        var truncated = false;
        while (true)
        {
            var read = await stream.ReadOutputAsync(buffer, 0, buffer.Length, ct);
            if (read.EOF)
            {
                break;
            }

            var room = MaxLogBytes - (int)output.Length;
            if (read.Count > room)
            {
                output.Write(buffer, 0, Math.Max(room, 0));
                truncated = true;
                break;
            }

            output.Write(buffer, 0, read.Count);
        }

        var text = Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
        if (truncated)
        {
            text += "\n[sandbox: output truncated at 1 MB]";
        }

        return redactor.Redact(text);
    }

    private async Task<TrxSummary> ReadResultsAsync(string container, CancellationToken ct)
    {
        ContainerArchiveResponse archive;
        try
        {
            archive = await docker.Containers.GetArchiveFromContainerAsync(container, new ContainerPathStatParameters { Path = ResultsDir }, false, ct);
        }
        catch (DockerContainerNotFoundException)
        {
            return TrxSummary.Empty;
        }
        catch (DockerApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return TrxSummary.Empty;
        }

        var summary = TrxSummary.Empty;
        if (archive.Stream is null)
        {
            return summary;
        }

        // Buffer the archive (bounded): the HTTP stream is not seekable and may end without the tar trailer.
        using var buffered = new MemoryStream();
        await using (archive.Stream)
        {
            var chunk = new byte[CopyBufferBytes];
            int n;
            while ((n = await archive.Stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffered.Length + n > MaxResultsBytes)
                {
                    logger.LogWarning("Test results larger than {MaxBytes} bytes; ignoring the rest", MaxResultsBytes);
                    break;
                }

                buffered.Write(chunk, 0, n);
            }
        }

        buffered.Position = 0;
        await using var reader = new TarReader(buffered, leaveOpen: true);
        while (true)
        {
            TarEntry? entry;
            try
            {
                entry = await reader.GetNextEntryAsync(copyData: false, ct);
            }
            catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException)
            {
                break;
            }

            if (entry is null)
            {
                break;
            }

            if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile
                && entry.Name.EndsWith(".trx", StringComparison.OrdinalIgnoreCase)
                && entry.DataStream is not null)
            {
                try
                {
                    summary = summary.Add(TrxParser.Parse(entry.DataStream));
                }
                catch (System.Xml.XmlException ex)
                {
                    logger.LogWarning(ex, "Unreadable TRX file {Name}", entry.Name);
                }
            }
        }

        return summary;
    }

    private async Task KillQuietlyAsync(string container)
    {
        try
        {
            await docker.Containers.KillContainerAsync(container, new ContainerKillParameters { Signal = "KILL" }, CancellationToken.None);
        }
        catch (DockerApiException)
        {
        }
    }

    /// <summary>g) Removes both containers, the volume and the network, even after cancellation.</summary>
    private async Task CleanupAsync(RunNames run)
    {
        using var cts = new CancellationTokenSource(CleanupTimeout);
        foreach (var container in (string[])[run.Sandbox, run.Database])
        {
            await QuietlyAsync(() => docker.Containers.RemoveContainerAsync(container, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, cts.Token), container);
        }

        await QuietlyAsync(() => docker.Volumes.RemoveAsync(run.Volume, true, cts.Token), run.Volume);
        await QuietlyAsync(() => docker.Networks.DeleteNetworkAsync(run.Network, cts.Token), run.Network);
    }

    private async Task QuietlyAsync(Func<Task> action, string what)
    {
        try
        {
            await action();
        }
        catch (DockerContainerNotFoundException)
        {
        }
        catch (DockerApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
        }
        catch (Exception ex) when (ex is DockerApiException or HttpRequestException or IOException or OperationCanceledException or TimeoutException)
        {
            // The janitor removes anything labelled sentinel.sandbox=true that is left behind.
            logger.LogWarning(ex, "Sandbox cleanup could not remove {Resource}", what);
        }
    }

    private static SandboxResult Result(ValidationOutcome outcome, TrxSummary summary, string logs, Stopwatch sw)
    {
        PlatformMetrics.SandboxRun(outcome.ToString());
        return new(outcome, summary.Passed, summary.Failed, summary.Skipped, [.. summary.Failures.Select(x => x.Name).Distinct()],
            string.IsNullOrWhiteSpace(logs) ? "(no output)" : logs.Trim(), sw.ElapsedMilliseconds);
    }

    [GeneratedRegex(@"^[A-Za-z0-9_.=~!&|() ]{1,512}$")]
    private static partial Regex FilterPattern();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{0,59}\z")]
    private static partial Regex ConnectionNamePattern();

    /// <summary>True for a ConnectionStrings name: it becomes part of an environment variable's name.</summary>
    public static bool IsConnectionName(string? name) => name is not null && ConnectionNamePattern().IsMatch(name);

    [GeneratedRegex(@"error (CS|MSB|NU)\d{4}|Build FAILED", RegexOptions.CultureInvariant)]
    private static partial Regex BuildError();

    private sealed record RunNames(string Id)
    {
        public string Network => $"sbx-{Id}";

        public string Database => $"sbx-{Id}-db";

        public string Sandbox => $"sbx-{Id}";

        public string Volume => $"sbx-{Id}-work";
    }

    private sealed class TarFailure(string message) : IOException(message);
}
