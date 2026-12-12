using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DiscImageStudio.Core;

namespace DiscImageStudio;

/// <summary>Meta commands for the cross-platform CLI: per-command usage screens, a
/// machine-readable catalog dump (used to generate man pages and shell completions by the
/// Linux packaging scripts) and a version line. Windows GUI code paths are unaffected.</summary>
internal static partial class ConsoleModuleRunner
{
    private static readonly string[] HelpTokens = ["-h", "--help"];

    private const string ProgramName = "disc-image-studio";

    private static string ProductVersion { get; } =
        typeof(ConsoleModuleRunner).Assembly.GetName().Version is Version version
            ? version.ToString(3)
            : "0.0.0";

    /// <summary>Handles meta invocations before a job is dispatched. Returns null when the
    /// arguments describe a regular disc job, otherwise the process exit code.</summary>
    internal static int? TryHandleMetaArguments(string[] arguments, TextWriter output, TextWriter error)
    {
        if (arguments.Length == 0)
        {
            return null;
        }

        string verb = arguments[0].Trim().ToLowerInvariant();
        switch (verb)
        {
            case "version" or "--version":
                output.WriteLine($"Disc Image Studio CLI {ProductVersion}");
                output.WriteLine("Experimental offline image generation for CD, DVD and Blu-ray.");
                return 0;

            case "describe":
            {
                bool minify = arguments.Skip(1).Any(
                    argument => argument is "--minify" or "--compact");
                output.WriteLine(DescribeCatalogJson(!minify));
                return 0;
            }

            case "-h" or "--help":
                WriteGlobalUsage(output);
                return 0;

            case "help":
            {
                if (arguments.Length == 1)
                {
                    WriteGlobalUsage(output);
                    return 0;
                }

                string target = arguments[1].Trim().ToLowerInvariant();
                if (target is "-h" or "--help" or "help")
                {
                    WriteGlobalUsage(output);
                    return 0;
                }

                if (!Catalog.TryResolve(target, out IOpticalDiscModule? module) || module is null)
                {
                    error.WriteLine($"Unknown command '{target}'.");
                    error.WriteLine($"Run '{ProgramName} help' for the command list.");
                    return 2;
                }

                WriteCommandUsage(module.Descriptor, target, output);
                return 0;
            }
        }

        // "<command> ... -h|--help" must show usage instead of being swallowed by the
        // option parser (which reads --name value pairs and would demand a value for --help).
        if (Catalog.TryResolve(verb, out IOpticalDiscModule? jobModule) && jobModule is not null)
        {
            foreach (string token in arguments.Skip(1))
            {
                if (Array.IndexOf(HelpTokens, token) >= 0)
                {
                    WriteCommandUsage(jobModule.Descriptor, verb, output);
                    return 0;
                }
            }
        }

        return null;
    }

    internal static void WriteGlobalUsage(TextWriter output)
    {
        output.WriteLine("Disc Image Studio | experimental Linux and macOS CLI for offline CD, DVD and Blu-ray image generation");
        output.WriteLine($"Usage: {ProgramName} COMMAND [OPTIONS]");
        foreach (IOpticalDiscModule module in Catalog.Modules)
        {
            output.WriteLine();
            output.WriteLine(module.Descriptor.DisplayName);
            foreach (DiscCommandDescriptor command in module.Descriptor.Commands)
            {
                output.WriteLine($"  {command.Name,-20} {command.DisplayName}");
            }
        }

        output.WriteLine();
        output.WriteLine("Utility");
        output.WriteLine($"  {"help",-20} help <command> prints every option of one command");
        output.WriteLine($"  {"describe",-20} dumps the full command catalog as JSON (packaging hook)");
        output.WriteLine($"  {"version",-20} prints the CLI version");
        output.WriteLine();
        output.WriteLine("Every option takes a value: --name VALUE (or --name=VALUE); booleans use true/false.");
        output.WriteLine("Add -h or --help after any command to list its options.");
    }

