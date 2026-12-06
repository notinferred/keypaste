using System.CommandLine;
using System.Globalization;
using Keypaste.Cli.Output;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Import;
using Keypaste.Core.Recent;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// Brings another KDBX file in: <c>keypaste import &lt;file.kdbx&gt;</c> copies its entries into the
/// vault in use, or, where no vault is configured or with <c>--in-place</c>, keeps editing it where it is.
/// </summary>
/// <remarks>
/// <para>
/// The source is opened read-only and never saved. A copy takes the target's claim through
/// <see cref="VaultSession.OpenHeld{T}"/> before either password is asked for, so a vault the app or
/// an agent holds is refused before anybody types, and is saved only when no row is blocked. A dry
/// run saves nothing and takes no claim.
/// </para>
/// <para>
/// A file that is no KeePass database goes to <see cref="ImportFromExport"/> when a reader recognizes it as
/// another password manager's export.
/// </para>
/// </remarks>
internal static class ImportCommand
{
    /// <summary>
    /// Where the app imports, which the CLI leaves to it while it has the vault open: another vault's password never crosses to
    /// the app (THREATS.md T-10).
    /// </summary>
    internal const string InApp = "Import into it there, with File › Import…";

    private const string _none = "none";

    private static readonly Argument<string> _file = Syntax.Operand("file", "a KeePass database or another password manager's export");

    internal static Option<string> Into { get; } = Syntax.Value("--into", "group", "the group to copy into, the file's name by default");

    internal static Option<bool> DryRun { get; } = Syntax.Flag("--dry-run", "show where everything would land, and write nothing");

    internal static Option<bool> SkipExisting { get; } =
        Syntax.Flag("--skip-existing", "skip an exported item whose name your vault already has, rather than keeping both");

    internal static Option<bool> InPlace { get; } = Syntax.Flag("--in-place", "keep editing the KeePass file where it is instead of copying it");

    internal static Option<string> SourceKeyfile { get; } = Syntax.Value(
        "--source-keyfile", "path|none", "the KeePass file's key file; a <name>.keyx or <name>.key beside it is used unless this says none");

    internal static CliVerb Command { get; } = new(
        "import",
        "copy in an export or a KeePass database, or edit it in place\n\n"
            + "copies every item of another KeePass file into your vault, with its fields, attachments and history, under "
            + "a group named after the file; the file itself is never changed and its Trash is left behind. with no "
            + "vault configured, or --in-place, the file is kept where it is and remembered as a vault to open.\n\n"
            + "another password manager's export is copied the same way, all of it or nothing, and every part of it that "
            + $"cannot be copied is named with why. exports it reads: {string.Join(", ", ExportImport.Readers.Select(reader => reader.Format))}.",
        Execute)
    {
        _file, Into, DryRun, SkipExisting, InPlace, SourceKeyfile, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        var into = line.GetValue(Into);
        var hasTarget = VaultLocator.TryResolve(line, context.Environment, out var target, out _);
        var inPlace = line.GetValue(InPlace) || !hasTarget;

        if (inPlace && into is not null)
        {
            context.Stderr.WriteLine(line.GetValue(InPlace)
                ? "keypaste import: --into copies into a vault, and --in-place keeps editing the file itself; choose one"
                : $"keypaste import: --into needs a vault to copy into: pass --vault or set {VaultLocator.EnvironmentVariable}");
            return CliApp.ExitUsageError;
        }

        // A dry run's plan is a table for a person; --json reports what an import wrote.
        if (line.GetValue(CliOptions.Json) && line.GetValue(DryRun))
        {
            context.Stderr.WriteLine("keypaste import: --json reports what an import wrote, and --dry-run writes nothing; choose one");
            return CliApp.ExitUsageError;
        }

        var source = Path.GetFullPath(line.GetValue(_file)!);
        if (!File.Exists(source))
        {
            context.Stderr.WriteLine($"keypaste import: no file at '{source}'");
            return CliApp.ExitNotFound;
        }

        if (!KdbxImport.TryProbe(source, out var probe, out var probeError))
        {
            if (ImportFromExport.Execute(source, line, hasTarget ? target : null, into, context) is { } exported)
            {
                return exported;
            }

            context.Stderr.WriteLine($"keypaste import: {probeError}");
            return CliApp.ExitInternalError;
        }

        if (line.GetValue(SkipExisting))
        {
            context.Stderr.WriteLine("keypaste import: --skip-existing is for another password manager's export; a KeePass file's items are all copied");
            return CliApp.ExitUsageError;
        }

        if (!TrySourceKeyfile(line, probe, context, out var keyfile))
        {
            return CliApp.ExitNotFound;
        }

        if (!inPlace)
        {
            if (!File.Exists(target))
            {
                context.Stderr.WriteLine($"keypaste import: no vault at '{target}'");
                return CliApp.ExitNotFound;
            }

            if (PathIdentity.SameFile(source, target))
            {
                context.Stderr.WriteLine("keypaste import: that is the vault you are importing into");
                return CliApp.ExitUsageError;
            }
        }

        context.Stderr.WriteLine($"  {Describe(probe, keyfile, Dot(context))}");

        return inPlace
            ? KeepInPlace(probe, keyfile, line.GetValue(DryRun), line.GetValue(CliOptions.Json), context)
            : Copy(probe, keyfile, target, line, into, context);
    }

