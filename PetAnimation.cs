namespace HuTaoDesktopPet;

internal sealed record PetAnimation(
    string Id,
    int Row,
    int[] Durations,
    bool Loop = false)
{
    public int FrameCount => Durations.Length;
    public int TotalDuration => Durations.Sum();
}

internal static class PetAnimations
{
    public static readonly IReadOnlyDictionary<string, PetAnimation> All =
        new Dictionary<string, PetAnimation>(StringComparer.OrdinalIgnoreCase)
        {
            ["idle"] = new("idle", 0, [280, 110, 110, 140, 140, 320], true),
            ["running-right"] = new("running-right", 1, [120, 120, 120, 120, 120, 120, 120, 220], true),
            ["running-left"] = new("running-left", 2, [120, 120, 120, 120, 120, 120, 120, 220], true),
            ["waving"] = new("waving", 3, [140, 140, 140, 280]),
            ["jumping"] = new("jumping", 4, [140, 140, 140, 140, 280]),
            ["failed"] = new("failed", 5, [140, 140, 140, 140, 140, 140, 140, 240]),
            ["waiting"] = new("waiting", 6, [150, 150, 150, 150, 150, 260], true),
            ["running"] = new("running", 7, [120, 120, 120, 120, 120, 220], true),
            ["review"] = new("review", 8, [150, 150, 150, 150, 150, 280], true),
        };
}
