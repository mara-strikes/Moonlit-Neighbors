using System;
using System.IO;
using MoonlitNeighbors.Common.Config;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

using MoonlitNeighbors.Common.Systems;

namespace MoonlitNeighbors.Common.Features
{
	// Presets: five named bundles over the server config, plus the
	// extra knobs (raid budget, adaptation speed, pacing) other
	// systems can read from Current. Applying a preset writes the
	// real ModConfig fields, so the config menu always shows the
	// truth afterwards; nothing is hidden state. Players can then
	// tweak individual sliders and the preset name just stops
	// matching, which is fine. Presets are a starting point, not
	// a mode you are locked into.
	public enum MoonlitNeighborsPreset
	{
		Custom,
		CozyBuilder,
		Vanilla,
		HyperModded,
		Spice,
		Hardcore,
		HoldTheTown
	}

	// The knobs that do not have config fields yet. Defaults are the
	// Vanilla preset, so systems reading Current before any preset is
	// applied get sane values.
	public struct PresetKnobs
	{
		public float RaidBudgetMultiplier;
		public float AdaptationSpeed;
		public float AttentionGainMultiplier;
		public float FleeChanceMultiplier;
		public bool HollowHoursEnabled;
		public bool TributeEnabled;
		// Active tower defence: beacons, barricades, mid-raid
		// tribute. Opt-in only; every other preset stays ambient.
		public bool TowerDefenceEnabled;
	}

	public static class Presets
	{
		public static MoonlitNeighborsPreset CurrentPreset { get; private set; } = MoonlitNeighborsPreset.Vanilla;
		public static PresetKnobs Current { get; private set; } = KnobsFor(MoonlitNeighborsPreset.Vanilla);

		public static string DisplayName(MoonlitNeighborsPreset preset) => preset switch {
			MoonlitNeighborsPreset.CozyBuilder => Loc.T("PresetCozyBuilder"),
			MoonlitNeighborsPreset.Vanilla => Loc.T("PresetVanilla"),
			MoonlitNeighborsPreset.HyperModded => Loc.T("PresetHyperModded"),
			MoonlitNeighborsPreset.Spice => Loc.T("PresetSpice"),
			MoonlitNeighborsPreset.Hardcore => Loc.T("PresetHardcore"),
			MoonlitNeighborsPreset.HoldTheTown => Loc.T("PresetHoldTheTown"),
			_ => Loc.T("PresetCustom")
		};

		// Plain descriptions, house voice, no sales pitch.
		public static string Description(MoonlitNeighborsPreset preset) => preset switch {
			MoonlitNeighborsPreset.CozyBuilder =>
				Loc.T("PresetCozyBuilderDesc"),
			MoonlitNeighborsPreset.Vanilla =>
				Loc.T("PresetVanillaDesc"),
			MoonlitNeighborsPreset.HyperModded =>
				Loc.T("PresetHyperModdedDesc"),
			MoonlitNeighborsPreset.Spice =>
				Loc.T("PresetSpiceDesc"),
			MoonlitNeighborsPreset.Hardcore =>
				Loc.T("PresetHardcoreDesc"),
			MoonlitNeighborsPreset.HoldTheTown =>
				Loc.T("PresetHoldTheTownDesc"),
			_ => Loc.T("PresetCustomDesc")
		};

