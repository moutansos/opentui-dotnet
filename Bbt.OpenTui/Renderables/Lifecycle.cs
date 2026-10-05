namespace Bbt.OpenTui.Renderables;

/// <summary>Why a renderable became attached to, or detached from, the context root.</summary>
public enum AttachmentReason
{
    /// <summary>Inserted into an ancestor that is already attached to the context root.</summary>
    Inserted,
    /// <summary>Moved between parents while remaining attached to the context root.</summary>
    Reparented,
    /// <summary>A detached ancestor was attached, carrying this node with it.</summary>
    AncestorAttached,
    /// <summary>The node became effectively visible because it or an ancestor was shown.</summary>
    Shown,
    /// <summary>Removed from an attached ancestor without disposal.</summary>
    Removed,
    /// <summary>Moved out of the attached tree into a detached parent.</summary>
    ReparentedAway,
    /// <summary>An attached ancestor was detached, carrying this node with it.</summary>
    AncestorDetached,
    /// <summary>The node stopped being effectively visible because it or an ancestor was hidden.</summary>
    Hidden,
    /// <summary>Detached as part of disposing the node.</summary>
    Disposed
}

/// <summary>Attachment transition delivered after the tree mutation, before the next layout pass.</summary>
public sealed class AttachmentChangedEventArgs : EventArgs
{
    internal AttachmentChangedEventArgs(Renderable node, Renderable? previousParent, Renderable? parent,
        AttachmentReason reason, bool effectivelyVisible)
    {
        Node = node;
        PreviousParent = previousParent;
        Parent = parent;
        Reason = reason;
        IsEffectivelyVisible = effectivelyVisible;
    }

    /// <summary>The node whose attachment changed. May already be disposed when <see cref="Reason"/> is <see cref="AttachmentReason.Disposed"/>.</summary>
    public Renderable Node { get; }
    /// <summary>The parent before the mutation, or null when the node was detached.</summary>
    public Renderable? PreviousParent { get; }
    /// <summary>The parent after the mutation, or null when the node is detached or disposed.</summary>
    public Renderable? Parent { get; }
    public AttachmentReason Reason { get; }
    /// <summary>True when the node reaches the context root after the mutation. Hiding does not detach it.</summary>
    public bool IsAttached => Reason is not (
        AttachmentReason.Removed or AttachmentReason.ReparentedAway or AttachmentReason.AncestorDetached or AttachmentReason.Disposed);
    /// <summary>True when the node is attached and visible through every ancestor after the mutation.
    /// A hidden node that is reparented inside the tree remains attached but not effectively visible.</summary>
    public bool IsEffectivelyVisible { get; }
}

/// <summary>Computed border-box geometry in absolute terminal cells, delivered during the geometry phase.</summary>
public sealed class GeometryChangedEventArgs : EventArgs
{
    internal GeometryChangedEventArgs(Renderable node, CellRect previous, CellRect bounds)
    {
        Node = node;
        Previous = previous;
        Bounds = bounds;
    }

    public Renderable Node { get; }
    /// <summary>The border box before this synchronization. Default when the node had no computed bounds.</summary>
    public CellRect Previous { get; }
    /// <summary>The border box after this synchronization. Default when the node left the layout.</summary>
    public CellRect Bounds { get; }
    public bool SizeChanged => Previous.Width != Bounds.Width || Previous.Height != Bounds.Height;
    public bool PositionChanged => Previous.X != Bounds.X || Previous.Y != Bounds.Y;
}
