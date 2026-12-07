using System.Text.Json;
using System.Text;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Testing;

/// <summary>An owned native cell copy. This never holds a Session, native storage or a live lease.</summary>
public sealed class FrameSnapshot(CellFrame cells)
{
    private readonly CellFrame frame = cells ?? throw new ArgumentNullException(nameof(cells));
    public int Width => frame.Width;
    public int Height => frame.Height;
    public string NativeVersion => frame.NativeVersion;
    public string Rid => frame.Rid;
    public WidthMethod WidthMethod => frame.WidthMethod;
    public IReadOnlyList<Cell> Cells => frame.Cells;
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

    // Explicit writer: no anonymous-object reflection, trimming roots or dynamic JSON metadata.
    public string Serialize()
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("NativeVersion", NativeVersion); writer.WriteString("Rid", Rid);
            writer.WriteString("WidthMethod", WidthMethod.ToString());
            writer.WriteNumber("Width", Width); writer.WriteNumber("Height", Height);
            writer.WriteStartArray("Cells");
            foreach (Cell cell in frame.Cells)
            {
                writer.WriteStartObject(); writer.WriteString("Text", cell.Text);
                WriteColor(writer, "Foreground", cell.Foreground); WriteColor(writer, "Background", cell.Background);
                writer.WriteNumber("Attributes", (uint)cell.Attributes); writer.WriteBoolean("IsContinuation", cell.IsContinuation);
                if (cell.IsImage) writer.WriteBoolean("IsImage", true);
                writer.WriteEndObject();
            }
            writer.WriteEndArray(); writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteColor(Utf8JsonWriter writer, string name, Color color)
    {
        writer.WriteStartArray(name);
        writer.WriteNumberValue(color.PackedRed); writer.WriteNumberValue(color.PackedGreen);
        writer.WriteNumberValue(color.PackedBlue); writer.WriteNumberValue(color.PackedAlpha);
        writer.WriteEndArray();
    }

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

        JsonElement encodedCells = root.GetProperty("Cells");
        if (encodedCells.GetArrayLength() != checked(width * height))
            throw new InvalidDataException("Snapshot cell count does not match dimensions.");

        Cell[] cells = encodedCells.EnumerateArray().Select(c => new Cell(
            c.GetProperty("Text").GetString() ?? throw new InvalidDataException("Missing snapshot cell text."),
            ColorFrom(c.GetProperty("Foreground")),
            ColorFrom(c.GetProperty("Background")),
            (TextAttributes)c.GetProperty("Attributes").GetUInt32(),
            c.GetProperty("IsContinuation").GetBoolean())
        {
            IsImage = c.TryGetProperty("IsImage", out JsonElement image) && image.GetBoolean(),
        }).ToArray();

        if (!Enum.TryParse(root.GetProperty("WidthMethod").GetString(), out WidthMethod method) || !Enum.IsDefined(method))
            throw new InvalidDataException("Unknown snapshot width method.");
        string version = root.GetProperty("NativeVersion").GetString() ?? throw new InvalidDataException("Missing native version.");
        string rid = root.GetProperty("Rid").GetString() ?? throw new InvalidDataException("Missing RID.");
        return new(new CellFrame(width, height, cells, version, rid, method));
    }

    public IReadOnlyList<string> Diff(FrameSnapshot actual)
    {
        ArgumentNullException.ThrowIfNull(actual);
        List<string> diff = new();
        if (NativeVersion != actual.NativeVersion) diff.Add($"NativeVersion: {NativeVersion} -> {actual.NativeVersion}");
        if (Rid != actual.Rid) diff.Add($"Rid: {Rid} -> {actual.Rid}");
        if (WidthMethod != actual.WidthMethod) diff.Add($"WidthMethod: {WidthMethod} -> {actual.WidthMethod}");

        if (Width != actual.Width || Height != actual.Height)
            diff.Add($"Dimensions: {Width}x{Height} -> {actual.Width}x{actual.Height}");

        for (int y = 0; y < Math.Min(Height, actual.Height); y++)
            for (int x = 0; x < Math.Min(Width, actual.Width); x++)
                if (this[x, y] != actual[x, y])
                    diff.Add($"({x},{y}): {this[x, y]} -> {actual[x, y]}");

        return diff.AsReadOnly();
    }
}
