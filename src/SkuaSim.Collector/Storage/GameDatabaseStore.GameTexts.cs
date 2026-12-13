using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Storage;

public sealed partial class GameDatabaseStore
{
    /// <summary>
    /// Masks the player names the collector knows in a game text (text, monster name → masked text). Older collectors
    /// stored boss messages as they came, so each flush runs it over the stored ones too.
    /// </summary>
    public Func<string, string, string>? GameTextMask { get; set; }

    private void MaskStoredGameTexts(GameDatabase db)
    {
        if (GameTextMask is not { } mask)
            return;
        foreach (var monster in db.Monsters.Values)
        {
            foreach (var (text, count) in monster.SpecialMessages.ToList())
            {
                var masked = mask(text, monster.Name);
                if (masked == text)
                    continue;
                monster.SpecialMessages.Remove(text);
                monster.SpecialMessages[masked] = monster.SpecialMessages.GetValueOrDefault(masked) + count;
            }
            foreach (var (key, skill) in monster.SkillEvents.Where(p => !string.IsNullOrEmpty(p.Value.Message)).ToList())
            {
                var masked = mask(skill.Message, monster.Name);
                if (masked == skill.Message)
                    continue;
                monster.SkillEvents.Remove(key);
                skill.Key = key.Replace(skill.Message, masked, StringComparison.OrdinalIgnoreCase);
                skill.Message = masked;
                MergeMonsterSkillEvents(monster.SkillEvents, new() { [skill.Key] = skill });
            }
        }
    }
}
