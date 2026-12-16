using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.Ledger;
using MoonlitNeighbors.Common.NPCs;
using MoonlitNeighbors.Common.Systems;
using Terraria;
using Terraria.GameContent.UI.Elements;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.UI;

namespace MoonlitNeighbors.Common.UI
{
	// Creature AI browser (#78) with the inspect flow (#79) and
	// copy/paste (#80). Client-only: the dedicated server never
	// builds the index or the interface. Rows are a fixed pool
	// of recycled elements; the catalog index builds lazily on
	// first open and refilters only when the query, filter or
	// policy revision changes. Nothing scans or searches while
	// the panel is closed.
	public class CatalogUISystem : ModSystem
	{
		private UserInterface userInterface;
		private CatalogUIState state;
		private bool open;

		public static CatalogUISystem Instance =>
			ModContent.GetInstance<CatalogUISystem>();

		public override void Load()
		{
			if (Main.dedServ)
				return;
			userInterface = new UserInterface();
			state = new CatalogUIState();
			state.Activate();
		}

		public override void Unload()
		{
			userInterface = null;
			state = null;
		}

		public bool IsOpen => open;

		public void Toggle()
		{
			if (open)
				Close();
			else
				Open();
		}

		public void Open()
		{
			if (Main.dedServ || state == null)
				return;
			CreatureCatalog.EnsureIndex();
			state.Refresh(true);
			userInterface.SetState(state);
			open = true;
		}

		public void OpenForType(int type, int inspectedSlot = -1)
		{
			Open();
			state?.SelectType(type, inspectedSlot);
		}

		public void Close()
		{
			userInterface.SetState(null);
			open = false;
		}

		public override void UpdateUI(GameTime gameTime)
		{
			if (Main.netMode == NetmodeID.Server)
				return;
			if (MoonlitNeighbors.BrowserKeybind != null &&
				MoonlitNeighbors.BrowserKeybind.JustPressed)
				Toggle();
			if (MoonlitNeighbors.InspectKeybind != null &&
				MoonlitNeighbors.InspectKeybind.JustPressed)
				InspectAtCursor();
			if (open)
			{
				userInterface.Update(gameTime);
				// The panel is modal: while it is open the game
				// does not also swing weapons at the same clicks.
				if (Main.LocalPlayer != null)
					Main.LocalPlayer.mouseInterface = true;
				if (Keyboard.GetState().IsKeyDown(Keys.Escape) &&
					!state.SearchFocused)
					Close();
			}
		}

		// Inspect (#79): one scan, only on the keypress, over
		// active NPCs under the cursor. The selected type stays
		// usable after the creature despawns because the panel
		// works from the catalog entry, not the live slot.
		private void InspectAtCursor()
		{
			if (Main.dedServ)
				return;
			Vector2 mouse = Main.MouseWorld;
			NPC best = null;
			float bestSq = float.MaxValue;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (npc == null || !npc.active)
					continue;
				if (!npc.Hitbox.Contains((int)mouse.X, (int)mouse.Y))
					continue;
				float d = Vector2.DistanceSquared(npc.Center, mouse);
				if (d < bestSq)
				{
					bestSq = d;
					best = npc;
				}
			}
			if (best == null)
				return;
			RecentCreatures.Record(best.type, true, (int)Main.GameUpdateCount);
			OpenForType(best.type, best.whoAmI);
		}

