namespace InstantPose.Windows;

/// <summary>
/// When the value fields' gesture ends. A Tab from one box of a field to the next, or to the next field, lets go of one box and
/// takes the next, in the same frame or the next and in either order; ending the gesture on the let-go would leave the next box's
/// typing with no gesture to send it. So a let-go only ends the gesture once a whole frame has passed with no box taken, and a
/// Tab goes on with the same gesture: one undo step. Pure, so it is tested without ImGui; the offline tests compile this file.
/// </summary>
internal sealed class FieldRelease
{
    private int letGo = -1;

    /// <summary>A box was let go in ImGui frame <paramref name="frame"/>.</summary>
    public void LetGo(int frame) => letGo = frame;

    /// <summary>A box is taken this frame: a let-go before it doesn't end the gesture.</summary>
    public void Taken() => letGo = -1;

    /// <summary>Whether the gesture ends at the end of frame <paramref name="frame"/>: a box was let go in an earlier frame and none taken since. True once.</summary>
    public bool Ends(int frame)
    {
        if (letGo < 0 || letGo >= frame)
            return false;
        letGo = -1;
        return true;
    }
}
