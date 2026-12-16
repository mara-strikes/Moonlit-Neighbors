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
		private static readonly List<StoredAiRule> WorldTownRules =
			new List<StoredAiRule>();
		private static readonly List<StoredAiRule> WorldCritterRules =
			new List<StoredAiRule>();
		private static readonly List<StoredAiRule> SessionTownRules =
			new List<StoredAiRule>();
		private static readonly List<StoredAiRule> SessionCritterRules =
			new List<StoredAiRule>();
		private static HostileSetting worldHostileAll = HostileSetting.Inherit;

		public static int WorldRuleCount => WorldHostileRules.Count;

		public static int SessionTownRuleCount => SessionTownRules.Count;

		public static int SessionCritterRuleCount => SessionCritterRules.Count;

		public override void PostSetupContent() => RefreshServer();

		public override void ClearWorld()
		{
			WorldHostileRules.Clear();
			WorldTownRules.Clear();
			WorldCritterRules.Clear();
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
			tag["aiTownRules"] = StoreList(WorldTownRules);
			tag["aiCritterRules"] = StoreList(WorldCritterRules);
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
			CompileWorldTables();
			AiPolicy.BumpRevision();
		}

		private static void CompileWorldTables()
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

		public static bool SetSessionTownTypeRule(int type, TownSetting setting)
		{
			if (!SetRuleInList(SessionTownRules, type, (int)setting, (int)TownSetting.Inherit))
				return false;
			CompileFriendlyList(SessionTownRules, 2, true);
			AiPolicy.BumpRevision();
			return true;
		}

		public static bool SetSessionCritterTypeRule(int type, CritterSetting setting)
		{
			if (!SetRuleInList(SessionCritterRules, type, (int)setting, (int)CritterSetting.Inherit))
				return false;
			CompileFriendlyList(SessionCritterRules, 2, false);
			AiPolicy.BumpRevision();
			return true;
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
						type < NPCID.Count && type >= PolicyLayerRules.MinType;
				return NPCID.Search.TryGetId(name, out type);
			}
			if (ModContent.TryFind<ModNPC>(mod, name, out ModNPC found))
			{
				type = found.Type;
				return true;
			}
			return false;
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

		public static bool SetSessionTypeRule(int type, HostileSetting setting)
		{
			bool exists = AiPolicy.Session.ForType(type) != HostileSetting.Inherit;
			if (setting != HostileSetting.Inherit && !exists &&
				CountSessionHostileRules() >= MaxTypeRules)
				return false;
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
			return true;
		}

		public static int CountSessionHostileRules()
		{
			int count = 0;
			for (int t = PolicyLayerRules.MinType;
				t < AiPolicy.Session.MaxTypeExclusive; t++)
				if (AiPolicy.Session.ForType(t) != HostileSetting.Inherit)
					count++;
			return count;
		}

		// ---- staged batch (#104) ----
		// A batch stages into bounded sparse copies of only the
		// lists it touches. Duplicates collapse last-wins and
		// no-ops drop out before any live list is touched, so a
		// rejected batch leaves rules, revision and undo exactly
		// as they were. Commit swaps the copies in, compiles each
		// changed table once and bumps the revision once.
		public sealed class AiRuleBatchStage
		{
			internal List<StoredAiRule> WorldHostile;
			internal List<StoredAiRule> WorldTown;
			internal List<StoredAiRule> WorldCritter;
			internal List<StoredAiRule> SessionTown;
			internal List<StoredAiRule> SessionCritter;
			internal List<int> SessionHostileTypes;
			internal List<HostileSetting> SessionHostileSettings;
			internal AiChangeRequest[] EffectiveChanges;
			internal int[] PreviousSettings;
			public bool HasChanges =>
				EffectiveChanges != null && EffectiveChanges.Length > 0;
		}

		private static int ListId(AiRuleKind kind, AiScope scope) =>
			kind switch
			{
				AiRuleKind.Hostile => scope == AiScope.World ? 0 : 5,
				AiRuleKind.Town => scope == AiScope.World ? 1 : 3,
				AiRuleKind.Critter => scope == AiScope.World ? 2 : 4,
				_ => -1
			};

		private static bool ApplyStagedEdit(List<StoredAiRule> list,
			string mod, string name, int setting)
		{
			for (int i = 0; i < list.Count; i++)
			{
				StoredAiRule r = list[i];
				if (r.Mod == mod && r.Name == name)
				{
					if (setting == 0)
						list.RemoveAt(i);
					else
					{
						r.Setting = setting;
						list[i] = r;
					}
					return true;
				}
			}
			if (setting == 0)
				return true;
			list.Add(new StoredAiRule { Mod = mod, Name = name, Setting = setting });
			return true;
		}

		public static bool TryStageBatch(AiChangeRequest[] requests,
			out AiRuleBatchStage stage)
		{
			stage = null;
			if (requests == null || requests.Length == 0)
				return false;
			var mods = new string[requests.Length];
			var names = new string[requests.Length];
			for (int i = 0; i < requests.Length; i++)
			{
				AiChangeRequest r = requests[i];
				if (!Enum.IsDefined(typeof(AiRuleKind), r.Kind) ||
					!Enum.IsDefined(typeof(AiScope), r.Scope) ||
					!AiMutation.SettingInRangePublic(r.Kind, r.Setting) ||
					!TryIdentity(r.Type, out mods[i], out names[i]))
					return false;
			}
			// Collapse duplicate keys last-wins, then drop no-ops
			// against the live setting.
			var effective = new List<AiChangeRequest>();
			var effMods = new List<string>();
			var effNames = new List<string>();
			for (int i = 0; i < requests.Length; i++)
			{
				int found = -1;
				for (int j = 0; j < effective.Count; j++)
				{
					AiChangeRequest e = effective[j];
					if (e.Type == requests[i].Type &&
						e.Kind == requests[i].Kind &&
						e.Scope == requests[i].Scope)
					{
						found = j;
						break;
					}
				}
				if (found >= 0)
				{
					AiChangeRequest e = effective[found];
					e.Setting = requests[i].Setting;
					effective[found] = e;
				}
				else
				{
					effective.Add(requests[i]);
					effMods.Add(mods[i]);
					effNames.Add(names[i]);
				}
			}
			var kept = new List<AiChangeRequest>();
			var keptMods = new List<string>();
			var keptNames = new List<string>();
			var previous = new List<int>();
			for (int i = 0; i < effective.Count; i++)
			{
				AiChangeRequest e = effective[i];
				int prev = AiMutation.CurrentSetting(e.Type, e.Kind, e.Scope);
				if (prev == e.Setting)
					continue;
				kept.Add(e);
				keptMods.Add(effMods[i]);
				keptNames.Add(effNames[i]);
				previous.Add(prev);
			}
			stage = new AiRuleBatchStage
			{
				EffectiveChanges = kept.ToArray(),
				PreviousSettings = previous.ToArray()
			};
			for (int i = 0; i < kept.Count; i++)
			{
				AiChangeRequest e = kept[i];
				switch (ListId(e.Kind, e.Scope))
				{
					case 0:
						stage.WorldHostile ??= new List<StoredAiRule>(WorldHostileRules);
						ApplyStagedEdit(stage.WorldHostile, keptMods[i], keptNames[i], e.Setting);
						break;
					case 1:
						stage.WorldTown ??= new List<StoredAiRule>(WorldTownRules);
						ApplyStagedEdit(stage.WorldTown, keptMods[i], keptNames[i], e.Setting);
						break;
					case 2:
						stage.WorldCritter ??= new List<StoredAiRule>(WorldCritterRules);
						ApplyStagedEdit(stage.WorldCritter, keptMods[i], keptNames[i], e.Setting);
						break;
					case 3:
						stage.SessionTown ??= new List<StoredAiRule>(SessionTownRules);
						ApplyStagedEdit(stage.SessionTown, keptMods[i], keptNames[i], e.Setting);
						break;
					case 4:
						stage.SessionCritter ??= new List<StoredAiRule>(SessionCritterRules);
						ApplyStagedEdit(stage.SessionCritter, keptMods[i], keptNames[i], e.Setting);
						break;
					case 5:
						if (stage.SessionHostileTypes == null)
						{
							stage.SessionHostileTypes = new List<int>();
							stage.SessionHostileSettings = new List<HostileSetting>();
							for (int t = PolicyLayerRules.MinType;
								t < AiPolicy.Session.MaxTypeExclusive; t++)
							{
								HostileSetting s = AiPolicy.Session.ForType(t);
								if (s != HostileSetting.Inherit)
								{
									stage.SessionHostileTypes.Add(t);
									stage.SessionHostileSettings.Add(s);
								}
							}
						}
						ApplyStagedHostileEdit(stage, e.Type, (HostileSetting)e.Setting);
						break;
					default:
						stage = null;
						return false;
				}
			}
			if ((stage.WorldHostile != null && stage.WorldHostile.Count > MaxTypeRules) ||
				(stage.WorldTown != null && stage.WorldTown.Count > MaxTypeRules) ||
				(stage.WorldCritter != null && stage.WorldCritter.Count > MaxTypeRules) ||
				(stage.SessionTown != null && stage.SessionTown.Count > MaxTypeRules) ||
				(stage.SessionCritter != null && stage.SessionCritter.Count > MaxTypeRules) ||
				(stage.SessionHostileTypes != null && stage.SessionHostileTypes.Count > MaxTypeRules))
			{
				stage = null;
				return false;
			}
			return true;
		}

		private static void ApplyStagedHostileEdit(AiRuleBatchStage stage,
			int type, HostileSetting setting)
		{
			for (int i = 0; i < stage.SessionHostileTypes.Count; i++)
			{
				if (stage.SessionHostileTypes[i] == type)
				{
					if (setting == HostileSetting.Inherit)
					{
						stage.SessionHostileTypes.RemoveAt(i);
						stage.SessionHostileSettings.RemoveAt(i);
					}
					else
						stage.SessionHostileSettings[i] = setting;
					return;
				}
			}
			if (setting == HostileSetting.Inherit)
				return;
			stage.SessionHostileTypes.Add(type);
			stage.SessionHostileSettings.Add(setting);
		}

		public static bool CommitStagedBatch(AiRuleBatchStage stage)
		{
			if (stage == null)
				return false;
			if (!stage.HasChanges)
				return true;
			bool worldTouched = stage.WorldHostile != null ||
				stage.WorldTown != null || stage.WorldCritter != null;
			ReplaceList(WorldHostileRules, stage.WorldHostile);
			ReplaceList(WorldTownRules, stage.WorldTown);
			ReplaceList(WorldCritterRules, stage.WorldCritter);
			ReplaceList(SessionTownRules, stage.SessionTown);
			ReplaceList(SessionCritterRules, stage.SessionCritter);
			if (worldTouched)
				CompileWorldTables();
			if (stage.SessionTown != null)
				CompileFriendlyList(SessionTownRules, 2, true);
			if (stage.SessionCritter != null)
				CompileFriendlyList(SessionCritterRules, 2, false);
			if (stage.SessionHostileTypes != null)
			{
				int capacity = NPCLoader.NPCCount;
				for (int i = 0; i < stage.SessionHostileTypes.Count; i++)
					capacity = Math.Max(capacity, stage.SessionHostileTypes[i] + 1);
				AiPolicy.Session.Compile(capacity,
					stage.SessionHostileTypes.ToArray(),
					stage.SessionHostileSettings.ToArray());
			}
			AiPolicy.BumpRevision();
			return true;
		}

		private static void ReplaceList(List<StoredAiRule> live,
			List<StoredAiRule> staged)
		{
			if (staged == null)
				return;
			live.Clear();
			live.AddRange(staged);
		}

		public static void ClearSession()
		{
			AiPolicy.Session.Clear();
			SessionTownRules.Clear();
			SessionCritterRules.Clear();
			FriendlyPolicy.ClearSession();
			AiPolicy.BumpRevision();
		}
	}
}
