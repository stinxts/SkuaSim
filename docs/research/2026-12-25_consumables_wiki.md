# Consumable sizes and durations on the AQW Wiki (2026-12-25)

Source: https://aqwwiki.wikidot.com, item pages and their notes (not reader comments). Fetched with `AqwWikiFetcher`
(robots.txt, 3 s spacing, one at a time). 86 requests in total: 50, 10, 15, 7 and 4. The last run got HTTP 503 on
`/potent-revitalize-elixir-ac` and no further request was made.

## Does a second elixir, tonic or potion replace the first?

**Not stated on any page checked**, so the simulator's rule is unchanged (same aura renews, different ones run side by
side, as captured for a tonic with an elixir and a potion). Checked: the item pages below, `/use-items`, `/items`,
`/misc-items`, `/alchemy`, `/alchemy-location`, `/alchemy-mini-game`, `/alchemy-faction`, `/aqw-faq`, `/glossary`,
`/enhancements`, `/spellcraft`, and elixir/tonic pages (`/might-tonic`, `/sage-tonic`, `/fate-tonic`, `/mind-tonic`,
`/brilliance-tonic`, `/body-tonic`, `/mastery-tonic`, `/battle-elixir`, `/destruction-elixir`, `/honor-potion`,
`/potent-honor-potion`, `/felicitous-philtre`). `/potions`, `/elixirs`, `/tonics`, `/consumables`, `/auras`, `/combat`,
`/buffs`, `/action-bar`, `/game-mechanics`, `/combat-mechanics` do not exist (404).

## The items that were not complete (55)

