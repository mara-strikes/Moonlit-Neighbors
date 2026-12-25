using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.NPCs;
using MoonlitNeighbors.Common.Systems;
using Terraria;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.UI
{
	[Flags]
	public enum CreatureCategory
	{
		None = 0,
		Hostile = 1,
		Town = 2,
		Critter = 4
	}

	// One catalog row's worth of metadata. Plain struct in a
	// flat array: the index is built once per content/language
	// revision and searched without allocation.
	public struct CatalogEntry
	{
		public int Type;
		public string DisplayName;
		public string InternalName;
		public string ModName; // "" for vanilla
		public string SearchText; // normalized display + internal + mod
		public CreatureCategory Category;
		// Type-preview snapshot taken at index build (#100):
		// traits from the initialized content sample, classified without
		// touching the live trait cache, so row/detail
		// summaries can run the shared AiPolicy.Resolve
		// instead of a second, divergent winning-rule walk.
		public EnemyTraits PreviewTraits;
		public int PreviewAiStyle;
		public int PreviewRuntimeType;
		public Intelligence PreviewNativeTier;

		// Negative vanilla variants (Green Slime netID -3)
		// share their base type's runtime policy: AiPolicy
		// resolves npc.type, never the netID alias.
		public bool IsPolicyAlias =>
			Type < 0 && PreviewRuntimeType > 0;
		public int PolicyType =>
			IsPolicyAlias ? PreviewRuntimeType : Type;

		// The displayed result is the runtime resolver's
		// result for the type preview: same layer walk,
		// same group rule, same safety clamps.
		public EffectivePolicy ResolvePreview() =>
			AiPolicy.Resolve(PolicyType, PreviewAiStyle,
				PreviewTraits, PreviewNativeTier, false,
				HostileSetting.Inherit);
	}

	// Lazy creature index for the browser (#78). Nothing here
	// runs while the panel is closed: the index builds on first
	// open, rebuilds only when the content count or the active
	// language changes, and filtering writes into a caller-owned
	// result list instead of allocating per keystroke. Icons are
	// loaded by the UI on demand for visible rows only.
	public static class CreatureCatalog
	{
		private static CatalogEntry[] entries = new CatalogEntry[0];
		private static int builtForCount = -1;
		private static string builtForLanguage;
		private static readonly Dictionary<int, int> TypeIndex =
			new Dictionary<int, int>();
		private static int unknownRecentIndex = -1;
		private static string[] sourceMods = new string[0];
		// Bumped on every index rebuild (content count or
		// language change, unknown-recent row added or
		// dropped) so the browser can rebind exactly when
		// the rows it shows may have been renamed or
		// renumbered, and never on an idle frame (#102).
		private static int indexRevision;

		// Distinct non-vanilla source mods in the built index,
		// sorted; rebuilt with the index, never per keystroke.
		// Callers must not mutate the returned array.
		public static string[] SourceMods => sourceMods;

		public static bool IsBuilt => builtForCount >= 0;
		public static int Count => entries.Length;
		public static int IndexRevision => indexRevision;
		public static CatalogEntry EntryAt(int index) => entries[index];

		// Type-to-entry index (#102): selection, category
		// and name lookups are O(1) dictionary reads, not
		// linear scans that cost more the later the
		// selected entry sits. The synthetic unknown
		// recent row (type -1) is deliberately absent.
		public static bool TryEntryIndex(int type,
			out int entryIndex)
		{
			if (TypeIndex.TryGetValue(type, out entryIndex) &&
				entryIndex >= 0 && entryIndex < entries.Length &&
				entries[entryIndex].Type == type)
				return true;
			entryIndex = -1;
			return false;
		}

		public static bool TryEntry(int type,
			out CatalogEntry entry)
		{
			if (TryEntryIndex(type, out int entryIndex))
			{
				entry = entries[entryIndex];
				return true;
			}
			entry = default;
			return false;
		}

		public static void Invalidate() => builtForCount = -1;

		public static void EnsureIndex()
		{
			string language = Language.ActiveCulture?.Name ?? "";
			if (builtForCount == NPCLoader.NPCCount &&
				builtForLanguage == language)
				return;
			Build(NPCLoader.NPCCount, language);
		}

		private static void SyncUnknownRecentEntry()
		{
			bool hasUnknown = false;
			for (int i = 0; i < RecentCreatures.Count; i++)
			{
				if (!RecentCreatures.At(i).Known)
				{
					hasUnknown = true;
					break;
				}
			}
			if (hasUnknown && unknownRecentIndex < 0)
			{
				var expanded = new CatalogEntry[entries.Length + 1];
				Array.Copy(entries, expanded, entries.Length);
				unknownRecentIndex = entries.Length;
				expanded[unknownRecentIndex] = new CatalogEntry
				{
					Type = -1,
					DisplayName = "Unknown creature",
					InternalName = "unknown",
					ModName = "",
					SearchText = "unknown creature",
					Category = CreatureCategory.None
				};
				entries = expanded;
				indexRevision++;
			}
			else if (!hasUnknown && unknownRecentIndex >= 0)
			{
				// The synthetic row is appended after the real index.
				Array.Resize(ref entries, unknownRecentIndex);
				unknownRecentIndex = -1;
				indexRevision++;
			}
		}

		// Last-build evidence (#99): rows kept, candidates
		// skipped as unsupported/duplicate, and fallback
		// SetDefaults probes (registered mod types with no
		// initialized sample only -- normally zero).
		public static int LastBuildSkipped { get; private set; }
		public static int LastBuildFallbackProbes { get; private set; }

		// A catalog identity is supported only when the
		// initialized sample agrees with it (#99): the
		// storage offset MinType and every other negative
		// slot are not identities, type 0 is a placeholder,
		// a negative variant's sample must carry that exact
		// netID (so it resolves to the same identity live),
		// and a modded identity's sample type is itself.
		// Pure: fixtures pin the sentinel matrix without a
		// content stack. Missing-definition sentinels (a
		// sample whose netID/type disagree, or no sample
		// and no registration) never become rows.
		public static bool IsSupportedIdentity(int netId,
			int sampleType, int sampleNetId, int capacity)
		{
			if (netId == 0 || netId <= NPCID.NegativeIDCount
				|| netId >= capacity || sampleType <= 0
				|| sampleNetId != netId)
				return false;
			if (netId < 0)
				return sampleType < NPCID.Count;
			return netId < NPCID.Count || sampleType == netId;
		}

		// Live identity (#99): a negative vanilla variant
		// inspects as its netID, not its shared base type,
		// so the row, the recent ring and the stored rule
		// all name the same creature. Anything else (and
		// any out-of-range netID) falls back to the type.
		public static int LiveIdentity(int type, int netId) =>
			netId < 0 && netId > NPCID.NegativeIDCount
				? netId : type;

		private static void Build(int capacity, string language)
		{
			// Enumerate initialized content samples, never
			// probe id slots (#99): ContentSamples is filled
			// at load (PostSetupContent), keyed by netID, so
			// verified negative variants are present and no
			// mod's SetDefaults runs on the UI thread at
			// first open. Samples are read-only references:
			// classification below only reads fields.
			var samples = ContentSamples.NpcsByNetId;
			if (samples == null || samples.Count == 0)
			{
				// Samples not initialized yet: stay unbuilt
				// and retry on the next open instead of
				// falling back to a full probing scan.
				builtForCount = -1;
				return;
			}
			var candidates = new List<KeyValuePair<int, NPC>>();
			foreach (KeyValuePair<int, NPC> pair in samples)
				candidates.Add(pair);
			// Registered mod content with no sample (should
			// not happen once samples initialize) is the one
			// safe fallback: probe that type only, counted.
			int fallbackProbes = 0;
			foreach (ModNPC modNpc in ModContent.GetContent<ModNPC>())
			{
				int type = modNpc.Type;
				if (type < NPCID.Count || type >= capacity
					|| samples.ContainsKey(type))
					continue;
				var probe = new NPC();
				probe.SetDefaults(type);
				fallbackProbes++;
				candidates.Add(new KeyValuePair<int, NPC>(type, probe));
			}
			// Deterministic row order, variants first, as
			// before: ascending netID.
			candidates.Sort((a, b) => a.Key.CompareTo(b.Key));
			var list = new List<CatalogEntry>();
			var seen = new HashSet<int>();
			int skipped = 0;
			TypeIndex.Clear();
			unknownRecentIndex = -1;
			foreach (KeyValuePair<int, NPC> pair in candidates)
			{
				int type = pair.Key;
				NPC sample = pair.Value;
				if (sample == null || !seen.Add(type)
					|| !IsSupportedIdentity(type, sample.type,
						sample.netID, capacity)
					|| !AiSettingsSystem.TryIdentity(type,
						out string mod, out string name)
					// Identity must round-trip: a row whose
					// stored form resolves elsewhere (or
					// nowhere, e.g. a missing mod) is hidden.
					|| !AiSettingsSystem.TryResolveType(mod, name,
						out int resolved) || resolved != type
					|| (sample.ModNPC == null && type >= NPCID.Count))
				{
					skipped++;
					continue;
				}
				var category = CreatureCategory.None;
				if (sample.townNPC)
					category = CreatureCategory.Town;
				else if (sample.catchItem != 0 || sample.friendly && sample.lifeMax <= 5)
					category = CreatureCategory.Critter;
				else if (!sample.friendly)
					category = CreatureCategory.Hostile;
				string display = Lang.GetNPCNameValue(type);
				if (string.IsNullOrEmpty(display))
					display = name;
				if (string.IsNullOrWhiteSpace(display))
				{
					skipped++;
					continue;
				}
				EnemyTraits previewTraits =
					TraitClassifier.ClassifyPreview(sample);
				CatalogEntry entry = new CatalogEntry
				{
					Type = type,
					DisplayName = display,
					InternalName = name,
					ModName = mod,
					SearchText = Normalize(display + " " + name + " " + mod),
					Category = category,
					PreviewTraits = previewTraits,
					PreviewAiStyle = sample.aiStyle,
					PreviewRuntimeType = sample.type,
					PreviewNativeTier =
						Behaviour.NativeTierFor(sample, previewTraits)
				};
				int entryIndex = list.Count;
				list.Add(entry);
				TypeIndex[type] = entryIndex;
			}
			entries = list.ToArray();
			LastBuildSkipped = skipped;
			LastBuildFallbackProbes = fallbackProbes;
			string[] distinct = DistinctMods(entries);
			sourceMods = distinct.Length > 0 && distinct[0] == ""
				? distinct[1..] : distinct;
			builtForCount = capacity;
			builtForLanguage = language;
			indexRevision++;
		}

		// Lowercase and strip diacritics so a plain-ASCII query
		// still finds accented localized names.
		// Applied to both the index text and the query.
		public static string Normalize(string text)
		{
			string lowered = (text ?? "").ToLowerInvariant()
				.Normalize(NormalizationForm.FormD);
			var builder = new StringBuilder(lowered.Length);
			foreach (char c in lowered)
			{
				if (CharUnicodeInfo.GetUnicodeCategory(c) !=
					UnicodeCategory.NonSpacingMark)
					builder.Append(c);
			}
			return builder.ToString();
		}

		// Distinct source mods in a row set, sorted with
		// vanilla ("") first when present. Pure: fixtures and
		// the index build share it.
		public static string[] DistinctMods(CatalogEntry[] source)
		{
			var seen = new HashSet<string>();
			var mods = new List<string>();
			for (int i = 0; i < source.Length; i++)
			{
				string mod = source[i].ModName ?? "";
				if (seen.Add(mod))
					mods.Add(mod);
			}
			mods.Sort(StringComparer.OrdinalIgnoreCase);
			if (mods.Remove(""))
				mods.Insert(0, "");
			return mods.ToArray();
		}

		// Source-mod filter (#78): null = every source,
		// "" = vanilla only, otherwise that mod only. This is
		// what tells same-name creatures from different mods
		// apart; a mod that is no longer loaded simply
		// matches nothing.
		public static bool MatchesMod(CatalogEntry entry,
			string modFilter)
		{
			if (modFilter == null)
				return true;
			return string.Equals(entry.ModName ?? "", modFilter,
				StringComparison.OrdinalIgnoreCase);
		}

		// Token-AND search: every space-separated token must
		// appear somewhere in the normalized display/internal/
		// mod text, in any order ("bat othermod" and
		// "othermod bat" agree). Split once per filter call,
		// never per row.
		private static string[] QueryTokens(string query)
		{
			string q = Normalize(query);
			if (q.Length == 0)
				return new string[0];
			return q.Split(new[] { ' ' },
				StringSplitOptions.RemoveEmptyEntries);
		}

		private static bool MatchesTokens(string searchText,
			string[] tokens)
		{
			for (int i = 0; i < tokens.Length; i++)
			{
				if (!searchText.Contains(tokens[i]))
					return false;
			}
			return true;
		}

		// Filter into a caller-owned list (cleared, then filled
		// with entry indices). changedOnly uses the compiled
		// rule tables; recentTypes is a small set from the
		// recent ring and may be null.
		public static void Filter(string query, CreatureCategory category,
			bool changedOnly, bool recentOnly, HashSet<int> recentTypes,
			List<int> results) =>
			Filter(query, category, changedOnly, recentOnly,
				recentTypes, null, results);

		public static void Filter(string query, CreatureCategory category,
			bool changedOnly, bool recentOnly, HashSet<int> recentTypes,
			string modFilter, List<int> results)
		{
			results.Clear();
			string[] tokens = QueryTokens(query);
			if (recentOnly)
			{
				SyncUnknownRecentEntry();
				bool unknownAdded = false;
				for (int i = 0; i < RecentCreatures.Count; i++)
				{
					RecentCreatures.RecentEntry recent = RecentCreatures.At(i);
					if (!recent.Known)
					{
						if (!unknownAdded && unknownRecentIndex >= 0)
						{
							CatalogEntry unknown = entries[unknownRecentIndex];
							if ((category == CreatureCategory.None ||
								category == CreatureCategory.Hostile) &&
								!changedOnly &&
								MatchesMod(unknown, modFilter) &&
								MatchesTokens(unknown.SearchText, tokens))
							{
								results.Add(unknownRecentIndex);
								unknownAdded = true;
							}
						}
						continue;
					}
					if (TypeIndex.TryGetValue(recent.Type, out int entryIndex))
					{
						CatalogEntry e = entries[entryIndex];
						if (category != CreatureCategory.None &&
							(e.Category & category) == 0)
							continue;
						if (changedOnly && !HasExplicitRule(e.Type, e.Category))
							continue;
						if (!MatchesMod(e, modFilter))
							continue;
						if (!MatchesTokens(e.SearchText, tokens))
							continue;
						// One row per type (#79): the ring may
						// hold a type twice (hit, other, hit
						// again); Recent lists it once, at its
						// newest position.
						if (!results.Contains(entryIndex))
							results.Add(entryIndex);
					}
				}
				return;
			}
			for (int i = 0; i < entries.Length; i++)
			{
				if (i == unknownRecentIndex)
					continue;
				CatalogEntry e = entries[i];
				if (category != CreatureCategory.None &&
					(e.Category & category) == 0)
					continue;
				if (changedOnly && !HasExplicitRule(e.Type, e.Category))
					continue;
				if (!MatchesMod(e, modFilter))
					continue;
				if (!MatchesTokens(e.SearchText, tokens))
					continue;
				results.Add(i);
			}
		}

		// Synthetic-entry variant for fixtures and scale checks:
		// same filter code, caller-supplied rows.
		public static void FilterEntries(CatalogEntry[] source, string query,
			CreatureCategory category, List<int> results) =>
			FilterEntries(source, query, category, null, results);

		public static void FilterEntries(CatalogEntry[] source, string query,
			CreatureCategory category, string modFilter,
			List<int> results)
		{
			results.Clear();
			string[] tokens = QueryTokens(query);
			for (int i = 0; i < source.Length; i++)
			{
				CatalogEntry e = source[i];
				if (category != CreatureCategory.None &&
					(e.Category & category) == 0)
					continue;
				if (!MatchesMod(e, modFilter))
					continue;
				if (!MatchesTokens(e.SearchText, tokens))
					continue;
				results.Add(i);
			}
		}

		// Changed filter (#100): a rule counts when the
		// shared resolver would actually pick one up for
		// this entry -- type, group and All rules at any
		// layer, friendly All rules included. The old
		// type/All-only walk hid group-ruled and
		// friendly-All-ruled creatures from Changed.
		public static bool HasExplicitRule(int type,
			CreatureCategory category)
		{
			bool hasEntry = TryEntry(type, out CatalogEntry entry);
			int policyType = hasEntry ? entry.PolicyType : type;
			if ((category & CreatureCategory.Town) != 0)
			{
				FriendlyPolicy.EffectiveTownFor(policyType,
					out PolicyLayer layer, out _);
				return layer != PolicyLayer.None;
			}
			if ((category & CreatureCategory.Critter) != 0)
			{
				FriendlyPolicy.EffectiveCritterFor(policyType,
					out PolicyLayer layer, out _);
				return layer != PolicyLayer.None;
			}
			AiGroup? group = hasEntry
				? AiPolicy.GroupFor(entry.PreviewTraits) : null;
			return HostileRuleSet(AiPolicy.Server, policyType, group)
				|| HostileRuleSet(AiPolicy.World, policyType, group)
				|| HostileRuleSet(AiPolicy.Session, policyType, group);
		}

		private static bool HostileRuleSet(PolicyLayerRules rules,
			int type, AiGroup? group) =>
			rules.ForType(type) != HostileSetting.Inherit
				|| rules.All != HostileSetting.Inherit
				|| (group.HasValue
					&& rules.Groups[(int)group.Value]
						!= HostileSetting.Inherit);
	}

	// Bounded local ring of recently encountered creature types
	// (#79): what hurt you, and what you inspected. Recorded at
	// event time from the verified damage source, never by
	// re-reading a live NPC slot later, so slot reuse can never
	// rewrite history. Unknown projectile sources are recorded
	// as unknown, not guessed.
	public static class RecentCreatures
	{
		public const int Capacity = 16;

		public struct RecentEntry
		{
			public int Type; // -1 in the identity sense means unknown; see Known
			public bool Known;
			public int Tick;
		}

		private static readonly RecentEntry[] Ring = new RecentEntry[Capacity];
		private static int head;
		private static int count;
		private static readonly HashSet<int> TypeSet = new HashSet<int>();
		private static int revision;

		public static int Count => count;
		public static HashSet<int> Types => TypeSet;
		public static int Revision => revision;

		public static void Record(int type, bool known, int tick)
		{
			// Most recent first; a repeat of the head entry just
			// refreshes its tick instead of eating ring slots.
			if (count > 0)
			{
				int last = (head - 1 + Capacity) % Capacity;
				if (Ring[last].Type == type && Ring[last].Known == known)
				{
					Ring[last].Tick = tick;
					revision++;
					return;
				}
			}
			Ring[head] = new RecentEntry { Type = type, Known = known, Tick = tick };
			head = (head + 1) % Capacity;
			if (count < Capacity)
				count++;
			revision++;
			RebuildTypeSet();
		}

		private static void RebuildTypeSet()
		{
			TypeSet.Clear();
			for (int i = 0; i < count; i++)
			{
				RecentEntry entry = At(i);
				if (entry.Known)
					TypeSet.Add(entry.Type);
			}
		}

		// Newest first.
		public static RecentEntry At(int index)
		{
			int slot = (head - 1 - index + Capacity * 2) % Capacity;
			return Ring[slot];
		}

		public static void Clear()
		{
			head = 0;
			count = 0;
			TypeSet.Clear();
			revision++;
		}
	}
}
