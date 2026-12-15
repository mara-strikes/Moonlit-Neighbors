using System;
using System.Collections.Generic;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.NPCs;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace MoonlitNeighbors.Common.Systems
{
	// One stored rule, in stable identity form (#74): the
	// originating mod's internal name plus the NPC's internal
	// name. Vanilla NPCs use an empty mod name and the NPCID
	// search name. Type ids are never persisted: load order can
	// change and content can be missing, and neither may shift
	// a rule onto a different creature.
	public struct StoredAiRule
	{
		public string Mod;
		public string Name;
		public int Setting; // HostileSetting, TownSetting or CritterSetting by list
	}

	// Owns the three policy layers' data (#74): server defaults
	// come from the native ServerSide ModConfig, world deltas
	// live in versioned world save data, and the session layer
	// is memory-only and dies with the world. Compilation into
	// the flat resolver tables happens once per change, never
	// per tick. Every refresh path (config OnChanged, preset
	// apply via config writes, world load/unload) funnels into
	// the Compile* methods here so the revision the NPC tier
	// caches watch is always the right one.
	public class AiSettingsSystem : ModSystem
	{
		public const int WorldDataVersion = 1;
		public const int MaxTypeRules = 512;

		private static readonly List<StoredAiRule> WorldHostileRules =
			new List<StoredAiRule>();
		private static HostileSetting worldHostileAll = HostileSetting.Inherit;

		public static int WorldRuleCount => WorldHostileRules.Count;

		public override void PostSetupContent() => RefreshServer();

		public override void ClearWorld()
		{
			WorldHostileRules.Clear();
			worldHostileAll = HostileSetting.Inherit;
			FriendlyPolicy.ClearWorld();
			ClearSession();
			CompileWorld();
		}

		public override void OnWorldUnload() => ClearSession();

		// ---- server layer (native config) ----

		public static void RefreshServer()
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null)
				return;
			AiPolicy.Server.All = config.HostileAll;
			FriendlyPolicy.ServerTownAll = config.TownAll;
			FriendlyPolicy.ServerCritterAll = config.CritterAll;

			int capacity = NPCLoader.NPCCount;
			int count = config.TypeRules?.Count ?? 0;
			if (count > MaxTypeRules)
				count = MaxTypeRules;
			var ids = new int[count];
			var settings = new HostileSetting[count];
			int n = 0;
			if (config.TypeRules != null)
			{
				for (int i = 0; i < count; i++)
				{
					var rule = config.TypeRules[i];
					if (rule == null || rule.Npc == null)
						continue;
					int type = rule.Npc.Type;
					if (type < 0)
						continue; // unloaded content: rule stays, inactive
					if (!Enum.IsDefined(typeof(HostileSetting), rule.Setting))
						continue;
					ids[n] = type;
					settings[n] = rule.Setting;
					n++;
				}
			}
			AiPolicy.Server.Compile(capacity,
				n == ids.Length ? ids : Trim(ids, n),
				n == settings.Length ? settings : Trim(settings, n));
			AiPolicy.BumpRevision();
		}

		private static T[] Trim<T>(T[] source, int n)
		{
			var result = new T[n];
			Array.Copy(source, result, n);
			return result;
		}

		// ---- world layer (versioned world data) ----

		public override void SaveWorldData(TagCompound tag)
		{
			tag["aiVersion"] = WorldDataVersion;
			tag["aiAll"] = (int)worldHostileAll;
			tag["aiTownAll"] = (int)FriendlyPolicy.WorldTownAll;
			tag["aiCritterAll"] = (int)FriendlyPolicy.WorldCritterAll;
			var list = new List<TagCompound>();
			for (int i = 0; i < WorldHostileRules.Count; i++)
			{
				StoredAiRule r = WorldHostileRules[i];
				list.Add(new TagCompound
				{
					["mod"] = r.Mod ?? "",
					["name"] = r.Name ?? "",
					["setting"] = r.Setting
				});
			}
			tag["aiRules"] = list;
		}

		public override void LoadWorldData(TagCompound tag)
		{
			WorldHostileRules.Clear();
			worldHostileAll = HostileSetting.Inherit;
			FriendlyPolicy.ClearWorld();
			if (tag.ContainsKey("aiVersion") &&
				tag.GetInt("aiVersion") == WorldDataVersion)
			{
				worldHostileAll = ValidOr(tag.GetInt("aiAll"),
					HostileSetting.Inherit);
				FriendlyPolicy.WorldTownAll = ValidOr(tag.GetInt("aiTownAll"),
					TownSetting.Inherit);
				FriendlyPolicy.WorldCritterAll = ValidOr(
					tag.GetInt("aiCritterAll"), CritterSetting.Inherit);
				if (tag.ContainsKey("aiRules"))
				{
					foreach (TagCompound entry in
						tag.GetList<TagCompound>("aiRules"))
					{
						if (WorldHostileRules.Count >= MaxTypeRules)
							break;
						string name = entry.GetString("name");
						if (string.IsNullOrEmpty(name))
							continue;
						int setting = entry.GetInt("setting");
						if (!Enum.IsDefined(typeof(HostileSetting), setting))
							continue;
						WorldHostileRules.Add(new StoredAiRule
						{
							Mod = entry.GetString("mod") ?? "",
							Name = name,
							Setting = setting
						});
					}
				}
			}
			CompileWorld();
		}

		private static HostileSetting ValidOr(int value, HostileSetting fallback) =>
			Enum.IsDefined(typeof(HostileSetting), value)
				? (HostileSetting)value : fallback;

		private static TownSetting ValidOr(int value, TownSetting fallback) =>
			Enum.IsDefined(typeof(TownSetting), value)
				? (TownSetting)value : fallback;

		private static CritterSetting ValidOr(int value, CritterSetting fallback) =>
			Enum.IsDefined(typeof(CritterSetting), value)
				? (CritterSetting)value : fallback;

		// Resolve stored identities against the content that is
		// actually loaded and compile the world layer. Rules for
		// missing content stay stored and inactive; if the mod
		// returns, the next compile reactivates them untouched.
		public static void CompileWorld()
		{
			AiPolicy.World.All = worldHostileAll;
			int capacity = NPCLoader.NPCCount;
			var ids = new int[WorldHostileRules.Count];
			var settings = new HostileSetting[WorldHostileRules.Count];
			int n = 0;
			for (int i = 0; i < WorldHostileRules.Count; i++)
			{
				StoredAiRule r = WorldHostileRules[i];
				int type = ResolveType(r.Mod, r.Name);
				if (type < 0)
					continue;
				ids[n] = type;
				settings[n] = (HostileSetting)r.Setting;
				n++;
			}
			AiPolicy.World.Compile(capacity,
				n == ids.Length ? ids : Trim(ids, n),
				n == settings.Length ? settings : Trim(settings, n));
			AiPolicy.BumpRevision();
		}

		// ---- stable identity <-> live type id ----

		public static bool TryIdentity(int type, out string mod, out string name)
		{
			mod = "";
			name = null;
			if (type < PolicyLayerRules.MinType)
				return false;
			if (type < NPCID.Count)
			{
				// Most vanilla types resolve through NPCID.Search,
				// but the negative vanilla ids (slime variants and
				// friends) are not in that dictionary. Vanilla ids
				// themselves are stable across versions, so those
				// fall back to an explicit id form instead of
				// losing the rule.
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

		public static int ResolveType(string mod, string name)
		{
			if (string.IsNullOrEmpty(name))
				return -1;
			if (string.IsNullOrEmpty(mod))
			{
				if (name.StartsWith("id:"))
					return int.TryParse(name.Substring(3), out int raw) &&
						raw < NPCID.Count ? raw : -1;
				return NPCID.Search.TryGetId(name, out int id) ? id : -1;
			}
			return ModContent.TryFind<ModNPC>(mod, name, out ModNPC found)
				? found.Type : -1;
		}

		// ---- mutation API (validated by callers, #77) ----

		// Set or clear (Inherit) one world type rule. Returns
		// false when the type has no stable identity.
		public static bool SetWorldTypeRule(int type, HostileSetting setting)
		{
			if (!TryIdentity(type, out string mod, out string name))
				return false;
			for (int i = 0; i < WorldHostileRules.Count; i++)
			{
				StoredAiRule r = WorldHostileRules[i];
				if (r.Mod == mod && r.Name == name)
				{
					if (setting == HostileSetting.Inherit)
						WorldHostileRules.RemoveAt(i);
					else
					{
						r.Setting = (int)setting;
						WorldHostileRules[i] = r;
					}
					CompileWorld();
					return true;
				}
			}
			if (setting == HostileSetting.Inherit)
				return true;
			if (WorldHostileRules.Count >= MaxTypeRules)
				return false;
			WorldHostileRules.Add(new StoredAiRule
			{
				Mod = mod, Name = name, Setting = (int)setting
			});
			CompileWorld();
			return true;
		}

		public static HostileSetting WorldTypeRule(int type)
		{
			if (!TryIdentity(type, out string mod, out string name))
				return HostileSetting.Inherit;
			for (int i = 0; i < WorldHostileRules.Count; i++)
			{
				StoredAiRule r = WorldHostileRules[i];
				if (r.Mod == mod && r.Name == name)
					return (HostileSetting)r.Setting;
			}
			return HostileSetting.Inherit;
		}

		public static void SetWorldAll(HostileSetting setting)
		{
			worldHostileAll = setting;
			CompileWorld();
		}

		// ---- session layer ----

		public static void SetSessionTypeRule(int type, HostileSetting setting)
		{
			// Session rules compile into the session layer's own
			// table, keyed by live type id: they never persist,
			// so identity stability across loads does not apply.
			int capacity = Math.Max(NPCLoader.NPCCount, type + 1);
			// Rebuild from the current table plus this change.
			var ids = new List<int>();
			var settings = new List<HostileSetting>();
			for (int t = PolicyLayerRules.MinType;
				t < AiPolicy.Session.MaxTypeExclusive; t++)
			{
				HostileSetting s = AiPolicy.Session.ForType(t);
				if (s != HostileSetting.Inherit && t != type)
				{
					ids.Add(t);
					settings.Add(s);
				}
			}
			if (setting != HostileSetting.Inherit)
			{
				ids.Add(type);
				settings.Add(setting);
			}
			AiPolicy.Session.Compile(capacity, ids.ToArray(), settings.ToArray());
			AiPolicy.BumpRevision();
		}

		public static void ClearSession()
		{
			AiPolicy.Session.Clear();
			FriendlyPolicy.ClearSession();
			AiPolicy.BumpRevision();
		}
	}
}
