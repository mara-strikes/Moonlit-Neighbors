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

	// Complete snapshot of the world+session layers (#98):
	// every stored rule plus the six global (All) defaults.
	// Rules travel in live type-id form; a stored rule whose
	// content is not loaded here cannot be encoded and is
	// counted as unresolved by the collector, never silently
	// dropped from the stored lists.
	public struct AiSnapshotNumericRule
	{
		public int Type;
		public AiScope Scope;
		public NumericAiValues Values;
	}

	public sealed class AiSnapshotData
	{
		public HostileSetting WorldHostileAll = HostileSetting.Inherit;
		public TownSetting WorldTownAll = TownSetting.Inherit;
		public CritterSetting WorldCritterAll = CritterSetting.Inherit;
		public HostileSetting SessionHostileAll = HostileSetting.Inherit;
		public TownSetting SessionTownAll = TownSetting.Inherit;
		public CritterSetting SessionCritterAll = CritterSetting.Inherit;
		public readonly System.Collections.Generic.List<AiChangeRequest> Rules =
			new System.Collections.Generic.List<AiChangeRequest>();
		// World+session numeric rules (#98): a late joiner
		// must not keep stale local numeric values, or miss
		// the server's, just because the categorical rules
		// replaced whole. The server numeric layer is local
		// config and never travels.
		public readonly System.Collections.Generic.List<AiSnapshotNumericRule>
			NumericRules =
				new System.Collections.Generic.List<AiSnapshotNumericRule>();
		// Sender-side only: stored rules skipped because their
		// mod/content is not loaded on the sender (inactive
		// there exactly as here). Kept on the sender untouched.
		public int UnresolvedRules;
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
		// Consistent total cap (#98): six stored lists (world +
		// session, one per kind), each capped at MaxTypeRules at
		// edit time, so a complete snapshot is always at most
		// this many rules and is never truncated to fit.
		public const int MaxSnapshotRules = MaxTypeRules * 6;
		// Two numeric lists (world + session), same per-list
		// edit-time cap, same complete-or-not-sent rule.
		public const int MaxSnapshotNumericRules = MaxTypeRules * 2;

		private static readonly List<StoredAiRule> WorldHostileRules =
			new List<StoredAiRule>();
		private static readonly List<StoredAiRule> WorldTownRules =
			new List<StoredAiRule>();
		private static readonly List<StoredAiRule> WorldCritterRules =
			new List<StoredAiRule>();
		private static readonly List<StoredAiRule> SessionHostileRules =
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

		public static int StoredRuleCount =>
			WorldHostileRules.Count + WorldTownRules.Count +
			WorldCritterRules.Count + SessionHostileRules.Count +
			SessionTownRules.Count + SessionCritterRules.Count;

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
			// Clean reset (#74): the world layer dies with the
			// world, exactly like the session layer and the
			// world numeric rules. Leaving the stored hostile/
			// town/critter deltas (and their compiled tables)
			// alive past unload meant the menu and the next
			// world's pre-load window ran on the previous
			// world's rules with a stale revision. SaveWorldData
			// has already run by unload, so clearing here
			// cannot eat the saved deltas.
			ClearSession();
			WorldHostileRules.Clear();
			WorldTownRules.Clear();
			WorldCritterRules.Clear();
			WorldNumericRules.Clear();
			worldHostileAll = HostileSetting.Inherit;
			FriendlyPolicy.ClearWorld();
			CompileWorld();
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
					// Unloaded content: rule stays in config,
					// inactive until it returns. Negative ids
					// are NOT unloaded -- vanilla slime variants
					// live below zero (GreenSlime is -3) and the
					// resolver table is offset for them (#74).
					if (rule.Npc.IsUnloaded)
						continue;
					int type = rule.Npc.Type;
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
				// Same negative-vanilla rule as RefreshServer:
				// only genuinely unloaded content is inactive.
				if (rule.Npc.IsUnloaded)
					continue;
				int type = rule.Npc.Type;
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

		// Stored identities are bounded (#74): a hand-edited or
		// corrupt save must not park unbounded strings in the
		// rule lists. Real mod/internal names are far shorter.
		private const int MaxStoredModLength = 128;
		private const int MaxStoredNameLength = 256;

		private static bool ValidStoredIdentity(string mod, string name) =>
			!string.IsNullOrEmpty(name) &&
			name.Length <= MaxStoredNameLength &&
			(mod == null || mod.Length <= MaxStoredModLength);

		private static void LoadList(TagCompound tag, string key,
			List<StoredAiRule> into, Type enumType)
		{
			into.Clear();
			if (!tag.ContainsKey(key))
				return;
			foreach (TagCompound entry in tag.GetList<TagCompound>(key))
			{
				string mod = entry.GetString("mod") ?? "";
				string name = entry.GetString("name");
				if (!ValidStoredIdentity(mod, name))
					continue;
				int setting = entry.GetInt("setting");
				if (!Enum.IsDefined(enumType, setting))
					continue;
				// Duplicates validate to one rule, last wins --
				// the same winner Compile would pick. Keeping
				// both was worse than untidy: SetRuleInList
				// edits the first match while Compile applies
				// the last, so a duplicated save silently
				// ignored every later edit to that type (#74).
				for (int i = into.Count - 1; i >= 0; i--)
				{
					if (into[i].Mod == mod && into[i].Name == name)
						into.RemoveAt(i);
				}
				if (into.Count >= MaxTypeRules)
					break;
				into.Add(new StoredAiRule
				{
					Mod = mod,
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
				LoadList(tag, "aiRules", WorldHostileRules,
					typeof(HostileSetting));
				LoadList(tag, "aiTownRules", WorldTownRules, typeof(TownSetting));
				LoadList(tag, "aiCritterRules", WorldCritterRules, typeof(CritterSetting));
				if (tag.ContainsKey("aiNumericRules"))
				{
					foreach (TagCompound entry in
						tag.GetList<TagCompound>("aiNumericRules"))
					{
						string mod = entry.GetString("mod") ?? "";
						string name = entry.GetString("name");
						if (!ValidStoredIdentity(mod, name))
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
						// Duplicates: last wins, one stored rule
						// (same validation as LoadList, #74).
						for (int i = WorldNumericRules.Count - 1;
							i >= 0; i--)
						{
							if (WorldNumericRules[i].Mod == mod &&
								WorldNumericRules[i].Name == name)
								WorldNumericRules.RemoveAt(i);
						}
						if (WorldNumericRules.Count >= MaxTypeRules)
							break;
						WorldNumericRules.Add(new StoredNumericAiRule
						{
							Mod = mod,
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

		private static List<StoredAiRule> RuleList(AiRuleKind kind,
			AiScope scope)
		{
			if (scope == AiScope.World)
			{
				return kind switch
				{
					AiRuleKind.Hostile => WorldHostileRules,
					AiRuleKind.Town => WorldTownRules,
					_ => WorldCritterRules
				};
			}
			return kind switch
			{
				AiRuleKind.Hostile => SessionHostileRules,
				AiRuleKind.Town => SessionTownRules,
				_ => SessionCritterRules
			};
		}

		// Staged batch commit (#104): the one path batch edits,
		// batch undo and delta mirroring land through. Changes
		// are deduped by stored identity (last change to a key
		// wins), no-ops against the stored value are skipped,
		// and the survivors are applied to bounded sparse
		// copies of only the lists they touch. Final capacity
		// is validated on the copies - a mixed batch that
		// removes one rule and adds another at the limit lands
		// whole, in any member order - and only then are the
		// copies swapped in, each changed table compiled once,
		// and exactly one revision published. Any rejection
		// (bad kind/scope/setting, no stable identity, final
		// list over MaxTypeRules) touches nothing: no list, no
		// compiled table, no revision, and the caller's undo
		// entry is left exactly as it was. A list already over
		// the cap (hand-edited save only; the setters and the
		// snapshot swap both refuse to create one) may shrink
		// but never grow. effective/previousSettings report
		// the deduped, non-no-op changes and the stored values
		// they replaced (last duplicate wins, as in Compile),
		// which is what an undo entry must restore. An
		// all-no-op batch succeeds with effective empty and
		// publishes no revision.
		public static bool TryApplyRuleBatch(AiChangeRequest[] changes,
			out AiChangeRequest[] effective, out int[] previousSettings)
		{
			effective = Array.Empty<AiChangeRequest>();
			previousSettings = Array.Empty<int>();
			if (changes == null || changes.Length == 0)
				return false;
			var staged = new List<AiChangeRequest>();
			var stagedMod = new List<string>();
			var stagedName = new List<string>();
			var indexByKey =
				new Dictionary<(byte, byte, string, string), int>();
			for (int i = 0; i < changes.Length; i++)
			{
				AiChangeRequest c = changes[i];
				if (!Enum.IsDefined(typeof(AiRuleKind), c.Kind) ||
					!Enum.IsDefined(typeof(AiScope), c.Scope) ||
					!AiMutation.SettingInRange(c.Kind, c.Setting))
					return false;
				if (!TryIdentity(c.Type, out string mod, out string name))
					return false;
				var key = ((byte)c.Kind, (byte)c.Scope, mod, name);
				if (indexByKey.TryGetValue(key, out int at))
				{
					staged[at] = c; // last change to a key wins
				}
				else
				{
					indexByKey[key] = staged.Count;
					staged.Add(c);
					stagedMod.Add(mod);
					stagedName.Add(name);
				}
			}
			var kept = new List<AiChangeRequest>();
			var keptMod = new List<string>();
			var keptName = new List<string>();
			var previous = new List<int>();
			for (int i = 0; i < staged.Count; i++)
			{
				List<StoredAiRule> rules =
					RuleList(staged[i].Kind, staged[i].Scope);
				int stored = 0; // Inherit in every rule enum
				for (int j = 0; j < rules.Count; j++)
				{
					if (rules[j].Mod == stagedMod[i] &&
						rules[j].Name == stagedName[i])
						stored = rules[j].Setting;
				}
				if (staged[i].Setting == stored)
					continue; // no-op: never staged, never compiled
				kept.Add(staged[i]);
				keptMod.Add(stagedMod[i]);
				keptName.Add(stagedName[i]);
				previous.Add(stored);
			}
			if (kept.Count == 0)
				return true;
			var copies =
				new Dictionary<List<StoredAiRule>, List<StoredAiRule>>();
			for (int i = 0; i < kept.Count; i++)
			{
				List<StoredAiRule> rules =
					RuleList(kept[i].Kind, kept[i].Scope);
				if (!copies.TryGetValue(rules,
						out List<StoredAiRule> copy))
				{
					copy = new List<StoredAiRule>(rules);
					copies[rules] = copy;
				}
				// Remove every stored entry for the key (a
				// hand-edited duplicate collapses too), then
				// add the final value unless it is Inherit.
				for (int j = copy.Count - 1; j >= 0; j--)
				{
					if (copy[j].Mod == keptMod[i] &&
						copy[j].Name == keptName[i])
						copy.RemoveAt(j);
				}
				if (kept[i].Setting != 0)
				{
					copy.Add(new StoredAiRule
					{
						Mod = keptMod[i],
						Name = keptName[i],
						Setting = kept[i].Setting
					});
				}
			}
			foreach (KeyValuePair<List<StoredAiRule>,
					List<StoredAiRule>> pair in copies)
			{
				if (pair.Value.Count > MaxTypeRules &&
					pair.Value.Count > pair.Key.Count)
					return false; // final capacity: nothing swapped
			}
			foreach (KeyValuePair<List<StoredAiRule>,
					List<StoredAiRule>> pair in copies)
			{
				pair.Key.Clear();
				pair.Key.AddRange(pair.Value);
			}
			// Compile each changed table once and publish one
			// revision for the whole batch. CompileWorld also
			// compiles the world friendly lists, so those are
			// only compiled separately when it did not run.
			AiPolicy.BeginRevisionBatch();
			if (copies.ContainsKey(WorldHostileRules))
			{
				CompileWorld();
			}
			else
			{
				if (copies.ContainsKey(WorldTownRules))
					CompileFriendlyList(WorldTownRules, 1, true);
				if (copies.ContainsKey(WorldCritterRules))
					CompileFriendlyList(WorldCritterRules, 1, false);
			}
			if (copies.ContainsKey(SessionHostileRules))
				CompileSessionHostile();
			if (copies.ContainsKey(SessionTownRules))
				CompileFriendlyList(SessionTownRules, 2, true);
			if (copies.ContainsKey(SessionCritterRules))
				CompileFriendlyList(SessionCritterRules, 2, false);
			AiPolicy.BumpRevision();
			AiPolicy.EndRevisionBatch(true);
			effective = kept.ToArray();
			previousSettings = previous.ToArray();
			return true;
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
				// losing the rule. Unsupported ids are rejected,
				// never probed: GetName throws on them, which
				// crashed catalog index builds that scan from
				// MinType (#100).
				if (NPCID.Search.TryGetName(type, out name))
					return true;
				if (type >= 0)
					return false;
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
						type < NPCID.Count
						&& type > NPCID.NegativeIDCount
						&& (type < 0 || NPCID.Search.ContainsId(type));
				return NPCID.Search.TryGetId(name, out type)
					&& type > NPCID.NegativeIDCount
					&& type < NPCID.Count;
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

		// Session rules are stored in the same stable identity
		// form as world rules (#98), even though they never
		// persist: one bounded, directly enumerable list per
		// kind shares the edit-time cap, the compile path and
		// the atomic snapshot swap with the world layer.
		public static bool SetSessionTypeRule(int type, HostileSetting setting)
		{
			if (!SetRuleInList(SessionHostileRules, type, (int)setting, (int)HostileSetting.Inherit))
				return false;
			CompileSessionHostile();
			AiPolicy.BumpRevision();
			return true;
		}

		private static void CompileSessionHostile()
		{
			int capacity = NPCLoader.NPCCount;
			var ids = new int[SessionHostileRules.Count];
			var settings = new HostileSetting[SessionHostileRules.Count];
			int n = 0;
			for (int i = 0; i < SessionHostileRules.Count; i++)
			{
				StoredAiRule r = SessionHostileRules[i];
				if (!TryResolveType(r.Mod, r.Name, out int type))
					continue;
				ids[n] = type;
				settings[n] = (HostileSetting)r.Setting;
				n++;
			}
			AiPolicy.Session.Compile(capacity,
				n == ids.Length ? ids : Trim(ids, n),
				n == settings.Length ? settings : Trim(settings, n));
		}

		// ---- complete snapshot (#98) ----

		// Enumerate the stored lists directly: O(stored rules),
		// never a walk of the whole type catalog searching the
		// stored lists per id. Returns false (and sends
		// nothing) if any list somehow exceeds its cap: the
		// snapshot is complete or it is not sent at all.
		// Duplicate stored identities (hand-edited saves only;
		// the setters dedupe) collapse last-wins, exactly as
		// the table compile resolves them.
		public static bool TryCollectSnapshot(out AiSnapshotData snapshot)
		{
			snapshot = new AiSnapshotData
			{
				WorldHostileAll = worldHostileAll,
				WorldTownAll = FriendlyPolicy.WorldTownAll,
				WorldCritterAll = FriendlyPolicy.WorldCritterAll,
				SessionHostileAll = AiPolicy.Session.All,
				SessionTownAll = FriendlyPolicy.SessionTownAll,
				SessionCritterAll = FriendlyPolicy.SessionCritterAll
			};
			if (WorldHostileRules.Count > MaxTypeRules ||
				WorldTownRules.Count > MaxTypeRules ||
				WorldCritterRules.Count > MaxTypeRules ||
				SessionHostileRules.Count > MaxTypeRules ||
				SessionTownRules.Count > MaxTypeRules ||
				SessionCritterRules.Count > MaxTypeRules ||
				WorldNumericRules.Count > MaxTypeRules ||
				SessionNumericRules.Count > MaxTypeRules)
			{
				snapshot = null;
				return false;
			}
			var byKey = new Dictionary<(int, byte, byte), AiChangeRequest>();
			Collect(WorldHostileRules, AiRuleKind.Hostile, AiScope.World, byKey, snapshot);
			Collect(WorldTownRules, AiRuleKind.Town, AiScope.World, byKey, snapshot);
			Collect(WorldCritterRules, AiRuleKind.Critter, AiScope.World, byKey, snapshot);
			Collect(SessionHostileRules, AiRuleKind.Hostile, AiScope.Session, byKey, snapshot);
			Collect(SessionTownRules, AiRuleKind.Town, AiScope.Session, byKey, snapshot);
			Collect(SessionCritterRules, AiRuleKind.Critter, AiScope.Session, byKey, snapshot);
			snapshot.Rules.AddRange(byKey.Values);
			var numericByKey =
				new Dictionary<(int, byte), AiSnapshotNumericRule>();
			CollectNumeric(WorldNumericRules, AiScope.World,
				numericByKey, snapshot);
			CollectNumeric(SessionNumericRules, AiScope.Session,
				numericByKey, snapshot);
			snapshot.NumericRules.AddRange(numericByKey.Values);
			return true;
		}

		private static void CollectNumeric(
			List<StoredNumericAiRule> rules, AiScope scope,
			Dictionary<(int, byte), AiSnapshotNumericRule> byKey,
			AiSnapshotData snapshot)
		{
			for (int i = 0; i < rules.Count; i++)
			{
				StoredNumericAiRule r = rules[i];
				if (r.Values.IsEmpty)
					continue; // no-op entry; setters remove these
				if (!TryResolveType(r.Mod, r.Name, out int type))
				{
					snapshot.UnresolvedRules++;
					continue;
				}
				byKey[(type, (byte)scope)] = new AiSnapshotNumericRule
				{
					Type = type,
					Scope = scope,
					Values = r.Values
				};
			}
		}

		private static void Collect(List<StoredAiRule> rules,
			AiRuleKind kind, AiScope scope,
			Dictionary<(int, byte, byte), AiChangeRequest> byKey,
			AiSnapshotData snapshot)
		{
			for (int i = 0; i < rules.Count; i++)
			{
				StoredAiRule r = rules[i];
				if (!TryResolveType(r.Mod, r.Name, out int type))
				{
					snapshot.UnresolvedRules++;
					continue;
				}
				byKey[(type, (byte)kind, (byte)scope)] = new AiChangeRequest
				{
					Type = type,
					Kind = kind,
					Scope = scope,
					Setting = r.Setting
				};
			}
		}

		// Validate into temporary sparse storage, then swap
		// once (#98). Any invalid, duplicate or over-cap entry
		// rejects the whole snapshot with no partial update;
		// on success the absent entries are gone (this is a
		// replacement, not an overlay) and the layers compile
		// exactly once. The server layer, group rules and
		// client-side preferences are local state and are
		// never touched here.
		public static bool TryReplaceSnapshot(AiSnapshotData snapshot)
		{
			if (snapshot == null || snapshot.Rules == null ||
				snapshot.Rules.Count > MaxSnapshotRules ||
				snapshot.NumericRules == null ||
				snapshot.NumericRules.Count > MaxSnapshotNumericRules)
				return false;
			if (!Enum.IsDefined(typeof(HostileSetting), snapshot.WorldHostileAll) ||
				!Enum.IsDefined(typeof(TownSetting), snapshot.WorldTownAll) ||
				!Enum.IsDefined(typeof(CritterSetting), snapshot.WorldCritterAll) ||
				!Enum.IsDefined(typeof(HostileSetting), snapshot.SessionHostileAll) ||
				!Enum.IsDefined(typeof(TownSetting), snapshot.SessionTownAll) ||
				!Enum.IsDefined(typeof(CritterSetting), snapshot.SessionCritterAll))
				return false;
			var worldHostile = new List<StoredAiRule>();
			var worldTown = new List<StoredAiRule>();
			var worldCritter = new List<StoredAiRule>();
			var sessionHostile = new List<StoredAiRule>();
			var sessionTown = new List<StoredAiRule>();
			var sessionCritter = new List<StoredAiRule>();
			var seen = new HashSet<(int, byte, byte)>();
			for (int i = 0; i < snapshot.Rules.Count; i++)
			{
				AiChangeRequest r = snapshot.Rules[i];
				if (!Enum.IsDefined(typeof(AiRuleKind), r.Kind) ||
					!Enum.IsDefined(typeof(AiScope), r.Scope) ||
					!AiMutation.SettingInRange(r.Kind, r.Setting))
					return false;
				if (!TryIdentity(r.Type, out string mod, out string name))
					return false;
				if (!seen.Add((r.Type, (byte)r.Kind, (byte)r.Scope)))
					return false;
				List<StoredAiRule> list;
				if (r.Scope == AiScope.World)
				{
					list = r.Kind switch
					{
						AiRuleKind.Hostile => worldHostile,
						AiRuleKind.Town => worldTown,
						_ => worldCritter
					};
				}
				else
				{
					list = r.Kind switch
					{
						AiRuleKind.Hostile => sessionHostile,
						AiRuleKind.Town => sessionTown,
						_ => sessionCritter
					};
				}
				if (list.Count >= MaxTypeRules)
					return false;
				list.Add(new StoredAiRule { Mod = mod, Name = name, Setting = r.Setting });
			}
			var worldNumeric = new List<StoredNumericAiRule>();
			var sessionNumeric = new List<StoredNumericAiRule>();
			var seenNumeric = new HashSet<(int, byte)>();
			for (int i = 0; i < snapshot.NumericRules.Count; i++)
			{
				AiSnapshotNumericRule r = snapshot.NumericRules[i];
				if (!Enum.IsDefined(typeof(AiScope), r.Scope) ||
					r.Values.IsEmpty)
					return false;
				for (int f = 0; f <= (int)NumericAiField.PursuitTicks; f++)
				{
					NumericAiValue v = r.Values.For((NumericAiField)f);
					if (v.IsSet && !NumericAiSettings.IsValidValue(
						(NumericAiField)f, v.Value))
						return false;
				}
				if (!TryIdentity(r.Type, out string mod, out string name))
					return false;
				if (!seenNumeric.Add((r.Type, (byte)r.Scope)))
					return false;
				List<StoredNumericAiRule> list =
					r.Scope == AiScope.World ? worldNumeric : sessionNumeric;
				if (list.Count >= MaxTypeRules)
					return false;
				list.Add(new StoredNumericAiRule
				{
					Mod = mod, Name = name, Values = r.Values
				});
			}
			WorldHostileRules.Clear();
			WorldHostileRules.AddRange(worldHostile);
			WorldTownRules.Clear();
			WorldTownRules.AddRange(worldTown);
			WorldCritterRules.Clear();
			WorldCritterRules.AddRange(worldCritter);
			SessionHostileRules.Clear();
			SessionHostileRules.AddRange(sessionHostile);
			SessionTownRules.Clear();
			SessionTownRules.AddRange(sessionTown);
			SessionCritterRules.Clear();
			SessionCritterRules.AddRange(sessionCritter);
			worldHostileAll = snapshot.WorldHostileAll;
			FriendlyPolicy.WorldTownAll = snapshot.WorldTownAll;
			FriendlyPolicy.WorldCritterAll = snapshot.WorldCritterAll;
			AiPolicy.Session.All = snapshot.SessionHostileAll;
			FriendlyPolicy.SessionTownAll = snapshot.SessionTownAll;
			FriendlyPolicy.SessionCritterAll = snapshot.SessionCritterAll;
			WorldNumericRules.Clear();
			WorldNumericRules.AddRange(worldNumeric);
			SessionNumericRules.Clear();
			SessionNumericRules.AddRange(sessionNumeric);
			CompileWorld(); // bumps the revision exactly once
			CompileNumericRules(WorldNumericRules, WorldNumeric);
			CompileNumericRules(SessionNumericRules, SessionNumeric);
			CompileSessionHostile();
			CompileFriendlyList(SessionTownRules, 2, true);
			CompileFriendlyList(SessionCritterRules, 2, false);
			return true;
		}

		public static void ClearSession()
		{
			AiPolicy.Session.Clear();
			SessionHostileRules.Clear();
			SessionTownRules.Clear();
			SessionCritterRules.Clear();
			SessionNumericRules.Clear();
			SessionNumeric.Clear();
			FriendlyPolicy.ClearSession();
			AiPolicy.BumpRevision();
		}
	}
}
