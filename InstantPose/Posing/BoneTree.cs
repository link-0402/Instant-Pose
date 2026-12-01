namespace InstantPose.Posing;

/// <summary>
/// The bone tree as the posing window and the overlay show it: hidden bones (partial roots, <see cref="Bone.IsHidden"/>)
/// are left out and their children shown in their place, so a face's bones sit under the body's head. The selection
/// groups (a bone with everything below it, its siblings, its descendants) and the click rules follow that tree. Pure, so
/// the rules are tested without ImGui; the offline tests compile this file.
/// </summary>
internal static class BoneTree
{
    /// <summary>The nearest bone above <paramref name="bone"/> that isn't hidden, across partials; null for a top bone.</summary>
    public static Bone? VisibleParent(Bone bone)
    {
        for (var parent = bone.Parent; parent != null; parent = parent.Parent)
            if (!parent.IsHidden)
                return parent;
        return null;
    }

    /// <summary>The bones shown under <paramref name="bone"/>: its children, a hidden one replaced by the ones shown under it.</summary>
    public static void VisibleChildren(Bone bone, List<Bone> into)
    {
        foreach (var child in bone.Children)
        {
            if (child.IsHidden)
                VisibleChildren(child, into);
            else
                into.Add(child);
        }
    }

    /// <summary>The top of the shown tree: the roots hung on nothing, a hidden one replaced by the ones shown under it.</summary>
    public static List<Bone> VisibleRoots(Skeleton skeleton)
    {
        var roots = new List<Bone>();
        foreach (var partial in skeleton.Partials)
        {
            if (partial == null)
                continue;
            foreach (var root in partial.RootBones)
            {
                if (root.Parent != null)
                    continue;
                if (root.IsHidden)
                    VisibleChildren(root, roots);
                else
                    roots.Add(root);
            }
        }
        return roots;
    }

    /// <summary>Every shown bone below <paramref name="bone"/>, each before the bones below it.</summary>
    public static List<string> Descendants(Bone bone)
    {
        var names = new List<string>();
        AddBelow(bone, names);
        return names;
    }

    /// <summary><paramref name="bone"/> and every shown bone below it (Instant Edit's Shift-click).</summary>
    public static List<string> Subtree(Bone bone)
    {
        var names = new List<string> { bone.Name };
        AddBelow(bone, names);
        return names;
    }

    /// <summary>The shown bones under <paramref name="bone"/>'s shown parent, the bone itself among them.</summary>
    public static List<string> Siblings(Skeleton skeleton, Bone bone)
    {
        List<Bone> row;
        if (VisibleParent(bone) is { } parent)
        {
            row = [];
            VisibleChildren(parent, row);
        }
        else
            row = VisibleRoots(skeleton);
        return row.ConvertAll(sibling => sibling.Name);
    }

    /// <summary>Whether <paramref name="bone"/> sits below <paramref name="ancestor"/>, across partials.</summary>
    public static bool IsBelow(Bone bone, Bone? ancestor)
    {
        if (ancestor == null)
            return false;
        for (var parent = bone.Parent; parent != null; parent = parent.Parent)
            if (parent == ancestor)
                return true;
        return false;
    }

    /// <summary>
    /// A click on <paramref name="bone"/> in the list or on the character, Instant Edit's rules (<c>BonePosing.ClickBone</c>):
    /// alone it selects only the bone, Ctrl adds or removes it, Shift selects it with every bone below it (Ctrl+Shift adds them).
    /// </summary>
    public static void Click(PoseSelection selection, Bone bone, bool ctrl, bool shift)
    {
        if (shift)
            selection.Set(Subtree(bone), ctrl, bone.Name);
        else
            selection.Click(bone.Name, ctrl);
    }

    private static void AddBelow(Bone bone, List<string> names)
    {
        foreach (var child in bone.Children)
        {
            if (!child.IsHidden)
                names.Add(child.Name);
            AddBelow(child, names);
        }
    }
}
