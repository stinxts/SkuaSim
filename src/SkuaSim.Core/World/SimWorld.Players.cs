using Newtonsoft.Json.Linq;
using SkuaSim.Core.Runtime;

namespace SkuaSim.Core.World;

/// <summary>
/// What a character does with the other accounts of the run: go to one of them, the group, and drawing monsters with a packet
/// (facts in docs/ROOM_RULES.md, sections 4 and 7).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Something no source tells for sure decided a result: in the room list with several accounts, else among the synthesized data.</summary>
    private void Assume(string key, string text)
    {
        if (_ctx.Rooms.Several)
            _ctx.Rooms.Assume(key, text);
        else
            Trace.Synthesize(key, text);
    }

    // ---------------------------------------------------------------- goto

    /// <summary>
    /// The client's <c>world.goto</c> (World.as): only alive and out of combat; to a player in the same room it only changes the cell, else it asks the server.
    /// </summary>
    public void Goto(string name)
    {
        name = (name ?? "").Trim().ToLowerInvariant();
        if (name.Length == 0 || !LoggedIn)
            return;
        if (State != 1)
        {
            Trace.Info($"Goto('{name}'): the client goes to nobody while the character fights or is dead.");
            return;
        }
        if (Room?.Listed.FirstOrDefault(p => p != this && Eq(p.Username, name)) is { } near)
        {
            if (!Eq(near.Cell, Cell))
                Jump(near.Cell, near.Pad, autoCorrect: false);
            return;
        }
        RequestGoto(name);
    }

    /// <summary>The packet <c>cmd goto</c>: the server moves the character into the player's room, as a join, or refuses.</summary>
    public void RequestGoto(string name)
    {
        name = (name ?? "").Trim().ToLowerInvariant();
        if (name.Length == 0)
            return;
        AnswerLater("goto", () =>
        {
            if (_ctx.Rooms.FindPlayer(name) is not { } other)
            {
                SendServerString("warning", ServerMessageTexts.PlayerNotFound(name));
                return;
            }
            if (other == this)
                return;
            _ctx.Rooms.Assume("goto", "How long the server takes for a goto was never measured: it takes as long as a join.");
            if (other.Room == Room)
            {
                _ctx.Rooms.Assume("goto-same-room", "A goto packet to a player in the same room moves the character to his cell: the client never sends one, so the server's answer is unknown.");
                Jump(other.Cell, other.Pad, autoCorrect: false);
                return;
            }
            Enter(other.MapName, other.RoomNumber, other.Cell, other.Pad, GotoRefusal(other.MapName));
        });
    }

    private string? GotoRefusal(string map)
    {
        if (PvpMatchRules.For(map) != null)
            return ServerMessageTexts.GotoPvpZone;
        return _ctx.Scenario.World.LockedZoneMaps.Any(m => Eq(m, map)) || JoinRefusal(map) != null ? ServerMessageTexts.GotoLockedZone : null;
    }

    // ---------------------------------------------------------------- aggro by packet

    /// <summary>The packet <c>aggroMon</c>: the monsters it names fight the sender, wherever in the room they stand.</summary>
    public void DrawAggro(IReadOnlyList<int> mapIds)
    {
        var room = Room;
        AnswerLater("aggroMon", () =>
        {
            lock (Sync)
            {
                if (room == null || room != Room || !MapLoaded || !Alive)
                    return;
                foreach (var monster in room.Map.Monsters)
                {
                    if (!monster.Alive || !mapIds.Contains(monster.MapID))
                        continue;
                    if (!Eq(monster.Cell, Cell))
                        Assume("aggro-other-cell", "The packet \"aggroMon\" also draws the monsters it names in other cells: they attack the sender there, and he gets their kills. " +
                                                   "Army scripts rely on it, but no recording shows it.");
                    AddAggro(monster);
                }
            }
        });
    }

    // ---------------------------------------------------------------- the group

    /// <summary>The client's <c>world.partyID</c>, <c>partyOwner</c> and <c>partyMembers</c> (the others, in lower case); -1 and empty without a group.</summary>
    public (int Id, string Owner, IReadOnlyList<string> Members) Party => _ctx.Rooms.PartyOf(this) is { } party
        ? (party.Id, party.Owner.Username, party.Members.Where(m => m != this).Select(m => m.Username.ToLowerInvariant()).ToList())
        : (-1, "", []);

    /// <summary>
    /// A <c>gp</c> packet: <c>pi</c> invite, <c>pa</c>/<c>pd</c> accept/decline (party number), <c>pk</c> kick, <c>pl</c> leave, <c>ps</c> summon, <c>pp</c> promote,
    /// <c>pc</c> disband. A summoned client goes there by itself after its <c>psa</c>, so that one and <c>psd</c> change nothing here.
    /// </summary>
    public void SendPartyPacket(string verb, string? argument) => AnswerLater("gp", () =>
    {
        var rooms = _ctx.Rooms;
        rooms.Assume("party", "Group packets were never recorded: who hears what follows the client's code, and requests that the server would refuse get no answer. " +
                              "A group changes nothing about kills, drops or auras.");
        var party = rooms.PartyOf(this);
        var other = verb is "pi" or "pk" or "ps" or "pp" ? rooms.FindPlayer(argument) : null;
        var member = other != this && party != null && other != null && party.Members.Contains(other);
        switch (verb)
        {
            case "pi" when other != null && other != this && rooms.PartyOf(other) == null && party is not { Members.Count: >= SimParty.MaxMembers }:
                var invitation = rooms.Invite(this, other);
                TellClient(other, new JObject { ["cmd"] = "pi", ["owner"] = invitation.Owner.Username, ["pid"] = invitation.Id });
                break;

            case "pa" when party == null && rooms.TakeInvitation(this, argument) is ({ Members.Count: < SimParty.MaxMembers } joined, _):
                var before = joined.Members.ToList();
                rooms.DropOwnEmpty(this);
                joined.Members.Add(this);
                JObject Joined(params SimWorld[] who) => new() { ["cmd"] = "pa", ["owner"] = joined.Owner.Username, ["pid"] = joined.Id, ["ul"] = new JArray(who.Select(w => w.Username)) };
                foreach (var old in before)
                    TellClient(old, Joined(this));
                TellClient(this, Joined([.. before]));
                break;

            case "pd" when rooms.TakeInvitation(this, argument) is (_, { } from):
                TellClient(from, new JObject { ["cmd"] = "pd", ["unm"] = Username });
                break;

            case "pk" when member && party!.Owner == this:
                LeaveParty(party, other!, "k");
                break;

            case "pl" when party != null:
                LeaveParty(party, this, "l");
                break;

            case "ps" when member:
                // The client moves to the cell when the packet names one, and goes to the player when it does not.
                var summon = new JObject { ["cmd"] = "ps", ["unm"] = Username };
                if (other!.Room == Room)
                    (summon["strF"], summon["strP"]) = (Cell, Pad);
                TellClient(other, summon);
                break;

            case "pp" when member && party!.Owner == this:
                party.Owner = other!;
                foreach (var one in party.Members)
                    TellClient(one, new JObject { ["cmd"] = "pp", ["owner"] = party.Owner.Username });
                break;

            case "pc" when party?.Owner == this:
                Disband(party);
                break;

            case "psa" or "psd":
                break;

            default:
                Trace.Info($"Group packet '{verb}' with '{argument}': nothing to do for it now.");
                break;
        }
    });

    private void LeaveParty(SimParty party, SimWorld who, string how)
    {
        var all = party.Members.ToList();
        party.Members.Remove(who);
        if (party.Owner == who && party.Members.Count > 0)
            party.Owner = party.Members[0];
        foreach (var one in all)
            TellClient(one, new JObject { ["cmd"] = "pr", ["unm"] = who.Username, ["typ"] = how, ["owner"] = party.Owner.Username });
        if (party.Members.Count < 2)
            Disband(party);
    }

    private void Disband(SimParty party)
    {
        _ctx.Rooms.Drop(party);
        foreach (var one in party.Members)
            TellClient(one, new JObject { ["cmd"] = "pc" });
    }

    private void TellClient(SimWorld whom, JObject packet) => whom.Post("room:party", () => whom.SendServerJson(packet, messageForReport: null));
}

/// <summary>A group of up to five characters. Only a list: it changes nothing in a fight.</summary>
internal sealed class SimParty(int id, SimWorld owner)
{
    /// <summary>The client calls a group with four other members full (World.as isPartyFull).</summary>
    public const int MaxMembers = 5;

    public int Id { get; } = id;
    public SimWorld Owner { get; set; } = owner;
    public List<SimWorld> Members { get; } = [owner];
}
