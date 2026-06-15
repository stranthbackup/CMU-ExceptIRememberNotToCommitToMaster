using Robust.Shared.Serialization;

namespace Content.Shared._AU14.Radio;

/// <summary>
/// How much of a radio message gets corrupted, from a few words at Light to
/// barely readable at Heavy.
/// </summary>
[Serializable, NetSerializable]
public enum RadioJamIntensity : byte
{
    None = 0,
    Light = 1,
    Medium = 2,
    Heavy = 3,
}
