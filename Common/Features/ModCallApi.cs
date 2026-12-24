using System;
using System.Collections.Generic;
using MoonlitNeighbors.Common.Ledger;
using MoonlitNeighbors.Common.NPCs;
using Terraria;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.Features
{
	// Mod.Call API for other mod authors. Advisory only: observed
	// reality beats registration (a boss flag set at runtime still
	// exempts the enemy), and unknown enemies already get the safe
	// ambient fallback, so registering is an upgrade, never a
	// requirement. No compat patches needed to coexist.
	//
	// Routed from MoonlitNeighbors.Call(params object[] args) in
	// MoonlitNeighbors.cs. See docs/mod-call.md for a working
	// integration example (optional discovery, version check,
	// RegisterEnemy, RegisterFaction, OptOut).
	//
	// Calls (first arg is the verb, string, case-insensitive):
	//   "RegisterEnemy", int npcType, string movement, string attack,
	//                    string handling [, bool humanoid]
	//       movement: Ground/Fly/Swim/Burrow/Stationary
	//       attack:   Contact/Ranged/Caster/Summoner/Passive
	//       handling: AmbientOnly/Steerable/MayFlee/Exempt
	//       Returns true on success.
	//   "RegisterFaction", int npcType, string faction
	//       faction: Wilds/Corruption/Crimson/Jungle/Snow/Desert/
	//                Ocean/Underworld/Hallow/Dungeon
	//       Returns true on success.
	//   "OptOut", int npcType
	//       Hands off entirely, same as Exempt. Returns true.
	//   "PhaseYieldV1", ModNPC actor, int ticks
	//       Scripted-phase suspension for one registered
	//       live instance: 1..600 ticks, 0 releases early,
	//       a second request only extends. Server/SP only.
	//       Returns true on success. See PhaseYield.cs.
	//   "GetFaction", int npcType -> string faction name
	//   "GetStanding", string faction, string playerName
	//       -> float[] { grudge, truceProgress, fear }
	//   "AddAttention", float amount -> true
	//   "ApplyPreset", string preset -> bool
	//   "Version" -> string, the API version
	//
	// Unknown verbs and bad arguments return null/false rather than
	// throwing into another mod's load. Being a good neighbour is
	// the whole point of this file.
	public static class ModCallApi
	{
		public const string ApiVersion = "1";

		// Faction overrides registered by other mods. Consulted by
		// FactionFor below; ThreatLedger.FactionForNPC stays the
		// vanilla seed table.
		private static readonly Dictionary<int, Faction> FactionOverrides =
			new Dictionary<int, Faction>();

		public static void ResetContent()
		{
			FactionOverrides.Clear();
			lastAddAttentionTick = -100000;
		}

		public static object HandleCall(object[] args)
		{
			try
			{
				if (args == null || args.Length == 0 || !(args[0] is string verb))
					return null;

				switch (verb.ToLowerInvariant())
				{
					case "version":
						return ApiVersion;
					case "phaseyieldv1":
						return args.Length == 3 && args[1] is ModNPC actor &&
							args[2] is int ticks && SteerGlobalNPC.RequestPhaseYield(actor, ticks);
					case "registerenemy":
						return RegisterEnemy(args);
					case "registerfaction":
						return RegisterFaction(args);
					case "optout":
						return OptOut(args);
					case "getfaction":
						return GetFaction(args);
					case "getstanding":
						return GetStanding(args);
					case "addattention":
						return AddAttention(args);
					case "applypreset":
						return ApplyPreset(args);
					default:
						return null;
				}
			}
			catch
			{
				// Never throw across a Mod.Call boundary.
				return null;
			}
		}

		private static bool RegisterEnemy(object[] args)
		{
			if (args.Length < 5 || !(args[1] is int npcType))
				return false;
			if (!TryParseEnum(args[2], out MovementFamily movement))
				return false;
			if (!TryParseEnum(args[3], out AttackStyle attack))
				return false;
			if (!TryParseEnum(args[4], out Handling handling))
				return false;
			bool humanoid = args.Length > 5 && args[5] is bool h && h;

			// A mod cannot register its way into making a boss
			// flee; the classifier re-checks instance flags anyway,
			// but MayFlee on a non-humanoid is refused here too.
			if (handling == Handling.MayFlee && !humanoid)
				handling = Handling.Steerable;

			TraitClassifier.Register(npcType, new EnemyTraits {
				Movement = movement,
				Attack = attack,
				Handling = handling,
				Humanoid = humanoid,
				IsRegistered = true
			});
			return true;
		}

		private static bool RegisterFaction(object[] args)
		{
			if (args.Length < 3 || !(args[1] is int npcType))
				return false;
			if (!TryParseEnum(args[2], out Faction faction))
				return false;
			FactionOverrides[npcType] = faction;
			return true;
		}

		private static bool OptOut(object[] args)
		{
			if (args.Length < 2 || !(args[1] is int npcType))
				return false;
			TraitClassifier.OptOut(npcType);
			return true;
		}

		private static string GetFaction(object[] args)
		{
			if (args.Length < 2 || !(args[1] is int npcType))
				return null;
			return FactionForType(npcType).ToString();
		}

		private static float[] GetStanding(object[] args)
		{
			if (args.Length < 3)
				return null;
			if (!TryParseEnum(args[1], out Faction faction))
				return null;
			if (!(args[2] is string playerKey))
				return null;
			FactionMemory mem = ThreatLedger.Instance.Of(faction);
			return new[] {
				mem.GrudgeFor(playerKey),
				mem.TruceFor(playerKey),
				mem.Fear
			};
		}

		private static int lastAddAttentionTick = -100000;

		private static bool AddAttention(object[] args)
		{
			if (Main.netMode == Terraria.ID.NetmodeID.MultiplayerClient)
				return false;
			if (args.Length < 2)
				return false;
			float amount;
			if (args[1] is float f) amount = f;
			else if (args[1] is double d) amount = (float)d;
			else if (args[1] is int i) amount = i;
			else return false;
			// NaN/Infinity rejected: Clamp(NaN) is NaN and would
			// poison the meter and the save file (issue #42).
			if (float.IsNaN(amount) || float.IsInfinity(amount))
				return false;
			// Rate limit: at most one call per second across all
			// callers, so a per-tick caller cannot pin the meter.
			int now = (int)Main.GameUpdateCount;
			if (now - lastAddAttentionTick < 60)
				return false;
			lastAddAttentionTick = now;
			// Clamped: another mod being loud is fine, another mod
			// maxing the meter in one call is not.
			ThreatLedger.Instance.AddAttention(Math.Clamp(amount, -5f, 5f));
			return true;
		}

		private static bool ApplyPreset(object[] args)
		{
			if (Main.netMode == Terraria.ID.NetmodeID.MultiplayerClient)
				return false;
			if (args.Length < 2)
				return false;
			if (!TryParseEnum(args[1], out MoonlitNeighborsPreset preset))
				return false;
			return Presets.Apply(preset);
		}

		// Faction for an NPC instance: registered override first,
		// then the ledger's vanilla seed table, then Wilds.
		public static Faction FactionFor(NPC npc)
		{
			if (npc != null && FactionOverrides.TryGetValue(npc.type, out Faction faction))
				return faction;
			return npc != null ? ThreatLedger.FactionForNPC(npc) : Faction.Wilds;
		}

		public static Faction FactionForType(int npcType)
		{
			if (FactionOverrides.TryGetValue(npcType, out Faction faction))
				return faction;
			// Seed table needs an instance; without one, Wilds is
			// the honest answer for a bare type id.
			return ThreatLedger.FactionForType(npcType);
		}

		private static bool TryParseEnum<T>(object value, out T result) where T : struct, Enum
		{
			result = default;
			if (value is T direct)
			{
				// A cast (MoonlitNeighborsPreset)99 is still invalid.
				if (!Enum.IsDefined(typeof(T), direct))
					return false;
				result = direct;
				return true;
			}
			if (value is string text
				&& Enum.TryParse(text, ignoreCase: true, out result)
				&& Enum.IsDefined(typeof(T), result))
				return true;
			return false;
		}
	}
}
