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

	public struct StoredNumericAiRule
	{
		public string Mod;
		public string Name;
		public NumericAiValues Values;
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
		private static readonly List<StoredAiRule> WorldTownRules =
			new List<StoredAiRule>();
		private static readonly List<StoredAiRule> WorldCritterRules =
			new List<StoredAiRule>();
		private static readonly List<StoredAiRule> SessionTownRules =
			new List<StoredAiRule>();
		private static readonly List<StoredAiRule> SessionCritterRules =
			new List<StoredAiRule>();
		private static readonly List<StoredNumericAiRule> WorldNumericRules =
			new List<StoredNumericAiRule>();
		private static readonly List<StoredNumericAiRule> SessionNumericRules =
			new List<StoredNumericAiRule>();
		private static readonly NumericAiLayer ServerNumeric = new NumericAiLayer();
		private static readonly NumericAiLayer WorldNumeric = new NumericAiLayer();
		private static readonly NumericAiLayer SessionNumeric = new NumericAiLayer();
		private static HostileSetting worldHostileAll = HostileSetting.Inherit;

		public static int WorldRuleCount => WorldHostileRules.Count;

		public override void PostSetupContent() => RefreshServer();

		public override void ClearWorld()
		{
			WorldHostileRules.Clear();
			WorldTownRules.Clear();
			WorldCritterRules.Clear();
			WorldNumericRules.Clear();
			worldHostileAll = HostileSetting.Inherit;
			FriendlyPolicy.ClearWorld();
			ClearSession();
			CompileWorld();
			WorldNumeric.Clear();
		}

		public override void OnWorldUnload()
		{
			ClearSession();
			WorldNumericRules.Clear();
			WorldNumeric.Clear();
		}

		// ---- server layer (native config) ----

		public static void RefreshServer()
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null)
				return;
			AiPolicy.Server.All = config.HostileAll;
			PreyMatrix.Compile(config.PreyGroups);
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

			CompileServerNumeric(config.NumericTypeRules);
			AiPolicy.BumpRevision();
		}

		private static void CompileServerNumeric(List<NumericAiTypeRule> rules)
		{
			if (rules == null)
			{
				ServerNumeric.Compile(NPCLoader.NPCCount, null, null);
				return;
			}
			int count = Math.Min(rules.Count, MaxTypeRules);
			var ids = new int[count];
			var values = new NumericAiValues[count];
			int n = 0;
			for (int i = 0; i < count; i++)
			{
				NumericAiTypeRule rule = rules[i];
				if (rule == null || rule.Npc == null)
					continue;
				int type = rule.Npc.Type;
				if (type < 0)
					continue;
				NumericAiValues row = default;
				if (rule.OverrideHungerRatePer60Ticks &&
					NumericAiSettings.IsValidValue(
						NumericAiField.HungerRatePer60Ticks,
						rule.HungerRatePer60Ticks))
					row.Set(NumericAiField.HungerRatePer60Ticks,
						new NumericAiValue { IsSet = true, Value = rule.HungerRatePer60Ticks });
				if (rule.OverridePreyPreferenceWeight &&
					NumericAiSettings.IsValidValue(
						NumericAiField.PreyPreferenceWeight,
						rule.PreyPreferenceWeight))
					row.Set(NumericAiField.PreyPreferenceWeight,
						new NumericAiValue { IsSet = true, Value = rule.PreyPreferenceWeight });
				if (rule.OverrideHomeRadiusTiles &&
					NumericAiSettings.IsValidValue(
						NumericAiField.HomeRadiusTiles,
						rule.HomeRadiusTiles))
					row.Set(NumericAiField.HomeRadiusTiles,
						new NumericAiValue { IsSet = true, Value = rule.HomeRadiusTiles });
				if (rule.OverridePursuitTicks &&
					NumericAiSettings.IsValidValue(NumericAiField.PursuitTicks, rule.PursuitTicks))
					row.Set(NumericAiField.PursuitTicks,
						new NumericAiValue { IsSet = true, Value = rule.PursuitTicks });
				ids[n] = type;
				values[n] = row;
				n++;
			}
			ServerNumeric.Compile(NPCLoader.NPCCount,
				n == ids.Length ? ids : Trim(ids, n),
				n == values.Length ? values : Trim(values, n));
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
			tag["aiTownRules"] = StoreList(WorldTownRules);
			tag["aiCritterRules"] = StoreList(WorldCritterRules);
			// World numeric rules are world-scoped like the
			// setting rules above; without this they silently
			// vanished on unload (OnWorldUnload clears them).
			var numeric = new List<TagCompound>();
			for (int i = 0; i < WorldNumericRules.Count; i++)
			{
				StoredNumericAiRule r = WorldNumericRules[i];
				var entry = new TagCompound
				{
					["mod"] = r.Mod ?? "",
					["name"] = r.Name ?? ""
				};
				foreach (NumericAiField field in
					Enum.GetValues(typeof(NumericAiField)))
				{
					NumericAiValue v = r.Values.For(field);
					if (v.IsSet)
						entry[field.ToString()] = v.Value;
				}
				numeric.Add(entry);
			}
			tag["aiNumericRules"] = numeric;
		}

		private static List<TagCompound> StoreList(List<StoredAiRule> rules)
		{
			var list = new List<TagCompound>();
			for (int i = 0; i < rules.Count; i++)
			{
				StoredAiRule r = rules[i];
				list.Add(new TagCompound
				{
					["mod"] = r.Mod ?? "",
					["name"] = r.Name ?? "",
					["setting"] = r.Setting
				});
			}
			return list;
		}

		private static void LoadList(TagCompound tag, string key,
			List<StoredAiRule> into, Type enumType)
		{
			into.Clear();
			if (!tag.ContainsKey(key))
				return;
			foreach (TagCompound entry in tag.GetList<TagCompound>(key))
			{
				if (into.Count >= MaxTypeRules)
					break;
				string name = entry.GetString("name");
				if (string.IsNullOrEmpty(name))
					continue;
				int setting = entry.GetInt("setting");
				if (!Enum.IsDefined(enumType, setting))
					continue;
				into.Add(new StoredAiRule
				{
					Mod = entry.GetString("mod") ?? "",
					Name = name,
					Setting = setting
				});
			}
		}

		public override void LoadWorldData(TagCompound tag)
		{
			WorldHostileRules.Clear();
			WorldTownRules.Clear();
			WorldCritterRules.Clear();
			WorldNumericRules.Clear();
			WorldNumeric.Clear();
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
				LoadList(tag, "aiTownRules", WorldTownRules, typeof(TownSetting));
				LoadList(tag, "aiCritterRules", WorldCritterRules, typeof(CritterSetting));
				if (tag.ContainsKey("aiNumericRules"))
				{
					foreach (TagCompound entry in
						tag.GetList<TagCompound>("aiNumericRules"))
					{
						if (WorldNumericRules.Count >= MaxTypeRules)
							break;
						string name = entry.GetString("name");
						if (string.IsNullOrEmpty(name))
							continue;
						NumericAiValues values = default;
						foreach (NumericAiField field in
							Enum.GetValues(typeof(NumericAiField)))
						{
							string key = field.ToString();
							if (!entry.ContainsKey(key))
								continue;
							float v = entry.GetFloat(key);
							if (NumericAiSettings.IsValidValue(field, v))
								values.Set(field, new NumericAiValue
								{
									IsSet = true,
									Value = v
								});
						}
						if (values.IsEmpty)
							continue;
						WorldNumericRules.Add(new StoredNumericAiRule
						{
							Mod = entry.GetString("mod") ?? "",
							Name = name,
							Values = values
						});
					}
				}
			}
			CompileWorld();
			CompileNumericRules(WorldNumericRules, WorldNumeric);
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
				if (!TryResolveType(r.Mod, r.Name, out int type))
					continue;
				ids[n] = type;
				settings[n] = (HostileSetting)r.Setting;
				n++;
			}
			AiPolicy.World.Compile(capacity,
				n == ids.Length ? ids : Trim(ids, n),
				n == settings.Length ? settings : Trim(settings, n));
			CompileFriendlyList(WorldTownRules, 1, true);
			CompileFriendlyList(WorldCritterRules, 1, false);
			AiPolicy.BumpRevision();
		}

		private static void CompileFriendlyList(List<StoredAiRule> rules,
			int layer, bool town)
		{
			int capacity = NPCLoader.NPCCount;
			var ids = new int[rules.Count];
			var settings = new int[rules.Count];
			int n = 0;
			for (int i = 0; i < rules.Count; i++)
			{
				if (!TryResolveType(rules[i].Mod, rules[i].Name, out int type))
					continue;
				ids[n] = type;
				settings[n] = rules[i].Setting;
				n++;
			}
			if (n != ids.Length)
			{
				var tIds = new int[n]; Array.Copy(ids, tIds, n);
				var tSettings = new int[n]; Array.Copy(settings, tSettings, n);
				ids = tIds; settings = tSettings;
			}
			if (town)
				FriendlyPolicy.CompileTown(layer, capacity, ids, settings);
			else
				FriendlyPolicy.CompileCritter(layer, capacity, ids, settings);
		}

		private static bool SetRuleInList(List<StoredAiRule> rules, int type,
			int setting, int inheritValue)
		{
			if (!TryIdentity(type, out string mod, out string name))
				return false;
			for (int i = 0; i < rules.Count; i++)
			{
				StoredAiRule r = rules[i];
				if (r.Mod == mod && r.Name == name)
				{
					if (setting == inheritValue)
						rules.RemoveAt(i);
					else
					{
						r.Setting = setting;
						rules[i] = r;
					}
					return true;
				}
			}
			if (setting == inheritValue)
				return true;
			if (rules.Count >= MaxTypeRules)
				return false;
			rules.Add(new StoredAiRule { Mod = mod, Name = name, Setting = setting });
			return true;
		}

		public static bool SetWorldTownTypeRule(int type, TownSetting setting)
		{
			if (!SetRuleInList(WorldTownRules, type, (int)setting, (int)TownSetting.Inherit))
				return false;
			CompileFriendlyList(WorldTownRules, 1, true);
			AiPolicy.BumpRevision();
			return true;
		}

		public static bool SetWorldCritterTypeRule(int type, CritterSetting setting)
		{
			if (!SetRuleInList(WorldCritterRules, type, (int)setting, (int)CritterSetting.Inherit))
				return false;
			CompileFriendlyList(WorldCritterRules, 1, false);
			AiPolicy.BumpRevision();
			return true;
		}

		public static void SetSessionTownTypeRule(int type, TownSetting setting)
		{
			SetRuleInList(SessionTownRules, type, (int)setting, (int)TownSetting.Inherit);
			CompileFriendlyList(SessionTownRules, 2, true);
			AiPolicy.BumpRevision();
		}

		public static void SetSessionCritterTypeRule(int type, CritterSetting setting)
		{
			SetRuleInList(SessionCritterRules, type, (int)setting, (int)CritterSetting.Inherit);
			CompileFriendlyList(SessionCritterRules, 2, false);
			AiPolicy.BumpRevision();
		}

		// ---- stable identity <-> live type id ----

		public static bool TryIdentity(int type, out string mod, out string name)
		{
			mod = "";
			name = null;
			if (type <= NPCID.NegativeIDCount)
				return false;
			if (type < NPCID.Count)
			{
				// Most vanilla types resolve through NPCID.Search,
				// but the negative vanilla ids (slime variants and
				// friends) are not in that dictionary. Vanilla ids
				// themselves are stable across versions, so those
				// fall back to an explicit id form instead of
				// losing the rule.
				if (NPCID.Search.TryGetName(type, out name))
					return true;
				if (type >= 0) return false;
				name = "id:" + type;
				return true;
			}
			ModNPC modNpc = ModContent.GetModNPC(type);
			if (modNpc == null || modNpc.Mod == null)
				return false;
			mod = modNpc.Mod.Name;
			name = modNpc.Name;
			return true;
		}

		public static int ResolveType(string mod, string name) =>
			TryResolveType(mod, name, out int type) ? type : -1;

		// -1 is a real vanilla type, so "not found" cannot be a
		// sentinel value: callers that compile rules must use
		// this form, or negative vanilla types silently drop.
		public static bool TryResolveType(string mod, string name, out int type)
		{
			type = 0;
			if (string.IsNullOrEmpty(name))
				return false;
			if (string.IsNullOrEmpty(mod))
			{
				if (name.StartsWith("id:"))
					return int.TryParse(name.Substring(3), out type) &&
						type < NPCID.Count && type > NPCID.NegativeIDCount &&
						(type < 0 || NPCID.Search.ContainsId(type));
				return NPCID.Search.TryGetId(name, out type) &&
					type > NPCID.NegativeIDCount && type < NPCID.Count;
			}
			if (ModContent.TryFind<ModNPC>(mod, name, out ModNPC found))
			{
				type = found.Type;
				return true;
			}
			return false;
		}

		private static void CompileNumericRules(
			List<StoredNumericAiRule> rules, NumericAiLayer layer)
		{
			var ids = new int[rules.Count];
			var values = new NumericAiValues[rules.Count];
			int n = 0;
			for (int i = 0; i < rules.Count; i++)
			{
				StoredNumericAiRule rule = rules[i];
				if (!TryResolveType(rule.Mod, rule.Name, out int type))
					continue;
				ids[n] = type;
				values[n] = rule.Values;
				n++;
			}
			layer.Compile(NPCLoader.NPCCount,
				n == ids.Length ? ids : Trim(ids, n),
				n == values.Length ? values : Trim(values, n));
		}

		private static bool SetNumericRuleInList(
			List<StoredNumericAiRule> rules, int type,
			NumericAiField field, float? value)
		{
			if (!NumericAiSettings.IsValidField(field) ||
				(value.HasValue &&
				 !NumericAiSettings.IsValidValue(field, value.Value)) ||
				!TryIdentity(type, out string mod, out string name))
				return false;

			for (int i = 0; i < rules.Count; i++)
			{
				StoredNumericAiRule rule = rules[i];
				if (rule.Mod != mod || rule.Name != name)
					continue;
				rule.Values.Set(field, value.HasValue
					? new NumericAiValue { IsSet = true, Value = value.Value }
					: default);
				if (rule.Values.IsEmpty)
					rules.RemoveAt(i);
				else
					rules[i] = rule;
				return true;
			}

			if (!value.HasValue)
				return true;
			if (rules.Count >= MaxTypeRules)
				return false;
			NumericAiValues values = default;
			values.Set(field, new NumericAiValue
			{
				IsSet = true,
				Value = value.Value
			});
			rules.Add(new StoredNumericAiRule
			{
				Mod = mod,
				Name = name,
				Values = values
			});
			return true;
		}

		public static bool SetWorldNumericRule(int type,
			NumericAiField field, float? value)
		{
			if (!SetNumericRuleInList(WorldNumericRules, type, field, value))
				return false;
			CompileNumericRules(WorldNumericRules, WorldNumeric);
			AiPolicy.BumpRevision();
			return true;
		}

		public static bool SetSessionNumericRule(int type,
			NumericAiField field, float? value)
		{
			if (!SetNumericRuleInList(SessionNumericRules, type, field, value))
				return false;
			CompileNumericRules(SessionNumericRules, SessionNumeric);
			AiPolicy.BumpRevision();
			return true;
		}

		public static bool TryResolveNumericValue(int type,
			NumericAiField field, out ResolvedNumericAiValue resolved)
		{
			if (!NumericAiSettings.IsValidField(field))
			{
				resolved = default;
				return false;
			}
			if (SessionNumeric.TryGet(type, field, out float value))
			{
				resolved = new ResolvedNumericAiValue
				{
					Value = value,
					Source = NumericAiSource.Session
				};
				return true;
			}
			if (WorldNumeric.TryGet(type, field, out value))
			{
				resolved = new ResolvedNumericAiValue
				{
					Value = value,
					Source = NumericAiSource.World
				};
				return true;
			}
			if (ServerNumeric.TryGet(type, field, out value))
			{
				resolved = new ResolvedNumericAiValue
				{
					Value = value,
					Source = NumericAiSource.Server
				};
				return true;
			}
			resolved = new ResolvedNumericAiValue
			{
				Value = NumericAiSettings.BuiltInDefault(field),
				Source = NumericAiSource.BuiltIn
			};
			return true;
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
			SessionTownRules.Clear();
			SessionCritterRules.Clear();
			SessionNumericRules.Clear();
			SessionNumeric.Clear();
			FriendlyPolicy.ClearSession();
			AiPolicy.BumpRevision();
		}
	}
}
