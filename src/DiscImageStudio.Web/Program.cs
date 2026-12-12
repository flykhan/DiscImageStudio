using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using DiscImageStudio;
using DiscImageStudio.Core;

// disc-image-studio-web — local Web UI for the experimental Linux CLI engine.
//   disc-image-studio-web serve [--port 5178] [--work DIR] [--no-browser]
// Binds to 127.0.0.1 only. Generation runs in-process through the same
// DiscModuleCatalog the CLI uses; burning shells out to the disc-burn helper.

var opts = ParseArgs(args);
if (opts.Help)
{
    Console.WriteLine("""
        disc-image-studio-web — Web UI for disc-image-studio (Linux/macOS)

        USAGE
            disc-image-studio-web serve [--port N] [--work DIR] [--no-browser]

            --port N        listen port (default 5178)
            --work DIR      workspace for uploads/outputs
                            (default ~/.local/share/disc-image-studio-web)
            --no-browser    do not open a browser window
        """);
    return 0;
}
if (!opts.Serve)
{
    Console.Error.WriteLine("usage: disc-image-studio-web serve [--port N] [--work DIR] [--no-browser]");
    return 2;
}

string work = opts.Work ?? Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    ".local", "share", "disc-image-studio-web");
work = Path.GetFullPath(work);
string inputDir = Path.Combine(work, "input");
string outputDir = Path.Combine(work, "output");
Directory.CreateDirectory(inputDir);
Directory.CreateDirectory(outputDir);

var jobs = new ConcurrentDictionary<string, Job>();
var gate = new SemaphoreSlim(1, 1);

var commandIndex = new Dictionary<string, DiscCommandDescriptor>(StringComparer.OrdinalIgnoreCase);
foreach (var module in ConsoleModuleRunner.Catalog.Modules)
    foreach (var descriptor in module.Descriptor.Commands)
        commandIndex[descriptor.Name] = descriptor;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.WebHost.UseUrls($"http://127.0.0.1:{opts.Port}");
var app = builder.Build();

// ------------------------------------------------------------ statics ----
string? indexHtml = null;
app.MapGet("/", () =>
{
    indexHtml ??= ReadResource("disc-image-studio-web.index.html");
    return Results.Content(indexHtml, "text/html; charset=utf-8");
});

app.MapGet("/ws/{*rel}", (string rel) =>
{
    var full = Path.GetFullPath(Path.Combine(work, rel.Replace('/', Path.DirectorySeparatorChar)));
    if (!full.StartsWith(work + Path.DirectorySeparatorChar) || !File.Exists(full))
        return Results.NotFound();
    string? mime = Path.GetExtension(full).ToLowerInvariant() switch
    {
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif",
        ".wav" => "audio/wav", ".txt" or ".md" => "text/plain; charset=utf-8",
        ".json" => "application/json", ".cue" => "text/plain; charset=utf-8",
        _ => "application/octet-stream",
    };
    return Results.File(path: full, contentType: mime);
});

// --------------------------------------------------------------- state ----
app.MapGet("/api/state", () =>
{
    var devices = new List<string>();
    foreach (var dir in new[] { "/dev" })
    {
        try
        {
            foreach (var f in Directory.GetFileSystemEntries(dir))
            {
                var name = Path.GetFileName(f);
                if ((name.StartsWith("sr") || name.StartsWith("hd")) && name.Length > 2 &&
                    name[2..].All(char.IsDigit) && File.Exists(f)) devices.Add(f);
            }
        }
        catch { /* non-Linux */ }
    }
    static string? Which(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':')
            .Select(p => Path.Combine(p, name)).FirstOrDefault(File.Exists);
    var tools = new Dictionary<string, string?>
    {
        ["wodim"] = Which("wodim"), ["cdrecord"] = Which("cdrecord"),
        ["cdrdao"] = Which("cdrdao"), ["growisofs"] = Which("growisofs"),
        ["mkisofs"] = Which("mkisofs") ?? Which("genisoimage"),
        ["disc-burn"] = FindDiscBurn(),
    };
    return Results.Json(new
    {
        version = CliVersion(),
        work,
        devices,
        tools,
        busy = jobs.Values.Any(j => j.Status == "running"),
    });
});

