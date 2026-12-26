# Mod.Call integration guide

Moonlit Neighbors classifies unknown modded enemies conservatively as
`AmbientOnly` by default, so other mods work alongside it with zero
integration code and no hard dependency (`modReferences`). When you want
your enemies to participate in squad steering, morale fleeing, or a
specific biome faction—or to opt a custom-AI enemy out completely—use
`Mod.Call`.

## Quick start

Most mods need no integration. Unknown enemies retain the conservative
ambient fallback. For optional integration, put this inside your existing
`ModSystem.PostSetupContent()` (replace `ExampleEnemy` with your NPC):

```csharp
if (ModLoader.TryGetMod("MoonlitNeighbors", out var moonlit) &&
    moonlit.Call("Version") is string version && version == "1")
{
    moonlit.Call("RegisterEnemy", ModContent.NPCType<ExampleEnemy>(),
        "Fly", "Contact", "Steerable");
}
```

For custom AI that must remain untouched, use
`moonlit.Call("OptOut", npcType)` instead, inside the same guard.
Faction registration is optional. Do not add a hard dependency.
Registration describes capabilities, not behavior scripts; native
instance safety restrictions still win.

## Contract

The public entry point is `MoonlitNeighbors.Call(params object[] args)` in
[`MoonlitNeighbors.cs`](../MoonlitNeighbors.cs), which delegates directly
to `ModCallApi.HandleCall(object[] args)` in
[`Common/Features/ModCallApi.cs`](../Common/Features/ModCallApi.cs).
Calls never throw across the mod boundary; unknown verbs return `null`,
and invalid registration arguments return `false`.

## Complete standalone example

Drop this file into a mod with no `modReferences` entry for
`MoonlitNeighbors` and no bundled assets (the stub `ModNPC` classes
borrow vanilla textures):

```csharp
using Terraria.ID;
using Terraria.ModLoader;

namespace ExampleMod.Common.Systems
{
	// Optional integration: safe when MoonlitNeighbors is absent,
	// mismatched in API version, or reloaded.
	public class MoonlitNeighborsCompatSystem : ModSystem
	{
		public override void PostSetupContent()
		{
			// 1. Optional discovery (no hard dependency).
			if (!ModLoader.TryGetMod("MoonlitNeighbors", out Mod moonlit))
				return;

			// 2. Version check before calling registration verbs.
			if (moonlit.Call("Version") is not string apiVersion || apiVersion != "1")
				return;

			int skirmisherType = ModContent.NPCType<ExampleSkirmisher>();
			int constructType = ModContent.NPCType<ExampleConstruct>();

			// 3. RegisterEnemy: movement, attack, handling [, bool humanoid].
			moonlit.Call("RegisterEnemy", skirmisherType,
				"Ground", "Ranged", "MayFlee", true);

			// 4. RegisterFaction: biome/evil faction name.
			moonlit.Call("RegisterFaction", skirmisherType, "Jungle");

			// 5. OptOut: leave this NPC type completely hands-off (Exempt).
			moonlit.Call("OptOut", constructType);
		}
	}

	public class ExampleSkirmisher : ModNPC
	{
		public override string Texture => $"Terraria/Images/NPC_{NPCID.SkeletonArcher}";

		public override void SetDefaults()
		{
			NPC.width = 18;
			NPC.height = 40;
			NPC.lifeMax = 120;
			NPC.damage = 24;
			NPC.aiStyle = 3;
		}
	}

	public class ExampleConstruct : ModNPC
	{
		public override string Texture => $"Terraria/Images/NPC_{NPCID.GraniteGolem}";

		public override void SetDefaults()
		{
			NPC.width = 28;
			NPC.height = 44;
			NPC.lifeMax = 200;
			NPC.damage = 30;
			NPC.aiStyle = 3;
		}
	}
}
```

## Available calls

Verb names (first argument, `string`) and enum string arguments are
case-insensitive.

| Call | Arguments | Return | Notes |
| --- | --- | --- | --- |
| `"Version"` | none | `string` (`"1"`) | Check before registering. |
| `"RegisterEnemy"` | `int npcType`, `string movement`, `string attack`, `string handling` `[, bool humanoid]` | `bool` | `movement`: `Ground`, `Fly`, `Swim`, `Burrow`, `Stationary`. `attack`: `Contact`, `Ranged`, `Caster`, `Summoner`, `Passive`. `handling`: `AmbientOnly`, `Steerable`, `MayFlee`, `Exempt`. `humanoid` defaults to `false`. |
| `"RegisterFaction"` | `int npcType`, `string faction` | `bool` | `faction`: `Wilds`, `Corruption`, `Crimson`, `Jungle`, `Snow`, `Desert`, `Ocean`, `Underworld`, `Hallow`, `Dungeon`. |
| `"OptOut"` | `int npcType` | `bool` | Forces `Handling.Exempt` regardless of `RegisterEnemy` order. |
| `"PhaseYieldV1"` | `ModNPC actor`, `int ticks` | `bool` | Scripted-phase suspension for one registered live instance (see above): 1–600 ticks, `0` releases early, a second request only extends. Server/singleplayer only; stale instance or unsupported duration returns `false`. |
| `"GetFaction"` | `int npcType` | `string` | Effective faction name for `npcType` (`"Wilds"` if unregistered and unmapped). |
| `"GetStanding"` | `string faction`, `string playerName` | `float[]` | `{ grudge, truceProgress, fear }`, or `null` on bad args. |
| `"AddAttention"` | `float amount` | `bool` | Server/singleplayer only. Clamped to `[-5, 5]`, NaN/Infinity rejected, 60-tick global rate limit. |
| `"ApplyPreset"` | `string preset` | `bool` | Server/singleplayer only. Applies a `MoonlitNeighborsPreset`. |

