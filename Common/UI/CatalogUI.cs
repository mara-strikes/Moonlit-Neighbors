using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.NPCs;
using MoonlitNeighbors.Common.Systems;
using Terraria;
using Terraria.GameContent.UI.Elements;
using Terraria.ID;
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

		public override void OnWorldUnload()
		{
			if (open)
			{
				userInterface.SetState(null);
				open = false;
			}
			// World-exit reset: catalog state is intentionally cleared on world unload
			state?.ResetWorldBoundary();
			CatalogClipboard.Clear();
			CreatureCatalog.Invalidate();
			RecentCreatures.Clear();
		}

		public override void ClearWorld()
		{
			OnWorldUnload();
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

		public void OpenForType(int type)
		{
			Open();
			state?.SelectType(type);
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
			bool searchFocused = open && state != null && state.SearchFocused;
			if (!searchFocused &&
				MoonlitNeighbors.BrowserKeybind != null &&
				MoonlitNeighbors.BrowserKeybind.JustPressed)
				Toggle();
			if (!searchFocused &&
				MoonlitNeighbors.InspectKeybind != null &&
				MoonlitNeighbors.InspectKeybind.JustPressed)
				InspectAtCursor();
			if (open)
			{
				userInterface.Update(gameTime);
				// The panel is modal: while it is open the game
				// does not also swing weapons at the same clicks.
				if (Main.LocalPlayer != null)
					Main.LocalPlayer.mouseInterface = true;
				if (!searchFocused &&
					Keyboard.GetState().IsKeyDown(Keys.Escape) &&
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
			OpenForType(best.type);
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
		private int selectedEntryIndex = -1;
		private bool hasSelection;
		private AiScope scope = AiScope.Session; // session is the safe default (#79)
		private int pendingSetting;
		private int editRevision = -1;
		// Built paste awaiting confirm (#103): the first Paste
		// press only previews it, the second press applies it.
		// Any selection, scope or copy change drops it.
		private AiChangeRequest[] pendingPaste;
		private string pendingPreview = "";
		private int lastRevision = -1;
		private string lastQuery;
		private int lastRecentRevision = -1;
		private readonly List<int> results = new List<int>();
		private KeyboardState previousKeys;
		private int lastRowScroll = -1;
		private int lastRowSelected = -1;
		private int lastRowRevision = -1;
		private string lastRowQuery;
		private int lastDetailSelected = -1;
		private int lastDetailRevision = -1;
		private AiScope lastDetailScope = AiScope.Session;
		private string lastDetailQuery;
		private bool lastDetailSearchFocused;
		private string lastSearchText;

		private static readonly string[] FilterNames =
			{ "All", "Recent", "Changed", "Hostile", "Town", "Critter" };
		private static readonly string[] TownSettingLabels =
			{ "Inherit", "Vanilla", "Shelter", "Full" };
		private static readonly string[] CritterSettingLabels =
			{ "Inherit", "Vanilla", "Warn", "Full" };
		private static readonly string[] HostileSettingLabels =
			{ "Inherit", "Vanilla", "Instinct", "Cunning", "Tact." };

		public void ResetWorldBoundary()
		{
			query = "";
			SearchFocused = false;
			filterCategory = CreatureCategory.None;
			filterRecent = false;
			filterChanged = false;
			scroll = 0;
			selectedType = 0;
			selectedEntryIndex = -1;
			hasSelection = false;
			scope = AiScope.Session;
			pendingSetting = 0;
			editRevision = -1;
			ClearPendingPaste();
			lastRevision = -1;
			lastQuery = null;
			lastRecentRevision = -1;
			results.Clear();
			previousKeys = new KeyboardState();
			searchBox?.SetText("Search: ");
			status?.SetText("");
			detail?.SetText("Select a creature to see and change its behaviour.");
			scopeButton?.SetText("Session");
			if (applyButton != null)
				SetSettingButtons(CreatureCategory.None, null);
		}

		private void ClearPendingPaste()
		{
			pendingPaste = null;
			pendingPreview = "";
			if (pasteButton != null)
				pasteButton.SetText("Paste");
		}

		public override void OnInitialize()
		{
			panel = new UIPanel();
			panel.Width.Set(560f, 0f);
			panel.Height.Set(534f, 0f);
			panel.HAlign = 0.5f;
			panel.VAlign = 0.5f;
			Append(panel);

			title = new UIText("Creature AI", 1.1f);
			title.Left.Set(12f, 0f);
			title.Top.Set(8f, 0f);
			panel.Append(title);

			searchBox = new UITextPanel<string>("Search: ", 0.9f);
			searchBox.Left.Set(12f, 0f);
			searchBox.Top.Set(38f, 0f);
			searchBox.Width.Set(530f, 0f);
			searchBox.Height.Set(30f, 0f);
			searchBox.OnLeftClick += (evt, el) => SearchFocused = true;
			panel.Append(searchBox);

			for (int i = 0; i < filterButtons.Length; i++)
			{
				int captured = i;
				var button = new UITextPanel<string>(FilterNames[i], 0.8f);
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

			detail = new UIText("", 0.85f);
			detail.Left.Set(12f, 0f);
			detail.Top.Set(374f, 0f);
			detail.Width.Set(530f, 0f);
			detail.Height.Set(78f, 0f);
			panel.Append(detail);

			for (int i = 0; i < settingButtons.Length; i++)
			{
				int captured = i;
				var button = new UITextPanel<string>("", 0.8f);
				button.Left.Set(12f + i * 66f, 0f);
				button.Top.Set(454f, 0f);
				button.Width.Set(62f, 0f);
				button.Height.Set(26f, 0f);
				button.OnLeftClick += (evt, el) => EditSetting(captured);
				panel.Append(button);
				settingButtons[i] = button;
			}

			scopeButton = MakeButton(346f, "Scope: Session", (evt, el) =>
			{
				scope = scope == AiScope.Session ? AiScope.World : AiScope.Session;
				editRevision = -1;
				ClearPendingPaste();
				RefreshDetail();
			});
			applyButton = MakeButton(346f + 66f, "Apply", (evt, el) => ApplyPending());
			undoButton = MakeButton(12f, "Undo", (evt, el) =>
			{
				AiMutationSystem.SendUndo();
				SetStatus("Undo sent.");
				lastRevision = -1;
			});
			resetButton = MakeButton(78f, "Reset", (evt, el) =>
			{
				EditSetting(0);
				ApplyPending();
			});
			copyButton = MakeButton(144f, "Copy", (evt, el) =>
			{
				if (!TrySelectedEntry(out CatalogEntry entry))
					return;
				CatalogClipboard.CopyFrom(entry.PolicyType, entry.Category);
				ClearPendingPaste();
				SetStatus("Copied this creature's behaviour settings.");
			});
			pasteButton = MakeButton(210f, "Paste", (evt, el) => PasteToSelection());
			// Action row sits under the setting row.
			foreach (var b in new[] { undoButton, resetButton, copyButton, pasteButton })
				b.Top.Set(486f, 0f);
			scopeButton.Top.Set(486f, 0f);
			applyButton.Top.Set(486f, 0f);

			status = new UIText("", 0.8f);
			status.Left.Set(12f, 0f);
			status.Top.Set(512f, 0f);
			panel.Append(status);
			SetSettingButtons(CreatureCategory.None, null);
		}

		private UITextPanel<string> MakeButton(float left, string text,
			MouseEvent handler)
		{
			var button = new UITextPanel<string>(text, 0.8f);
			button.Left.Set(left, 0f);
			button.Top.Set(454f, 0f);
			button.Width.Set(62f, 0f);
			button.Height.Set(26f, 0f);
			button.OnLeftClick += handler;
			panel.Append(button);
			return button;
		}

		private void SetFilter(int index)
		{
			SearchFocused = false;
			filterRecent = index == 1;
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
		}

		public void Refresh(bool force)
		{
			if (!CreatureCatalog.IsBuilt)
				return;
			bool dirty = force || lastRevision != AiPolicy.Revision ||
				lastQuery != query ||
				lastRecentRevision != RecentCreatures.Revision;
			if (dirty)
			{
				CreatureCatalog.Filter(query, filterCategory,
					filterChanged, filterRecent,
					filterRecent ? RecentCreatures.Types : null, results);
				lastRevision = AiPolicy.Revision;
				lastQuery = query;
				lastRecentRevision = RecentCreatures.Revision;
			}
			if (scroll > Math.Max(0, results.Count - 1))
				scroll = Math.Max(0, results.Count - 1);

			int renderedSelected = hasSelection ? selectedType : -1;
			bool rowDirty = force ||
				lastRowScroll != scroll ||
				lastRowSelected != renderedSelected ||
				lastRowRevision != AiPolicy.Revision ||
				lastRowQuery != query ||
				dirty;
			if (rowDirty)
			{
				for (int i = 0; i < VisibleRows; i++)
				{
					int resultIndex = scroll + i;
					if (resultIndex < results.Count)
					{
						int entryIndex = results[resultIndex];
						CatalogEntry e = CreatureCatalog.EntryAt(entryIndex);
						rows[i].SetEntry(entryIndex,
							e.DisplayName + (e.ModName.Length > 0 ? " (" + e.ModName + ")" : "") +
							"  -  " + EffectiveSummary(e));
						rows[i].Selected = hasSelection && e.Type == selectedType;
					}
					else
					{
						rows[i].SetEntry(-1, "");
						rows[i].Selected = false;
					}
				}
				lastRowScroll = scroll;
				lastRowSelected = renderedSelected;
				lastRowRevision = AiPolicy.Revision;
				lastRowQuery = query;
			}

			string searchText = "Search: " + query + (SearchFocused ? "|" : "");
			if (lastSearchText != searchText)
			{
				lastSearchText = searchText;
				searchBox.SetText(searchText);
			}

			bool detailDirty = force ||
				lastDetailSelected != renderedSelected ||
				lastDetailRevision != AiPolicy.Revision ||
				lastDetailScope != scope ||
				lastDetailQuery != query ||
				lastDetailSearchFocused != SearchFocused;
			if (detailDirty)
			{
				lastDetailSelected = renderedSelected;
				lastDetailRevision = AiPolicy.Revision;
				lastDetailScope = scope;
				lastDetailQuery = query;
				lastDetailSearchFocused = SearchFocused;
				RefreshDetail();
			}
		}

		private string EffectiveSummary(CatalogEntry e)
		{
			if ((e.Category & CreatureCategory.Town) != 0)
				return "Town: " + FriendlyPolicy.EffectiveTownFor(e.PolicyType);
			if ((e.Category & CreatureCategory.Critter) != 0)
				return "Critter: " + FriendlyPolicy.EffectiveCritterFor(e.PolicyType);
			return e.Category == CreatureCategory.Hostile
				? EffectiveHostile(e.ResolvePreview()) : "No AI controls";
		}

		private static string EffectiveHostile(EffectivePolicy policy) =>
			policy.Released ? "Vanilla" : policy.Tier.ToString();

		private static string PolicySource(PolicyLayer layer, PolicySourceKind kind) =>
			layer == PolicyLayer.None ? "designed default" : layer + " " + kind;

		private static AiRuleKind RuleKind(CreatureCategory category) =>
			(category & CreatureCategory.Town) != 0 ? AiRuleKind.Town :
			(category & CreatureCategory.Critter) != 0 ? AiRuleKind.Critter :
			AiRuleKind.Hostile;

		private bool TrySelectedEntry(out CatalogEntry entry)
		{
			entry = default;
			if (!hasSelection || selectedEntryIndex < 0 ||
				selectedEntryIndex >= CreatureCatalog.Count)
				return false;
			entry = CreatureCatalog.EntryAt(selectedEntryIndex);
			return entry.Type == selectedType;
		}

		public void SelectType(int type)
		{
			for (int i = 0; i < CreatureCatalog.Count; i++)
			{
				if (CreatureCatalog.EntryAt(i).Type == type)
				{
					SelectEntry(i);
					return;
				}
			}
		}

		private string NameOf(int type)
		{
			for (int i = 0; i < CreatureCatalog.Count; i++)
			{
				CatalogEntry e = CreatureCatalog.EntryAt(i);
				if (e.Type == type)
					return e.DisplayName;
			}
			return "";
		}

		private void SelectEntry(int entryIndex)
		{
			ClearPendingPaste();
			CatalogEntry e = CreatureCatalog.EntryAt(entryIndex);
			selectedType = e.Type;
			selectedEntryIndex = entryIndex;
			hasSelection = true;
			editRevision = -1;
			RefreshDetail();
		}

		private void EditSetting(int setting)
		{
			if (!TrySelectedEntry(out CatalogEntry entry) ||
				!HasEditableSettings(entry.Category, ControlRestriction(entry)) ||
				setting < 0 || setting >= SettingLabels(entry.Category).Length)
				return;
			ClearPendingPaste();
			pendingSetting = setting;
			editRevision = AiPolicy.Revision;
			RefreshDetail();
		}

		private void RefreshDetail()
		{
			if (!hasSelection)
			{
				detail.SetText(results.Count == 0
					? "No creatures match. Try clearing the search or filter."
					: "Select a creature to see and change its behaviour.");
				SetSettingButtons(CreatureCategory.None, null);
				return;
			}
			if (!TrySelectedEntry(out CatalogEntry e))
			{
				SetSettingButtons(CreatureCategory.None, null);
				return;
			}
			AiRuleKind kind = RuleKind(e.Category);
			int explicitSetting = AiMutation.CurrentSetting(e.PolicyType, kind, scope);
			if (editRevision != AiPolicy.Revision)
			{
				editRevision = -1;
				pendingSetting = explicitSetting;
			}

			string restriction = ControlRestriction(e);
			string policyText;
			if (e.Category == CreatureCategory.None)
				policyText = "No AI controls";
			else if (kind == AiRuleKind.Town)
			{
				TownSetting setting = FriendlyPolicy.EffectiveTownFor(e.PolicyType,
					out PolicyLayer layer, out PolicySourceKind sourceKind);
				policyText = setting + "   Source: " + PolicySource(layer, sourceKind);
			}
			else if (kind == AiRuleKind.Critter)
			{
				CritterSetting setting = FriendlyPolicy.EffectiveCritterFor(e.PolicyType,
					out PolicyLayer layer, out PolicySourceKind sourceKind);
				policyText = setting + "   Source: " + PolicySource(layer, sourceKind);
			}
			else
			{
				EffectivePolicy policy = e.ResolvePreview();
				policyText = EffectiveHostile(policy) + "   Source: " +
					(policy.Released && policy.Clamp != PolicyClamp.None
						? "safety exclusion" : PolicySource(policy.Layer, policy.SourceKind)) +
					"   Safety: " + policy.Clamp;
			}

			string explicitLabel = CatalogClipboard.SettingName(kind, explicitSetting);
			string pending = pendingSetting != explicitSetting
				? "  ->  " + CatalogClipboard.SettingName(kind, pendingSetting) : "";
			detail.SetText(e.DisplayName + " (" + e.InternalName + ")" +
				(e.ModName.Length > 0 ? " from " + e.ModName : " (vanilla)") +
				"\n" + scope + (e.IsPolicyAlias ? " shared base type rule: " : " type rule: ") +
				explicitLabel + pending +
				"\nType preview: " + policyText + pendingPreview +
				(restriction == null ? "" : "\n" + restriction));
			scopeButton.SetText(scope == AiScope.Session ? "Session" : "World");
			SetSettingButtons(e.Category, restriction, explicitSetting);
		}

		private string ControlRestriction(CatalogEntry entry)
		{
			if (entry.IsPolicyAlias)
			{
				string baseName = NameOf(entry.PolicyType);
				return "Protected: shared AI rule. Edit " +
					(baseName.Length > 0 ? baseName : "NPC " + entry.PolicyType) + " instead.";
			}
			EnemyTraits traits = entry.PreviewTraits;
			if (traits.IsBoss)
				return "Protected: boss AI and stats are not controlled.";
			if ((entry.Category & CreatureCategory.Town) != 0)
				return "Supported: town shelter reactions only.";
			if ((entry.Category & CreatureCategory.Critter) != 0)
				return "Supported: critter warning reactions only.";
			if (traits.Handling == Handling.Exempt)
				return "Protected: exempt enemy; no steering or recruitment controls apply.";
			if (traits.Handling == Handling.AmbientOnly)
				return "Limited: unknown content may use safe weather-only behavior.";
			if (traits.Handling == Handling.MayFlee)
				return "Supported: movement, panic and injury controls may apply.";
			return "Supported: faction AI controls may apply.";
		}

		private static string[] SettingLabels(CreatureCategory category) =>
			(category & CreatureCategory.Town) != 0 ? TownSettingLabels :
			(category & CreatureCategory.Critter) != 0 ? CritterSettingLabels :
			HostileSettingLabels;

		private static bool HasEditableSettings(CreatureCategory category, string restriction) =>
			category != CreatureCategory.None && !(restriction != null &&
				(restriction.StartsWith("Protected:", StringComparison.Ordinal) ||
				 restriction.StartsWith("Limited:", StringComparison.Ordinal)));

		private void SetSettingButtons(CreatureCategory category, string restriction,
			int explicitSetting = 0)
		{
			bool editable = HasEditableSettings(category, restriction);
			string[] labels = SettingLabels(category);
			for (int i = 0; i < settingButtons.Length; i++)
			{
				var button = settingButtons[i];
				if (!editable || i >= labels.Length)
				{
					button.Remove();
					continue;
				}
				if (button.Parent == null)
					panel.Append(button);
				button.SetText(labels[i]);
				button.BackgroundColor = i == pendingSetting
					? new Color(70, 90, 140, 220) : new Color(30, 34, 48, 180);
			}
			bool canApply = editable && editRevision == AiPolicy.Revision &&
				pendingSetting != explicitSetting;
			applyButton.IgnoresMouseInteraction = !canApply;
			applyButton.BackgroundColor = canApply
				? new Color(70, 90, 140, 220) : new Color(30, 34, 48, 180);
		}

		private void ApplyPending()
		{
			if (!TrySelectedEntry(out CatalogEntry entry) ||
				!HasEditableSettings(entry.Category, ControlRestriction(entry)) ||
				editRevision != AiPolicy.Revision)
				return;
			AiRuleKind kind = RuleKind(entry.Category);
			if (pendingSetting == AiMutation.CurrentSetting(entry.PolicyType, kind, scope))
				return;
			var request = new AiChangeRequest
			{
				Type = entry.PolicyType,
				Kind = kind,
				Scope = scope,
				Setting = pendingSetting,
				ExpectedRevision = editRevision
			};
			editRevision = -1;
			ClearPendingPaste();
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				MutationResult result = AiMutation.Apply(request, Main.myPlayer);
				SetStatus("Apply: " + result);
			}
			else
			{
				AiMutationSystem.SendApply(request);
				SetStatus("Apply sent to the host.");
			}
			lastRevision = -1;
			RefreshDetail();
		}

		private void PasteToSelection()
		{
			if (!TrySelectedEntry(out CatalogEntry entry) || !CatalogClipboard.Copied.Has)
			{
				ClearPendingPaste();
				SetStatus("Nothing copied yet.");
				return;
			}
			string restriction = ControlRestriction(entry);
			if (!HasEditableSettings(entry.Category, restriction))
			{
				ClearPendingPaste();
				SetStatus(restriction ?? "No AI controls for this creature.");
				return;
			}
			// Check the selected row's controls even on confirmation.
			if (pendingPaste != null)
			{
				AiChangeRequest[] batch = pendingPaste;
				ClearPendingPaste();
				foreach (AiChangeRequest change in batch)
				{
					if (change.ExpectedRevision != AiPolicy.Revision)
					{
						SetStatus("Rules changed. Preview the paste again.");
						RefreshDetail();
						return;
					}
				}
				ApplyPasteBatch(batch);
				RefreshDetail();
				return;
			}
			var skipped = new List<int>();
			AiChangeRequest[] pasteBatch = CatalogClipboard.BuildPaste(
				new[] { entry.PolicyType },
				new[] { entry.Category },
				scope, AiPolicy.Revision, skipped);
			if (pasteBatch == null)
			{
				SetStatus(skipped.Count > 0
					? "Paste skipped: different role."
					: "Nothing to paste for this creature.");
				return;
			}
			// Preview first (#103): show exactly what paste would
			// write at the chosen scope, and apply only on the
			// confirming second Paste press.
			CatalogClipboard.PreviewLine[] lines =
				CatalogClipboard.BuildPreview(pasteBatch);
			pendingPaste = pasteBatch;
			pendingPreview = "\nPaste preview (" + scope + "):";
			bool anyChange = false;
			foreach (CatalogClipboard.PreviewLine line in lines)
			{
				pendingPreview += "\n" + CatalogClipboard.FormatPreviewLine(line, NameOf(line.Type));
				anyChange |= line.Changed;
			}
			pasteButton.SetText("Confirm");
			RefreshDetail();
			SetStatus(anyChange
				? "Paste previewed. Press Paste again to apply."
				: "Preview: copied settings already in force. Press Paste again to confirm.");
			return;
		}

		private void ApplyPasteBatch(AiChangeRequest[] batch)
		{
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				MutationResult result = AiMutation.ApplyBatch(batch, Main.myPlayer);
				SetStatus("Paste: " + result);
			}
			else
			{
				// Batch packets are a second protocol; remote
				// paste sends the single-type batch as one Apply
				// per kind only when it is a single change.
				if (batch.Length == 1)
				{
					AiMutationSystem.SendApply(batch[0]);
					SetStatus("Paste sent to the host.");
				}
				else
					SetStatus("Multi-field paste is host/single-player only for now.");
			}
			lastRevision = -1;
		}

		private void SetStatus(string text) => status.SetText(text);

		public override void Update(GameTime gameTime)
		{
			base.Update(gameTime);
			// Mouse wheel scrolling over the recycled row pool.
			int wheel = Terraria.GameInput.PlayerInput.ScrollWheelDelta;
			if (wheel != 0)
			{
				scroll -= Math.Sign(wheel);
				if (scroll < 0)
					scroll = 0;
			}
			KeyboardState keys = Keyboard.GetState();
			if (SearchFocused)
			{
				foreach (Keys key in keys.GetPressedKeys())
				{
					if (previousKeys.IsKeyDown(key))
						continue;
					if (key == Keys.Back && query.Length > 0)
						query = query.Substring(0, query.Length - 1);
					else if (key == Keys.Enter || key == Keys.Escape)
						SearchFocused = false;
					else if (key == Keys.Space)
						query += " ";
					else if (key >= Keys.A && key <= Keys.Z)
						query += (char)('a' + (key - Keys.A));
					else if (key >= Keys.D0 && key <= Keys.D9)
						query += (char)('0' + (key - Keys.D0));
					if (query.Length > 40)
						query = query.Substring(0, 40);
				}
				scroll = 0;
				lastQuery = null;
			}
			previousKeys = keys;
			Refresh(false);
		}

		private class RowElement : UIPanel
		{
			public int EntryIndex = -1;
			public bool Selected;
			private readonly UIText label;

			public RowElement()
			{
				label = new UIText("", 0.8f);
				label.Left.Set(4f, 0f);
				label.Top.Set(2f, 0f);
				Append(label);
			}

			public void SetEntry(int entryIndex, string text)
			{
				EntryIndex = entryIndex;
				label.SetText(text);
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
