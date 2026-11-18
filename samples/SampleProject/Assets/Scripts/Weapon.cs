// A data asset: values kept in .asset files instead of on an object in a scene.
// Make one in the Project panel with New Data Asset > Weapon, then fill it in in the Inspector.

public class Weapon : DataAsset
{
    public string title = "Sword";

    [Header("Fighting")]
    [Range(0, 360)] [Tooltip("Degrees per second the Armed script turns its object")]
    public float damage = 90;
    [Min(0.1f)] public float cooldown = 0.5f;

    [Space]
    [Multiline(3)] public string description = "";
}
