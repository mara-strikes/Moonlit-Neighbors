using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.NPCs
{
	public enum MovementFamily
	{
		Ground,
		Fly,
		Swim,
		Burrow,
		Stationary,
		Unknown
	}

	public enum AttackStyle
	{
		Contact,
		Ranged,
		Caster,
		Summoner,
		Passive,
		Unknown
	}

	// What the director is allowed to do with this enemy. Ambient is the
	// safe default: mild steering at most, never fleeing, never a raid role.
	public enum Handling
	{
		Exempt,      // bosses, friendlies, town NPCs, critters: hands off
		AmbientOnly, // unknown or grind: vanilla behaviour, tiny bias at most
		Steerable,   // known hostile: squad steering allowed
		MayFlee      // humanoid-ish known hostile: morale/fleeing allowed
	}

	public struct EnemyTraits
	{
		public MovementFamily Movement;
		public AttackStyle Attack;
		public Handling Handling;
		public bool IsBoss;
		public bool IsFriendly;
		public bool IsTown;
		public bool IsCritter;
		public bool IsEventEnemy;
		public bool IsSegment;
		public bool IsModded;
		public bool IsRegistered; // another mod told us what this is via Mod.Call
		public bool IsOptedOut; // the content author called OptOut (issue #171)
		public bool Humanoid;
		public int LifeMax;
		public int Damage;
		public int Defense;
		public float KnockbackResist;
		public float SizeTiles; // rough footprint, for leader/scout suitability
		public string SourceMod; // null for vanilla

		public bool NeverFlees =>
			Handling == Handling.Exempt ||
			Handling == Handling.AmbientOnly ||
			IsBoss || IsEventEnemy || IsSegment;
	}

	// Classifies enemies by observed traits, never by hardcoded type lists
	// for role assignment. The one exception is the event-enemy exclusion
	// set below: fleeing invasion enemies would break event counters, so
	// they are excluded by identity on purpose. Unknown (unregistered
	// modded) enemies always land in AmbientOnly.
	public static class TraitClassifier
	{
		private static readonly Dictionary<int, EnemyTraits> Cache = new Dictionary<int, EnemyTraits>();
		private static readonly Dictionary<int, EnemyTraits> Registered = new Dictionary<int, EnemyTraits>();

		// Hard author opt-out (#171), kept apart from the RegisterEnemy
		// slot so no later registration order can overwrite it. Keyed by
		// stable content identity (mod internal name + NPC internal
		// name; empty mod for vanilla), never by raw type id alone:
		// type ids are reassigned across loads, so an id-keyed opt-out
		// could land on a different creature after a content reload
		// reuses the id. Entries are resolved to live type ids lazily,
		// once per session by ResolveOptOuts, which only admits
		// identities that resolve in the currently loaded content.
		private static readonly HashSet<(string Mod, string Name)> OptOutIdentities =
			new HashSet<(string Mod, string Name)>();

		// Live type ids the loaded content currently backs the
		// identities above with. Rebuilt per load; an opt-out whose
		// content is not loaded simply has no live id and stays
		// inactive until that content returns.
		private static HashSet<int> OptOutTypes = new HashSet<int>();

		// Invasion/event enemies. Exclusion only, never role assignment.
		private static readonly HashSet<int> EventTypes = new HashSet<int>
		{
			// Goblin Army
			NPCID.GoblinPeon, NPCID.GoblinThief, NPCID.GoblinWarrior,
			NPCID.GoblinSorcerer, NPCID.GoblinArcher, NPCID.GoblinSummoner,
			// Pirate Invasion
			NPCID.PirateDeckhand, NPCID.PirateCorsair, NPCID.PirateDeadeye,
			NPCID.PirateCrossbower, NPCID.PirateCaptain, NPCID.Parrot,
			// Martian Madness
			NPCID.MartianDrone, NPCID.MartianOfficer, NPCID.MartianEngineer,
			NPCID.MartianTurret, NPCID.GigaZapper, NPCID.Scutlix,
			// Frost / Pumpkin Moon, Old One's Army, pillars are handled
			// by boss/event context checks in MoraleSystem as a backstop.
			NPCID.Scarecrow1, NPCID.Splinterling, NPCID.Hellhound,
			NPCID.Poltergeist, NPCID.HeadlessHorseman,
			NPCID.ElfCopter, NPCID.Nutcracker, NPCID.Yeti, NPCID.Krampus,
			NPCID.DD2GoblinT1, NPCID.DD2GoblinT2, NPCID.DD2GoblinT3,
			NPCID.DD2WyvernT1, NPCID.DD2WyvernT2, NPCID.DD2WyvernT3,
			NPCID.DD2JavelinstT1, NPCID.DD2JavelinstT2, NPCID.DD2JavelinstT3,
			NPCID.DD2DarkMageT1, NPCID.DD2DarkMageT3,
			NPCID.DD2SkeletonT1, NPCID.DD2SkeletonT3,
			NPCID.DD2WitherBeastT2, NPCID.DD2WitherBeastT3,
			NPCID.DD2DrakinT2, NPCID.DD2DrakinT3,
			NPCID.DD2KoboldWalkerT2, NPCID.DD2KoboldWalkerT3, NPCID.DD2KoboldFlyerT2, NPCID.DD2KoboldFlyerT3,
			NPCID.DD2LightningBugT3, NPCID.DD2OgreT2, NPCID.DD2OgreT3,
			NPCID.DD2Betsy,
			NPCID.LunarTowerSolar, NPCID.LunarTowerVortex,
			NPCID.LunarTowerNebula, NPCID.LunarTowerStardust,
			// Pumpkin / Frost Moon
			NPCID.Pumpking, NPCID.MourningWood, NPCID.SantaNK1,
			NPCID.Everscream, NPCID.IceQueen, NPCID.PresentMimic,
			NPCID.Flocko, NPCID.ZombieElf, NPCID.GingerbreadMan,
			NPCID.ElfArcher, NPCID.Scarecrow2, NPCID.Scarecrow3,
			NPCID.Scarecrow4, NPCID.Scarecrow5, NPCID.Scarecrow6,
			NPCID.Scarecrow7, NPCID.Scarecrow8, NPCID.Scarecrow9,
			NPCID.Scarecrow10,
			// Lunar pillar minions
			NPCID.SolarCorite, NPCID.SolarSroller, NPCID.SolarSolenian,
			NPCID.SolarDrakomire, NPCID.SolarDrakomireRider,
			NPCID.SolarCrawltipedeHead, NPCID.SolarCrawltipedeBody,
			NPCID.SolarCrawltipedeTail,
			NPCID.VortexHornet, NPCID.VortexHornetQueen, NPCID.VortexLarva,
			NPCID.VortexRifleman, NPCID.VortexSoldier,
			NPCID.NebulaBeast, NPCID.NebulaBrain, NPCID.NebulaHeadcrab,
			NPCID.NebulaSoldier,
			NPCID.StardustCellBig, NPCID.StardustCellSmall,
			NPCID.StardustJellyfishBig, NPCID.StardustJellyfishSmall,
			NPCID.StardustSoldier, NPCID.StardustSpiderBig,
			NPCID.StardustSpiderSmall, NPCID.StardustWormHead,
			NPCID.StardustWormBody, NPCID.StardustWormTail
		};

		private static readonly HashSet<int> RangedTypes = new HashSet<int>
		{
			NPCID.SkeletonArcher, NPCID.GoblinArcher, NPCID.ElfArcher,
			NPCID.PirateDeadeye, NPCID.PirateCrossbower,
			NPCID.SkeletonSniper, NPCID.TacticalSkeleton,
			NPCID.SkeletonCommando, NPCID.MartianOfficer,
			NPCID.VortexRifleman, NPCID.NebulaSoldier,
			NPCID.DD2JavelinstT1, NPCID.DD2JavelinstT2, NPCID.DD2JavelinstT3,
			NPCID.SpikedIceSlime, NPCID.SpikedJungleSlime,
			NPCID.DesertLamiaLight, NPCID.DesertLamiaDark
		};

		// Worm heads: realLife is -1 on the head (body segments
		// point at the head), so realLife alone reads the head as
		// a free steerable enemy (issue #38). Exclusion identity
		// only, same rule as event types. aiStyle 6 is the vanilla
		// worm family and covers modded worms riding it.
		private static readonly HashSet<int> WormHeadTypes = new HashSet<int>
		{
			NPCID.EaterofWorldsHead, NPCID.TheDestroyer,
			NPCID.WyvernHead, NPCID.DiggerHead, NPCID.DevourerHead,
			NPCID.SeekerHead, NPCID.TombCrawlerHead,
			NPCID.SolarCrawltipedeHead, NPCID.StardustWormHead,
			NPCID.BoneSerpentHead, NPCID.GiantWormHead,
			NPCID.LeechHead, NPCID.BloodEelHead
		};

		private static bool IsSegmentInstance(NPC npc) =>
			npc.realLife >= 0 || npc.aiStyle == 6
			|| WormHeadTypes.Contains(npc.type);

		// Context backstop for event families identity lists miss
		// (moon events, DD2, lunar apocalypse).
		public static bool EventActive() =>
			Main.invasionType > 0 || Main.bloodMoon || Main.eclipse ||
			Main.pumpkinMoon || Main.snowMoon ||
			Terraria.GameContent.Events.DD2Event.Ongoing;

		// Called from the Mod.Call handler (another chunk) when a mod
		// author registers explicit traits for their enemy. Observed
		// reality still wins for boss/friendly/town flags at classify time.
		public static void Register(int npcType, EnemyTraits traits)
		{
			traits.IsRegistered = true;
			Registered[npcType] = traits;
			Cache.Remove(npcType);
		}

		// A mod author's hard opt-out (#171). Recorded by stable
		// content identity, not by type id: the id space churns
		// across loads, and an id-keyed opt-out could hand itself
		// to an unrelated creature after a reload reuses the id.
		// Returns false when the id has no stable identity in the
		// loaded content (an author can only opt out content that
		// exists), and the call never touches the RegisterEnemy
		// slot, so registration order cannot erase it.
		public static bool RegisterOptOut(int npcType)
		{
			if (!TryIdentityFor(npcType, out string mod, out string name))
				return false;
			OptOutIdentities.Add((mod, name));
			OptOutTypes.Add(npcType);
			Cache.Remove(npcType);
			// A mid-session opt-out must invalidate revision-cached
			// reads the same tick (raid filtered pools, per-NPC
			// tier/release caches), or an opted-out type keeps
			// being recruited/steered until some unrelated rule
			// change happens to bump the revision.
			AiPolicy.BumpRevision();
			return true;
		}

		// True when the loaded content behind this live type id is
		// opted out. Type-level (no instance): recruitment pools
		// consult it before any NPC exists (#171).
		public static bool IsOptedOut(int npcType) =>
			OptOutTypes.Contains(npcType);

		// Rebuild the live opt-out id set from the stored
		// identities against the content loaded right now. Called
		// from the cache-lifecycle system on every load seam, so a
		// reload that reassigns type ids re-points each opt-out at
		// its own creature and leaves a reused id alone. Pure
		// ModContent/NPCID lookups: no instances, no scans. Any
		// change to the live set bumps the policy revision so
		// revision-cached tier/pool reads re-resolve at once.
		public static void ResolveOptOuts()
		{
			var live = new HashSet<int>();
			foreach ((string mod, string name) in OptOutIdentities)
			{
				if (TryResolveIdentity(mod, name, out int type))
					live.Add(type);
			}
			if (!live.SetEquals(OptOutTypes))
			{
				OptOutTypes = live;
				AiPolicy.BumpRevision();
			}
		}

		// Drop a RegisterEnemy slot (fixture teardown, #171).
		// Test-only surface cleanup; gameplay never calls this.
		public static void Unregister(int npcType)
		{
			Registered.Remove(npcType);
			Cache.Remove(npcType);
		}

		// Drop one author's opt-out by live type id (fixture
		// teardown, #171): removes only that identity, so a debug
		// fixture cannot wipe another mod's opt-out planted in the
		// same session. Test-only surface cleanup; gameplay never
		// calls this (an author opt-out is hard for the session).
		public static void ClearOptOut(int npcType)
		{
			if (!TryIdentityFor(npcType, out string mod, out string name))
				return;
			OptOutIdentities.Remove((mod, name));
			OptOutTypes.Remove(npcType);
			Cache.Remove(npcType);
			AiPolicy.BumpRevision();
		}

		public static void ClearOptOuts()
		{
			OptOutIdentities.Clear();
			OptOutTypes.Clear();
		}

		// Identity helpers mirroring AiSettingsSystem.TryIdentity /
		// TryResolveType (#74). Duplicated deliberately: the systems
		// layer references this namespace, not the other way round.
		private static bool TryIdentityFor(int type,
			out string mod, out string name)
		{
			mod = "";
			name = null;
			if (type < PolicyLayerRules.MinType)
				return false;
			if (type < NPCID.Count)
			{
				name = NPCID.Search.GetName(type) ?? ("id:" + type);
				return true;
			}
			ModNPC modNpc = ModContent.GetModNPC(type);
			if (modNpc == null || modNpc.Mod == null)
				return false;
			mod = modNpc.Mod.Name;
			name = modNpc.Name;
			return true;
		}

		private static bool TryResolveIdentity(string mod, string name,
			out int type)
		{
			type = 0;
			if (string.IsNullOrEmpty(name))
				return false;
			if (string.IsNullOrEmpty(mod))
			{
				if (name.StartsWith("id:"))
					return int.TryParse(name.Substring(3), out type) &&
						type < NPCID.Count &&
						type >= PolicyLayerRules.MinType;
				return NPCID.Search.TryGetId(name, out type);
			}
			if (ModContent.TryFind<ModNPC>(mod, name, out ModNPC found))
			{
				type = found.Type;
				return true;
			}
			return false;
		}

		public static void ClearCache()
		{
			Cache.Clear();
		}

		public static EnemyTraits Classify(NPC npc)
		{
			// Cache holds TYPE-intrinsic traits only (issue #38).
			// Instance state (boss/friendly/town/critter/segment
			// flips, scaled stats) is patched onto a copy every
			// call, so the first instance seen can never downgrade
			// the type forever.
			if (!Cache.TryGetValue(npc.type, out EnemyTraits traits))
			{
				traits = ClassifyUncached(npc);
				Cache[npc.type] = traits;
			}

			traits.IsBoss = npc.boss;
			traits.IsFriendly = npc.friendly;
			traits.IsTown = npc.townNPC;
			traits.IsCritter = npc.catchItem != 0;
			traits.IsSegment = IsSegmentInstance(npc);
			traits.IsEventEnemy = EventTypes.Contains(npc.type);
			if (npc.lifeMax > 0)
				traits.LifeMax = npc.lifeMax;
			traits.Damage = npc.damage;
			traits.Defense = npc.defense;
			traits.KnockbackResist = npc.knockBackResist;
			traits.SizeTiles = Math.Max(npc.width, npc.height) / 16f;
			// Hard author opt-out (#171) first, before every
			// per-instance downgrade below: a segment instance of an
			// opted-out type must read Exempt, never the AmbientOnly
			// the segment rule would otherwise hand it. Movement/
			// Attack stay as classified (information only); only
			// Handling is pinned, and it is also stamped on the copy
			// so every gate reading traits sees it.
			traits.IsOptedOut = IsOptedOut(npc.type);
			if (traits.IsOptedOut)
				traits.Handling = Handling.Exempt;
			else if (traits.IsBoss || traits.IsFriendly || traits.IsTown
				|| traits.IsCritter)
				traits.Handling = Handling.Exempt;
			else if (traits.IsSegment || traits.IsEventEnemy)
				traits.Handling = Handling.AmbientOnly;
			// else: base Handling from the cached type traits,
			// restored even if a previous instance was downgraded.
			return traits;
		}

		private static EnemyTraits ClassifyUncached(NPC npc)
		{
			bool isModded = npc.ModNPC != null;
			string sourceMod = isModded ? npc.ModNPC.Mod.Name : null;

			if (Registered.TryGetValue(npc.type, out EnemyTraits reg))
			{
				// Type-intrinsic base only; Classify patches
				// instance flags/stats and downgrades per call.
				reg.IsEventEnemy = EventTypes.Contains(npc.type);
				reg.IsModded = isModded;
				reg.SourceMod = sourceMod;
				if (reg.LifeMax <= 0) reg.LifeMax = npc.lifeMax;
				if (reg.Damage <= 0) reg.Damage = npc.damage;
				if (reg.Defense == 0) reg.Defense = npc.defense;
				if (reg.SizeTiles <= 0f)
					reg.SizeTiles = Math.Max(npc.width, npc.height) / 16f;
				return reg;
			}

			var t = new EnemyTraits
			{
				// Instance flags stay false in the cached base;
				// Classify patches them per instance.
				IsBoss = false,
				IsFriendly = false,
				IsTown = false,
				IsCritter = false,
				IsEventEnemy = EventTypes.Contains(npc.type),
				IsSegment = false,
				IsModded = isModded,
				IsRegistered = false,
				LifeMax = npc.lifeMax,
				Damage = npc.damage,
				Defense = npc.defense,
				KnockbackResist = npc.knockBackResist,
				SizeTiles = Math.Max(npc.width, npc.height) / 16f,
				SourceMod = sourceMod,
				Movement = MovementFamily.Unknown,
				Attack = AttackStyle.Unknown,
				Handling = Handling.AmbientOnly
			};

			// No early Exempt return: a boss/friendly first instance
			// must not cache Movement/Attack Unknown for the type.
			// Movement family from physics flags + aiStyle family.
			// aiStyle numbers are vanilla AI families, not enemy identity:
			// 1 slime, 2 demon eye, 3 fighter, 9 caster, 10 jellyfish,
			// 13 bat. Anything unrecognised stays Unknown.
			if (IsSegmentInstance(npc))
				t.Movement = MovementFamily.Burrow;
			else if (npc.noGravity && npc.aiStyle != 9)
				t.Movement = MovementFamily.Fly;
			else if (npc.aiStyle == 10)
				t.Movement = MovementFamily.Swim;
			else if (npc.aiStyle == 1 || npc.aiStyle == 3 || npc.aiStyle == 9)
				// Hovering casters (Dark Caster: aiStyle 9 +
				// noGravity) are ground-plan humanoids that hover,
				// not flyers (issue #38).
				t.Movement = MovementFamily.Ground;

			if (npc.damage <= 0)
				t.Attack = AttackStyle.Passive;
			else if (npc.aiStyle == 9)
				t.Attack = AttackStyle.Caster;
			else if (RangedTypes.Contains(npc.type))
				// Archers/gunners ride the fighter aiStyle but shoot;
				// without this they close to contact like idiots.
				// Modded ranged enemies register via Mod.Call.
				t.Attack = AttackStyle.Ranged;
			else if (npc.aiStyle == 3)
				t.Attack = AttackStyle.Contact;

			// Humanoid-ish: fighter/caster body plan that could
			// plausibly decide to run, independent of gravity:
			// hovering casters count (issue #38).
			t.Humanoid = (npc.aiStyle == 3 || npc.aiStyle == 9) &&
				npc.height >= 32 &&
				!IsSegmentInstance(npc);

			if (isModded)
			{
				// Unknown modded enemy: safe ambient fallback. It can be
				// promoted later by registration or observed behaviour,
				// never by guessing.
				t.Handling = Handling.AmbientOnly;
				return t;
			}

			// Vanilla hostile we understand. Event/segment
			// downgrade is per-instance in Classify; the cached
			// base keeps the type's real handling.
			t.Handling = t.Humanoid ? Handling.MayFlee : Handling.Steerable;
			return t;
		}
	}
	// Cache is per-world-load: modded type ids/registrations can
	// differ between sessions, and ClearCache had no callers.
	// Opt-out identities (#171) are re-resolved against the loaded
	// content on the same seams, so a type-id change across loads
	// cannot carry an opt-out onto a different creature. The
	// identities themselves are session state: other mods call
	// OptOut during their own load, after this mod's PostSetupContent
	// may already have run, so they are deliberately not cleared
	// per world; only Unload ends them.
	public class TraitClassifierCacheSystem : ModSystem
	{
		public override void PostSetupContent()
		{
			TraitClassifier.ResolveOptOuts();
			TraitClassifier.ClearCache();
		}

		public override void ClearWorld()
		{
			TraitClassifier.ResolveOptOuts();
			TraitClassifier.ClearCache();
		}

		public override void OnWorldLoad()
		{
			TraitClassifier.ResolveOptOuts();
			TraitClassifier.ClearCache();
		}

		public override void OnWorldUnload()
		{
			TraitClassifier.ResolveOptOuts();
			TraitClassifier.ClearCache();
		}

		public override void Unload()
		{
			TraitClassifier.ClearOptOuts();
			TraitClassifier.ClearCache();
		}
	}
}
