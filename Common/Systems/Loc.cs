using System;
using System.Collections.Generic;
using Terraria.Localization;

namespace MoonlitNeighbors.Common.Systems
{
	// Player-facing text lives in Localization/*.hjson under
	// Mods.MoonlitNeighbors.Messages. Callers pass a short key, never a
	// sentence. Server announces must never render raw keys:
	// in compat stacks another mod can hook GetTextValue and
	// return the key (observed with SpiritMod loaded), and a
	// dedicated server may not have the culture loaded at all.
	// So Loc falls back to the shipped English text whenever
	// localization resolution returns the key itself.
	// A localized message in two forms: NetworkText.FromKey for
	// per-client rendering in multiplayer (#67, each client renders
	// in its own language; the server never bakes its language into
	// the packet), and the server-rendered string for logs and
	// singleplayer. Nested LocMsg args stay nested NetworkText, so
	// composed lines (telegraph = faction + verb + arc) localize
	// whole, not fragment by fragment on the server.
	public readonly struct LocMsg
	{
		public readonly NetworkText Net;
		public readonly string Rendered;
		public LocMsg(NetworkText net, string rendered)
		{ Net = net; Rendered = rendered; }
	}

	internal static class Loc
	{
		private static readonly Dictionary<string, string> Fallback =
			new Dictionary<string, string>
		{
			["Join2"] = "{0} {1}",
			["ForecastScout"] = "A scout was seen near town today, so keep an eye out tonight.",
			["ForecastFullMoonBusy"] = "The moon is full tonight and the town has attracted interest, so expect company.",
			["ForecastFullMoonQuiet"] = "The moon is full tonight, but nothing unusual is expected.",
			["ForecastRain"] = "Rain is coming tonight, and enemies are harder to hear in the rain.",
			["ForecastFirstNight"] = "Night falls and the town settles in. Watch the treeline; not everything approaches directly.",
			["ForecastAttention"] = "The wilds may be paying attention to this place.",
			["RaidDawnRetreat"] = "Dawn is coming, and the raid is pulling back.",
			["RaidCalmRetreat"] = "The pressure lifts, and the raid is pulling back.",
			["RaidBreakingOff"] = "The raid is breaking off.",
			["RaidTownHeld"] = "The town held, and the raiders left some coin behind.",
			["LeaderBackRemembers"] = "{0} is back, and still remembers {1}.",
			["LeaderBack"] = "{0} is back, and has not forgotten.",
			["LeaderDead"] = "{0} is dead, and the rest are retreating.",
			["TheirLeader"] = "Their leader",
			["LeaderScarred"] = "{0} the Scarred",
			["LeaderSighting"] = "Someone saw {0} out there again.",
			["Telegraph"] = "{0} {1} coming {2} tonight.",
			["FactionWilds"] = "Something out in the wilds",
			["FactionCorruption"] = "The corruption",
			["FactionCrimson"] = "The crimson",
			["FactionJungle"] = "The jungle",
			["FactionSnow"] = "Things from the snow",
			["FactionDesert"] = "Things from the desert",
			["FactionOcean"] = "Things from the ocean",
			["FactionUnderworld"] = "Things from below",
			["FactionHallow"] = "The hallow",
			["FactionDungeon"] = "The dungeon",
			["ArcWest"] = "from the west",
			["ArcEast"] = "from the east",
			["ArcAbove"] = "from above",
			["ArcBelow"] = "from below",
			["VerbAre"] = "are",
			["VerbIs"] = "is",
			["AdaptFlyers"] = "They have stopped walking into the traps, so expect more flying enemies this time.",
			["AdaptRanged"] = "They are keeping their distance now, so watch the sides.",
			["AdaptMelee"] = "They are bringing more close-range enemies this time.",
			["DefencesHeld"] = "The defences held, and it shows in what the raiders left behind.",
			["DoorsBarricaded"] = "Doors are barricaded. Whatever wants in has to work for it.",
			["TributeTaken"] = "They took the coin and left. Cheaper than a funeral, probably.",
			["ScoutTeaching"] = "That one is a scout. Kill it and tonight stays quieter; let it run home and they will know the way in.",
			["ScoutDownFirst"] = "Scout down. Whatever was planning to follow it will have to guess now.",
			["ScoutDown1"] = "Scout down. That buys the town a quieter night.",
			["ScoutDown2"] = "That scout will not be reporting back.",
			["ScoutDown3"] = "Good catch. They will be guessing at the way in now.",
			["LeaderIntro1"] = "{0} is leading this one. The others will follow {0}'s lead.",
			["LeaderIntro2"] = "That is {0} out front. Drop {0} and the rest will lose their nerve.",
			["LeaderIntro3"] = "{0} brought them here. {0} is the one to watch.",
			["DawnLeaderDead1"] = "Morning. {0} will not be leading anyone back here.",
			["DawnLeaderDead2"] = "The town is still standing, and {0} is not. Fair trade.",
			["DawnLeaderDead3"] = "Quiet out there now. Losing {0} took the fight out of them.",
			["DawnHeld1"] = "Morning. The town held, and everyone is pretending they slept fine.",
			["DawnHeld2"] = "Daylight, and the critters are back. That is usually a good sign.",
			["DawnHeld3"] = "Morning. Whatever came in the night has gone home to think it over.",
			["HollowForecast"] = "The air feels wrong tonight. Staying inside would not be a bad idea.",
			["HollowStart"] = "The lamps keep flickering. Something is off about tonight.",
			["TributeGone1"] = "The tribute is gone by morning. Whatever took it seems satisfied, for now.",
			["TributeGone2"] = "The coins left by the town are gone. Someone collected.",
			["ScoutTruce"] = "The scout left unharmed, and something about that seems to have been noticed.",
			["TruceGift"] = "Something was left at the edge of town. A gift, apparently.",
			["PresetCozyBuilder"] = "Cozy builder",
			["PresetVanilla"] = "Vanilla",
			["PresetHyperModded"] = "Hyper-modded",
			["PresetSpice"] = "Spice",
			["PresetHardcore"] = "Hardcore",
			["PresetHoldTheTown"] = "Hold the town",
			["PresetCustom"] = "Custom",
			["PresetCozyBuilderDesc"] = "Ambient life, critters quietly face trouble, no raids or panic. Build in peace.",
			["PresetVanillaDesc"] = "The intended experience. Probes, raids, adaptation, rest nights.",
			["PresetHyperModdedDesc"] = "For stacks that made you overpowered. Bigger budgets, faster learning.",
			["PresetSpiceDesc"] = "Your playthrough feels stagnant. This adds variety, with some challenging twists.",
			["PresetHardcoreDesc"] = "All settings enabled, unforgiving challenges. You chose this path.",
			["PresetHoldTheTownDesc"] = "Active defence. Beacons, barricades, buy-offs. Your walls are a strategy now.",
			["PresetCustomDesc"] = "Your own mix.",
			["DamageScopeWorld"] = "{0}% (World)",
			["DamageScopeNeutral"] = "{0}% (Neutral)",
			["DamageScopeNeutralCalm"] = "100% (Neutral, Calm)",
			["DamageScopePersonal"] = "{0}% (Personal)",
			["DamageScopePersonalClamped"] = "{0}% (Personal, clamped to host {1}-{2}%)",
			["DamageScopeWorldDenied"] = "{0}% (World, host disallows personal)",
			["DamageStatusNotice"] = "PvE damage: Outgoing {0}, Incoming {1}."
		};

		public static LocMsg M(string key, params object[] args)
		{
			args ??= System.Array.Empty<object>();
			var netArgs = new object[args.Length];
			var strArgs = new object[args.Length];
			for (int i = 0; i < args.Length; i++)
			{
				if (args[i] is LocMsg m)
				{ netArgs[i] = m.Net; strArgs[i] = m.Rendered; }
				else
				{ netArgs[i] = args[i]; strArgs[i] = args[i]; }
			}
			return new LocMsg(
				NetworkText.FromKey("Mods.MoonlitNeighbors.Messages." + key, netArgs),
				T(key, strArgs));
		}

		// Two localized sentences as one announce line.
		public static LocMsg Join(LocMsg a, LocMsg b) => M("Join2", a, b);

		public static string T(string key, params object[] args)
		{
			string full = "Mods.MoonlitNeighbors.Messages." + key;
			string value = Language.GetTextValue(full, args);
			if (value != full)
				return value;
			if (!Fallback.TryGetValue(key, out string fallback))
				return value;
			return args == null || args.Length == 0
				? fallback
				: string.Format(fallback, args);
		}
	}
}
