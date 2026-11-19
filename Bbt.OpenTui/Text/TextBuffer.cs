using System.Text;
using System.Runtime.InteropServices;
using System.Globalization;
using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Text;

/// <summary>A style token belonging to one text buffer, not a transferable native handle.</summary>
public sealed class TextHighlightStyle
{
    internal TextHighlightStyle(TextBuffer owner, uint id) { Owner = owner; Id = id; }
    internal TextBuffer Owner { get; }
    internal uint Id { get; }
}

public sealed unsafe class TextBuffer : NativeResource
{
    private sealed class RetainedMemory
    {
        internal sealed class Slot(byte id, GCHandle pin)
        {
            internal byte Id = id;
            internal GCHandle Pin = pin;
        }

        internal readonly List<Slot> Slots = [];
        internal uint Style;

        internal void Clear()
        {
            foreach (Slot slot in Slots)
                if (slot.Pin.IsAllocated) slot.Pin.Free();
            Slots.Clear();
        }

        // The rope must be cleared first. Keep registry IDs reusable, but remove
        // native borrowed references before releasing their managed pins.
        internal void ReleaseBorrowed(uint text)
        {
            foreach (Slot slot in Slots)
            {
                if (!slot.Pin.IsAllocated) continue;
                if (Native.ReplaceTextMemory(text, slot.Id, null, 0, 0) == 0)
                    throw new InvalidOperationException("Native text memory release failed.");
                slot.Pin.Free();
            }
        }
    }

    private readonly RetainedMemory retained;
    private int registrySlots;
    private bool hasStyledSlot;
    private bool hasViewSlots;

    public TextBuffer() : this(new RetainedMemory()) { }

    private TextBuffer(RetainedMemory retained) :
        base(Create(retained), h => { Native.DestroyText(h); retained.Clear(); Native.DestroySyntaxStyle(retained.Style); })
    {
        this.retained = retained;
    }

    private static uint Create(RetainedMemory retained)
    {
        lock (NativeRuntime.Gate)
        {
            NativeRuntime.EnsureLoaded();
            uint text = Native.CreateText(WidthMethod.Unicode);
            if (text == 0) throw new InvalidOperationException("Native text creation failed.");
            retained.Style = Native.CreateSyntaxStyle();
            if (retained.Style == 0 || Native.TextSyntaxStyle(text, retained.Style) == 0)
            {
                Native.DestroyText(text);
                if (retained.Style != 0) Native.DestroySyntaxStyle(retained.Style);
                throw new InvalidOperationException("Native text style registry creation failed.");
            }
            return text;
        }
    }

    public int ByteSize
    {
        get
        {
            lock (NativeRuntime.Gate)
                return checked((int)Native.TextByteSize(Id));
        }
    }

    /// <summary>Total native display columns, excluding newlines. Not a string or grapheme count.</summary>
    public uint DisplayLength { get { lock (NativeRuntime.Gate) return Native.TextLength(Id); } }
    public uint LineCount { get { lock (NativeRuntime.Gate) return Native.TextLineCount(Id); } }

    /// <summary>Native tab width: clamped to [2,254] and rounded up to an even value.</summary>
    public byte TabWidth
    {
        get { lock (NativeRuntime.Gate) return Native.TextTabWidth(Id); }
        set { lock (NativeRuntime.Gate) Native.TextTabWidth(Id, value); }
    }

    /// <summary>Copies all input bytes, colors and links synchronously into native-owned storage.
    /// Replaces text/highlights and releases retained append memory; views keep their identity.</summary>
    public void SetStyledText(StyledText value)
    {
        ArgumentNullException.ThrowIfNull(value);
        int length = 0;
        foreach (StyledChunk chunk in value.Chunks)
            length = checked(length + TextCoordinates.Utf8.GetByteCount(chunk.Text)
                + TextCoordinates.Utf8.GetByteCount(chunk.Style.Link ?? ""));
        byte[] bytes = new byte[length];
        Color[] colors = new Color[checked(value.Chunks.Count * 2)];
        NativeStyledChunk[] chunks = new NativeStyledChunk[value.Chunks.Count];
        lock (NativeRuntime.Gate)
        {
            _ = Id;
            bool hasContent = value.Chunks.Any(chunk => chunk.Text.Length > 0);
            bool needsSlot = !hasStyledSlot && hasContent;
            if (needsSlot && registrySlots >= 255)
                throw new InvalidOperationException("Native text registry has no slot left for styled text. Create a new text buffer.");
            fixed (byte* data = bytes)
            fixed (Color* color = colors)
            fixed (NativeStyledChunk* native = chunks)
            {
                int offset = 0;
                for (int i = 0; i < chunks.Length; i++)
                {
                    StyledChunk chunk = value.Chunks[i];
                    int textLength = TextCoordinates.Utf8.GetBytes(chunk.Text, bytes.AsSpan(offset));
                    chunks[i].Text = data + offset;
                    chunks[i].Length = (nuint)textLength;
                    offset += textLength;
                    colors[i * 2] = chunk.Style.Foreground.GetValueOrDefault();
                    colors[i * 2 + 1] = chunk.Style.Background.GetValueOrDefault();
                    chunks[i].Foreground = chunk.Style.Foreground.HasValue ? color + i * 2 : null;
                    chunks[i].Background = chunk.Style.Background.HasValue ? color + i * 2 + 1 : null;
                    chunks[i].Attributes = (uint)chunk.Style.Attributes;
                    int linkLength = TextCoordinates.Utf8.GetBytes(chunk.Style.Link ?? "", bytes.AsSpan(offset));
                    chunks[i].Link = linkLength == 0 ? null : data + offset;
                    chunks[i].LinkLength = (nuint)linkLength;
                    offset += linkLength;
                }

                // Never reset the registry: native views retain an ellipsis chunk
                // in it. Clear our rope/references and reuse only our own slots.
                // Native clear allocates empty-rope state, and the native all-empty
                // styled path clears again without reclaiming its arena. Do neither
                // when already empty; highlight clearing is still unconditional.
                if (Native.TextByteSize(Id) != 0) Native.ClearText(Id);
                Native.ClearTextHighlights(Id);
                retained.ReleaseBorrowed(Id);
                if (hasContent) Native.SetStyledText(Id, native, (uint)chunks.Length);
                if (needsSlot) { hasStyledSlot = true; registrySlots++; }
                string expected = value.ToString().Replace("\r\n", "\n").Replace('\r', '\n');
                if (ReadText(Id) != expected) throw new InvalidOperationException("Native styled-text replacement failed.");
            }
        }
    }