    private static int Copy(KdbxProbe probe, string? keyfile, string target, ParseResult line, string? into, CliContext context) =>
        line.GetValue(DryRun)
            ? WithSource(probe, keyfile, context, opened => VaultSession.Open(target, line, context, vault => Preview(opened, vault, into, context)))
            : VaultSession.OpenHeld<ImportSource>(
                target,
                line,
                context,
                next => WithSource(probe, keyfile, context, next),
                (opened, vault) => Apply(opened, vault, into, probe.Path, line.GetValue(CliOptions.Json), context),
                InApp);

    private static int Preview(ImportSource source, Vault vault, string? into, CliContext context)
    {
        var plan = source.DefaultPlan(vault, into);
        var problems = source.Check(vault, plan);
        var output = context.Stdout;
        var arrow = ConsoleMarks.Carried(output, "→", "->");

        output.WriteLine($"  {Count(source.EntryCount, "item", "items")} in {Count(plan.Rows.Count + source.Skipped.Count, "group", "groups")}");

        var labels = plan.Rows.Select(row => Label(row.SourceGroup, row.IsRootEntries))
            .Concat(source.Skipped.Select(skip => Label(skip.SourceGroup, isRoot: false)))
            .ToList();
        var width = labels.Select(label => label.Length).DefaultIfEmpty(0).Max();
        var countWidth = plan.Rows.Select(row => row.EntryCount)
            .Concat(source.Skipped.Select(skip => skip.EntryCount))
            .DefaultIfEmpty(0).Max().ToString(CultureInfo.InvariantCulture).Length;

        for (var i = 0; i < plan.Rows.Count; i++)
        {
            var row = plan.Rows[i];
            var destination = EntryNameSanitizer.SanitizePath(row.Destination).Text;
            var note = row.Rerouted is { } rerouted
                ? $"      ({EntryNameSanitizer.SanitizeProse(rerouted, 256).Text})"
                : string.Empty;
            output.WriteLine($"    {labels[i].PadRight(width)}  {Number(row.EntryCount, countWidth)}  {arrow} {destination}{note}");
        }

        for (var i = 0; i < source.Skipped.Count; i++)
        {
            output.WriteLine($"    {labels[plan.Rows.Count + i].PadRight(width)}  {Number(source.Skipped[i].EntryCount, countWidth)}  skipped");
        }

        var blocked = Report(plan, problems, context);
        output.WriteLine("  nothing was written (--dry-run)");
        return blocked ? CliApp.ExitUsageError : CliApp.ExitSuccess;
    }

