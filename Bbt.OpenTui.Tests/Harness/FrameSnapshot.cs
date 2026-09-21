using System.Text.Json;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Tests.Harness;

public sealed class FrameSnapshot(CellFrame frame)
{
    public int Width => frame.Width;
    public int Height => frame.Height;
    public Cell this[int x, int y] => frame[x, y];
    public string GetText(int x, int y, int width) => frame.GetText(x, y, width);
    public IReadOnlyList<Cell> GetRow(int y) => GetRegion(0, y, Width, 1);

    public IReadOnlyList<Cell> GetRegion(int x, int y, int width, int height)
    {
        if (width < 0 || height < 0 || x < 0 || y < 0 || x > Width - width || y > Height - height)
            throw new ArgumentOutOfRangeException(nameof(width));

        return Array.AsReadOnly(Enumerable.Range(y, height).SelectMany(row => Enumerable.Range(x, width).Select(col => this[col, row])).ToArray());
    }

    public string ToPlainText(bool trimTrailingSpaces = false) => frame.ToPlainText(trimTrailingSpaces);

    public string Serialize() => JsonSerializer.Serialize(new
    {
        NativeVersion = NativeDiagnostics.Version,
        Rid = "linux-x64",
        WidthMethod = "Unicode",
        Width,
        Height,
        Cells = frame.Cells.Select(c => new
        {
            c.Text,
            Foreground = Packed(c.Foreground),
            Background = Packed(c.Background),
            Attributes = (uint)c.Attributes,
            c.IsContinuation
        })
    }, new JsonSerializerOptions { WriteIndented = true });

    private static ushort[] Packed(Color color) => [color.PackedRed, color.PackedGreen, color.PackedBlue, color.PackedAlpha];

    public static FrameSnapshot Deserialize(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        int width = root.GetProperty("Width").GetInt32(), height = root.GetProperty("Height").GetInt32();

        OptimizedBuffer.Dimensions(width, height);

        Color ColorFrom(JsonElement value)
        {
            ushort[] channels = value.EnumerateArray().Select(c => c.GetUInt16()).ToArray();
            if (channels.Length != 4) throw new InvalidDataException("Expected four packed color channels.");

            return new(channels[0], channels[1], channels[2], channels[3]);
        }

        Cell[] cells = root.GetProperty("Cells").EnumerateArray().Select(c => new Cell(
            c.GetProperty("Text").GetString()!,
            ColorFrom(c.GetProperty("Foreground")),
            ColorFrom(c.GetProperty("Background")),
            (TextAttributes)c.GetProperty("Attributes").GetUInt32(),
            c.GetProperty("IsContinuation").GetBoolean())).ToArray();

        if (cells.Length != checked(width * height))
            throw new InvalidDataException("Snapshot cell count does not match dimensions.");

        return new(new CellFrame(width, height, cells));
    }

    public IReadOnlyList<string> Diff(FrameSnapshot actual)
    {
        List<string> diff = new();

        if (Width != actual.Width || Height != actual.Height)
            diff.Add($"Dimensions: {Width}x{Height} -> {actual.Width}x{actual.Height}");

        for (int y = 0; y < Math.Min(Height, actual.Height); y++)
            for (int x = 0; x < Math.Min(Width, actual.Width); x++)
                if (this[x, y] != actual[x, y])
                    diff.Add($"({x},{y}): {this[x, y]} -> {actual[x, y]}");

        return diff.AsReadOnly();
    }
}
