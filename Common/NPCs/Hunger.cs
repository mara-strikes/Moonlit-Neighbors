using System;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Ledger;
using MoonlitNeighbors.Common.Systems;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.NPCs
{
	// Ecology track: hunger and satiation on a spawned creature (#136).
	//
	// Every eligible creature carries a simple hunger state from the
	// moment it spawns: it starts neither starving nor stuffed
	// (0.55), hunger rises slowly while it is alive and unengaged,
	// feeding on a nearby kill drops it, and prolonged hunger makes
	// the creature read its surroundings through its stomach:
	// food scent is followed more strongly, and a satiated creature
	// is calmer about food than a starving one. Nothing here changes
	// damage, health, drops, or spawn counts. Hunger is a need
	// signal consumed by the scent layer (Scent Think multiplies
	// food pull by HungerResponse), never an order of its own.
	//
	// Rules, matching the rest of the ecology layers:
	//  - Bosses, event enemies, segments, town NPCs, critters and
	//    friendlies are exempt: they do not get a hunger state that
	//    does anything. Unknown modded enemies (AmbientOnly) get a
	//    capped, weather-grade version, same safe fallback as
	//    affinities and scent.
	//  - Calm level, the EcologyEnabled kill switch, or
	//    EcologyStrength 0 means hunger stays at its spawn value and
	//    nothing reads it. Off leaves the core game untouched.
	//  - Orders outrank appetite: fleeing, scouting, leading and
	//    raid creatures do not feed in the open. The scent think
	//    already yields to those orders; hunger only bends the
	//    food term, it never issues a steer.
	//  - AFK farms: a creature near an idle player does not get
	//    hungrier from standing around (MoraleSystem idle gate, the
	//    same farm-friendly rule as everywhere else).
	//  - Perf contract: one staggered think per creature every 30
	//    ticks, phase offset from scent (30 ticks, *11) and
	//    affinities (15 ticks, *7). No allocations, no scans:
	//    feeding is fed in by events (a kill near the creature
	//    calls NoteFed), not discovered by searching.
	public enum HungerState
	{
		Content, // fed enough: food is background noise
		Hungry,  // could eat: food scent pulls noticeably harder
		Starving // long unfed: food scent is the loudest thing around
	}

	public static class Hunger
	{
		// 0 = just fed / full, 1 = starving. Pure functions of the
		// numbers below, so the rig fixtures can pin the curve
		// without a live world.
		public const float SpawnHunger = 0.55f;
		public const float HungryAt = 0.6f;
		public const float StarvingAt = 0.85f;

		// Rise per tick while alive, unengaged and unfed. At 60
		// ticks per second a fresh spawn crosses into Hungry in
		// about a minute of wandering and into Starving after
		// roughly five minutes unfed. Slow on purpose: hunger is
		// an ecology drift, not a timer on the fight.
		public const float RisePerTick = 0.00003f;

		// A fed creature falls at 50x the rise rate while it is
		// digesting (RecentFeedTicks after a sighting of food).
		public const float DigestPerTick = RisePerTick * 50f;
		public const int RecentFeedTicks = 60 * 20;

		// How much a good feed drops hunger at once (a kill eaten
		// on the spot). Several kills to greedy fully satiate.
		public const float FeedDrop = 0.3f;

		public static HungerState StateFor(float hunger)
		{
			if (hunger >= StarvingAt)
				return HungerState.Starving;
			if (hunger >= HungryAt)
				return HungerState.Hungry;
			return HungerState.Content;
		}

		// Multiplier the scent think applies to the Food term of a
		// creature profile. Content: food reads at plain strength.
		// Hungry: clearly stronger. Starving: strongest, but still
		// capped so a starving slime does not out-pull a raid.
		private static readonly float[] StateMultiplier =
			{ 1f, 1.6f, 2.4f };

		// Same curve for any hunger value, clamped to the bands.
		public static float HungerMultiplier(float hunger)
		{
			float h = MathHelper.Clamp(hunger, 0f, 1f);
			if (h >= StarvingAt)
				return StateMultiplier[(int)HungerState.Starving];
			if (h >= HungryAt)
				return StateMultiplier[(int)HungerState.Hungry];
			// Content band: blend a little so the response feels
			// continuous as the creature gets hungrier, from 0.8
			// freshly fed to 1.0 at the Hungry edge.
			return MathHelper.Lerp(0.8f, 1f, h / HungryAt);
		}

		// Advance one think step. Pure arithmetic: the GlobalNPC
		// supplies the ticks and the engaged flag.
		public static float Advance(float hunger, int ticks,
			bool engagedOrFed) => Advance(hunger, ticks, engagedOrFed, 1f);

		public static float Advance(float hunger, int ticks,
			bool engagedOrFed, float strength)
		{
			float h = MathHelper.Clamp(hunger, 0f, 1f);
			float s = MathHelper.Clamp(strength, 0f, 2f);
			if (engagedOrFed)
				return Math.Max(0f, h - DigestPerTick * ticks * s);
			return Math.Min(1f, h + RisePerTick * ticks * s);
		}

		// Drop hunger after a feed event, clamped at fed.
		public static float Feed(float hunger, float amount)
		{
			if (amount <= 0f || float.IsNaN(amount))
				return MathHelper.Clamp(hunger, 0f, 1f);
			return Math.Max(0f,
				MathHelper.Clamp(hunger, 0f, 1f) - amount);
		}

		public static bool Enabled
		{
			get
			{
				var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
				return config != null && config.EcologyEnabled &&
					config.Level != MoonlitNeighborsLevel.Calm;
			}
		}

		// Who hunger applies to. The exempt set matches the scent
		// and affinity layers: bosses, events, segments, friendly,
		// town and critter creatures never carry a live hunger.
		public static bool Eligible(EnemyTraits traits) =>
			traits.Handling != Handling.Exempt && !traits.IsSegment &&
			!traits.IsEventEnemy && !traits.IsBoss &&
			!traits.IsFriendly && !traits.IsTown && !traits.IsCritter;

		// Effective response curve after tier scaling, resolved
		// for a creature: dumb hunger is weather (capped), smart
		// hunger reads at the full curve. Unknown modded enemies
		// (AmbientOnly) ride at the capped end.
		public static float ResponseFor(NPC npc, EnemyTraits traits,
			float hunger)
		{
			float mult = HungerMultiplier(hunger);
			switch (Behaviour.TierFor(npc, traits))
			{
				case Intelligence.Dumb:
					mult = Math.Min(mult, 1.4f);
					break;
				case Intelligence.Instinct:
					mult = Math.Min(mult, 1.9f);
					break;
			}
			if (traits.Handling == Handling.AmbientOnly)
				mult = Math.Min(mult, 1.3f);
			return mult;
		}
	}

	public class HungerGlobalNPC : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		private float hunger = Hunger.SpawnHunger;
		private int lastThinkTick = -100000;
		private int lastFedTick = -100000;

		// Read access for layers above (scent) and the rig fixtures.
		public float HungerLevel => hunger;
		public HungerState State => Hunger.StateFor(hunger);
		internal int LastFedTickValue => lastFedTick;

		private void ResetState()
		{
			hunger = Hunger.SpawnHunger;
			lastThinkTick = -100000;
			lastFedTick = -100000;
		}

		public override void SetDefaults(NPC npc) => ResetState();
		public override void OnSpawn(NPC npc, IEntitySource source) =>
			ResetState();

		// A feed event lands here: a kill the creature was near
		// (ScentGlobalNPC.OnKill calls this for neighbours within
		// eating range), or a rig fixture. Amount is the drop.
		internal void NoteFed(float amount)
		{
			hunger = Hunger.Feed(hunger, amount);
			lastFedTick = (int)Main.GameUpdateCount;
		}

		internal void SetHungerForTest(float value)
		{
			hunger = MathHelper.Clamp(value, 0f, 1f);
			lastThinkTick = (int)Main.GameUpdateCount;
		}

		public override void PostAI(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			int now = (int)Main.GameUpdateCount;
			// 30-tick staggered think, phase *3 so it does not
			// stack the same frame as scent (*11) or affinities
			// (*7). First think seeds the clock without a jump.
			if ((now + npc.whoAmI * 3) % 30 != 0)
				return;
			// Scripted-phase yield (#174): hunger does not
			// advance during the pause. The think clock is
			// still stamped, so resume does not apply the
			// whole yielded window as one hunger jump.
			if (SteerGlobalNPC.IsYielded(npc))
			{
				lastThinkTick = now;
				return;
			}
			if (!Hunger.Enabled || !npc.active || npc.life <= 0)
				return;
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			float strength = config == null ? 0f :
				MathHelper.Clamp(config.EcologyStrength, 0f, 2f);
			if (strength <= 0f)
				return;
			EnemyTraits traits = TraitClassifier.Classify(npc);
			if (!Hunger.Eligible(traits))
				return;
			// AFK farm friendly: standing around an idle player
			// does not build hunger.
			if (MoraleSystem.NearestPlayerIdle(npc.Center))
			{
				lastThinkTick = now;
				return;
			}
			var morale = npc.GetGlobalNPC<MoraleGlobalNPC>();
			bool orders = morale.IsFleeing || morale.IsLeader ||
				morale.IsScout || npc.GetGlobalNPC<RaidNPC>().IsRaid;
			bool recentlyFed = now - lastFedTick < Hunger.RecentFeedTicks;
			bool engaged = orders || recentlyFed;
			if (lastThinkTick < 0 || now < lastThinkTick)
			{
				lastThinkTick = now;
				return;
			}
			int ticks = now - lastThinkTick;
			lastThinkTick = now;
			// EcologyStrength scales how fast hunger moves, both
			// ways. 1 is normal, 0.5 is a slow drift, 2 is fast.
			hunger = Hunger.Advance(hunger, ticks, engaged, strength);
		}
	}
}