## Scripted phases on a registered enemy

Register the enemy type first (`RegisterEnemy`, below); only a
registered live instance can yield, so unknown content stays on the
conservative ambient fallback. From that live ModNPC on the server or
in single player, call once when the scripted phase starts. Pass the
instance itself, not its type ID.

```cs
if (ModLoader.TryGetMod("MoonlitNeighbors", out var moonlit))
{
    bool accepted = moonlit.Call("PhaseYieldV1", this, 90) is true;
}
```

The duration is 1–600 simulation ticks. Another request extends the
deadline only if it ends later. Pass 0 to release early. A successful
request discards pending steering. Perception, morale, hunger, hearing
and scent decisions for that instance also pause, so nothing recorded
mid-phase steers the resume. The next normal decision uses current
eligibility, including Vanilla and permanent OptOut. A sibling of the
same type keeps its own behavior. No registration or state is saved by
this call. A stale instance, client request or unsupported duration
returns false. Older versions may return null for the unknown verb.
This is a cooperative API. Instance checks do not authenticate the caller.

## Why non-humanoid `MayFlee` is downgraded

`Handling.MayFlee` allows morale breaks and retreating behaviour. In
Moonlit Neighbors, fleeing is restricted to humanoid-bodied enemies so
non-humanoid creatures (slimes, beasts, flyers without a humanoid body
plan) do not unexpectedly run away.

In `ModCallApi.RegisterEnemy`, if `handling == Handling.MayFlee` and
`humanoid` is `false` (or omitted, since the 6th argument defaults to
`false`), the registration is still accepted and returns `true`, but
`Handling` is downgraded to `Handling.Steerable`.

## Why instance restrictions still win

`RegisterEnemy` only sets the type-intrinsic base traits in
[`TraitClassifier`](../Common/NPCs/TraitClassifier.cs). On every call
to `TraitClassifier.Classify(NPC npc)`, Moonlit Neighbors copies the
cached type traits and reapplies live instance checks:

1. **`OptOut` always wins.** Any type in `OptedOutTypes` resolves to
   `Handling.Exempt`, whether `OptOut` was called before or after
   `RegisterEnemy`.
2. **Boss, friendly, town, and critter flags force `Exempt`.** If
   `npc.boss`, `npc.friendly`, `npc.townNPC`, or `npc.catchItem != 0`
   is true on the instance, `Classify` sets `Handling.Exempt`. A mod
   cannot register a boss or friendly NPC into steering or fleeing.
3. **Segments and event enemies force `AmbientOnly`.** Multi-segment
   worms (`npc.realLife >= 0`, `npc.aiStyle == 6`, or `WormHeadTypes`)
   and invasion/event enemies (`EventTypes`) are downgraded per instance
   to `Handling.AmbientOnly` so steering or fleeing cannot break worm
   bodies or stall event progress.
4. **`EnemyTraits.NeverFlees`** returns `true` whenever `Handling` is
   `Exempt` or `AmbientOnly`, or when `IsBoss`, `IsEventEnemy`, or
   `IsSegment` is set.

Because these restrictions are applied to the returned copy per instance,
a temporary boss or segmented instance never permanently overwrites the
cached base traits of normal instances of the same type.

## Reload lifecycle

`MoonlitNeighbors.Load()` and `MoonlitNeighbors.Unload()` clear both
`TraitClassifier` (`ResetContent()`) and `ModCallApi` faction overrides
(`ModCallApi.ResetContent()`). Re-running your calls in
`ModSystem.PostSetupContent()` ensures registrations stay in sync with
reassigned NPC type IDs after a mod reload.

## Verification

In-engine assertions against the real `MoonlitNeighbors.Call` entry
point live in `RunModCallFixtures` in
[`Common/Debug/TestHarness.cs`](../Common/Debug/TestHarness.cs)
(`HYSTEST_MODCALL=1`, also chained from the policy fixture run). The
fixture runs the example's registration sequence with fake type ids
(no real registration is touched), captures the returned values and
effective classification for valid and rejected registrations, and
exercises the absent-dependency and wrong-version guards plus
idempotent re-registration as on reload. Building the exact snippet
above in an isolated fixture mod, a full unload/reload cycle, and the
dedicated-server fixture run still require an installed tModLoader
environment; public CI runs static lexical, localization, and
formatting checks only.
