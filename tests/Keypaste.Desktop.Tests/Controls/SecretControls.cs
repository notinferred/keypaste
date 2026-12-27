using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>One control a view declares, or its code makes, that holds or shows a secret.</summary>
/// <param name="View">The view or class that declares it.</param>
/// <param name="Kind">Its type.</param>
/// <param name="Name">Its name, or empty.</param>
/// <param name="Classes">The classes it always has, which tell two without a name apart.</param>
internal sealed record DeclaredSecret(string View, string Kind, string Name, string Classes)
{
    /// <summary>What a place names it by.</summary>
    internal string Key => $"{View}.{(Name.Length > 0 ? Name : $"{Kind}[{Classes}]")}";
}

/// <summary>
/// The boxes a secret is typed in and the values an eye shows, found in the window as it runs and set against every one the views declare,
/// so a sweep of the accessibility layer can say which it never reached.
/// </summary>
internal static partial class SecretControls
{
    /// <summary>The boxes a secret is typed in.</summary>
    internal static bool IsBox(Type type) => typeof(MaskedInput).IsAssignableFrom(type) || typeof(SecretEditor).IsAssignableFrom(type);

    /// <summary>The values an eye shows.</summary>
    internal static bool IsRevealed(Type type) => typeof(RevealedValue).IsAssignableFrom(type);

    private static readonly IReadOnlyList<Type> _types = [.. typeof(MaskedInput).Assembly.GetTypes().Where(type => IsBox(type) || IsRevealed(type))];

    // One the code makes with what it is set to written out, so its name and classes can be read.
    private static readonly Regex _made = new($$"""\bnew\s+(?:\w+\.)*(?<type>{{string.Join('|', _types.Select(type => type.Name))}})\s*(?:\(\s*\)\s*)?\{(?<set>(?:[^{}]|\{[^{}]*\})*)\}""");

