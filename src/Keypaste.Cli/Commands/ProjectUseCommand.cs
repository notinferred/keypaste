using System.CommandLine;
using System.Globalization;
using System.Text;
using Keypaste.Cli.Output;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// <c>keypaste project use [project]</c>: writes this folder's sealed <c>.env.keypaste</c>, or seals the one here, and records this
/// computer's Yes for the folder, so a run and the shell hook here use the project without asking whether the folder may.
/// </summary>
/// <remarks>
/// A file here whose seal does not hold is printed whole against the copy last verified on this computer, every literal with its
/// value, and sealed only at the person's <c>y</c>, or with <c>--yes</c>, which still prints it: nobody seals lines they were not
/// shown. A file written before the sealed format gets its header only when it names nothing but the project.
/// </remarks>
internal static class ProjectUseCommand
{
    private static readonly Argument<string?> _project = Syntax.Optional("project", "the project, or the one this folder's .env.keypaste names");

    internal static CliVerb Command { get; } = new(
        "use",
        $"link this folder to a project with a sealed {EnvReferenceFile.FileName}\n\n"
            + $"writes a {EnvReferenceFile.FileName} here that names the project and is sealed with its seal key, or seals the one here "
            + "as it is, and remembers on this computer that this folder uses that project. `keypaste run` and the shell hook in this "
            + "folder then load the stage you choose, dev unless `keypaste stage` or --stage picks another. while the "
            + "keypaste app has the vault open, it asks there.\n\n"
            + "a file here whose seal does not hold is printed against the copy last verified on this computer, every literal with its "
            + "value, and sealed only when you answer y; --yes answers for you and still prints it.",
        Execute)
    {
        _project, CliOptions.Yes, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        if (!VaultLocator.TryResolve(line, context.Environment, out var vaultPath, out var locateError))
        {
            return Fail(context, locateError);
        }

        var folder = context.WorkingDirectory;
        var found = new DiscoveredEnvFile(folder, Path.Combine(folder, EnvReferenceFile.FileName));
        byte[]? existing = null;

        if (File.Exists(found.Path) || new FileInfo(found.Path).LinkTarget is not null)
        {
            if (!EnvFileDiscovery.TryRead(found, out existing, out var readProblem))
            {
                return Fail(context, $"{readProblem}; nothing was sealed");
            }
        }

        var named = line.GetValue(_project);

        if (named is null && existing is null)
        {
            return Fail(context, $"there is no {EnvReferenceFile.FileName} here to seal; name a project, as in: keypaste project use acme-api");
        }

        var assumeYes = line.GetValue(CliOptions.Yes);
        var json = line.GetValue(CliOptions.Json);
        var keypasteHome = context.Environment.Get(KeypasteHome.EnvironmentVariable);
        var home = KeypasteHome.Resolve(keypasteHome);

        int LinkHere(Vault vault)
        {
            var allows = FolderAllowances.For(keypasteHome, VaultIdentity.Of(home, vaultPath), () => vault, edit =>
            {
                if (!edit(vault))
                {
                    return AgentSave.Unchanged;
                }

                vault.Save();
                return AgentSave.Saved;
            });

            if (existing is not null && !Verifies(vault, existing) && !Confirmed(context, vault, found, existing, named, allows.Of(folder), assumeYes, out var declined))
            {
                return declined ? ExitCode.Refused : ExitCode.UsageError;
            }

            var made = existing is null ? FolderSeal.New(vault, named!) : FolderSeal.Reseal(vault, existing, named);

            if (!made.Sealed)
            {
                context.Refuse($"keypaste project use: {EnvReferenceFile.FileName} could not be sealed: {Shown(made.Problem)}");
                return named is not null && made.Record is null && existing is null ? ExitCode.NotFound : ExitCode.UsageError;
            }

            // The key is saved before any file names it.
            if (made.VaultChanged)
            {
                vault.Save();
            }

            if (!FolderSeal.TryReplace(found, existing, made.Text, out var writeProblem))
            {
                context.Refuse($"keypaste project use: {Shown(writeProblem)}");
                return ExitCode.InternalError;
            }

            var copy = SealedEnvFile.TryRead(Encoding.UTF8.GetBytes(made.Text), out var file, out _) == SealedEnvFileRead.Read ? file!.ShownText : string.Empty;
            var allowed = allows.TryAllow(folder, made.Record.Id, copy, context.Clock.GetUtcNow(), out var allowProblem);
            var literals = file is not null && file.TryVerify(vault, out var verified, out _) == EnvSealCheck.Verified
                ? verified!.Document.Lines.Count(fileLine => fileLine.Reference is null)
                : 0;

            return Linked(context, made.Record.Name, found.Path, allowed, literals, allowProblem, json);
        }

        return VaultSession.OpenHeld(
            vaultPath,
            line,
            context,
            LinkHere,
            (holder, refusal) => OwnerProjects.Link(vaultPath, line, context, holder, refusal, new LinkFolderRequest(folder, named) { File = existing }, reply =>
            {
                if (reply.Rewrote.Length > 0)
                {
                    context.Stderr.WriteLine($"keypaste project use: {Shown(reply.Rewrote)}");
                }

                return Linked(context, reply.Project, found.Path, reply.Allowed, reply.Literals, reply.Reason, json);
            }));
    }

