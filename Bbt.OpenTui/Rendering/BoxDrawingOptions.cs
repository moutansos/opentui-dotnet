namespace Bbt.OpenTui.Rendering;

[Flags]
public enum BorderSides : uint
{
    None = 0,
    Left = 1,
    Bottom = 2,
    Right = 4,
    Top = 8,
    All = Left | Bottom | Right | Top
}

public enum BorderStyle { Single, Double, Rounded, Heavy }

public enum TitleAlignment { Left, Center, Right }

/// <summary>Appearance of a box drawn in terminal cells.</summary>
public sealed record BoxDrawingOptions
{
    public BorderSides Border { get; init; } = BorderSides.None;
    public BorderStyle BorderStyle { get; init; } = BorderStyle.Single;
    public Color BorderColor { get; init; } = Color.White;
    public Color BackgroundColor { get; init; } = Color.Transparent;
    public bool ShouldFill { get; init; } = true;
    public string? Title { get; init; }
    public Color? TitleColor { get; init; }
    public TitleAlignment TitleAlignment { get; init; } = TitleAlignment.Left;
    public string? BottomTitle { get; init; }
    public TitleAlignment BottomTitleAlignment { get; init; } = TitleAlignment.Left;

    internal void Validate()
    {
        if ((Border & ~BorderSides.All) != 0) throw new ArgumentOutOfRangeException(nameof(Border));
        if (!Enum.IsDefined(BorderStyle)) throw new ArgumentOutOfRangeException(nameof(BorderStyle));
        if (!Enum.IsDefined(TitleAlignment)) throw new ArgumentOutOfRangeException(nameof(TitleAlignment));
        if (!Enum.IsDefined(BottomTitleAlignment)) throw new ArgumentOutOfRangeException(nameof(BottomTitleAlignment));
    }
}
