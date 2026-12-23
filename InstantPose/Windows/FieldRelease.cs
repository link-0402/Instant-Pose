namespace InstantPose.Windows;

/// <summary>
/// When the value fields' gesture ends. A Tab from one box of a field to the next, or to the next field, lets go of one box and
/// takes the next, in the same frame or the next and in either order; ending the gesture on the let-go would leave the next box's
/// typing with no gesture to send it. So a let-go only ends the gesture once a whole frame has passed with no box taken, and a
/// Tab goes on with the same gesture: one undo step. ImGui never says that a box was let go when it isn't drawn in that frame (a
/// click on the map clears the selection before the fields are reached), so a gesture the boxes began also ends in the first frame
/// that neither holds a box nor waits on a let-go. A click from one box into another ends the gesture at once; one drawn above the box let go
/// was taken before that, so it begins its own a frame later (<see cref="Begins"/>). Pure, so it is tested without ImGui; the offline tests
/// compile this file.
/// </summary>
internal sealed class FieldRelease
{
    private int letGo = -1;
    private bool began, taken, waiting;

    /// <summary>A box taken began the gesture.</summary>
    public void Began() => began = true;

    /// <summary>A box was let go in ImGui frame <paramref name="frame"/>.</summary>
    public void LetGo(int frame) => letGo = frame;

    /// <summary>A click elsewhere let a box go and ended the gesture: a box already taken this frame was drawn above it.</summary>
    public void Clicked() => waiting = taken;

    /// <summary>Whether a box held this frame begins a gesture: <paramref name="activated"/> just now, or taken by the click that ended the last one. Asked before <see cref="Taken"/>.</summary>
    public bool Begins(bool activated)
    {
        var begins = activated || waiting;
        waiting = false;
        return begins;
    }

    /// <summary>A box is taken this frame: a let-go before it doesn't end the gesture.</summary>
    public void Taken()
    {
        letGo = -1;
        taken = true;
    }

    /// <summary>
    /// Asked once at the end of each frame: whether the gesture ends in <paramref name="frame"/>. A box was let go in an earlier frame and none
    /// taken since, or the gesture began here and no box was taken this frame. True once.
    /// </summary>
    public bool Ends(int frame)
    {
        var held = taken;
        taken = false;
        if (letGo < 0 ? held || !began : letGo >= frame)
            return false;
        letGo = -1;
        began = false;
        return true;
    }
}