app.MapGet("/api/catalog", () => Results.Text(
    ConsoleModuleRunner.DescribeCatalogJson(indented: false), "application/json"));

// --------------------------------------------------------------- upload ----
app.MapPost("/api/upload", async (HttpRequest req) =>
{
    if (!req.HasFormContentType) return Results.BadRequest(new { error = "multipart/form-data required" });
    var form = await req.ReadFormAsync();
    var sub = Sanitize(req.Query["dir"].ToString());
    var target = string.IsNullOrEmpty(sub) ? inputDir : Path.GetFullPath(Path.Combine(inputDir, sub));
    if (!target.StartsWith(inputDir)) return Results.BadRequest(new { error = "bad dir" });
    Directory.CreateDirectory(target);
    var saved = new List<object>();
    foreach (var file in form.Files)
    {
        var name = Sanitize(Path.GetFileName(file.FileName));
        if (name.Length == 0) name = "upload.bin";
        var path = Path.Combine(target, name);
        await using (var stream = File.Create(path)) await file.CopyToAsync(stream);
        saved.Add(new { name = Path.GetRelativePath(inputDir, path), size = new FileInfo(path).Length, abs = path, url = WebUrl(path) });
    }
    return Results.Json(new { saved });
});

app.MapGet("/api/files", () =>
{
    IEnumerable<object> List(string dir) => Directory.Exists(dir)
        ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTime)
            .Select(f => (object)new
            {
                name = Path.GetRelativePath(dir, f),
                size = new FileInfo(f).Length,
                abs = f,
                mtime = File.GetLastWriteTimeUtc(f).ToString("u"),
                url = WebUrl(f),
            })
        : [];
    return Results.Json(new { inputs = List(inputDir), outputs = List(outputDir) });
});

// ----------------------------------------------------------------- job ----
app.MapPost("/api/jobs", async (HttpRequest req) =>
{
    using var body = await JsonDocument.ParseAsync(req.Body);
    var root = body.RootElement;
    var command = root.GetProperty("command").GetString() ?? "";
    if (!commandIndex.TryGetValue(command, out var descriptor))
        return Results.BadRequest(new { error = $"unknown command: {command}" });

    var flat = new List<string>();
    if (root.TryGetProperty("options", out var options))
    {
        foreach (var prop in options.EnumerateObject())
        {
            var option = descriptor.Options.FirstOrDefault(o =>
                o.Name.Equals(prop.Name, StringComparison.OrdinalIgnoreCase));
            if (option is null) continue;
            var value = prop.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                ? "" : prop.Value.ToString().Trim();
            var isPath = option.ValueType is DiscOptionValueType.InputFile or DiscOptionValueType.OutputFile
                or DiscOptionValueType.InputFolder;
            if (isPath)
            {
                if (value.Length == 0) continue;
                value = ResolveWorkspacePath(value);
                if (!value.StartsWith(work + Path.DirectorySeparatorChar))
                    return Results.BadRequest(new { error = $"{prop.Name}: 路径必须在工作区内" });
                if (option.ValueType == DiscOptionValueType.InputFile && !File.Exists(value))
                    return Results.BadRequest(new { error = $"{prop.Name}: 文件不存在 {value}" });
                if (option.ValueType == DiscOptionValueType.InputFolder && !Directory.Exists(value))
                    return Results.BadRequest(new { error = $"{prop.Name}: 目录不存在 {value}" });
            }
            else if (value.Length == 0)
            {
                continue; // engine treats missing as default
            }
            flat.Add("--" + prop.Name);
            flat.Add(value);
        }
    }

    foreach (var option in descriptor.Options.Where(o => o.Required &&
        !flat.Contains("--" + o.Name, StringComparer.OrdinalIgnoreCase)))
    {
        if (option.ValueType == DiscOptionValueType.OutputFile)
        {
            flat.Add("--" + option.Name);
            flat.Add(Path.Combine(outputDir,
                $"{command}-{option.Name}-{DateTime.UtcNow:yyyyMMdd-HHmmss}{OutputSuffix(command, option.Name)}"));
        }
        else
        {
            return Results.BadRequest(new { error = $"缺少必填参数 --{option.Name}" });
        }
    }

    var job = new Job
    {
        Command = command,
        Arguments = [.. flat],
        Started = DateTime.UtcNow,
        Status = "running",
        Cts = new CancellationTokenSource(),
    };
    jobs[job.Id] = job;
    _ = Task.Run(() => RunJobAsync(job));
    return Results.Json(View(job));
});