		public static PresetKnobs KnobsFor(MoonlitNeighborsPreset preset) => preset switch {
			MoonlitNeighborsPreset.CozyBuilder => new PresetKnobs {
				RaidBudgetMultiplier = 0f,
				AdaptationSpeed = 0.5f,
				AttentionGainMultiplier = 0.5f,
				FleeChanceMultiplier = 0.5f,
				// Cozy means off, honestly (#49): Calm already
				// gated both, so true here was a dead knob that
				// silently re-enabled them if the level was
				// raised by hand. Build in peace means peace.
				HollowHoursEnabled = false,
				TributeEnabled = false
			},
			MoonlitNeighborsPreset.HyperModded => HyperModdedKnobs(),
			MoonlitNeighborsPreset.Spice => new PresetKnobs {
				RaidBudgetMultiplier = 1.35f,
				AdaptationSpeed = 1.5f,
				AttentionGainMultiplier = 1.4f,
				FleeChanceMultiplier = 1.0f,
				HollowHoursEnabled = true,
				TributeEnabled = true
			},
			MoonlitNeighborsPreset.Hardcore => new PresetKnobs {
				RaidBudgetMultiplier = 1.6f,
				AdaptationSpeed = 2.0f,
				AttentionGainMultiplier = 1.6f,
				FleeChanceMultiplier = 1.4f,
				HollowHoursEnabled = true,
				TributeEnabled = true
			},
			MoonlitNeighborsPreset.HoldTheTown => new PresetKnobs {
				RaidBudgetMultiplier = 1.15f,
				AdaptationSpeed = 1.25f,
				AttentionGainMultiplier = 1.1f,
				FleeChanceMultiplier = 1.0f,
				HollowHoursEnabled = true,
				TributeEnabled = true,
				TowerDefenceEnabled = true
			},
			_ => new PresetKnobs { // Vanilla and Custom
				RaidBudgetMultiplier = 1f,
				AdaptationSpeed = 1f,
				AttentionGainMultiplier = 1f,
				FleeChanceMultiplier = 1f,
				HollowHoursEnabled = true,
				TributeEnabled = true
			}
		};

		private static PresetKnobs HyperModdedKnobs() => new PresetKnobs {
			RaidBudgetMultiplier = 1.5f,
			AdaptationSpeed = 1.75f,
			AttentionGainMultiplier = 1.25f,
			FleeChanceMultiplier = 1.0f,
			HollowHoursEnabled = true,
			TributeEnabled = true
		};

		// Full bundle a preset writes: level, toggles, and knobs.
		// Persisted per world and synced whole (issue #41), so
		// world A's Hardcore can never leak into world B.
		// FriendlyAIEnabled is deliberately NOT in the bundle
		// (#49): every preset set it true, so the bundle field
		// was dead and applying a preset (or loading a world)
		// silently re-enabled a kill switch the host had turned
		// off for mod-compat reasons. It lives only in the
		// server config now, which tModLoader syncs itself.
		public struct PresetBundle
		{
			public MoonlitNeighborsLevel Level;
			public bool ProbesEnabled;
			public bool CritterWarningsEnabled;
			public bool ForecastEnabled;
			public PresetKnobs Knobs;
		}

		public static PresetBundle BundleFor(MoonlitNeighborsPreset preset)
		{
			var bundle = new PresetBundle {
				Level = MoonlitNeighborsLevel.Stirring,
				ProbesEnabled = true,
				CritterWarningsEnabled = true,
				ForecastEnabled = true,
				Knobs = KnobsFor(preset)
			};
			switch (preset)
			{
				case MoonlitNeighborsPreset.CozyBuilder:
					bundle.Level = MoonlitNeighborsLevel.Calm;
					bundle.ProbesEnabled = false;
					break;
				case MoonlitNeighborsPreset.HyperModded:
				case MoonlitNeighborsPreset.Spice:
				case MoonlitNeighborsPreset.HoldTheTown:
					bundle.Level = MoonlitNeighborsLevel.Frenzy;
					break;
				case MoonlitNeighborsPreset.Hardcore:
					bundle.Level = MoonlitNeighborsLevel.FullMoon;
					break;
			}
			return bundle;
		}

		internal static void WriteBundleToConfig(PresetBundle bundle,
			MoonlitNeighborsServerConfig config)
		{
			config.Level = bundle.Level;
			config.ProbesEnabled = bundle.ProbesEnabled;
			config.CritterWarningsEnabled = bundle.CritterWarningsEnabled;
			config.ForecastEnabled = bundle.ForecastEnabled;
			config.RaidBudgetMultiplier = bundle.Knobs.RaidBudgetMultiplier;
			config.AdaptationSpeed = bundle.Knobs.AdaptationSpeed;
			config.AttentionGainMultiplier = bundle.Knobs.AttentionGainMultiplier;
			config.FleeChanceMultiplier = bundle.Knobs.FleeChanceMultiplier;
			config.HollowHoursEnabled = bundle.Knobs.HollowHoursEnabled;
			config.TributeEnabled = bundle.Knobs.TributeEnabled;
			config.TowerDefenceEnabled = bundle.Knobs.TowerDefenceEnabled;
		}

