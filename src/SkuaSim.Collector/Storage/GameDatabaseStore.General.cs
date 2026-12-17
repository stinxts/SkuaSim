using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Storage;

public sealed partial class GameDatabaseStore
{
    private static void MergeGeneral(GameDatabase targetDb, GameDatabase sourceDb)
    {
        var target = targetDb.General ??= new CapturedGeneralData();
        if (sourceDb.General is not { } source)
            return;

        target.Ping = CapturedPing.Merge(target.Ping, source.Ping);
        foreach (var (id, src) in source.HairShops)
        {
            if (!target.HairShops.TryGetValue(id, out var dst))
                target.HairShops[id] = dst = new CapturedHairShop { ID = id };
            foreach (var (hairId, hair) in src.Hairs)
                dst.Hairs[hairId] = new CapturedHair { ID = hair.ID, Name = hair.Name, FileName = hair.FileName, Gender = hair.Gender };
            dst.Maps.UnionWith(src.Maps);
            if (src.LastSeenUtc > dst.LastSeenUtc)
                dst.LastSeenUtc = src.LastSeenUtc;
        }

        foreach (var (name, src) in source.NpcFriends)
            if (!target.NpcFriends.TryGetValue(name, out var dst) || src.LastSeenUtc >= dst.LastSeenUtc)
                target.NpcFriends[name] = new CapturedNpcFriend { Name = src.Name, Location = src.Location, LastSeenUtc = src.LastSeenUtc };

        foreach (var (key, src) in source.MailAttachments)
            if (!target.MailAttachments.TryGetValue(key, out var dst) || src.FirstSeenUtc < dst.FirstSeenUtc)
                target.MailAttachments[key] = new CapturedMailAttachment { Type = src.Type, ItemID = src.ItemID, Quantity = src.Quantity, FirstSeenUtc = src.FirstSeenUtc };

        foreach (var (map, signals) in source.MapSignals)
        {
            if (!target.MapSignals.TryGetValue(map, out var dstSignals))
                target.MapSignals[map] = dstSignals = new Dictionary<string, CapturedMapSignal>(StringComparer.Ordinal);
            foreach (var (name, src) in signals)
            {
                if (!dstSignals.TryGetValue(name, out var dst))
                    dstSignals[name] = dst = new CapturedMapSignal();
                dst.Count += src.Count;
                dst.Min = dst.Min is { } min && src.Min is { } srcMin ? Math.Min(min, srcMin) : dst.Min ?? src.Min;
                dst.Max = dst.Max is { } max && src.Max is { } srcMax ? Math.Max(max, srcMax) : dst.Max ?? src.Max;
            }
        }
    }
}