9 complete now, 12 partly known (5 of them were already), 34 without a size. "Partly" counts only when a number has an
effect in the simulator. Cooldowns stated by the wiki agree with the five captured ones that could be compared (Decay 60 s,
Mystify 45 s, Enrage 20 s, Bananach's 16 s, Shriekward 10 s).

| Item | Page | What the page says | Used | Still open |
|---|---|---|---|---|
| Potent Renew Elixir | /potent-renew-elixir | Description only: Use to regenerate health for 10 minutes. | no size | (regenerate, health) |
| Potent Revitalize Elixir | /potent-revitalize-elixir | (no new effect or cooldown line used; see status) | no size | (regenerate, health) |
| Potent Revitalize Elixir | /potent-revitalize-elixir | (no new effect or cooldown line used; see status) | no size | (regenerate, health) |
| Renew Elixir | /renew-elixir | Description only: Used to regenerate health for 5 minutes. | no size | (regenerate, health) |
| Revitalize Elixir | /revitalize-elixir | Description only: Use to regenerate health for 9 minutes. | no size | (regenerate, health) |
| Unstable Divine Elixir | /unstable-divine-elixir | Description only: Use to increase your healing potential by 55% but slightly increase all mana costs for 15 minutes. | no new size | (slightly, increase, mana costs) |
| Blessed Coffee of the Lightguard | /hole-y-cheese | Applies Hole-y Cheese, increasing Strength and Endurance by 40% for 30 seconds. Cooldown lasts 60 seconds. | yes, complete | - |
| Boar's Feet in Salted-Butter Sauce | /water-of-life | Applies Eau de Vie, applying a small HoT and reducing Incoming Damage by 10% for 20 seconds. Cooldown lasts for 60 seconds. | yes, partly | (healing, heal, hot) |
| Bottled Lightning | /scroll-of-chain-lightning | Cooldown lasts 60 seconds. | no size; cooldown | (damage) |
| Breath of Life | /health-potion-1 | Cooldown lasts 60 seconds. | no size; cooldown | (restores, health, damage) |
| Clarity Cordial | /clarity-cordial | Effect lasts 45 seconds. | yes, complete | - |
| Coconut Milk | /coconut-milk | Applies Glug Glug Glug, healing for a small amount. Cooldown lasts 60 seconds. | no size; cooldown | (healing) |
| Cuppycake | /cuppycake | Applies Cuppycake, increasing Haste by 25% and reducing Hit Chance by 50% for 16.5 seconds. Cooldown lasts 60 seconds. | yes, complete | - |
| Dark Potion | /dark-potion | Applies MEAT, increasing damage by 75% for 15 seconds. | yes, complete | - |
| Dragon's Blessing Brew | /dragon-s-blessing-brew | Cooldown lasts 60 seconds. | no new size | (restores, health) |
| Elders' Blood | /elders-blood | Applies Elders' Despair, increasing Damage Over Time boost by 50%, Crit Chance by 50%, and Haste by 25% for 15 seconds. Cooldown lasts 60 seconds. | yes, partly | (damages, damage over time boost) |
| Empty Potion Bottle | /empty-potion-bottle | (no new effect or cooldown line used; see status) | no size | its text gives no size |
| Endurance Draught | /endurance-draught | Effect lasts 45 seconds. Cooldown lasts 60 seconds. | yes, complete | - |
| Essence Potion | /essence-potion | Cooldown lasts .045 seconds. | no size | (restores) |
| Health Potion | /health-potion-1 | Cooldown lasts 60 seconds. | no size; cooldown | (restores, health, damage) |
| Hole-y Cheese | /hole-y-cheese | Applies Hole-y Cheese, increasing Strength and Endurance by 40% for 30 seconds. Cooldown lasts 60 seconds. | yes, complete | - |
| Holy Wasabi | /holy-wasabi | Applies Holy Wasabi, doubling all damage dealt to Undead Kind for 30 seconds. Cooldown lasts 60 seconds. | no size; duration/name; cooldown | (damage) |
| Potent Life Potion | /potent-life-potion | (no new effect or cooldown line used; see status) | no new size | (restores, health) |
| Potent Life Potion | /potent-life-potion | (no new effect or cooldown line used; see status) | no new size | (restores, health) |
| Potent Vigor Potion | /potent-vigor-potion-ac | Description only: Restores a significant amount of health and applies Righteous increasing all healing received by 25% for 15 seconds. | yes, partly | (restores, health) |
| Potion of Inscrutable Mutation | /potion-of-inscrutable-mutation | Applies one of the following auras when consumed: Cooldown lasts 60 seconds. | no size; cooldown | (boosts, haste, crit, evasion, hit, an effect by chance) |
| Potion of Speed | /potion-of-speed | Effect lasts for 15 seconds. Cooldown lasts for 60 seconds. | yes, complete | - |
| Resolve Potion | /resolve-potion | Cooldown lasts 45 seconds. | no size; cooldown | (restores) |
| Shriekward Potion | /shriekward-potion | Applies Shriekward, removing Shriek from the player and preventing Chaos Harpy or Ultra Chaos Harpy from applying Shriek for 4 seconds. Cooldown lasts 10 seconds. | no size; duration/name | (prevent) |
| Sparrow's Blood | /sparrow-s-blood | Applies Sparrow's Flight for 15 seconds. Cooldown lasts 60 seconds. | yes, partly | (heal) |
| Steal Their Breath | /scroll-of-life-steal | Cooldown lasts 60 seconds. | no size; cooldown | (drains) |
| Taro Cake | /taro-cake | Cooldown lasts 60 seconds. | no size; cooldown | (increase, healthy) |
| Trollola Terrine | /cuppycake | Applies Cuppycake, increasing Haste by 25% and reducing Hit Chance by 50% for 16.5 seconds. Cooldown lasts 60 seconds. | yes, partly | (energized) |
| Vigil | /vigil | Applies Vigil to the user for 6 seconds, preventing the debuffs from the following monsters: Cooldown is 20 seconds. | no size; duration/name; cooldown | (prevents) |
| Vigor Potion | /vigor-potion | Cooldown lasts 45 seconds. | no size; cooldown | (restores, health) |
| Viper's Blood | /viper-s-blood | Applies Hasted for 15 seconds. Cooldown lasts 60 seconds. | yes, complete | - |
| Wasabi | /holy-wasabi | Applies Holy Wasabi, doubling all damage dealt to Undead Kind for 30 seconds. Cooldown lasts 60 seconds. | no size; duration/name; cooldown | (damage) |
| Water of Life | /water-of-life | Applies Eau de Vie, applying a small HoT and reducing Incoming Damage by 10% for 20 seconds. Cooldown lasts for 60 seconds. | yes, partly | (heal, hot) |
| Wind at your Back | /potion-of-speed | Effect lasts for 15 seconds. Cooldown lasts for 60 seconds. | yes, complete | - |
| Bananach's Last Will | /bananach-s-last-will | Removes the effects of Eye of the Storm and Endless Blizzard on yourself, while also increasing your Dodge by 6,000% for 3 seconds. Cooldown is 16 seconds. | yes, partly | (protect) |
| Scroll of Chain Lightning | /scroll-of-chain-lightning | Cooldown lasts 60 seconds. | no size; cooldown | (damage) |
| Scroll of Decay | /scroll-of-decay | Cooldown lasts 60 seconds. Deals 40% Hybrid Damage and applies Decay, Cannot Heal to the target, preventing it to heal (except lifesteals) for 10 seconds. | no size | (prevents, healing, damage, heal) |
| Scroll of Enrage | /scroll-of-enrage | Cooldown lasts 20 seconds. Applies Focus to the target, forcing it to attack the user for 6 seconds. Applies Reckless to the target, reducing all outgoing damage by 15% for 10 seconds. | no size | (focus, attack recklessly, lowering, damage, all outgoing damage) |
| Scroll of Ethereal Slumber | /scroll-of-ethereal-slumber | Cooldown lasts 60 seconds. | no new size | (stunned) |
| Scroll of Fire Flare | /scroll-of-fire-flare | Cooldown lasts 45 seconds. | no size; cooldown | (hit, damage) |
| Scroll of Fireball | /scroll-of-fireball-1 | Cooldown lasts 60 seconds. | no size; cooldown | (damage) |
| Scroll of Fireblast | /scroll-of-fireblast | Cooldown lasts 60 seconds. | no size; cooldown | (damage) |
| Scroll of Firebolt | /scroll-of-firebolt | Cooldown lasts 20 seconds. Has a chance to apply Burning to the target, casting a high DoT for 6 seconds. | no size; cooldown | (damage, an effect by chance) |
| Scroll of Life Steal | /scroll-of-life-steal | Cooldown lasts 60 seconds. | no size; cooldown | (drains) |
| Scroll of Mystify | /scroll-of-mystify | Cooldown lasts 45 seconds. Reduces Hit Chance by 50%. | no size | (miss, hit -50 % on the target, which SkuaSim does not apply) |
| Scroll of Plague Flare | /scroll-of-plague-flare | Cooldown lasts 45 seconds. | no size; cooldown | (damage) |
| Scroll of Shadowburn | /scroll-of-shadowburn | Cooldown lasts 60 seconds. Stun lasts 4 seconds. Deals 165% weapon damage. | no size; cooldown | (damage, stun) |
| Scroll of Ssikari's Breath | /scroll-of-ssikari-s-breath | Cooldown lasts 20 seconds. Damage Over Time lasts 10 seconds. Deals 100% spell damage on impact. | no size; cooldown | (damage) |
| Scroll of Underworld | /scroll-of-underworld | Cooldown lasts 45 seconds. | no size; cooldown | (damage) |
| Winds of Fury | /winds-of-fury | Applies Pangs to the target, a moderate DoT that lasts for 12 seconds. Cooldown lasts 60 seconds. | no size; duration/name; cooldown | (damage, increasing) |

## Read with care

- Items of one action share the page: Boar's Feet takes Water of Life, Blessed Coffee takes Hole-y Cheese, Trollola
  Terrine takes Cuppycake (its own text says its effects are reduced over time), Wind at your Back takes Potion of Speed,
  Bottled Lightning takes Chain Lightning, Steal Their Breath takes Life Steal, Wasabi takes Holy Wasabi.
- Potion of Inscrutable Mutation gives one of four auras (+30 % for 45 s) at random: not simulated.
- Damage numbers of scrolls (Shadowburn 165 % weapon damage and 4 s stun at 50 %, Ssikari's 100 % spell damage) have no
  mechanic in the simulator. Target changes other than damage taken (Mystify -50 % hit, Reckless -15 % damage) have none either.
- Essence Potion: "Cooldown lasts .045 seconds." looks like a typo and is not used.
- Potent Vigor Potion: the AC and non-AC pages say the same, so it does not matter which one the item is.
- Not fetched because of the refusal: `/potent-revitalize-elixir-ac` and `-non-ac`, and cooldowns of items whose effect was
  already complete (Mana Potion, Potion of Evasion, the barrier and shield potions, Soul Potion).