    private static void WriteCommandUsage(
        DiscModuleDescriptor module,
        string commandName,
        TextWriter output)
    {
        DiscCommandDescriptor command = module.Commands.First(
            candidate => candidate.Name.Equals(commandName, StringComparison.OrdinalIgnoreCase));

        output.WriteLine($"{command.Name} — {command.DisplayName}");
        if (!string.IsNullOrWhiteSpace(command.Description))
        {
            output.WriteLine(command.Description);
        }

        output.WriteLine();
        StringBuilder usage = new($"{ProgramName} {command.Name}");
        foreach (DiscOptionDefinition option in command.Options.Where(option => option.Required))
        {
            usage.Append($" --{option.Name} {FormatPlaceholder(option)}");
        }

        usage.Append(" [options]");
        output.WriteLine("Usage:");
        output.WriteLine($"  {usage}");

        output.WriteLine();
        output.WriteLine($"Module: {module.DisplayName} ({module.Id})");

        if (command.Options.Count == 0)
        {
            output.WriteLine("Options: none.");
            return;
        }

        output.WriteLine("Options:");
        int width = command.Options.Max(OptionColumnWidth) + 2;
        foreach (DiscOptionDefinition option in command.Options)
        {
            string head = $"  --{option.Name} {FormatPlaceholder(option)}";
            head = head.Length > width ? head + " " : head.PadRight(width);
            List<string> notes = [];
            if (option.Required)
            {
                notes.Add("required");
            }

            if (option.DefaultValue is not null)
            {
                notes.Add($"default: {option.DefaultValue}");
            }

            if (option.Unit is not null)
            {
                notes.Add(option.Unit);
            }

            string description = option.DisplayName;
            if (notes.Count > 0)
            {
                description += $" [{string.Join("; ", notes)}]";
            }

            output.WriteLine(WrapColumn(head, description, width));
        }

        output.WriteLine();
        output.WriteLine($"Example: see '{ProgramName} help' for related commands, "
            + $"{ProgramName} describe --minify for the machine-readable catalog.");
    }

    private static int OptionColumnWidth(DiscOptionDefinition option) =>
        $"  --{option.Name} {FormatPlaceholder(option)}".Length;

    private static string FormatPlaceholder(DiscOptionDefinition option) => option.ValueType switch
    {
        DiscOptionValueType.InputFile or DiscOptionValueType.OutputFile => "<file>",
        DiscOptionValueType.InputFolder => "<dir>",
        DiscOptionValueType.Integer => "<int>",
        DiscOptionValueType.Decimal => "<number>",
        DiscOptionValueType.Boolean => "<true|false>",
        DiscOptionValueType.Choice when option.Choices is { Count: > 0 } =>
            $"<{string.Join('|', option.Choices)}>",
        _ => "<text>",
    };

    private static string WrapColumn(string head, string text, int width)
    {
        const int total = 108;
        StringBuilder line = new(head.PadRight(width) + text);
        if (line.Length <= total)
        {
            return line.ToString().TrimEnd();
        }

        // Re-flow the description with the same indent for continuation lines.
        string indent = new(' ', width);
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        StringBuilder wrapped = new();
        StringBuilder current = new(head.TrimEnd());
        int column = head.TrimEnd().Length;
        current.Append(indent[..Math.Max(1, width - column)]);
        column = width;
        foreach (string word in words)
        {
            if (column + word.Length + 1 > total && current.Length > 0)
            {
                wrapped.AppendLine(current.ToString());
                current = new StringBuilder(indent);
                column = width;
            }

            current.Append(word).Append(' ');
            column += word.Length + 1;
        }

        wrapped.Append(current.ToString().TrimEnd());
        return wrapped.ToString();
    }

    internal static string DescribeCatalogJson(bool indented)
    {
        ModuleSnapshot[] modules = [.. Catalog.Modules.Select(module =>
        {
            DiscModuleDescriptor descriptor = module.Descriptor;
            return new ModuleSnapshot(
                descriptor.Id,
                descriptor.DisplayName,
                descriptor.Family.ToString(),
                descriptor.Description,
                descriptor.SupportsCancellation,
                [.. descriptor.Commands.Select(command => new CommandSnapshot(
                    command.Name,
                    command.DisplayName,
                    command.Description,
                    [.. command.Options.Select(option => new OptionSnapshot(
                        option.Name,
                        option.DisplayName,
                        option.ValueType.ToString(),
                        option.Required,
                        option.DefaultValue,
                        option.Unit,
                        option.Choices is null ? [] : [.. option.Choices]))]))]);
        })];

        CatalogSnapshot catalog = new(ProgramName, ProductVersion, modules);
        JsonSerializerOptions options = new() { WriteIndented = indented };
        options.Converters.Add(new JsonStringEnumConverter());
        return JsonSerializer.Serialize(catalog, options);
    }

    private sealed record CatalogSnapshot(string Program, string Version, ModuleSnapshot[] Modules);

    private sealed record ModuleSnapshot(
        string Id,
        string DisplayName,
        string Family,
        string Description,
        bool SupportsCancellation,
        CommandSnapshot[] Commands);

    private sealed record CommandSnapshot(
        string Name,
        string DisplayName,
        string Description,
        OptionSnapshot[] Options);

    private sealed record OptionSnapshot(
        string Name,
        string DisplayName,
        string ValueType,
        bool Required,
        string? DefaultValue,
        string? Unit,
        string[] Choices);
}