    /// <summary>Says what was sealed and whether this computer keeps the folder's Yes, the same from the app and from here.</summary>
    private static int Linked(CliContext context, string project, string path, bool allowed, int literals, string allowProblem, bool json)
    {
        var style = context.ConsoleStyle;
        var dot = style.Glyph(context.Stderr, Mark.Dot);
        context.Stderr.WriteLine(
            $"  {style.Paint(context.Stderr, Tone.Success, style.Glyph(context.Stderr, Mark.Done))} sealed {EnvReferenceFile.FileName} for {Shown(project)}" +
            (allowed ? $" {dot} this folder allowed on this computer" : string.Empty) +
            (literals > 0 ? $" {dot} {literals} literal{(literals == 1 ? string.Empty : "s")} in the clear" : string.Empty));

        if (!allowed)
        {
            context.Stderr.WriteLine($"keypaste project use: the folder was sealed but this computer's allow could not be kept: {Shown(allowProblem)}; the first run here asks");
        }

        return EditJson.Write(context, json, ExitCode.Success, writer =>
        {
            writer.WriteString("action", "project use");
            writer.WriteString("project", project);
            writer.WriteString("file", path);
            writer.WriteBoolean("folder_allowed", allowed);
            writer.WriteNumber("literals", literals);
        });
    }

    /// <summary>Whether the file here already holds its seal, so sealing it again seals nothing the person has not accepted.</summary>
    private static bool Verifies(Vault vault, byte[] bytes) =>
        SealedEnvFile.TryRead(bytes, out var file, out _) == SealedEnvFileRead.Read && file!.TryVerify(vault, out _, out _) == EnvSealCheck.Verified;

    /// <summary>
    /// Prints the whole file against the copy last verified here, then every literal with its value, and asks; <c>--yes</c> answers
    /// after printing; <paramref name="declined"/> says the person answered no. A file with no project line is printed as the seal will write it, with what that rewrites; a file whose frame
    /// cannot be read is printed whole and left for the seal to refuse.
    /// </summary>
    private static bool Confirmed(CliContext context, Vault vault, DiscoveredEnvFile found, byte[] bytes, string? project, FolderAllowance? previous, bool assumeYes, out bool declined)
    {
        declined = false;
        string text;
        string? rewritten = null;

        switch (SealedEnvFile.TryRead(bytes, out var file, out _))
        {
            case SealedEnvFileRead.Read:
                text = file!.ShownText;
                break;

            case SealedEnvFileRead.NoHeader when project is not null:
                var adopted = FolderSeal.Adoption(vault, bytes, project);

                if (adopted.Text is null)
                {
                    context.Stderr.WriteLine($"keypaste project use: {EnvReferenceFile.FileName} could not be sealed: {Shown(adopted.Problem)}");
                    return false;
                }

                text = adopted.Text;
                rewritten = adopted.Rewrites.Sentence;
                break;

            default:
                text = Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd('\n');
                break;
        }

        var lines = FileSealPrompt.Comparison(previous?.VerifiedCopy, text);
        var shownFolder = FolderAllowPrompt.ShownFolder(found.Folder, RunCommand.HomeOf(context));

        context.Stderr.WriteLine(previous is { } copy
            ? $"keypaste project use: {EnvReferenceFile.FileName} in {shownFolder} against the copy verified on this computer on {copy.VerifiedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC:"
            : $"keypaste project use: {EnvReferenceFile.FileName} in {shownFolder}, which has no verified copy on this computer, so every line is new:");

        if (rewritten is not null)
        {
            context.Stderr.WriteLine($"keypaste project use: {rewritten}");
        }

        foreach (var shown in lines)
        {
            var sign = shown.Kind switch
            {
                FileSealLineKind.Added => '+',
                FileSealLineKind.Removed => '-',
                _ => ' ',
            };

            context.Stderr.WriteLine($"  {sign} {shown.Text}{shown.Literal}");
        }

        var literals = lines.Where(shown => shown is { Kind: not FileSealLineKind.Removed, Literal: not null }).ToList();

        foreach (var literal in literals)
        {
            context.Stderr.WriteLine($"keypaste project use: literal {literal.Text}{literal.Literal}");
        }

        if (literals.Count > 0)
        {
            context.Stderr.WriteLine($"keypaste project use: {literals.Count} {(literals.Count == 1 ? "line holds a value" : "lines hold values")} in the clear, which anyone who reads this file or its git history sees");
        }

        if (assumeYes)
        {
            return true;
        }

        // A piped run must say --yes rather than have the seal answered by whatever its next line of input is.
        if (!context.Prompt.IsInteractive)
        {
            context.Stderr.WriteLine("keypaste project use: --yes is required when stdin is not a terminal; nothing was sealed");
            return false;
        }

        if (EditLines.Confirmed(context.Prompt.ReadLine($"Seal {EnvReferenceFile.FileName} as shown? [y/N] ")))
        {
            return true;
        }

        context.Stderr.WriteLine("Cancelled.");
        declined = true;
        return false;
    }

    private static string Shown(string text) => EntryNameSanitizer.SanitizeProse(text, 512).Text;

    private static int Fail(CliContext context, string message)
    {
        context.Refuse($"keypaste project use: {message}");
        return ExitCode.UsageError;
    }
}
