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
			state.AttachOutcomeHandler();
		}

		public override void Unload()
		{
			state?.DetachOutcomeHandler();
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
		private bool hasSelection;
		private AiScope scope = AiScope.Session; // session is the safe default (#79)
		private int pendingSetting;
		private int lastRevision = -1;
		private string lastQuery;
		private readonly List<int> results = new List<int>();
		private KeyboardState previousKeys;

		private static readonly string[] FilterNames =
			{ "All", "Recent", "Changed", "Hostile", "Town", "Critter" };

		public override void OnInitialize()
		{
			panel = new UIPanel();
			panel.Width.Set(560f, 0f);
			panel.Height.Set(500f, 0f);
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
			detail.Height.Set(44f, 0f);
			panel.Append(detail);

			for (int i = 0; i < settingButtons.Length; i++)
			{
				int captured = i;
				var button = new UITextPanel<string>("", 0.8f);
				button.Left.Set(12f + i * 66f, 0f);
				button.Top.Set(420f, 0f);
				button.Width.Set(62f, 0f);
				button.Height.Set(26f, 0f);
				button.OnLeftClick += (evt, el) => pendingSetting = captured;
				panel.Append(button);
				settingButtons[i] = button;
			}

			scopeButton = MakeButton(346f, "Scope: Session", (evt, el) =>
			{
				scope = scope == AiScope.Session ? AiScope.World : AiScope.Session;
				RefreshDetail();
			});
			applyButton = MakeButton(346f + 66f, "Apply", (evt, el) => ApplyPending());
			undoButton = MakeButton(12f, "Undo", (evt, el) =>
			{
				AiMutationSystem.SendUndo();
				// The outcome arrives by ack (or synchronously in
				// single-player) and sets the status; until then
				// say only that it was sent, never that it landed.
				if (Main.netMode == NetmodeID.MultiplayerClient)
					SetStatus(Loc.T("EditUndoSent"));
				lastRevision = -1;
			});
			resetButton = MakeButton(78f, "Reset", (evt, el) =>
			{
				pendingSetting = 0;
				ApplyPending();
			});
			copyButton = MakeButton(144f, "Copy", (evt, el) =>
			{
				if (!hasSelection)
					return;
				CatalogClipboard.CopyFrom(selectedType, CategoryOf(selectedType));
				SetStatus(Loc.T("EditCopied"));
			});
			pasteButton = MakeButton(210f, "Paste", (evt, el) => PasteToSelection());
			// Action row sits under the setting row.
			foreach (var b in new[] { undoButton, resetButton, copyButton, pasteButton })
				b.Top.Set(452f, 0f);
			scopeButton.Top.Set(452f, 0f);
			applyButton.Top.Set(452f, 0f);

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
				lastQuery != query;
			if (dirty)
			{
				CreatureCatalog.Filter(query, filterCategory,
					filterChanged, filterRecent,
					filterRecent ? RecentCreatures.Types : null, results);
				lastRevision = AiPolicy.Revision;
				lastQuery = query;
			}
			if (scroll > Math.Max(0, results.Count - 1))
				scroll = Math.Max(0, results.Count - 1);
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
					rows[i].SetEntry(-1, "");
			}
			searchBox.SetText("Search: " + query + (SearchFocused ? "|" : ""));
			RefreshDetail();
		}

		private string EffectiveSummary(CatalogEntry e)
		{
			if ((e.Category & CreatureCategory.Town) != 0)
				return "Town: " + FriendlyPolicy.EffectiveTownFor(e.Type);
			if ((e.Category & CreatureCategory.Critter) != 0)
				return "Critter: " + FriendlyPolicy.EffectiveCritterFor(e.Type);
			HostileSetting s = WinningHostile(e.Type);
			return s == HostileSetting.Inherit ? "As designed" : s.ToString();
		}

		private static HostileSetting WinningHostile(int type)
		{
			HostileSetting s = AiPolicy.Session.ForType(type);
			if (s != HostileSetting.Inherit)
				return s;
			s = AiPolicy.World.ForType(type);
			if (s != HostileSetting.Inherit)
				return s;
			s = AiPolicy.Server.ForType(type);
			if (s != HostileSetting.Inherit)
				return s;
			if (AiPolicy.Session.All != HostileSetting.Inherit)
				return AiPolicy.Session.All;
			if (AiPolicy.World.All != HostileSetting.Inherit)
				return AiPolicy.World.All;
			return AiPolicy.Server.All;
		}

		private CreatureCategory CategoryOf(int type)
		{
			for (int i = 0; i < CreatureCatalog.Count; i++)
			{
				CatalogEntry e = CreatureCatalog.EntryAt(i);
				if (e.Type == type)
					return e.Category;
			}
			return CreatureCategory.None;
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

		private void SelectEntry(int entryIndex)
		{
			CatalogEntry e = CreatureCatalog.EntryAt(entryIndex);
			selectedType = e.Type;
			hasSelection = true;
			pendingSetting = (int)WinningForCategory(e);
			RefreshDetail();
		}

		private int WinningForCategory(CatalogEntry e)
		{
			if ((e.Category & CreatureCategory.Town) != 0)
				return (int)FriendlyPolicy.EffectiveTownFor(e.Type);
			if ((e.Category & CreatureCategory.Critter) != 0)
				return (int)FriendlyPolicy.EffectiveCritterFor(e.Type);
			return (int)WinningHostile(e.Type);
		}

		// Whether this client may edit at all: single-player
		// and a listen-server host yes, anyone else is a
		// read-only guest (#97). The server re-checks identity
		// on every packet; this only drives the explanation.
		private static bool CanEditHere()
		{
			if (Main.netMode == NetmodeID.SinglePlayer)
				return true;
			if (Main.netMode == NetmodeID.Server)
				return Main.dedServ ? false : AiMutation.CanEdit(0);
			return false;
		}

		private void RefreshDetail()
		{
			if (!hasSelection)
			{
				detail.SetText(results.Count == 0
					? Loc.T("EditNoMatch")
					: Loc.T("EditSelectPrompt"));
				SetSettingButtons(CreatureCategory.None);
				return;
			}
			CatalogEntry e = default;
			bool found = false;
			for (int i = 0; i < CreatureCatalog.Count; i++)
			{
				if (CreatureCatalog.EntryAt(i).Type == selectedType)
				{
					e = CreatureCatalog.EntryAt(i);
					found = true;
					break;
				}
			}
			if (!found)
				return;
			string source = AiPolicy.TypeSetToVanilla(e.Type)
				? " " + Loc.T("EditVanillaNote")
				: "";
			// Read-only guests see why up front (#97): only the
			// host can edit, and a remote client's Apply would
			// be denied by the server.
			string readOnly = CanEditHere()
				? ""
				: " " + Loc.T("EditReadOnly");
			detail.SetText(e.DisplayName + " (" + e.InternalName + ")" +
				(e.ModName.Length > 0 ? " from " + e.ModName : " (vanilla)") +
				"\nNow: " + EffectiveSummary(e) + "   Scope: " + scope +
				source + readOnly);
			scopeButton.SetText(scope == AiScope.Session ? "Session" : "World");
			SetSettingButtons(e.Category);
		}

		private void SetSettingButtons(CreatureCategory category)
		{
			string[] labels;
			if ((category & CreatureCategory.Town) != 0)
				labels = new[] { "Inherit", "Vanilla", "Shelter", "Full", "" };
			else if ((category & CreatureCategory.Critter) != 0)
				labels = new[] { "Inherit", "Vanilla", "Warn", "Full", "" };
			else
				labels = new[] { "Inherit", "Vanilla", "Instinct", "Cunning", "Tact." };
			for (int i = 0; i < settingButtons.Length; i++)
				settingButtons[i].SetText(labels[i]);
		}

		private void ApplyPending()
		{
			if (!hasSelection)
				return;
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
				// The authority's edit revision, not the local
				// cache revision (#97): on a client the two
				// diverge after every mirrored delta.
				ExpectedRevision = AiMutationSystem.ExpectedRevisionForNextEdit()
			};
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				// Fires OnMutationOutcome synchronously.
				AiMutationSystem.SendApply(request);
			}
			else if (Main.netMode == NetmodeID.MultiplayerClient)
			{
				AiMutationSystem.SendApply(request);
				SetStatus(Loc.T("EditApplySent"));
			}
			else
			{
				// Server-side panel (listen host): same
				// authoritative path as single-player.
				MutationOutcome outcome = AiMutation.Apply(request,
					Main.myPlayer);
				ShowOutcome(outcome);
			}
			lastRevision = -1;
		}

		// CatalogUISystem.Load activates the state once;
		// subscribe exactly there and detach on unload, so
		// a mod reload cannot stack duplicate handlers.
		internal void AttachOutcomeHandler()
		{
			AiMutationSystem.OnOutcomeReceived -= OnMutationOutcome;
			AiMutationSystem.OnOutcomeReceived += OnMutationOutcome;
		}

		internal void DetachOutcomeHandler()
		{
			AiMutationSystem.OnOutcomeReceived -= OnMutationOutcome;
		}

		// Authoritative outcomes (#97): the editor shows what
		// the authority actually decided - applied, denied or
		// stale - including in single-player, where SendApply
		// and SendUndo fire the handler synchronously. Every
		// outcome forces a refresh so the panel stops showing
		// a value the authority did not commit.
		private void OnMutationOutcome(MutationOutcome outcome)
		{
			ShowOutcome(outcome);
			lastRevision = -1;
		}

		private void ShowOutcome(MutationOutcome outcome)
		{
			switch (outcome.Result)
			{
				case MutationResult.Applied:
					SetStatus(Loc.T("EditApplied"));
					break;
				case MutationResult.Denied:
					SetStatus(Loc.T("EditDenied"));
					break;
				case MutationResult.StaleRevision:
					SetStatus(Loc.T("EditStale"));
					break;
				default:
					SetStatus(Loc.T("EditInvalid"));
					break;
			}
		}

		private void PasteToSelection()
		{
			if (!hasSelection || !CatalogClipboard.Copied.Has)
			{
				SetStatus(Loc.T("EditNothingCopied"));
				return;
			}
			var skipped = new List<int>();
			AiChangeRequest[] batch = CatalogClipboard.BuildPaste(
				new[] { selectedType },
				new[] { CategoryOf(selectedType) },
				scope, AiMutationSystem.ExpectedRevisionForNextEdit(),
				skipped);
			if (batch == null)
			{
				SetStatus(skipped.Count > 0
					? Loc.T("EditPasteSkipped")
					: Loc.T("EditPasteNothing"));
				return;
			}
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				ShowOutcome(AiMutation.ApplyBatch(batch, Main.myPlayer));
			}
			else if (Main.netMode == NetmodeID.MultiplayerClient)
			{
				// Batch packets are a second protocol; remote
				// paste sends the single-type batch as one Apply
				// per kind only when it is a single change.
				if (batch.Length == 1)
				{
					AiMutationSystem.SendApply(batch[0]);
					SetStatus(Loc.T("EditPasteSent"));
				}
				else
					SetStatus(Loc.T("EditPasteMulti"));
			}
			else
			{
				ShowOutcome(AiMutation.ApplyBatch(batch, Main.myPlayer));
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