		public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
		{
			int index = layers.FindIndex(l =>
				l.Name.Equals("Vanilla: Mouse Text"));
			if (index < 0)
				return;
			layers.Insert(index, new LegacyGameInterfaceLayer(
				"MoonlitNeighbors: Creature Browser",
				() =>
				{
					if (open)
						userInterface.Draw(Main.spriteBatch, new GameTime());
					return true;
				},
				InterfaceScaleType.UI));
		}
	}

	[Flags]
	public enum CatalogRefreshPlan
	{
		None = 0,
		Refilter = 1,
		RebindRows = 2,
		RefreshDetail = 4,
		SyncSearch = 8,
		All = Refilter | RebindRows | RefreshDetail | SyncSearch
	}

	// Immutable snapshot of everything that can dirty the
	// browser (#102). The planner diffs two snapshots; an
	// equal pair plans nothing and costs no scans.
	public struct CatalogRefreshState : IEquatable<CatalogRefreshState>
	{
		public int PolicyRevision;
		public int RecentRevision;
		public int CatalogVersion;
		public string Query;
		public int Scroll;
		public int SelectedType;
		public bool HasSelection;
		public AiScope Scope;
		public bool Focused;
		public string Language;

		public bool Equals(CatalogRefreshState other) =>
			PolicyRevision == other.PolicyRevision &&
			RecentRevision == other.RecentRevision &&
			CatalogVersion == other.CatalogVersion &&
			string.Equals(Query, other.Query, StringComparison.Ordinal) &&
			Scroll == other.Scroll &&
			SelectedType == other.SelectedType &&
			HasSelection == other.HasSelection &&
			Scope == other.Scope &&
			Focused == other.Focused &&
			string.Equals(Language, other.Language, StringComparison.Ordinal);

		public override bool Equals(object obj) =>
			obj is CatalogRefreshState other && Equals(other);

		public override int GetHashCode() =>
			PolicyRevision ^ RecentRevision ^ CatalogVersion ^
			Scroll ^ SelectedType ^ (int)Scope;

		public static bool operator ==(CatalogRefreshState a,
			CatalogRefreshState b) => a.Equals(b);

		public static bool operator !=(CatalogRefreshState a,
			CatalogRefreshState b) => !a.Equals(b);
	}

	// Pure diff -> work decision (#102). Kept UI-free so the
	// rig fixture can drive 600 idle frames on a dedicated
	// server where no UIState can be built: equal snapshots
	// plan None, and only the named change plans its slice.
	public static class CatalogPlanner
	{
		public static CatalogRefreshPlan Plan(
			CatalogRefreshState now, CatalogRefreshState before)
		{
			var plan = CatalogRefreshPlan.None;
			bool refilter = now.PolicyRevision != before.PolicyRevision ||
				now.RecentRevision != before.RecentRevision ||
				now.CatalogVersion != before.CatalogVersion ||
				!string.Equals(now.Query, before.Query,
					StringComparison.Ordinal);
			if (refilter)
				plan |= CatalogRefreshPlan.Refilter |
					CatalogRefreshPlan.RebindRows |
					CatalogRefreshPlan.RefreshDetail;
			if (now.Scroll != before.Scroll ||
				now.SelectedType != before.SelectedType ||
				now.HasSelection != before.HasSelection ||
				now.CatalogVersion != before.CatalogVersion ||
				!string.Equals(now.Language, before.Language,
					StringComparison.Ordinal))
				plan |= CatalogRefreshPlan.RebindRows;
			if (now.SelectedType != before.SelectedType ||
				now.HasSelection != before.HasSelection ||
				now.Scope != before.Scope ||
				now.CatalogVersion != before.CatalogVersion ||
				!string.Equals(now.Language, before.Language,
					StringComparison.Ordinal))
				plan |= CatalogRefreshPlan.RefreshDetail;
			if (now.Focused != before.Focused ||
				!string.Equals(now.Query, before.Query,
					StringComparison.Ordinal) ||
				!string.Equals(now.Language, before.Language,
					StringComparison.Ordinal))
				plan |= CatalogRefreshPlan.SyncSearch;
			return plan;
		}
	}

	// Counters for the planner path used by the rig fixture.
	public static class CatalogRebindCounter
	{
		public static int Refilters;
		public static int RowRebinds;
		public static int Scans;

		public static void Reset()
		{
			Refilters = 0;
			RowRebinds = 0;
			Scans = 0;
		}

		public static void NoteRefilter() => Refilters++;
		public static void NoteRowRebind() => RowRebinds++;
		public static void NoteScan() => Scans++;
	}

	// What the panel shows for one hostile type (#100): the
	// explicit type rule at the selected scope (the editable
	// value), the runtime resolver's verdict, and whether that
	// verdict came from a live inspected instance or from the
	// type preview. The policy part always comes out of
	// AiPolicy.Resolve - the one resolver runtime uses - so
	// panel and runtime cannot disagree about layers, groups,
	// caps or safety exclusions.
	public struct CatalogHostileDisplay
	{
		public int ExplicitAtScope;
		public EffectivePolicy Policy;
		public bool IsInstance;
	}

	// Friendly equivalent (#100). Friendly runtime layering is
	// deliberately NOT the hostile layer-first walk:
	// EffectiveTownFor/EffectiveCritterFor take the first
	// non-Inherit type rule (Session > World > Server), then
	// the first non-Inherit All (Session > World > Server),
	// then the designed default. This resolver mirrors that
	// walk exactly and reports which step won.
	public struct CatalogFriendlyDisplay
	{
		public int ExplicitAtScope;
		public int EffectiveSetting;
		public PolicyLayer Layer;
		public PolicySourceKind SourceKind;
	}

	public static class CatalogDisplayResolver
	{
		private struct PreviewEntry
		{
			public int Revision;
			public EffectivePolicy Policy;
		}

		// Type previews only (visible rows rebind), stamped with
		// the policy revision so any accepted rule change
		// invalidates them. Bounded by types actually shown.
		private static readonly System.Collections.Generic.Dictionary<int, PreviewEntry> PreviewCache =
			new System.Collections.Generic.Dictionary<int, PreviewEntry>();

		// The explicit value stored at one scope for one type:
		// exactly what a write at that scope would replace, and
		// what pending edits are seeded from (#100). Group and
		// All rules are not stored per type, so they never
		// masquerade as an explicit per-type value.
		public static int ExplicitAtScope(int type, CreatureCategory category, AiScope scope)
		{
			AiRuleKind kind = (category & CreatureCategory.Town) != 0
				? AiRuleKind.Town
				: (category & CreatureCategory.Critter) != 0
					? AiRuleKind.Critter
					: AiRuleKind.Hostile;
			return AiMutation.CurrentSetting(type, kind, scope);
		}

		// Pure hostile display core: same inputs runtime hands
		// AiPolicy.Resolve, so fixtures can drive it with
		// synthetic traits and no NPC instance.
		public static CatalogHostileDisplay ResolveHostile(int type, AiScope scope,
			int aiStyle, EnemyTraits traits, Intelligence nativeTier,
			bool isLeader, bool fromInstance) => new CatalogHostileDisplay
		{
			ExplicitAtScope = ExplicitAtScope(type, CreatureCategory.Hostile, scope),
			Policy = AiPolicy.Resolve(type, aiStyle, traits, nativeTier,
				isLeader, HostileSetting.Inherit),
			IsInstance = fromInstance
		};

		// Type-template preview: a throwaway NPC at defaults,
		// classified exactly like CreatureCatalog.Build does.
		// Group rules and capability caps therefore see the
		// type's traits, but instance-only state (leader marks,
		// scaled life, event flips) is absent by construction -
		// callers must label this as a preview (#100).
		public static EffectivePolicy HostilePreviewPolicy(int type)
		{
			if (PreviewCache.TryGetValue(type, out PreviewEntry cached) &&
				cached.Revision == AiPolicy.Revision)
				return cached.Policy;
			var probe = new NPC();
			probe.SetDefaults(type);
			EnemyTraits traits = TraitClassifier.Classify(probe);
			EffectivePolicy policy = AiPolicy.Resolve(type, probe.aiStyle,
				traits, Behaviour.NativeTierFor(probe, traits), false,
				HostileSetting.Inherit);
			PreviewCache[type] = new PreviewEntry
			{
				Revision = AiPolicy.Revision,
				Policy = policy
			};
			return policy;
		}

		public static CatalogFriendlyDisplay ResolveFriendly(int type, AiScope scope, bool town)
		{
			int explicitAtScope = AiMutation.CurrentSetting(type,
				town ? AiRuleKind.Town : AiRuleKind.Critter, scope);
			for (int layerIndex = 2; layerIndex >= 0; layerIndex--)
			{
				int value = town
					? (int)FriendlyPolicy.TownTypeRule(layerIndex, type)
					: (int)FriendlyPolicy.CritterTypeRule(layerIndex, type);
				if (value != 0)
				{
					return new CatalogFriendlyDisplay
					{
						ExplicitAtScope = explicitAtScope,
						EffectiveSetting = value,
						Layer = LayerOfIndex(layerIndex),
						SourceKind = PolicySourceKind.Type
					};
				}
			}
			int sessionAll = town
				? (int)FriendlyPolicy.SessionTownAll
				: (int)FriendlyPolicy.SessionCritterAll;
			if (sessionAll != 0)
				return FriendlyAll(explicitAtScope, sessionAll, PolicyLayer.Session);
			int worldAll = town
				? (int)FriendlyPolicy.WorldTownAll
				: (int)FriendlyPolicy.WorldCritterAll;
			if (worldAll != 0)
				return FriendlyAll(explicitAtScope, worldAll, PolicyLayer.World);
			int serverAll = town
				? (int)FriendlyPolicy.ServerTownAll
				: (int)FriendlyPolicy.ServerCritterAll;
			if (serverAll != 0)
				return FriendlyAll(explicitAtScope, serverAll, PolicyLayer.Server);
			return new CatalogFriendlyDisplay
			{
				ExplicitAtScope = explicitAtScope,
				EffectiveSetting = town
					? (int)TownSetting.FullReactions
					: (int)CritterSetting.FullReactions,
				Layer = PolicyLayer.None,
				SourceKind = PolicySourceKind.Inherited
			};
		}

		private static CatalogFriendlyDisplay FriendlyAll(int explicitAtScope,
			int value, PolicyLayer layer) => new CatalogFriendlyDisplay
		{
			ExplicitAtScope = explicitAtScope,
			EffectiveSetting = value,
			Layer = layer,
			SourceKind = PolicySourceKind.All
		};

		private static PolicyLayer LayerOfIndex(int layerIndex) =>
			layerIndex == 2 ? PolicyLayer.Session
			: layerIndex == 1 ? PolicyLayer.World
			: PolicyLayer.Server;

		// Apply stays disabled until the pending value actually
		// differs from what is stored at the selected scope
		// (#100): seeding from the explicit value, then treating
		// an unchanged pending as no edit, means browsing,
		// selecting and scope-switching can never write.
		public static bool IsDeliberateEdit(int pending, int explicitAtScope) =>
			pending != explicitAtScope;

		// Setting rows: hostile has five choices; town and
		// critter have four. The fifth button must never be an
		// active blank choice for those roles (#100).
		public static int VisibleSettingCount(int categoryKey) =>
			categoryKey == 0 ? 5 : 4;

		public static int ClampPending(int pending, int categoryKey) =>
			pending >= 0 && pending < VisibleSettingCount(categoryKey)
				? pending : 0;

		// A captured inspected slot stays valid only while that
		// slot still holds a live NPC of the captured type. On
		// despawn or reuse the panel falls back to the labelled
		// type preview instead of showing stale instance data.
		public static bool IsInspectedValid(int slot, int type)
		{
			if (slot < 0 || Main.npc == null || slot >= Main.maxNPCs)
				return false;
			NPC npc = Main.npc[slot];
			return npc != null && npc.active && npc.type == type;
		}

		// Same leader test EnsureTier resolves with (#100):
		// the leader floor is part of the runtime verdict, so
		// an inspected leader's panel tier includes it.
		public static bool IsLeaderInstance(NPC npc) =>
			npc != null &&
			(npc.GetGlobalNPC<MoraleGlobalNPC>().IsLeader ||
				 npc.GetGlobalNPC<RaidNPC>().IsLeader);
	}

	public class CatalogUIState : UIState
	{
		private const int VisibleRows = 12;

		private UIPanel panel;
		private UIText title;
		private UITextPanel<string> searchBox;
		private UIText status;
		private UIText detail;
		private readonly UITextPanel<string>[] filterButtons =
			new UITextPanel<string>[6];
		private readonly RowElement[] rows = new RowElement[VisibleRows];
		private readonly UITextPanel<string>[] settingButtons =
			new UITextPanel<string>[5];
		private UITextPanel<string> scopeButton;
		private UITextPanel<string> applyButton;
		private UITextPanel<string> undoButton;
		private UITextPanel<string> resetButton;
		private UITextPanel<string> copyButton;
		private UITextPanel<string> pasteButton;

		private string query = "";
		public bool SearchFocused { get; private set; }
		private CreatureCategory filterCategory = CreatureCategory.None;
		private bool filterRecent;
		private bool filterChanged;
		private int scroll;
		private int selectedType;
		private bool hasSelection;
		private AiScope scope = AiScope.Session; // session is the safe default (#79)
		private int pendingSetting;
		// The inspected instance slot captured by the inspect
		// keypress (#100); -1 = plain type preview. Validated
		// against the live slot before every use.
		private int inspectedSlot = -1;
		// The explicit value pending was last seeded from:
		// an unedited pending tracks external rule changes,
		// a deliberate edit is never silently re-seeded (#100).
		private int pendingBaseline;
		private int lastRevision = -1;
		private string shownApplyText;
		private readonly List<int> results = new List<int>();
		private KeyboardState previousKeys;
		// #102 refresh bookkeeping: what the panel last rendered.
		// Refresh(false) rebinds a slice only when one of these
		// actually changed, so an idle frame costs a handful of
		// integer/string compares and nothing else.
		private int renderedScroll = int.MinValue;
		private int renderedSelectedType;
		private bool renderedHasSelection;
		// (lastPlanState carries the rendered revisions.)
		private int renderedRecentRevision = int.MinValue;
		private int renderedCatalogVersion = int.MinValue;
		private string renderedQuery;
		private AiScope renderedScope;
		private string renderedLanguage;
		private string renderedDetailText;
		private int renderedSettingCategory = int.MinValue;
		// Last text handed to each element; SetText is skipped
		// when unchanged, so re-setting a button never forces
		// a re-layout or allocates (#102).
		private string shownSearchText;
		private string shownDetailText;
		private string shownScopeText;
		// Diagnostic counters are reset by the harness only;
		// in play they just grow (ints, no allocation).
		private string shownStatusText;
		private CatalogRefreshState lastPlanState;
		private bool lastFocused;
		private readonly string[] shownSettingText =
			new string[5];
		// Cumulative counters for the harness/diagnostics (#102).
		public static int TotalRefilters;
		public static int TotalRowRebinds;
		public static int TotalFullScans;
		public static void ResetPerfCounters()
		{
			TotalRefilters = 0;
			TotalRowRebinds = 0;
			TotalFullScans = 0;
		}

		private static readonly string[] FilterKeys =
		{
			"BrowserFilterAll", "BrowserFilterRecent",
			"BrowserFilterChanged", "BrowserFilterHostile",
			"BrowserFilterTown", "BrowserFilterCritter"
		};

		// Static label sets resolved once per language (#102):
		// three setting-button rows, built lazily in
		// EnsureStaticLabels and never rebuilt per frame/click.
		private readonly string[][] settingLabelRows =
			new string[3][];
		private string staticLanguage;

		public override void OnInitialize()
		{
			panel = new UIPanel();
			panel.Width.Set(560f, 0f);
			panel.Height.Set(500f, 0f);
			panel.HAlign = 0.5f;
			panel.VAlign = 0.5f;
			Append(panel);

			title = new UIText(Loc.T("BrowserTitle"), 1.1f);
			title.Left.Set(12f, 0f);
			title.Top.Set(8f, 0f);
			panel.Append(title);

			searchBox = new UITextPanel<string>(Loc.T("BrowserSearch"), 0.9f);
			shownSearchText = Loc.T("BrowserSearch");
			searchBox.Left.Set(12f, 0f);
			searchBox.Top.Set(38f, 0f);
			searchBox.Width.Set(530f, 0f);
			searchBox.Height.Set(30f, 0f);
			searchBox.OnLeftClick += (evt, el) => SearchFocused = true;
			panel.Append(searchBox);

			for (int i = 0; i < filterButtons.Length; i++)
			{
				int captured = i;
				var button = new UITextPanel<string>(Loc.T(FilterKeys[i]), 0.8f);
				button.Left.Set(12f + i * 88f, 0f);
				button.Top.Set(74f, 0f);
				button.Width.Set(82f, 0f);
				button.Height.Set(26f, 0f);
				button.OnLeftClick += (evt, el) => SetFilter(captured);
				panel.Append(button);
				filterButtons[i] = button;
			}

			for (int i = 0; i < VisibleRows; i++)
			{
				var row = new RowElement();
				row.Left.Set(12f, 0f);
				row.Top.Set(106f + i * 22f, 0f);
				row.Width.Set(530f, 0f);
				row.Height.Set(20f, 0f);
				row.OnLeftClick += (evt, el) =>
				{
					if (row.EntryIndex >= 0)
						SelectEntry(row.EntryIndex);
				};
				panel.Append(row);
				rows[i] = row;
			}

			// Two detail lines (effect/inherited) plus the
			// clamp/preview line need room above the action rows.
			detail = new UIText("", 0.85f);
			detail.Left.Set(12f, 0f);
			detail.Top.Set(360f, 0f);
			detail.Width.Set(530f, 0f);
			detail.Height.Set(58f, 0f);
			panel.Append(detail);

			for (int i = 0; i < settingButtons.Length; i++)
			{
				int captured = i;
				var button = new UITextPanel<string>("", 0.8f);
				button.Left.Set(12f + i * 66f, 0f);
				button.Top.Set(420f, 0f);
				button.Width.Set(62f, 0f);
				button.Height.Set(26f, 0f);
				button.OnLeftClick += (evt, el) => SetPending(captured);
				panel.Append(button);
				settingButtons[i] = button;
			}

			scopeButton = MakeButton(346f, Loc.T("BrowserScope", Loc.T("BrowserScopeSession")), (evt, el) => SwitchScope());
			applyButton = MakeButton(346f + 66f, Loc.T("BrowserApplyDisabled"), (evt, el) => ApplyPending());
			undoButton = MakeButton(12f, Loc.T("BrowserUndo"), (evt, el) =>
			{
				AiMutationSystem.SendUndo();
				SetStatus(Loc.T("BrowserUndoSent"));
				lastRevision = -1;
			});
			resetButton = MakeButton(78f, Loc.T("BrowserReset"), (evt, el) =>
			{
				// Reset arms Inherit; the ordinary Apply writes it
				// (the deliberate-edit guard decides whether
				// anything is stored here to clear).
				SetPending(0);
				ApplyPending();
			});
			copyButton = MakeButton(144f, Loc.T("BrowserCopy"), (evt, el) =>
			{
				if (!hasSelection)
					return;
				if (CreatureCatalog.TryEntryOfType(selectedType, out CatalogEntry copiedEntry))
					CatalogClipboard.CopyFrom(selectedType, copiedEntry.Category);
				SetStatus(Loc.T("BrowserCopied"));
			});
			pasteButton = MakeButton(210f, Loc.T("BrowserPaste"), (evt, el) => PasteToSelection());
			// Action row sits under the setting row.
			foreach (var b in new[] { undoButton, resetButton, copyButton, pasteButton })
				b.Top.Set(452f, 0f);
			scopeButton.Top.Set(452f, 0f);
			applyButton.Top.Set(452f, 0f);

			EnsureStaticLabels();

			status = new UIText("", 0.8f);
			status.Left.Set(12f, 0f);
			status.Top.Set(478f, 0f);
			panel.Append(status);
		}

		private UITextPanel<string> MakeButton(float left, string text,
			MouseEvent handler)
		{
			var button = new UITextPanel<string>(text, 0.8f);
			button.Left.Set(left, 0f);
			button.Top.Set(420f, 0f);
			button.Width.Set(62f, 0f);
			button.Height.Set(26f, 0f);
			button.OnLeftClick += handler;
			panel.Append(button);
			return button;
		}

		// Resolves every static label once per language (#102).
		// Called from OnInitialize and when the language changes;
		// the arrays are reused, never allocated per frame.
		private void EnsureStaticLabels()
		{
			string language = Language.ActiveCulture?.Name ?? "";
			if (staticLanguage == language &&
				settingLabelRows[0] != null)
				return;
			staticLanguage = language;
			for (int r = 0; r < settingLabelRows.Length; r++)
				if (settingLabelRows[r] == null)
					settingLabelRows[r] = new string[5];
			settingLabelRows[0][0] = Loc.T("BrowserSettingInherit");
			settingLabelRows[0][1] = Loc.T("BrowserSettingVanilla");
			settingLabelRows[0][2] = Loc.T("BrowserSettingInstinct");
			settingLabelRows[0][3] = Loc.T("BrowserSettingCunning");
			settingLabelRows[0][4] = Loc.T("BrowserSettingTact");
			settingLabelRows[1][0] = Loc.T("BrowserSettingInherit");
			settingLabelRows[1][1] = Loc.T("BrowserSettingVanilla");
			settingLabelRows[1][2] = Loc.T("BrowserSettingShelter");
			settingLabelRows[1][3] = Loc.T("BrowserSettingFull");
			settingLabelRows[1][4] = "";
			settingLabelRows[2][0] = Loc.T("BrowserSettingInherit");
			settingLabelRows[2][1] = Loc.T("BrowserSettingVanilla");
			settingLabelRows[2][2] = Loc.T("BrowserSettingWarn");
			settingLabelRows[2][3] = Loc.T("BrowserSettingFull");
			settingLabelRows[2][4] = "";
			if (title != null)
				title.SetText(Loc.T("BrowserTitle"));
			if (searchBox != null)
			{
				shownSearchText = null;
				SyncSearchBox();
			}
			if (filterButtons[0] != null)
			{
				for (int i = 0; i < filterButtons.Length; i++)
					filterButtons[i].SetText(Loc.T(FilterKeys[i]));
			}
			if (scopeButton != null)
				SetScopeButtonText();
			if (applyButton != null)
			{
				shownApplyText = null;
				SyncApplyButton();
			}
			if (undoButton != null)
				undoButton.SetText(Loc.T("BrowserUndo"));
			if (resetButton != null)
				resetButton.SetText(Loc.T("BrowserReset"));
			if (copyButton != null)
				copyButton.SetText(Loc.T("BrowserCopy"));
			if (pasteButton != null)
				pasteButton.SetText(Loc.T("BrowserPaste"));
			// Detail/setting labels derive from the static set:
			// force one re-render against it.
			renderedDetailText = null;
			renderedSettingCategory = int.MinValue;
		}

		private void SetScopeButtonText()
		{
			string text = Loc.T("BrowserScope", scope == AiScope.Session
				? Loc.T("BrowserScopeSession")
				: Loc.T("BrowserScopeWorld"));
			if (shownScopeText != text)
			{
				shownScopeText = text;
				scopeButton.SetText(text);
			}
		}

		private void SetFilter(int index)
		{
			SearchFocused = false;
			lastPlanState = default;
			filterRecent = index == 1;
			// A language/content bump ahead of this click is
			// already in lastPlanState via the next Refresh;
			// the filter change itself refilters below.
			filterChanged = index == 2;
			filterCategory = index switch
			{
				3 => CreatureCategory.Hostile,
				4 => CreatureCategory.Town,
				5 => CreatureCategory.Critter,
				_ => CreatureCategory.None
			};
			scroll = 0;
			lastRevision = -1;
			// Filter changes refilter now; the next idle frame
			// must not redo it (#102).
			RefreshPlan(CatalogRefreshPlan.Refilter | CatalogRefreshPlan.RebindRows);
		}

		public void Refresh(bool force)
		{
			// Keeps the legacy open() call shape. force means
			// "render everything now"; the planner still decides
			// whether the underlying work is needed. An idle frame
			// is a handful of compares in Plan() (#102).
			RefreshPlan(force
				? CatalogRefreshPlan.All : CatalogRefreshPlan.None);
		}

		public void RefreshPlan(CatalogRefreshPlan callerPlan)
		{
			if (!CreatureCatalog.IsBuilt)
				return;
			EnsureStaticLabels();
			string language = Language.ActiveCulture?.Name ?? "";
			int policyRevision = AiPolicy.Revision;
			int recentRevision = filterRecent
				? RecentCreatures.Revision : renderedRecentRevision;
			CatalogRefreshState state = BuildRefreshState(
				policyRevision, recentRevision,
				CreatureCatalog.Version, language);
			CatalogRefreshPlan want = CatalogPlanner.Plan(
				state, lastPlanState);
			bool firstRender = renderedScroll == int.MinValue;
			if (firstRender && want == CatalogRefreshPlan.None &&
				callerPlan == CatalogRefreshPlan.None)
				want = CatalogRefreshPlan.All;
			if (callerPlan != CatalogRefreshPlan.None &&
				!(firstRender && want == CatalogRefreshPlan.All))
			{
				// A caller-forced slice (e.g. a text edit) must
				// not be skipped by the idle early-out below.
				want |= callerPlan;
			}
			if (want == CatalogRefreshPlan.None &&
				callerPlan == CatalogRefreshPlan.None &&
				state.Scroll == renderedScroll &&
				state.SelectedType == renderedSelectedType &&
				state.HasSelection == renderedHasSelection &&
				state.Query == renderedQuery &&
				state.Focused == lastFocused &&
				state.Scope == renderedScope)
				return;
			if ((want & CatalogRefreshPlan.Refilter) != 0)
			{
				TotalRefilters++;
				CatalogRebindCounter.NoteRefilter();
				CreatureCatalog.Filter(query, filterCategory,
					filterChanged, filterRecent,
					filterRecent ? RecentCreatures.Types : null, results);
				lastRevision = policyRevision;
				// lastPlanState below records what was filtered.
			}
			int maxScroll = MaxScrollFor(results.Count, VisibleRows);
			if (scroll > maxScroll)
				scroll = maxScroll;
			if (scroll < 0)
				scroll = 0;
			bool rowsDirty =
				(want & CatalogRefreshPlan.RebindRows) != 0 ||
				scroll != renderedScroll ||
				selectedType != renderedSelectedType ||
				hasSelection != renderedHasSelection ||
				language != renderedLanguage;
			if (rowsDirty)
				RebindRows();
			SyncSearchBox();
			bool detailDirty =
				(want & CatalogRefreshPlan.RefreshDetail) != 0 ||
				selectedType != renderedSelectedType ||
				hasSelection != renderedHasSelection ||
				scope != renderedScope ||
				language != renderedLanguage ||
				(want & CatalogRefreshPlan.Refilter) != 0;
			if (detailDirty)
				RefreshDetail();
			state = BuildRefreshState(policyRevision, recentRevision,
				CreatureCatalog.Version, language);
			state.Scroll = scroll;
			lastPlanState = state;
			renderedScroll = scroll;
			renderedSelectedType = selectedType;
			renderedHasSelection = hasSelection;
			renderedRecentRevision = recentRevision;
			renderedCatalogVersion = CreatureCatalog.Version;
			renderedQuery = query;
			renderedScope = scope;
			renderedLanguage = language;
			lastFocused = SearchFocused;
		}

		private CatalogRefreshState BuildRefreshState(
			int policyRevision, int recentRevision,
			int catalogVersion, string language) => new CatalogRefreshState
		{
			PolicyRevision = policyRevision,
			RecentRevision = recentRevision,
			CatalogVersion = catalogVersion,
			Query = query,
			Scroll = scroll,
			SelectedType = selectedType,
			HasSelection = hasSelection,
			Scope = scope,
			Focused = SearchFocused,
			Language = language
		};

		private void RebindRows()
		{
			for (int i = 0; i < VisibleRows; i++)
			{
				int resultIndex = scroll + i;
				if (resultIndex < results.Count)
				{
					int entryIndex = results[resultIndex];
					CatalogEntry e = CreatureCatalog.EntryAt(entryIndex);
					string text = BuildRowText(e);
					bool selected = hasSelection && e.Type == selectedType;
					if (rows[i].EntryIndex != entryIndex ||
						rows[i].ShownText() != text ||
						rows[i].Selected != selected)
					{
						TotalRowRebinds++;
						CatalogRebindCounter.NoteRowRebind();
						rows[i].SetEntry(entryIndex, text);
						rows[i].Selected = selected;
					}
				}
				else if (rows[i].EntryIndex != -1 ||
					rows[i].ShownText() != "")
				{
					TotalRowRebinds++;
					CatalogRebindCounter.NoteRowRebind();
					rows[i].SetEntry(-1, "");
					rows[i].Selected = false;
				}
			}
		}

		private string BuildRowText(CatalogEntry e) =>
			e.DisplayName +
			(e.ModName.Length > 0 ? " (" + e.ModName + ")" : "") +
			"  -  " + EffectiveSummary(e);

		private void SyncSearchBox()
		{
			if (searchBox == null)
				return;
			string text = Loc.T("BrowserSearch") + query +
				(SearchFocused ? "|" : "");
			if (shownSearchText != text)
			{
				shownSearchText = text;
				searchBox.SetText(text);
			}
		}

		// Row/detail summaries route through the shared display
		// resolver (#100), never a panel-local layer walk.
		private string EffectiveSummary(CatalogEntry e)
		{
			CatalogHostileDisplay? hostile = ResolveHostileDisplay(e);
			if (hostile != null)
			{
				EffectivePolicy p = hostile.Value.Policy;
				if (p.Released)
					return SettingName(0, (int)HostileSetting.Vanilla);
				return p.Requested == HostileSetting.Inherit
					? Loc.T("BrowserAsDesigned")
					: SettingName(0, (int)p.Requested);
			}
			CatalogFriendlyDisplay friendly = CatalogDisplayResolver.ResolveFriendly(
				e.Type, scope, (e.Category & CreatureCategory.Town) != 0);
			return SettingName(SettingRowIndex(e.Category),
				friendly.EffectiveSetting);
		}

		// A safety exclusion or a capability cap means the
		// requested tier is not what
		// runs, and the panel says so instead of hiding it.
		private static string ClampSummary(EffectivePolicy p)
		{
			if (p.Clamp == PolicyClamp.None)
				return "";
			if (p.Released && p.Requested == HostileSetting.Vanilla)
				return Loc.T("BrowserClampVanilla");
			return p.Clamp switch
			{
				PolicyClamp.Exempt => Loc.T("BrowserClampExempt"),
				PolicyClamp.Passive => Loc.T("BrowserClampPassive"),
				PolicyClamp.AmbientOnlyCap => Loc.T("BrowserClampAmbient"),
				PolicyClamp.SlimeFamily => Loc.T("BrowserClampSlime"),
				PolicyClamp.CapabilityCap => Loc.T("BrowserClampCapability"),
				PolicyClamp.PlayerCap => Loc.T("BrowserClampPlayer"),
				_ => ""
			};
		}

		private static string SourceSummary(EffectivePolicy p)
		{
			string layer = p.Layer switch
			{
				PolicyLayer.Session => Loc.T("BrowserSourceSession"),
				PolicyLayer.World => Loc.T("BrowserSourceWorld"),
				PolicyLayer.Server => Loc.T("BrowserSourceServer"),
				_ => Loc.T("BrowserSourceInherited")
			};
			string kind = p.SourceKind switch
			{
				PolicySourceKind.Type => Loc.T("BrowserSourceType"),
				PolicySourceKind.Group => Loc.T("BrowserSourceGroup"),
				PolicySourceKind.All => Loc.T("BrowserSourceAll"),
				_ => Loc.T("BrowserSourceInherited")
			};
			return Loc.T("BrowserSourceLine", layer, kind);
		}

		private string SettingName(int categoryKey, int setting)
		{
			EnsureStaticLabels();
			return Loc.T(SettingKeys(categoryKey, setting));
		}

		private static string SettingKeys(int categoryKey, int setting)
		{
			if (categoryKey == 1)
			{
				return setting switch
				{
					1 => "BrowserSettingVanilla",
					2 => "BrowserSettingShelter",
					3 => "BrowserSettingFull",
					_ => "BrowserSettingInherit"
				};
			}
			if (categoryKey == 2)
			{
				return setting switch
				{
					1 => "BrowserSettingVanilla",
					2 => "BrowserSettingWarn",
					3 => "BrowserSettingFull",
					_ => "BrowserSettingInherit"
				};
			}
			return setting switch
			{
				1 => "BrowserSettingVanilla",
				2 => "BrowserSettingInstinct",
				3 => "BrowserSettingCunning",
				4 => "BrowserSettingTact",
				_ => "BrowserSettingInherit"
			};
		}

		// The one hostile display path (#100). The selected
		// entry uses its inspected instance while that slot is
		// still valid; every other row is the labelled type
		// preview. Traits vary by instance (segment/event
		// flips, leader marks, scaled life), so only the
		// inspected instance gets instance data.
		private CatalogHostileDisplay? ResolveHostileDisplay(CatalogEntry e)
		{
			if ((e.Category & CreatureCategory.Town) != 0 ||
				(e.Category & CreatureCategory.Critter) != 0)
				return null;
			if (hasSelection && e.Type == selectedType &&
				CatalogDisplayResolver.IsInspectedValid(inspectedSlot, e.Type))
			{
				NPC npc = Main.npc[inspectedSlot];
				EnemyTraits traits = TraitClassifier.Classify(npc);
				return CatalogDisplayResolver.ResolveHostile(e.Type, scope,
					npc.aiStyle, traits, Behaviour.NativeTierFor(npc, traits),
					CatalogDisplayResolver.IsLeaderInstance(npc), true);
			}
			// Rows rebind only on policy/revision changes, and
			// the preview is cached per revision, so this stays
			// a cheap table lookup outside the cache miss.
			EffectivePolicy preview = CatalogDisplayResolver.HostilePreviewPolicy(e.Type);
			return new CatalogHostileDisplay
			{
				ExplicitAtScope = CatalogDisplayResolver.ExplicitAtScope(
					e.Type, CreatureCategory.Hostile, scope),
				Policy = preview,
				IsInstance = false
			};
		}

		private CreatureCategory CategoryOf(int type) =>
			CreatureCatalog.TryEntryOfType(type, out CatalogEntry e)
				? e.Category : CreatureCategory.None;

		public void SelectType(int type, int slot = -1)
		{
			if (CreatureCatalog.TryIndexOfType(type, out int i))
				SelectEntry(i, slot);
		}

		// The explicit value stored at the selected scope for
		// the selected creature (0 when nothing is selected).
		private int CurrentExplicitAtScope()
		{
			if (!hasSelection)
				return 0;
			return CatalogDisplayResolver.ExplicitAtScope(selectedType,
				CategoryOf(selectedType), scope);
		}

		private void ReloadPendingFromScope()
		{
			pendingSetting = ClampPendingToVisible(CurrentExplicitAtScope());
			pendingBaseline = pendingSetting;
		}

		// An unedited pending follows external changes to the
		// stored rule (another editor, a delta packet); only a
		// deliberate edit sticks until applied or re-seeded.
		private void SyncPendingBaseline()
		{
			if (!hasSelection)
				return;
			int current = ClampPendingToVisible(CurrentExplicitAtScope());
			if (pendingSetting == pendingBaseline && pendingBaseline != current)
				pendingSetting = current;
			if (pendingSetting == current)
				pendingBaseline = current;
		}

		private int ClampPendingToVisible(int value)
		{
			if (!hasSelection)
				return 0;
			return CatalogDisplayResolver.ClampPending(value,
				SettingRowIndex(CategoryOf(selectedType)));
		}

		private void SetPending(int value)
		{
			pendingSetting = ClampPendingToVisible(value);
			SyncApplyButton();
		}

		private void SwitchScope()
		{
			scope = scope == AiScope.Session ? AiScope.World : AiScope.Session;
			// Scope change reloads that scope's explicit setting
			// (#100): the other scope's pending never carries
			// over, and switching back and forth writes nothing.
			ReloadPendingFromScope();
			SyncApplyButton();
			RefreshPlan(CatalogRefreshPlan.RefreshDetail);
		}

		private void SyncApplyButton()
		{
			if (applyButton == null)
				return;
			bool enabled = hasSelection &&
				CatalogDisplayResolver.IsDeliberateEdit(pendingSetting,
					CurrentExplicitAtScope());
			string text = enabled
				? Loc.T("BrowserApply")
				: Loc.T("BrowserApplyDisabled");
			if (shownApplyText != text)
			{
				shownApplyText = text;
				applyButton.SetText(text);
			}
			applyButton.BackgroundColor = enabled
				? new Color(70, 90, 140, 220)
				: new Color(30, 34, 48, 120);
		}

		internal static CatalogRefreshState BuildRefreshStateForTest(
			int policyRevision, int recentRevision,
			int catalogVersion, string queryText,
			int scrollPosition, int selectedTypeValue,
			bool hasSelectionValue, AiScope scopeValue,
			bool focused, string languageValue) =>
			new CatalogRefreshState
			{
				PolicyRevision = policyRevision,
				RecentRevision = recentRevision,
				CatalogVersion = catalogVersion,
				Query = queryText,
				Scroll = scrollPosition,
				SelectedType = selectedTypeValue,
				HasSelection = hasSelectionValue,
				Scope = scopeValue,
				Focused = focused,
				Language = languageValue
			};

		// Visible-row projection shared by the UI and the rig
		// fixture (#102): entries at scroll..scroll+VisibleRows
		// clamped to the result size. Pure arithmetic - the
		// 600-idle-frame claim needs this even when no UIState
		// can be constructed on the dedicated server.
		public static int MaxScrollFor(int count, int visibleRows) =>
			Math.Max(0, count - visibleRows);

		public static int[] VisibleEntryIndices(
			List<int> source, int scrollPosition, int visibleRows)
		{
			int max = MaxScrollFor(source.Count, visibleRows);
			int start = Math.Min(Math.Max(scrollPosition, 0), max);
			int take = Math.Min(visibleRows, source.Count - start);
			if (take <= 0)
				return new int[0];
			var window = new int[take];
			for (int i = 0; i < take; i++)
				window[i] = source[start + i];
			return window;
		}

		public static void ResetCountersForTest()
		{
			ResetPerfCounters();
			CatalogRebindCounter.Reset();
		}

		// Diagnostics accessor for the rig (#102): refilters,
		// row rebinds and full scans since the last reset.
		public static (int refilters, int rowRebinds, int fullScans)
			PerfSnapshotForTest() =>
			(TotalRefilters + CatalogRebindCounter.Refilters,
				TotalRowRebinds + CatalogRebindCounter.RowRebinds,
				TotalFullScans + CatalogRebindCounter.Scans);

		private void SelectEntry(int entryIndex, int slot = -1)
		{
			CatalogEntry e = CreatureCatalog.EntryAt(entryIndex);
			bool sameType = hasSelection && selectedType == e.Type;
			selectedType = e.Type;
			hasSelection = true;
			inspectedSlot = slot;
			// Seed pending from the explicit value at the
			// selected scope (#100), never the effective result:
			// inherited/group/All values are displayed, not
			// silently stored at the selected scope on Apply.
			// Re-selecting the same type (e.g. re-inspecting)
			// keeps a deliberate pending edit.
			if (!sameType)
				ReloadPendingFromScope();
			SyncApplyButton();
			RefreshPlan(CatalogRefreshPlan.RefreshDetail | CatalogRefreshPlan.RebindRows);
		}

		private void RefreshDetail()
		{
			EnsureStaticLabels();
			string text;
			int categoryKey;
			if (!hasSelection)
			{
				text = results.Count == 0
					? Loc.T("BrowserNoMatch")
					: Loc.T("BrowserSelectPrompt");
				categoryKey = 0;
			}
			else if (!CreatureCatalog.TryEntryOfType(selectedType, out CatalogEntry e))
			{
				return;
			}
			else
			{
				categoryKey = SettingRowIndex(e.Category);
				string scopeName = scope == AiScope.Session
					? Loc.T("BrowserScopeSession")
					: Loc.T("BrowserScopeWorld");
				string names = e.DisplayName + " (" + e.InternalName + ")" +
					(e.ModName.Length > 0 ? " from " + e.ModName : " (vanilla)");
				int categoryKeyForNames = categoryKey;
				string explicitSetting = SettingName(
					categoryKeyForNames,
					CatalogDisplayResolver.ExplicitAtScope(e.Type, e.Category, scope));
				CatalogHostileDisplay? hostile = ResolveHostileDisplay(e);
				string effective;
				string sourceLine;
				string clampLine;
				string contextLine;
				if (hostile != null)
				{
					EffectivePolicy p = hostile.Value.Policy;
					// Released reads as Vanilla here; a safety
					// exclusion (boss/passive) is distinguished by
					// the clamp line below, not by this label.
					string effectiveTier = p.Released
						? SettingName(0, (int)HostileSetting.Vanilla)
						: p.Requested == HostileSetting.Inherit
							? Loc.T("BrowserAsDesigned")
							: SettingName(0, (int)p.Requested);
					effective = effectiveTier;
					sourceLine = SourceSummary(p);
					clampLine = ClampSummary(p);
					contextLine = hostile.Value.IsInstance
						? Loc.T("BrowserInspectedNote")
						: Loc.T("BrowserPreviewNote");
				}
				else
				{
					bool town = (e.Category & CreatureCategory.Town) != 0;
					CatalogFriendlyDisplay friendly =
						CatalogDisplayResolver.ResolveFriendly(e.Type, scope, town);
					effective = SettingName(categoryKeyForNames,
						friendly.EffectiveSetting);
					string layer = friendly.Layer switch
					{
						PolicyLayer.Session => Loc.T("BrowserSourceSession"),
						PolicyLayer.World => Loc.T("BrowserSourceWorld"),
						PolicyLayer.Server => Loc.T("BrowserSourceServer"),
						_ => Loc.T("BrowserSourceInherited")
					};
					string kind = friendly.SourceKind switch
					{
						PolicySourceKind.Type => Loc.T("BrowserSourceType"),
						PolicySourceKind.All => Loc.T("BrowserSourceAll"),
						_ => Loc.T("BrowserSourceInherited")
					};
					sourceLine = Loc.T("BrowserSourceLine", layer, kind);
					clampLine = "";
					contextLine = Loc.T("BrowserPreviewNote");
				}
				string vanillaNote = AiPolicy.TypeSetToVanilla(e.Type) &&
					(e.Category & CreatureCategory.Hostile) != 0 &&
					categoryKeyForNames == 0
					? Loc.T("BrowserVanillaNote") : "";
				string lines = Loc.T("BrowserNowScope", effective, scopeName,
					explicitSetting, sourceLine, clampLine, contextLine, vanillaNote);
				text = names + lines;
			}
			if (renderedDetailText != text)
			{
				renderedDetailText = text;
				if (shownDetailText != text)
				{
					shownDetailText = text;
					detail.SetText(text);
				}
			}
			SetScopeButtonText();
			SyncPendingBaseline();
			SyncApplyButton();
			if (renderedSettingCategory != categoryKey)
			{
				renderedSettingCategory = categoryKey;
				SetSettingButtons(categoryKey);
			}
		}

		private static int SettingRowIndex(CreatureCategory category)
		{
			if ((category & CreatureCategory.Town) != 0)
				return 1;
			if ((category & CreatureCategory.Critter) != 0)
				return 2;
			return 0;
		}

		private void SetSettingButtons(int rowIndex)
		{
			EnsureStaticLabels();
			string[] labels = settingLabelRows[rowIndex];
			int visible = CatalogDisplayResolver.VisibleSettingCount(rowIndex);
			for (int i = 0; i < settingButtons.Length; i++)
			{
				string text = i < visible ? labels[i] : "";
				if (shownSettingText[i] != text)
				{
					shownSettingText[i] = text;
					settingButtons[i].SetText(text);
				}
				// No active blank fifth choice for town/critter
				// (#100): dim it and ignore its clicks via the
				// pending clamp, so even a stray click is inert.
				settingButtons[i].BackgroundColor = i < visible
					? new Color(70, 90, 140, 220)
					: new Color(30, 34, 48, 60);
			}
		}

		private void ApplyPending()
		{
			if (!hasSelection)
				return;
			// Deliberate-edit guard (#100): with no edit at the
			// selected scope there is nothing to write - browsing,
			// selecting and scope-switching never mutate rules.
			// Reset (pending = Inherit) is a deliberate edit only
			// when this scope stores a value to clear.
			if (!CatalogDisplayResolver.IsDeliberateEdit(pendingSetting,
					CurrentExplicitAtScope()))
			{
				SyncApplyButton();
				return;
			}
			CreatureCategory category = CategoryOf(selectedType);
			AiRuleKind kind = (category & CreatureCategory.Town) != 0
				? AiRuleKind.Town
				: (category & CreatureCategory.Critter) != 0
					? AiRuleKind.Critter
					: AiRuleKind.Hostile;
			var request = new AiChangeRequest
			{
				Type = selectedType,
				Kind = kind,
				Scope = scope,
				Setting = pendingSetting,
				ExpectedRevision = AiPolicy.Revision
			};
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				MutationResult result = AiMutation.Apply(request, Main.myPlayer);
				SetStatus(Loc.T("BrowserApplyResult", result));
				// A send that lands makes pending the new baseline:
				// the stored rule is what pending now matches.
				if (result == MutationResult.Applied)
				{
					pendingBaseline = pendingSetting;
					SyncApplyButton();
				}
			}
			else
			{
				AiMutationSystem.SendApply(request);
				pendingBaseline = pendingSetting;
				SyncApplyButton();
				SetStatus(Loc.T("BrowserApplySent"));
			}
			lastRevision = -1;
		}

		private void PasteToSelection()
		{
			if (!hasSelection || !CatalogClipboard.Copied.Has)
			{
				SetStatus(Loc.T("BrowserNothingToPaste"));
				return;
			}
			var skipped = new List<int>();
			AiChangeRequest[] batch = CatalogClipboard.BuildPaste(
				new[] { selectedType },
				new[] { CategoryOf(selectedType) },
				scope, AiPolicy.Revision, skipped);
			if (batch == null)
			{
				SetStatus(skipped.Count > 0
					? Loc.T("BrowserPasteSkipped")
					: Loc.T("BrowserPasteNothing"));
				return;
			}
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				MutationResult result = AiMutation.ApplyBatch(batch, Main.myPlayer);
				SetStatus(Loc.T("BrowserPasteResult", result));
			}
			else
			{
				// Batch packets are a second protocol; remote
				// paste sends the single-type batch as one Apply
				// per kind only when it is a single change.
				if (batch.Length == 1)
				{
					AiMutationSystem.SendApply(batch[0]);
					SetStatus(Loc.T("BrowserPasteSent"));
				}
				else
					SetStatus(Loc.T("BrowserPasteMultiOnly"));
			}
			lastRevision = -1;
		}

		private void SetStatus(string text)
		{
			if (shownStatusText != text)
			{
				shownStatusText = text;
				status.SetText(text);
			}
		}

		public override void Update(GameTime gameTime)
		{
			base.Update(gameTime);
			// Mouse wheel scrolling over the recycled row pool.
			// Focus is preserved here: scrolling must not steal
			// the search box (#102).
			int wheel = Terraria.GameInput.PlayerInput.ScrollWheelDelta;
			if (wheel != 0)
			{
				int next = scroll - Math.Sign(wheel);
				int maxScroll = MaxScrollFor(results.Count, VisibleRows);
				if (next < 0)
					next = 0;
				if (next > maxScroll)
					next = maxScroll;
				if (next != scroll)
					scroll = next;
			}
			bool focusChanged = false;
			bool textChanged = false;
			if (SearchFocused)
			{
				KeyboardState keys = Keyboard.GetState();
				foreach (Keys key in keys.GetPressedKeys())
				{
					if (previousKeys.IsKeyDown(key))
						continue;
					string beforeKey = query;
					if (key == Keys.Back && query.Length > 0)
						query = query.Substring(0, query.Length - 1);
					else if (key == Keys.Enter || key == Keys.Escape)
					{
						SearchFocused = false;
						focusChanged = true;
					}
					else if (key == Keys.Space)
						query += " ";
					else if (key >= Keys.A && key <= Keys.Z)
						query += (char)('a' + (key - Keys.A));
					else if (key >= Keys.D0 && key <= Keys.D9)
						query += (char)('0' + (key - Keys.D0));
					if (query.Length > 40)
						query = query.Substring(0, 40);
					if (query.Length == 0 && beforeKey.Length > 0)
						textChanged = true;
					if (query != beforeKey)
						textChanged = true;
				}
				previousKeys = keys;
			}
			else
			{
				previousKeys = Keyboard.GetState();
			}
			if (textChanged)
			{
				// Only an actual edit resets the walk position;
				// an idle focused frame touches nothing (#102).
				scroll = 0;
				lastPlanState = default;
			}
			if (focusChanged)
				SyncSearchBox();
			CatalogRefreshPlan plan = CatalogRefreshPlan.None;
			if (textChanged) plan |= CatalogRefreshPlan.Refilter;
			if (focusChanged) plan |= CatalogRefreshPlan.SyncSearch;
			RefreshPlan(plan);
		}

		private class RowElement : UIPanel
		{
			public int EntryIndex = -1;
			public bool Selected;
			private readonly UIText label;
			private string shownText = "";

			public RowElement()
			{
				label = new UIText("", 0.8f);
				label.Left.Set(4f, 0f);
				label.Top.Set(2f, 0f);
				Append(label);
			}

			public string ShownText() => shownText;

			public void SetEntry(int entryIndex, string text)
			{
				EntryIndex = entryIndex;
				if (shownText != text)
				{
					shownText = text;
					label.SetText(text);
				}
			}

			public override void Draw(Microsoft.Xna.Framework.Graphics.SpriteBatch spriteBatch)
			{
				BackgroundColor = Selected
					? new Color(70, 90, 140, 220)
					: new Color(30, 34, 48, 180);
				base.Draw(spriteBatch);
			}
		}
	}
}