		internal static PresetBundle ReadBundleFromConfig(
			MoonlitNeighborsServerConfig config) => new PresetBundle {
			Level = config.Level,
			ProbesEnabled = config.ProbesEnabled,
			CritterWarningsEnabled = config.CritterWarningsEnabled,
			ForecastEnabled = config.ForecastEnabled,
			Knobs = new PresetKnobs {
				RaidBudgetMultiplier = config.RaidBudgetMultiplier,
				AdaptationSpeed = config.AdaptationSpeed,
				AttentionGainMultiplier = config.AttentionGainMultiplier,
				FleeChanceMultiplier = config.FleeChanceMultiplier,
				HollowHoursEnabled = config.HollowHoursEnabled,
				TributeEnabled = config.TributeEnabled,
				TowerDefenceEnabled = config.TowerDefenceEnabled
			}
		};

		// Writes the preset into the live server config. Server-side
		// only in multiplayer: the host's config is the world's rules,
		// clients inherit it. Broadcasts the full bundle so client
		// config copies cannot go stale (issue #41).
		public static bool Apply(MoonlitNeighborsPreset preset)
		{
			if (!Enum.IsDefined(typeof(MoonlitNeighborsPreset), preset))
				return false;
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return false; // host rules only
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null)
				return false;

			if (preset != MoonlitNeighborsPreset.Custom)
				WriteBundleToConfig(BundleFor(preset), config);
			// Custom: leave the config exactly as the player set it.
			CurrentPreset = preset;
			Current = ReadBundleFromConfig(config).Knobs;
			config.Preset = preset;
			if (Main.netMode == NetmodeID.Server)
				PresetSystem.Broadcast();
			return true;
		}

		internal static void SetCurrent(MoonlitNeighborsPreset preset)
		{
			CurrentPreset = preset;
			Current = KnobsFor(preset);
		}

