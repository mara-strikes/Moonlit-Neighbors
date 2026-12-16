using System;
using System.Collections.Generic;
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
	}

	// Lazy creature index for the browser (#78). Nothing here
	// runs while the panel is closed: the index builds on first
	// open, rebuilds only when the content count or the active
	// language changes, and filtering writes into a caller-owned
	// result list instead of allocating per keystroke. Icons are
	// loaded by the UI on demand for visible rows only.
	//
	// Enumeration (#99) covers registered content only: vanilla
	// ids the game itself names, named negative vanilla variants
	// from NPCID, and loaded ModNPCs. It never probes the
	// PolicyLayerRules storage range below zero, never
	// synthesizes identities for unnamed slots, and never calls
	// SetDefaults on a modded probe NPC. Vanilla categories come
	// from a vanilla-only probe (vanilla SetDefaults invokes no
	// mod code); modded rows fall back to Hostile.
	public static class CreatureCatalog
	{
		private static CatalogEntry[] entries = new CatalogEntry[0];
		private static int builtForCount = -1;
		private static string builtForLanguage;

		public static bool IsBuilt => builtForCount >= 0;
		public static int Count => entries.Length;
		public static CatalogEntry EntryAt(int index) => entries[index];

		public static void Invalidate() => builtForCount = -1;

		public static void EnsureIndex()
		{
			string language = Language.ActiveCulture?.Name ?? "";
			if (builtForCount == NPCLoader.NPCCount &&
				builtForLanguage == language)
				return;
			Build(NPCLoader.NPCCount, language);
		}

		private static void Build(int capacity, string language)
		{
			var list = new List<CatalogEntry>();
			var seen = new HashSet<int>();
			var probe = new NPC();
			// Vanilla positives: only ids NPCID.Search names.
			// Unnamed slots in 0..Count are gaps or sentinels
			// (type 0 included), not creatures; hiding them is
			// what keeps unsupported placeholders out.
			for (int type = 1; type < NPCID.Count; type++)
			{
				string vanillaName = NPCID.Search.GetName(type);
				if (vanillaName == null)
					continue;
				probe.SetDefaults(type);
				AddEntry(list, seen, type, "", vanillaName, probe);
			}
			// Verified negative variants: named NPCID constants
			// below zero (slime variants and friends). A negative
			// value is a real identity only when a constant names
			// it; the MinType storage offset itself proves
			// nothing, so the other ~1000 negative slots are
			// never probed.
			foreach (var variant in NegativeVanillaVariants())
			{
				probe.SetDefaults(variant.Key);
				AddEntry(list, seen, variant.Key, "", variant.Value, probe);
			}
			// Registered mod content only, from the loaded
			// ModNPC instances themselves: no integer probing
			// past NPCID.Count and no SetDefaults on the UI
			// thread for every other mod's content.
			foreach (ModNPC modNpc in ModContent.GetContent<ModNPC>())
			{
				if (modNpc == null || modNpc.Mod == null)
					continue;
				AddEntry(list, seen, modNpc.Type, modNpc.Mod.Name, modNpc.Name, null);
			}
			list.Sort((a, b) => a.Type.CompareTo(b.Type));
			entries = list.ToArray();
			builtForCount = capacity;
			builtForLanguage = language;
		}

		// Named negative NPCID constants, one name per type
		// value. The "None" sentinel name never counts as a
		// variant: a value named only "None" is a missing-
		// definition sentinel, separate from valid negative
		// identities that carry a real name.
		private static List<KeyValuePair<int, string>> NegativeVanillaVariants()
		{
			var byType = new Dictionary<int, string>();
			System.Reflection.FieldInfo[] fields;
			try
			{
				fields = typeof(NPCID).GetFields(
					System.Reflection.BindingFlags.Public |
					System.Reflection.BindingFlags.Static);
			}
			catch (Exception)
			{
				return new List<KeyValuePair<int, string>>();
			}
			if (fields != null)
			{
				foreach (var field in fields)
				{
					if (field == null || field.FieldType != typeof(int) ||
						field.Name == "Count")
						continue;
					int value = (int)field.GetValue(null);
					if (value >= 0 || value < PolicyLayerRules.MinType)
						continue;
					if (!byType.TryGetValue(value, out string existing) ||
						existing == "None")
						byType[value] = field.Name;
				}
			}
			var variants = new List<KeyValuePair<int, string>>();
			foreach (var pair in byType)
			{
				if (pair.Value != "None")
					variants.Add(pair);
			}
			return variants;
		}

		// One verified row: the type must round-trip through
		// stable identity (TryIdentity then TryResolveType,
		// never the ambiguous ResolveType sentinel) and must
		// not duplicate a type already added from an earlier
		// source. The supplied mod/name for modded rows must
		// match the canonical identity for that type.
		private static void AddEntry(List<CatalogEntry> list,
			HashSet<int> seen, int type, string mod, string name, NPC sample)
		{
			if (type == 0 || string.IsNullOrEmpty(name) || !seen.Add(type))
				return;
			if (!AiSettingsSystem.TryIdentity(type,
					out string canonicalMod, out string canonicalName))
				return;
			if (canonicalMod != (mod ?? "") ||
				(canonicalName != name &&
					!(canonicalName != null &&
						canonicalName.StartsWith("id:"))))
				return;
			if (!AiSettingsSystem.TryResolveType(canonicalMod,
					canonicalName, out int resolved) || resolved != type)
				return;
			// Prefer the real constant name over a synthesized
			// "id:<n>" form for display; rules always resolve
			// through the canonical identity above.
			string internalName = canonicalName != null &&
				canonicalName.StartsWith("id:") ? name : canonicalName;
			string display = Lang.GetNPCNameValue(type);
			if (string.IsNullOrEmpty(display))
				display = internalName;
			list.Add(new CatalogEntry
			{
				Type = type,
				DisplayName = display,
				InternalName = internalName,
				ModName = canonicalMod,
				SearchText = Normalize(display + " " + internalName + " " + canonicalMod),
				Category = CategoryForType(type, sample)
			});
		}

		// Category without invoking any mod's SetDefaults on
		// the UI thread and without inventing a sample API this
		// tModLoader version does not expose for NPCs (only
		// ItemsByType is used in this repo; there is no verified
		// NPCsByType). Vanilla rows pass a vanilla-only probe
		// sample, classified exactly as the old all-types probe
		// classified them: a hardcoded town subset would read
		// every other vanilla town NPC (Dryad, Arms Dealer,
		// Wizard, ...) as Hostile, and the UI would then send
		// Hostile rules for them. Modded rows pass no sample
		// (no mod SetDefaults) and default to Hostile;
		// genuinely friendly modded town NPCs read as Hostile
		// until a live instance is classified. None is not
		// guessed for modded rows because the catalog filters
		// on these flags and an all-None catalog would hide
		// the Changed/role filters.
		private static CreatureCategory CategoryForType(int type, NPC sample)
		{
			if (sample != null)
			{
				if (sample.townNPC)
					return CreatureCategory.Town;
				if (sample.catchItem != 0 || sample.friendly && sample.lifeMax <= 5)
					return CreatureCategory.Critter;
				if (!sample.friendly)
					return CreatureCategory.Hostile;
				return CreatureCategory.None;
			}
			return CreatureCategory.Hostile;
		}

		public static bool ContainsType(int type)
		{
			for (int i = 0; i < entries.Length; i++)
			{
				if (entries[i].Type == type)
					return true;
			}
			return false;
		}

		public static string Normalize(string text) =>
			(text ?? "").ToLowerInvariant();

		// Filter into a caller-owned list (cleared, then filled
		// with entry indices). changedOnly uses the compiled
		// rule tables; recentTypes is a small set from the
		// recent ring and may be null.
		public static void Filter(string query, CreatureCategory category,
			bool changedOnly, bool recentOnly, HashSet<int> recentTypes,
			List<int> results)
		{
			results.Clear();
			string q = Normalize(query);
			bool hasQuery = q.Length > 0;
			for (int i = 0; i < entries.Length; i++)
			{
				CatalogEntry e = entries[i];
				if (category != CreatureCategory.None &&
					(e.Category & category) == 0)
					continue;
				if (recentOnly &&
					(recentTypes == null || !recentTypes.Contains(e.Type)))
					continue;
				if (changedOnly && !HasExplicitRule(e.Type, e.Category))
					continue;
				if (hasQuery && !e.SearchText.Contains(q))
					continue;
				results.Add(i);
			}
		}

		// Synthetic-entry variant for fixtures and scale checks:
		// same filter code, caller-supplied rows.
		public static void FilterEntries(CatalogEntry[] source, string query,
			CreatureCategory category, List<int> results)
		{
			results.Clear();
			string q = Normalize(query);
			bool hasQuery = q.Length > 0;
			for (int i = 0; i < source.Length; i++)
			{
				CatalogEntry e = source[i];
				if (category != CreatureCategory.None &&
					(e.Category & category) == 0)
					continue;
				if (hasQuery && !e.SearchText.Contains(q))
					continue;
				results.Add(i);
			}
		}

		public static bool HasExplicitRule(int type, CreatureCategory category)
		{
			if ((category & CreatureCategory.Town) != 0)
				return FriendlyRuleSet(type, true);
			if ((category & CreatureCategory.Critter) != 0)
				return FriendlyRuleSet(type, false);
			return AiPolicy.Server.ForType(type) != HostileSetting.Inherit ||
				AiPolicy.World.ForType(type) != HostileSetting.Inherit ||
				AiPolicy.Session.ForType(type) != HostileSetting.Inherit ||
				AiPolicy.Server.All != HostileSetting.Inherit ||
				AiPolicy.World.All != HostileSetting.Inherit ||
				AiPolicy.Session.All != HostileSetting.Inherit;
		}

		private static bool FriendlyRuleSet(int type, bool town)
		{
			for (int layer = 0; layer < 3; layer++)
			{
				int value = town
					? (int)global::MoonlitNeighbors.Common.Ambient.FriendlyPolicy.TownTypeRule(layer, type)
					: (int)global::MoonlitNeighbors.Common.Ambient.FriendlyPolicy.CritterTypeRule(layer, type);
				if (value != 0)
					return true;
			}
			return false;
		}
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

		public static int Count => count;
		public static HashSet<int> Types => TypeSet;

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
					return;
				}
			}
			Ring[head] = new RecentEntry { Type = type, Known = known, Tick = tick };
			head = (head + 1) % Capacity;
			if (count < Capacity)
				count++;
			if (known)
				TypeSet.Add(type);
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
		}
	}
}