    /// <summary>Every one the views declare, or make in code. The theme's own are parts of these; a value with no source never shows.</summary>
    internal static IReadOnlyList<DeclaredSecret> Declared { get; } =
    [
        .. Sources("*.axaml").Where(file => !file.Contains($"{Path.DirectorySeparatorChar}Theme{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).SelectMany(file =>
            Element().Matches(Comment().Replace(File.ReadAllText(file), string.Empty))
                .Where(element => _types.Any(type => type.Name == element.Groups["type"].Value))
                .Where(element => IsBox(TypeOf(element)) || SourceAttribute().IsMatch(element.Value))
                .Select(element => new DeclaredSecret(Path.GetFileNameWithoutExtension(file), element.Groups["type"].Value, NameAttribute().Match(element.Value).Groups[1].Value, ClassesAttribute().Match(element.Value).Groups[1].Value))),
        .. Sources("*.cs").SelectMany(file => _made.Matches(File.ReadAllText(file)).Where(IsRead).Select(made =>
            new DeclaredSecret(Path.GetFileNameWithoutExtension(file), made.Groups["type"].Value, NameSet().Match(made.Value).Groups[1].Value, string.Join(' ', Quoted().Matches(ClassesSet().Match(made.Value).Value).Select(name => name.Groups[1].Value))))),
    ];

    /// <summary>Where the app's code makes one in a way <see cref="Declared"/> can't read.</summary>
    internal static IReadOnlyList<string> MadeInCode { get; } =
    [
        .. Sources("*.cs").SelectMany(file => _types
            .Where(type => Regex.IsMatch(_made.Replace(File.ReadAllText(file), made => IsRead(made) ? string.Empty : made.Value), $@"\bnew\s+(\w+\.)*{type.Name}\s*[({{]|\b{type.Name}\??\s+\w+\s*(\{{[^}}]*\}}\s*)?=>?\s*new\s*\("))
            .Select(type => $"{Path.GetFileName(file)} makes a {type.Name}")),
    ];

    /// <summary>Those drawn in the window now, each with what declares it. One no view declares fails: a sweep could not say it was missed elsewhere.</summary>
    internal static IReadOnlyList<(Control Control, DeclaredSecret Declared)> DrawnIn(Visual window, Func<Type, bool> kind) =>
    [
        .. Drawn(window).OfType<Control>()
            .Where(control => kind(control.GetType()) && control.IsEffectivelyVisible && !IsPart(control))
            .Where(control => control is not RevealedValue { Source: null })
            .Select(control => (control, DeclarationOf(control))),
    ];

    /// <summary>Fails if the window, or a popup open over it, gives assistive technology any run of <paramref name="length"/> characters of <paramref name="secret"/>.</summary>
    internal static void AssertNoneTold(Visual window, string secret, int length)
    {
        foreach (var root in Roots(window))
        {
            AutomationSurface.AssertNoPartExposes(root, secret, length);
        }
    }

    // A popup is drawn apart from the window that opened it.
    private static IEnumerable<Control> Roots(Visual window) =>
        new[] { (Control)window }.Concat(window.GetVisualDescendants().OfType<Popup>().Where(popup => popup is { IsOpen: true, Child: not null }).Select(popup => popup.Child!));

    private static IEnumerable<Visual> Drawn(Visual window) => Roots(window).SelectMany(root => root.GetVisualDescendants()).Distinct();

    private static bool IsPart(Control control) => control.TemplatedParent is Control parent && IsBox(parent.GetType());

    // Code may name one its view leaves without a name.
    private static DeclaredSecret DeclarationOf(Control control)
    {
        var views = control.GetVisualAncestors().Select(ancestor => ancestor.GetType().Name).ToList();
        var found = Declared
            .Where(declared => declared.Kind == control.GetType().Name && (declared.Name.Length == 0 || declared.Name == control.Name) && declared.Classes.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(control.Classes.Contains))
            .OrderBy(declared => declared.Name.Length > 0 ? 0 : 1)
            .ThenBy(declared => views.IndexOf(declared.View) is var at and >= 0 ? at : int.MaxValue)
            .ThenByDescending(declared => declared.Classes.Length)
            .FirstOrDefault();

        Assert.True(found is not null, $"{control.GetType().Name} '{control.Name}' in {views.FirstOrDefault(view => view.EndsWith("View", StringComparison.Ordinal) || view.EndsWith("Window", StringComparison.Ordinal))} is declared by no view");
        return found!;
    }

    // As in a view, a value with no source never shows.
    private static bool IsRead(Match made) => IsBox(TypeOf(made)) || SourceSet().IsMatch(made.Value);

    private static Type TypeOf(Match element) => _types.First(type => type.Name == element.Groups["type"].Value);

    private static string[] Sources(string pattern)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "keypaste.app.slnx")))
            {
                return Directory.GetFiles(Path.Combine(directory.FullName, "src", "Keypaste.Desktop"), pattern, SearchOption.AllDirectories);
            }
        }

        throw new InvalidOperationException("the repository is not above the tests");
    }

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex("""<\w+:(?<type>\w+)\b(?:[^>"]|"[^"]*")*>""")]
    private static partial Regex Element();

    [GeneratedRegex("""\s(?:x:)?Name="([^"]*)["]""")]
    private static partial Regex NameAttribute();

    [GeneratedRegex("""\sClasses="([^"]*)["]""")]
    private static partial Regex ClassesAttribute();

    [GeneratedRegex("""\sSource=""")]
    private static partial Regex SourceAttribute();

    [GeneratedRegex("""\bName\s*=\s*"([^"]*)["]""")]
    private static partial Regex NameSet();

    [GeneratedRegex("""\bClasses\s*=\s*\{[^}]*\}""")]
    private static partial Regex ClassesSet();

    [GeneratedRegex("""\bSource\s*=""")]
    private static partial Regex SourceSet();

    [GeneratedRegex("""["]([^"]*)["]""")]
    private static partial Regex Quoted();
}
