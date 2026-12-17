namespace SkuaSim.Collector.Models;

/// <summary>Game data of the general protocol (<see cref="GameDatabase.General"/>): nothing here belongs to a character.</summary>
public sealed class CapturedGeneralData
{
    /// <summary>Hair shops by ID ("loadHairShop").</summary>
    public Dictionary<int, CapturedHairShop> HairShops { get; set; } = new();

    /// <summary>NPCs that have a friendship level ("friendshipStats"), by name. The character's hearts and gifts are not read.</summary>
    public Dictionary<string, CapturedNpcFriend> NpcFriends { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What the AQW Team attaches to letters ("mailList"/"mailNew"), keyed "{type}:{itemId}:{quantity}". No text, sender,
    /// letter ID, nor how many letters there were.
    /// </summary>
    public Dictionary<string, CapturedMailAttachment> MailAttachments { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Map → signal → numbers: the string packets a map's script receives ("gsupdate", "gtc:Enter,Spawn").</summary>
    public Dictionary<string, Dictionary<string, CapturedMapSignal>> MapSignals { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>1.15.0: the ping of whoever collected this file, over all skill uses; null in older data.</summary>
    public CapturedPing? Ping { get; set; }

    [Newtonsoft.Json.JsonIgnore]
    public bool HasData => HairShops.Count > 0 || NpcFriends.Count > 0 || MailAttachments.Count > 0 || MapSignals.Count > 0 || Ping is { IsEmpty: false };
}

public sealed class CapturedHairShop
{
    public int ID { get; set; }
    public Dictionary<int, CapturedHair> Hairs { get; set; } = new();
    public HashSet<string> Maps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTime LastSeenUtc { get; set; }
}

public sealed class CapturedHair
{
    public int ID { get; set; }
    public string Name { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Gender { get; set; } = string.Empty;
}

public sealed class CapturedNpcFriend
{
    public string Name { get; set; } = string.Empty;

    /// <summary>As the client shows it ("strLocation").</summary>
    public string Location { get; set; } = string.Empty;

    public DateTime LastSeenUtc { get; set; }
}

public sealed class CapturedMailAttachment
{
    /// <summary>"item", "gold", "ac", "xp", "rep" or "cp" (client class MailHub).</summary>
    public string Type { get; set; } = string.Empty;

    public int ItemID { get; set; }
    public int Quantity { get; set; }
    public DateTime FirstSeenUtc { get; set; }
}

public sealed class CapturedMapSignal
{
    public long Count { get; set; }

    /// <summary>Range of the number sent with it (gsupdate: the map's kill count); null when it has none.</summary>
    public int? Min { get; set; }

    public int? Max { get; set; }
}