app.MapGet("/api/jobs", () => Results.Json(jobs.Values
    .OrderByDescending(j => j.Started).Take(40).Select(View).ToList()));

app.MapPost("/api/jobs/{id}/cancel", (string id) =>
{
    if (!jobs.TryGetValue(id, out var job) || job.Status != "running") return Results.NotFound();
    job.Cts.Cancel();
    return Results.Ok(View(job));
});

async Task RunJobAsync(Job job)
{
    await gate.WaitAsync();
    try
    {
        var module = ConsoleModuleRunner.Catalog.Resolve(job.Command);
        var progress = new Progress<DiscJobProgress>(p =>
        {
            if (!string.IsNullOrWhiteSpace(p.Message)) job.Append(p.Message);
            if (p.Fraction is { } f) job.Fraction = f;
        });
        var result = await module.ExecuteAsync(
            new DiscJobRequest(job.Command, job.Arguments), progress, job.Cts.Token);
        job.Summary = result.Summary;
        job.OutputPath = result.OutputPath;
        job.Status = result.Succeeded ? "done" : "failed";
        if (!result.Succeeded) job.Error = $"exit {result.ExitCode}";
    }
    catch (OperationCanceledException)
    {
        job.Status = "cancelled";
        job.Append("已取消 / cancelled");
    }
    catch (Exception error)
    {
        job.Status = "failed";
        job.Error = error.Message;
        job.Append("error: " + error.Message);
    }
    finally
    {
        job.Finished = DateTime.UtcNow;
        gate.Release();
    }
}

// ---------------------------------------------------------------- burn ----
app.MapPost("/api/burn", async (HttpRequest req) =>
{
    using var body = await JsonDocument.ParseAsync(req.Body);
    var root = body.RootElement;
    var kind = root.GetProperty("kind").GetString() ?? "";
    if (kind is not ("audio" or "data-cd" or "dvd" or "bd"))
        return Results.BadRequest(new { error = "kind must be audio|data-cd|dvd|bd" });
    var input = ResolveWorkspacePath(root.GetProperty("input").GetString() ?? "");
    if (!input.StartsWith(work + Path.DirectorySeparatorChar) || !File.Exists(input))
        return Results.BadRequest(new { error = $"工作区内找不到输入文件: {input}" });
    var burn = FindDiscBurn();
    if (burn is null)
        return Results.Problem("找不到 disc-burn：请安装本包，或将其放入 PATH / 设 DISC_BURN 环境变量",
            statusCode: StatusCodes.Status503ServiceUnavailable);

    var burnArgs = new List<string> { kind, input };
    if (root.TryGetProperty("device", out var dev) && dev.ValueKind == JsonValueKind.String &&
        dev.GetString() is { Length: > 0 } device && device.StartsWith("/dev/"))
    { burnArgs.Add("--device"); burnArgs.Add(device); }
    if (root.TryGetProperty("speed", out var speed) && speed.ToString() is { Length: > 0 } sp &&
        sp.All(char.IsDigit))
    { burnArgs.Add("--speed"); burnArgs.Add(sp); }
    var simulate = !root.TryGetProperty("simulate", out var sim) || sim.GetBoolean();
    if (simulate) burnArgs.Add("--simulate");
    burnArgs.Add("--yes");

    var job = new Job
    {
        Command = "burn:" + kind,
        Arguments = [.. burnArgs],
        Started = DateTime.UtcNow,
        Status = "running",
        Cts = new CancellationTokenSource(),
    };
    jobs[job.Id] = job;
    _ = Task.Run(() => RunBurnAsync(job, burn, simulate));
    return Results.Json(View(job));
});