    private static int Apply(ImportSource source, Vault vault, string? into, string path, bool json, CliContext context)
    {
        var plan = source.DefaultPlan(vault, into);

        if (Report(plan, source.Check(vault, plan), context))
        {
            context.Stderr.WriteLine("keypaste import: nothing was written");
            return CliApp.ExitUsageError;
        }

        var result = source.ApplyTo(vault, plan);
        vault.Save();

        var style = context.ConsoleStyle;
        var done = style.Paint(context.Stderr, Tone.Ok, style.Glyph(context.Stderr, Mark.Done));
        context.Stderr.WriteLine(
            $"  {done} {string.Join(Dot(context), Count(result.Entries, "item", "items"), Count(source.ProjectCount, "project", "projects"), $"copied into {EntryNameSanitizer.SanitizePath(plan.Into).Text}")}");

        if (result.DuplicateTitles > 0)
        {
            context.Stderr.WriteLine(
                $"  {Count(result.DuplicateTitles, "copied item shares", "copied items share")} a group and title with another item; every one was kept");
        }

        return Imported(context, json, path, plan.Into, result.Entries, source.ProjectCount);
    }

    private static int KeepInPlace(KdbxProbe probe, string? keyfile, bool dryRun, bool json, CliContext context)
    {
        var items = 0;
        var projects = 0;
        var exit = WithSource(probe, keyfile, context, opened =>
        {
            (items, projects) = (opened.EntryCount, opened.ProjectCount);
            var style = context.ConsoleStyle;
            var done = style.Paint(context.Stderr, Tone.Ok, style.Glyph(context.Stderr, Mark.Done));
            context.Stderr.WriteLine(
                $"  {done} {string.Join(Dot(context), Count(opened.EntryCount, "item", "items"), Count(opened.ProjectCount, "project", "projects"), "editing in place")}");
            return CliApp.ExitSuccess;
        });

        if (exit != CliApp.ExitSuccess)
        {
            return exit;
        }

        if (dryRun)
        {
            context.Stderr.WriteLine("  nothing was written (--dry-run)");
            return CliApp.ExitSuccess;
        }

        var recent = KeypasteHome.RecentPath(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        RecentVaults.Save(recent, RecentVaults.Remember(RecentVaults.Load(recent), probe.Path, context.Clock.GetUtcNow(), keyfile));

        var pass = keyfile is null ? $"--vault {probe.Path}" : $"--vault {probe.Path} --keyfile {keyfile}";
        context.Stderr.WriteLine(
            $"  the desktop app lists it under recent vaults; from the CLI pass {pass} or set {VaultLocator.EnvironmentVariable}");
        return EditJson.Write(context, json, CliApp.ExitSuccess, writer =>
        {
            writer.WriteString("action", "import");
            writer.WriteString("source", probe.Path);
            writer.WriteBoolean("in_place", true);
            writer.WriteNumber("items", items);
            writer.WriteNumber("projects", projects);
        });
    }

    /// <summary>The <c>--json</c> object of an import that copied items into a vault.</summary>
    internal static int Imported(CliContext context, bool json, string source, string into, int items, int projects) =>
        EditJson.Write(context, json, CliApp.ExitSuccess, writer =>
        {
            writer.WriteString("action", "import");
            writer.WriteString("source", source);
            writer.WriteBoolean("in_place", false);
            writer.WriteString("into", into);
            writer.WriteNumber("items", items);
            writer.WriteNumber("projects", projects);
        });

    /// <summary>Asks for the source's password, unlocks it and runs <paramref name="body"/>, mapping every failure to an exit code.</summary>
    /// <remarks>The password buffer is zeroed before <paramref name="body"/> runs, and the source's key when it returns.</remarks>
    private static int WithSource(KdbxProbe probe, string? keyfile, CliContext context, Func<ImportSource, int> body)
    {
        using var password = context.Prompt.ReadSecret($"Password for {probe.FileName}: ");
        if (password is null)
        {
            context.Stderr.WriteLine($"keypaste import: no password given for {probe.FileName}");
            return CliApp.ExitAuthFailed;
        }

        ImportSource? opened = null;
        try
        {
            opened = KdbxImport.Open(probe.Path, password.Value, keyfile);
            password.Dispose();
            return body(opened);
        }
        catch (InvalidMasterPasswordException) when (opened is null)
        {
            context.Stderr.WriteLine(keyfile is null
                ? $"keypaste import: wrong password for {probe.FileName}"
                : $"keypaste import: wrong password or key file for {probe.FileName}");
            return CliApp.ExitAuthFailed;
        }
        catch (UnreadableKeyfileException ex) when (opened is null)
        {
            context.Stderr.WriteLine($"keypaste import: {ex.Message}");
            return CliApp.ExitNotFound;
        }
        catch (VaultException ex) when (opened is null)
        {
            context.Stderr.WriteLine($"keypaste import: {ex.Message}");
            return CliApp.ExitInternalError;
        }
        finally
        {
            opened?.Dispose();
        }
    }

    /// <summary>Prints every blocked row, and every note, on stderr.</summary>
    /// <returns>Whether anything blocks.</returns>
    private static bool Report(ImportPlan plan, IReadOnlyList<ImportProblem> problems, CliContext context)
    {
        var cross = ConsoleMarks.Carried(context.Stderr, "✗", "x");
        var arrow = ConsoleMarks.Carried(context.Stderr, "→", "->");
        var blocked = false;

        foreach (var problem in problems)
        {
            var message = DisplayTextSanitizer.Sanitize(problem.Message).Text;
            var row = plan.Rows.FirstOrDefault(candidate => candidate.Index == problem.Index);
            var where = row is null
                ? string.Empty
                : $"{Label(row.SourceGroup, row.IsRootEntries)} {arrow} {EntryNameSanitizer.SanitizePath(row.Destination).Text}: ";

            if (problem.Blocks)
            {
                blocked = true;
                context.Stderr.WriteLine(context.ConsoleStyle.Paint(context.Stderr, Tone.Danger, $"  {cross} {where}{message}"));
            }
            else
            {
                context.Stderr.WriteLine($"  note: {where}{message}");
            }
        }

        return blocked;
    }

    private static bool TrySourceKeyfile(ParseResult line, KdbxProbe probe, CliContext context, out string? keyfile)
    {
        var given = line.GetValue(SourceKeyfile);
        keyfile = given switch
        {
            null => probe.SiblingKeyfile,
            _none => null,
            _ => Path.GetFullPath(given),
        };

        if (keyfile is not null && !File.Exists(keyfile))
        {
            context.Stderr.WriteLine($"keypaste import: no key file at '{keyfile}'");
            return false;
        }

        return true;
    }

    private static string Describe(KdbxProbe probe, string? keyfile, string separator)
    {
        var parts = new List<string> { probe.FileName, probe.Version, probe.Kdf, probe.Cipher };
        if (keyfile is not null)
        {
            parts.Add(string.Equals(keyfile, probe.SiblingKeyfile, StringComparison.Ordinal)
                ? $"key file found: {Path.GetFileName(keyfile)}"
                : $"key file: {Path.GetFileName(keyfile)}");
        }

        return EntryNameSanitizer.SanitizeProse(string.Join(separator, parts), 512).Text;
    }

    private static string Dot(CliContext context) => $" {context.ConsoleStyle.Glyph(context.Stderr, Mark.Dot)} ";

    private static string Label(string sourceGroup, bool isRoot) =>
        isRoot ? "(top level)" : EntryNameSanitizer.SanitizePath(sourceGroup).Text;

    private static string Number(int value, int width) =>
        value.ToString(CultureInfo.InvariantCulture).PadLeft(width);

    private static string Count(int value, string one, string many) =>
        value == 1 ? $"1 {one}" : string.Create(CultureInfo.InvariantCulture, $"{value} {many}");
}
