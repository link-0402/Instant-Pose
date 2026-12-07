namespace InstantPose.Resize;

internal readonly record struct NativeAddonIdentity(ushort Id, nint Address, string Name, int Generation)
{
    public bool Matches(ushort id, nint address, string name, int generation)
        => Id == id && Address == address && Name == name && Generation == generation;
}