async Task RunBurnAsync(Job job, string burnPath, bool simulate)
{
    await gate.WaitAsync();
    try
    {
        var psi = new ProcessStartInfo(burnPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in job.Arguments) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        using var reg = job.Cts.Token.Register(() => { try { proc.Kill(entireProcessTree: true); } catch { } });
        var pumpOut = PumpAsync(proc.StandardOutput);
        var pumpErr = PumpAsync(proc.StandardError);
        await Task.WhenAll(pumpOut, pumpErr);
        await proc.WaitForExitAsync();
        job.Status = proc.ExitCode == 0 ? "done" : "failed";
        if (proc.ExitCode != 0) job.Error = $"disc-burn 退出码 {proc.ExitCode}" + (simulate ? "（干跑失败）" : "");
    }
    catch (Exception error)
    {
        job.Status = job.Cts.IsCancellationRequested ? "cancelled" : "failed";
        job.Error = error.Message;
        job.Append("error: " + error.Message);
    }
    finally
    {
        job.Finished = DateTime.UtcNow;
        gate.Release();
    }

    async Task PumpAsync(StreamReader reader)
    {
        string? line;
        while ((line = await reader.ReadLineAsync()) is not null) job.Append(line);
    }
}

// ------------------------------------------------------------ helpers ----
string ResolveWorkspacePath(string value)
{
    value = value.Trim();
    if (Path.IsPathRooted(value)) return Path.GetFullPath(value);
    if (value.StartsWith("/ws/")) return Path.GetFullPath(Path.Combine(work, value[4..]));
    var withoutPrefix = value;
    string? preferred = null;
    foreach (var rootName in new[] { "input/", "output/" })
    {
        if (value.StartsWith(rootName))
        {
            withoutPrefix = value[rootName.Length..];
            preferred = value.StartsWith("input/") ? inputDir : outputDir;
            break;
        }
    }
    var name = Sanitize(withoutPrefix.TrimEnd('/'));
    if (name.Contains('/')) name = withoutPrefix; // nested relative dir, keep as-is after sanitization of segments
    var inPreferred = preferred is null ? null : Path.GetFullPath(Path.Combine(preferred, name));
    if (inPreferred is not null && (File.Exists(inPreferred) || Directory.Exists(inPreferred))) return inPreferred;
    var inInput = Path.GetFullPath(Path.Combine(inputDir, name));
    if (File.Exists(inInput) || Directory.Exists(inInput)) return inInput;
    return Path.GetFullPath(Path.Combine(outputDir, name));
}

static string OutputSuffix(string command, string option) => (command, option) switch
{
    ("cd-generate", "output") => ".wav",
    ("cd-preview-warp", "output") => ".png",
    ("cd-preview-track", "output") => ".txt",
    ("solve", "iso-output") => ".iso",
    ("encode", "output") => ".bin",
    ("calibrate", "output") => ".png",
    ("simulate", "output") => ".png",
    ("bd-probe", "output") => ".json",
    ("bd-encode", "output") => ".bin",
    ("bd-generate", "output") => ".iso",
    _ => "",
};

