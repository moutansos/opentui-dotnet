using System.Text;

namespace Bbt.OpenTui.Sandbox;

/// <summary>
/// A sandbox demo. Add a file under <c>Demos/</c> with a public class deriving from this type
/// and a public parameterless constructor; the menu, <c>--list</c>, and <c>--check</c> pick it
/// up automatically. Draw through <see cref="DemoHost"/> so the demo works both in the
/// interactive terminal menu and in headless runs.
/// </summary>
public abstract class Demo
{
    /// <summary>Menu entry text.</summary>
    public abstract string Title { get; }

    /// <summary>One or two lines shown under the menu list.</summary>
    public abstract string Description { get; }

    /// <summary>Stable identifier used by <c>--demo</c>. Defaults to a slug of <see cref="Title"/>.</summary>
    public virtual string Id => Slug(Title);

    /// <summary>
    /// Runs the demo. Return to hand control back to the menu. Honour
    /// <see cref="DemoHost.IsInteractive"/>: headless runs must not wait for input.
    /// </summary>
    public abstract void Run(DemoHost host);

    internal static string Slug(string title)
    {
        var slug = new StringBuilder(title.Length);
        foreach (char character in title.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(character)) slug.Append(character);
            else if (slug.Length > 0 && slug[^1] != '-') slug.Append('-');
        }
        return slug.ToString().Trim('-');
    }
}