		// Mirror live config fields into Current without touching
		// them: manual tweaks keep their (visible) knob values.
		public static void SyncCurrentFromConfig(MoonlitNeighborsPreset preset)
		{
			CurrentPreset = Enum.IsDefined(typeof(MoonlitNeighborsPreset), preset)
				? preset : MoonlitNeighborsPreset.Custom;
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config != null)
				Current = ReadBundleFromConfig(config).Knobs;
		}

		// Which preset the live config currently matches exactly,
		// or Custom. Called on every config change (issue #41).
		public static MoonlitNeighborsPreset Detect()
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null)
				return MoonlitNeighborsPreset.Custom;
			PresetBundle live = ReadBundleFromConfig(config);
			foreach (MoonlitNeighborsPreset preset in Enum.GetValues(typeof(MoonlitNeighborsPreset)))
			{
				if (preset == MoonlitNeighborsPreset.Custom)
					continue;
				if (BundlesMatch(live, BundleFor(preset)))
					return preset;
			}
			return MoonlitNeighborsPreset.Custom;
		}

		private static bool BundlesMatch(PresetBundle a, PresetBundle b) =>
			a.Level == b.Level
			&& a.ProbesEnabled == b.ProbesEnabled
			&& a.CritterWarningsEnabled == b.CritterWarningsEnabled
			&& a.ForecastEnabled == b.ForecastEnabled
			&& Close(a.Knobs.RaidBudgetMultiplier, b.Knobs.RaidBudgetMultiplier)
			&& Close(a.Knobs.AdaptationSpeed, b.Knobs.AdaptationSpeed)
			&& Close(a.Knobs.AttentionGainMultiplier, b.Knobs.AttentionGainMultiplier)
			&& Close(a.Knobs.FleeChanceMultiplier, b.Knobs.FleeChanceMultiplier)
			&& a.Knobs.HollowHoursEnabled == b.Knobs.HollowHoursEnabled
			&& a.Knobs.TributeEnabled == b.Knobs.TributeEnabled
			&& a.Knobs.TowerDefenceEnabled == b.Knobs.TowerDefenceEnabled;

		private static bool Close(float a, float b) => Math.Abs(a - b) < 0.001f;
	}

	// Per-world preset persistence + join/transition sync. The
	// FULL bundle (level, toggles, knobs) is saved and synced,
	// not just the preset name (issue #41).
	//
	// Precedence, stated once: a world's saved bundle WINS over
	// the global server config. ClearWorld writes Vanilla into
	// the live global config and LoadWorldData overwrites it
	// with the world's bundle, so the config menu always shows
	// the loaded world's truth (#41 doctrine). Known side
	// effect: the global config retains the last loaded world's
	// bundle after unload, until another world loads. This is
	// documented behaviour (SHIPPING.md known limits), not a
	// per-player setting: nothing here is player-personal.
	public class PresetSystem : ModSystem
	{
		public const byte SyncPacketId = 0xD3; // D0 player, D1 director, D2 hollow hours

		public override void ClearWorld()
		{
			// New world starts Vanilla; LoadWorldData then restores
			// this world's own bundle over it.
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config != null)
			{
				Presets.WriteBundleToConfig(
					Presets.BundleFor(MoonlitNeighborsPreset.Vanilla), config);
				config.Preset = MoonlitNeighborsPreset.Vanilla;
			}
			Presets.SetCurrent(MoonlitNeighborsPreset.Vanilla);
		}

		public override void SaveWorldData(TagCompound tag)
		{
			tag["preset"] = (int)Presets.CurrentPreset;
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null)
				return;
			Presets.PresetBundle b = Presets.ReadBundleFromConfig(config);
			tag["bundleLevel"] = (int)b.Level;
			tag["bundleProbes"] = b.ProbesEnabled;
			tag["bundleCritters"] = b.CritterWarningsEnabled;
			tag["bundleForecast"] = b.ForecastEnabled;
			tag["knobBudget"] = b.Knobs.RaidBudgetMultiplier;
			tag["knobAdapt"] = b.Knobs.AdaptationSpeed;
			tag["knobAttention"] = b.Knobs.AttentionGainMultiplier;
			tag["knobFlee"] = b.Knobs.FleeChanceMultiplier;
			tag["knobHollow"] = b.Knobs.HollowHoursEnabled;
			tag["knobTribute"] = b.Knobs.TributeEnabled;
			tag["knobTower"] = b.Knobs.TowerDefenceEnabled;
		}

		public override void LoadWorldData(TagCompound tag)
		{
			int value = tag.ContainsKey("preset") ? tag.GetInt("preset")
				: (int)MoonlitNeighborsPreset.Vanilla;
			var preset = Enum.IsDefined(typeof(MoonlitNeighborsPreset), value)
				? (MoonlitNeighborsPreset)value : MoonlitNeighborsPreset.Vanilla;
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null)
			{
				Presets.SetCurrent(preset);
				return;
			}
			if (tag.ContainsKey("bundleLevel"))
			{
				int level = tag.GetInt("bundleLevel");
				var bundle = new Presets.PresetBundle {
					Level = Enum.IsDefined(typeof(MoonlitNeighborsLevel), level)
						? (MoonlitNeighborsLevel)level : MoonlitNeighborsLevel.Stirring,
					ProbesEnabled = tag.GetBool("bundleProbes"),
					CritterWarningsEnabled = tag.GetBool("bundleCritters"),
					ForecastEnabled = tag.GetBool("bundleForecast"),
					Knobs = new PresetKnobs {
						RaidBudgetMultiplier = Safe(tag.GetFloat("knobBudget"), 1f, 0f, 2f),
						AdaptationSpeed = Safe(tag.GetFloat("knobAdapt"), 1f, 0f, 2.5f),
						AttentionGainMultiplier = Safe(tag.GetFloat("knobAttention"), 1f, 0f, 2.5f),
						FleeChanceMultiplier = Safe(tag.GetFloat("knobFlee"), 1f, 0f, 2f),
						HollowHoursEnabled = tag.GetBool("knobHollow"),
						TributeEnabled = tag.GetBool("knobTribute"),
						TowerDefenceEnabled = tag.GetBool("knobTower")
					}
				};
				Presets.WriteBundleToConfig(bundle, config);
			}
			else
			{
				// Legacy save: preset name only. Restore its full
				// bundle so level/toggles cannot leak from the
				// previously loaded world.
				Presets.WriteBundleToConfig(Presets.BundleFor(preset), config);
			}
			config.Preset = preset;
			Presets.SyncCurrentFromConfig(preset);
		}

		private static float Safe(float v, float fallback, float lo, float hi) =>
			float.IsNaN(v) || float.IsInfinity(v)
				? fallback : Math.Clamp(v, lo, hi);

		private static void WriteBundle(BinaryWriter writer)
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			Presets.PresetBundle b = config != null
				? Presets.ReadBundleFromConfig(config)
				: Presets.BundleFor(Presets.CurrentPreset);
			writer.Write((byte)Presets.CurrentPreset);
			writer.Write((byte)b.Level);
			writer.Write(b.ProbesEnabled);
			writer.Write(b.CritterWarningsEnabled);
			writer.Write(b.ForecastEnabled);
			writer.Write(b.Knobs.RaidBudgetMultiplier);
			writer.Write(b.Knobs.AdaptationSpeed);
			writer.Write(b.Knobs.AttentionGainMultiplier);
			writer.Write(b.Knobs.FleeChanceMultiplier);
			writer.Write(b.Knobs.HollowHoursEnabled);
			writer.Write(b.Knobs.TributeEnabled);
			writer.Write(b.Knobs.TowerDefenceEnabled);
		}

		// Returns false on truncated/invalid data; never throws,
		// never applies an undefined enum (issue #42).
		private static bool ReadBundle(BinaryReader reader)
		{
			// 2 bytes + 3 bools + 4 floats + 3 bools = 24 bytes.
			if (reader.BaseStream.Length - reader.BaseStream.Position < 24)
				return false;
			byte presetByte = reader.ReadByte();
			byte levelByte = reader.ReadByte();
			if (!Enum.IsDefined(typeof(MoonlitNeighborsPreset), (int)presetByte)
				|| !Enum.IsDefined(typeof(MoonlitNeighborsLevel), (int)levelByte))
				return false;
			var bundle = new Presets.PresetBundle {
				Level = (MoonlitNeighborsLevel)levelByte,
				ProbesEnabled = reader.ReadBoolean(),
				CritterWarningsEnabled = reader.ReadBoolean(),
				ForecastEnabled = reader.ReadBoolean(),
				Knobs = new PresetKnobs {
					RaidBudgetMultiplier = Safe(reader.ReadSingle(), 1f, 0f, 2f),
					AdaptationSpeed = Safe(reader.ReadSingle(), 1f, 0f, 2.5f),
					AttentionGainMultiplier = Safe(reader.ReadSingle(), 1f, 0f, 2.5f),
					FleeChanceMultiplier = Safe(reader.ReadSingle(), 1f, 0f, 2f),
					HollowHoursEnabled = reader.ReadBoolean(),
					TributeEnabled = reader.ReadBoolean(),
					TowerDefenceEnabled = reader.ReadBoolean()
				}
			};
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config != null)
			{
				Presets.WriteBundleToConfig(bundle, config);
				config.Preset = (MoonlitNeighborsPreset)presetByte;
			}
			Presets.SyncCurrentFromConfig((MoonlitNeighborsPreset)presetByte);
			return true;
		}

		public override void NetSend(BinaryWriter writer) => WriteBundle(writer);

		public override void NetReceive(BinaryReader reader) => ReadBundle(reader);

		internal static void Broadcast()
		{
			if (Main.netMode != NetmodeID.Server || Main.gameMenu)
				return; // load-time: packet not registered yet
			ModPacket packet = ModContent.GetInstance<global::MoonlitNeighbors.MoonlitNeighbors>().GetPacket();
			packet.Write(SyncPacketId);
			WriteBundle(packet);
			packet.Send();
		}

		internal static void HandleSyncPacket(BinaryReader reader, int whoAmI)
		{
			if (Main.netMode != NetmodeID.MultiplayerClient)
				return;
			ReadBundle(reader);
		}
	}
}