string WebUrl(string abs)
{
    var rel = Path.GetRelativePath(work, abs).Replace('\\', '/');
    if (rel.Length == 0 || rel.StartsWith("../") || Path.IsPathRooted(rel))
        throw new InvalidOperationException("path outside workspace: " + abs);
    return "/ws/" + rel;
}

static string? FindDiscBurn()
{
    var next = Path.Combine(AppContext.BaseDirectory, "disc-burn");
    if (File.Exists(next)) return next;
    var env = Environment.GetEnvironmentVariable("DISC_BURN");
    if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
    return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':')
        .Select(p => Path.Combine(p, "disc-burn")).FirstOrDefault(File.Exists);
}

static string CliVersion()
{
    using var doc = JsonDocument.Parse(ConsoleModuleRunner.DescribeCatalogJson(indented: false));
    return doc.RootElement.GetProperty("Version").GetString() ?? "dev";
}

static string Sanitize(string name)
{
    var sb = new StringBuilder();
    foreach (var ch in name)
        if (!Path.GetInvalidFileNameChars().Contains(ch) && ch is not ('/' or '\\')) sb.Append(ch);
    return sb.ToString().TrimStart('.', ' ');
}

static string ReadResource(string logicalName)
{
    var asm = Assembly.GetExecutingAssembly();
    using var stream = asm.GetManifestResourceStream(logicalName)
        ?? throw new InvalidOperationException("embedded resource missing: " + logicalName);
    using var reader = new StreamReader(stream, Encoding.UTF8);
    return reader.ReadToEnd();
}

Dictionary<string, object?> View(Job job) => new()
{
    ["id"] = job.Id,
    ["command"] = job.Command,
    ["status"] = job.Status,
    ["fraction"] = job.Fraction,
    ["started"] = job.Started.ToString("u"),
    ["summary"] = job.Summary,
    ["error"] = job.Error,
    ["outputPath"] = job.OutputPath is { } o && File.Exists(o) ? WebUrl(o) : null,
    ["log"] = job.Snapshot(),
};

Console.WriteLine($"disc-image-studio-web → http://127.0.0.1:{opts.Port}/   workspace: {work}");
if (!opts.NoBrowser)
{
    _ = Task.Delay(700).ContinueWith(_ =>
    {
        try { Process.Start(new ProcessStartInfo("xdg-open", $"http://127.0.0.1:{opts.Port}/") { UseShellExecute = false }); }
        catch { /* headless */ }
    });
}
app.Run();
return 0;

static CliOptions ParseArgs(string[] argv)
{
    var serve = argv.Length > 0 && argv[0] is "serve" or "--serve";
    int port = 5178;
    string? work = null;
    bool noBrowser = false;
    for (var i = 1; i < argv.Length; i++)
    {
        switch (argv[i])
        {
            case "--port": port = int.Parse(argv[++i]); break;
            case "--work": work = argv[++i]; break;
            case "--no-browser": noBrowser = true; break;
            case "-h" or "--help": return new CliOptions(true, port, work, noBrowser, true);
        }
    }
    return new CliOptions(serve, port, work, noBrowser, !serve && argv.Length == 0);
}

// ------------------------------------------------------------ model ----
sealed class Job
{
    public string Id { get; } = Guid.NewGuid().ToString("n")[..8];
    public string Command = "";
    public List<string> Arguments = [];
    public string Status = "queued";
    public double? Fraction;
    public DateTime Started;
    public DateTime? Finished;
    public string? Summary;
    public string? Error;
    public string? OutputPath;
    public CancellationTokenSource Cts = new();
    private readonly List<string> _log = [];
    private readonly object _sync = new();
    public void Append(string line)
    {
        lock (_sync)
        {
            _log.Add(line);
            if (_log.Count > 600) _log.RemoveRange(0, _log.Count - 600);
        }
    }
    public string[] Snapshot() { lock (_sync) return [.. _log]; }
}

sealed record CliOptions(bool Serve, int Port, string? Work, bool NoBrowser, bool Help);
