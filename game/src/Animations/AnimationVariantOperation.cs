using Godot;

namespace AlleyCat.Animations;

/// <summary>A single explicit change to the inherited entries (ANIM-003 TR7).</summary>
[GlobalClass]
public partial class AnimationVariantOperation : Resource
{
    /// <summary>The supported operations.</summary>
    public enum Action
    {
        /// <summary>Append a project's entries, optionally filtered by category and id; every key must be absent.</summary>
        Add,
        /// <summary>Remove an inherited key.</summary>
        Remove,
        /// <summary>Remove an inherited key and append the entry with that key from a project.</summary>
        Replace
    }

    /// <summary>The operation to perform.</summary>
    [Export]
    public Action Kind
    {
        get; set;
    }

    /// <summary>Canonical <c>res://</c> path of the animation project for an add or replace; empty on remove.</summary>
    [Export(PropertyHint.File, "*.blend")]
    public string Project { get; set; } = string.Empty;

    /// <summary>Category filter of an add, or the category of the key a remove or replace names.</summary>
    [Export(PropertyHint.Enum, ",idle,locomotion")]
    public string Category { get; set; } = string.Empty;

    /// <summary>Id filter of an add, or the id of the key a remove or replace names.</summary>
    [Export]
    public string EntryID { get; set; } = string.Empty;
}