    /// <summary>Registers a style in this buffer's exclusively owned registry. IDs are buffer-local,
    /// survive content replacement and cannot outlive this buffer. Links belong on styled chunks.</summary>
    public TextHighlightStyle RegisterStyle(string name, TextStyle style)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (style.Link is not null) throw new ArgumentException("Use styled chunks for hyperlinks.", nameof(style));
        byte[] bytes = TextCoordinates.Utf8.GetBytes("user:" + name);
        Color foreground = style.Foreground.GetValueOrDefault(), background = style.Background.GetValueOrDefault();
        lock (NativeRuntime.Gate)
        {
            _ = Id;
            fixed (byte* p = bytes)
            {
                uint id = Native.RegisterSyntaxStyle(retained.Style, p, (uint)bytes.Length,
                    style.Foreground.HasValue ? &foreground : null, style.Background.HasValue ? &background : null, (uint)style.Attributes);
                if (id == 0) throw new InvalidOperationException("Native style registration failed.");
                return new(this, id);
            }
        }
    }

    /// <summary>Half-open global display-column range EXCLUDING newlines (native highlight convention).
    /// Selection/text-range offsets instead count each newline as one column.</summary>
    public void AddHighlight(uint start, uint end, TextHighlightStyle style, byte priority = 2, ushort reference = 0)
    {
        ArgumentNullException.ThrowIfNull(style);
        if (end < start) throw new ArgumentOutOfRangeException(nameof(end));
        lock (NativeRuntime.Gate)
        {
            _ = Id;
            if (!ReferenceEquals(style.Owner, this)) throw new ArgumentException("Style must be registered on this buffer.", nameof(style));
            NativeHighlight highlight = new() { Start = start, End = end, Style = style.Id, Priority = priority, Reference = reference };
            Native.TextHighlight(Id, &highlight);
        }
    }

    public void RemoveHighlights(ushort reference) { lock (NativeRuntime.Gate) Native.RemoveTextHighlights(Id, reference); }
    public void ClearHighlights() { lock (NativeRuntime.Gate) Native.ClearTextHighlights(Id); }

    /// <summary>Native display-column range, counting newlines as one. Whole graphemes intersecting
    /// the range are returned, including when a boundary falls inside a wide grapheme.</summary>
    public string GetTextRange(uint start, uint end)
    {
        if (end < start) throw new ArgumentOutOfRangeException(nameof(end));
        lock (NativeRuntime.Gate)
        {
            byte[] bytes = new byte[checked((int)Native.TextByteSize(Id))];
            fixed (byte* p = bytes)
                return Encoding.UTF8.GetString(bytes, 0, checked((int)Native.TextRange(Id, start, end, p, (uint)bytes.Length)));
        }
    }

    /// <summary>Maps a native range/selection offset (newlines count as one) to a UTF-16 index
    /// in <see cref="Text"/>. Uses .NET text-element boundaries and native prefix measurements.
    /// Rounds forward through wide clusters/tabs and all zero-width text at the resulting position.</summary>
    public int DisplayOffsetToUtf16(uint offset)
    {
        lock (NativeRuntime.Gate)
        {
            uint total = checked(Native.TextLength(Id) + Native.TextLineCount(Id) - 1);
            if (offset > total) throw new ArgumentOutOfRangeException(nameof(offset));
            string value = ReadText(Id);
            int[] starts = [.. StringInfo.ParseCombiningCharacters(value), value.Length];
            using TextBuffer prefix = new() { TabWidth = TabWidth };
            uint At(int boundary) => MeasurePrefix(prefix, value, starts[boundary], total);
            int low = 0, high = starts.Length - 1;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (At(middle) < offset) low = middle + 1;
                else high = middle;
            }
            uint snapped = At(low);
            high = starts.Length - 1;
            // Several zero-width boundaries can share one display position. Choose
            // the last, including document end for an all-zero-width document.
            while (low < high)
            {
                int middle = low + (high - low + 1) / 2;
                if (At(middle) <= snapped) low = middle;
                else high = middle - 1;
            }
            return starts[low];
        }
    }

    /// <summary>Maps a UTF-16 index in normalized <see cref="Text"/> to a native range/selection
    /// offset. Requires a .NET text-element boundary; all widths come from native prefix measurement.
    /// Zero-width boundaries collapse to the same offset. Runtime/native Unicode segmentation may differ.</summary>
    public uint Utf16ToDisplayOffset(int index)
    {
        lock (NativeRuntime.Gate)
        {
            string value = ReadText(Id);
            _ = TextCoordinates.Utf16ToGrapheme(value, index);
            using TextBuffer prefix = new() { TabWidth = TabWidth };
            return MeasurePrefix(prefix, value, index, checked(Native.TextLength(Id) + Native.TextLineCount(Id) - 1));
        }
    }

    private static uint MeasurePrefix(TextBuffer prefix, string value, int index, uint total)
    {
        if (index == 0) return 0;
        if (index == value.Length) return total;
        prefix.Text = value[..index];
        return checked(prefix.DisplayLength + prefix.LineCount - 1);
    }

    public string Text
    {
        get
        {
            lock (NativeRuntime.Gate)
                return ReadText(Id);
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            StyledText replacement = new(new StyledChunk(value));
            lock (NativeRuntime.Gate)
            {
                _ = Id;
                if (!hasViewSlots && (value.Length == 0 || (!hasStyledSlot && registrySlots >= 255)))
                {
                    // A registry reset is safe only when no view ever retained an
                    // ellipsis entry. Preserve the original no-view append capacity.
                    Native.ResetText(Id);
                    retained.Clear();
                    registrySlots = 0;
                    hasStyledSlot = false;
                }
                // Unlike Clear + Append, native styled replacement reclaims the rope
                // arena. A default-style chunk still uses the buffer's plain defaults.
                SetStyledText(replacement);
            }
        }
    }

    /// <summary>Retains pinned UTF-8 storage until replacement or disposal. The native registry has
    /// 255 shared slots (also used by views and styled text); exhaustion throws, never silently truncates.</summary>
    public void Append(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        byte[] bytes = Encoding.UTF8.GetBytes(text);

        lock (NativeRuntime.Gate)
        {
            _ = Id;
            if (bytes.Length == 0) return;
            RetainedMemory.Slot? slot = retained.Slots.Find(slot => !slot.Pin.IsAllocated);
            retained.Slots.EnsureCapacity(retained.Slots.Count + 1);
            GCHandle pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                if (slot is null)
                {
                    // Finish managed allocation before publishing a borrowed pointer.
                    slot = new(0, pin);
                    ushort id = Native.RegisterTextMemory(Id, (byte*)pin.AddrOfPinnedObject(), (uint)bytes.Length, 0);
                    if (id == ushort.MaxValue) throw new InvalidOperationException("Native text registry is full (255 shared slots). Replace Text to reuse append slots.");
                    slot.Id = (byte)id;
                    retained.Slots.Add(slot);
                    registrySlots++;
                }
                else
                {
                    if (Native.ReplaceTextMemory(Id, slot.Id, (byte*)pin.AddrOfPinnedObject(), (uint)bytes.Length, 0) == 0)
                        throw new InvalidOperationException("Native text memory replacement failed.");
                    slot.Pin = pin;
                }
            }
            catch
            {
                pin.Free();
                throw;
            }

            Native.AppendTextMemory(Id, slot.Id);
        }
    }

    public void SetStyle(Color foreground, Color background, TextAttributes attributes = TextAttributes.None)
    {
        lock (NativeRuntime.Gate)
            ApplyStyle(Id, foreground, background, attributes);
    }

    // Callers hold NativeRuntime.Gate and validate the owning resource before passing its id.
    internal static string ReadText(uint id)
    {
        byte[] bytes = new byte[checked((int)Native.TextByteSize(id))];

        fixed (byte* p = bytes)
            return Encoding.UTF8.GetString(bytes, 0, (int)Native.GetText(id, p, (uint)bytes.Length));
    }

    internal static void ApplyStyle(uint id, Color foreground, Color background, TextAttributes attributes)
    {
        uint attr = (uint)attributes;

        Native.TextForeground(id, &foreground);
        Native.TextBackground(id, &background);
        Native.TextAttributes(id, &attr);
    }

    public TextBufferView CreateView()
    {
        lock (NativeRuntime.Gate)
            return new TextBufferView(this);
    }

    internal void RegisterViewSlot() { registrySlots++; hasViewSlots = true; }
}
