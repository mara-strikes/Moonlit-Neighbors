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
		// Sparse numeric overrides (#114): field tabs plus
		// inherit/step/apply for the selected creature type.
		private readonly UITextPanel<string>[] numericFieldButtons =
			new UITextPanel<string>[AiNumeric.FieldCount];
		private UITextPanel<string> numericInheritButton;
		private UITextPanel<string> numericMinusButton;
		private UITextPanel<string> numericPlusButton;
		private UITextPanel<string> numericApplyButton;
		private UITextPanel<string> numericBatchButton;
		private UIText numericDetail;
		private NumericField numericField = NumericField.HungerRate;
		private float? pendingNumeric;
		// Pending sparse set (#115): every field the user has
		// stepped or cleared for the selected creature type,
		// keyed by field. The per-field Apply still sends one
		// field; the batch Apply sends the whole set
		// atomically. Cleared when the selection, scope or
		// field tab changes under it, so slot reuse owns no
		// stale pending state.
		private readonly float?[] pendingNumericSet =
			new float?[AiNumeric.FieldCount];
		private readonly bool[] pendingNumericSetHas =
			new bool[AiNumeric.FieldCount];
		// True after a numeric batch Apply from this panel,
		// so the shared Undo button knows which undo path
		// the last accepted action belongs to (#115).
		private bool lastUndoWasNumericBatch;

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
			panel.Height.Set(550f, 0f);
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
				ClearPendingNumericSet();
				LoadPendingNumeric();
				RefreshDetail();
			});
			applyButton = MakeButton(346f + 66f, "Apply", (evt, el) => ApplyPending());
			undoButton = MakeButton(12f, "Undo", (evt, el) =>
			{
				// Routes to the numeric batch undo when the last
				// accepted action was a numeric batch (#115);
				// otherwise the enum undo, unchanged.
				if (lastUndoWasNumericBatch)
					AiMutationSystem.SendNumericBatchUndo();
				else
					AiMutationSystem.SendUndo();
				SetStatus("Undo sent.");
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
				SetStatus("Copied this creature's behaviour settings.");
			});
			pasteButton = MakeButton(210f, "Paste", (evt, el) => PasteToSelection());
			// Numeric row (#114): sits above the status line.
			// Field tabs pick the field; Inherit clears only
			// that field at the selected scope.
			string[] fieldNames = {
				"Hunger", "Prey weight", "Home radius"
			};
			for (int i = 0; i < AiNumeric.FieldCount; i++)
			{
				int captured = i;
				var tab = new UITextPanel<string>(fieldNames[i], 0.8f);
				tab.Left.Set(12f + i * 100f, 0f);
				tab.Top.Set(486f, 0f);
				tab.Width.Set(96f, 0f);
				tab.Height.Set(26f, 0f);
				tab.OnLeftClick += (evt, el) =>
				{
					numericField = (NumericField)captured;
					LoadPendingNumeric();
				};
				panel.Append(tab);
				numericFieldButtons[i] = tab;
			}
			numericInheritButton = MakeButton(316f, "Inherit", (evt, el) =>
			{
				pendingNumeric = null;
				RecordPendingNumericSet(numericField, null);
				RefreshNumericDetail();
			});
			numericMinusButton = MakeButton(382f, "-", (evt, el) => StepPendingNumeric(-1));
			numericPlusButton = MakeButton(414f, "+", (evt, el) => StepPendingNumeric(1));
			numericApplyButton = MakeButton(446f, "Apply", (evt, el) => ApplyPendingNumeric());
			// Batch Apply (#115): sits beside the single-field
			// Apply and sends the whole pending set atomically.
			numericBatchButton = MakeButton(446f + 62f, "All", (evt, el) => ApplyPendingNumericBatch());
			numericBatchButton.Width.Set(34f, 0f);
			foreach (var b in new[] {
				numericInheritButton, numericMinusButton,
				numericPlusButton, numericApplyButton,
				numericBatchButton })
				b.Top.Set(486f, 0f);
			numericDetail = new UIText("", 0.8f);
			numericDetail.Left.Set(12f, 0f);
			numericDetail.Top.Set(516f, 0f);
			numericDetail.Width.Set(535f, 0f);
			panel.Append(numericDetail);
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
			ClearPendingNumericSet();
			LoadPendingNumeric();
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

		private void RefreshDetail()
		{
			if (!hasSelection)
			{
				detail.SetText(results.Count == 0
					? "No creatures match. Try clearing the search or filter."
					: "Select a creature to see and change its behaviour.");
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
				? " Set to Vanilla: it will not be recruited for raids or probes."
				: "";
			detail.SetText(e.DisplayName + " (" + e.InternalName + ")" +
				(e.ModName.Length > 0 ? " from " + e.ModName : " (vanilla)") +
				"\nNow: " + EffectiveSummary(e) + "   Scope: " + scope + source);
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
				ExpectedRevision = AiPolicy.Revision
			};
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				MutationResult result = AiMutation.Apply(request, Main.myPlayer);
				lastUndoWasNumericBatch = false;
				SetStatus("Apply: " + result);
			}
			else
			{
				AiMutationSystem.SendApply(request);
				SetStatus("Apply sent to the host.");
			}
			lastRevision = -1;
		}

		private void PasteToSelection()
		{
			if (!hasSelection || !CatalogClipboard.Copied.Has)
			{
				SetStatus("Nothing copied yet.");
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
					? "Paste skipped: different role."
					: "Nothing to paste for this creature.");
				return;
			}
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				MutationResult result = AiMutation.ApplyBatch(batch, Main.myPlayer);
				lastUndoWasNumericBatch = false;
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

		// ---- sparse numeric overrides (#114) ----
		// Per-type exception only: a tier or faction All default
		// lives in the server config, never here, so setting one
		// creature affects just that creature type. Clearing a
		// field stores nothing (Inherit), never a hidden 0.

		private void LoadPendingNumeric()
		{
			pendingNumeric = null;
			if (hasSelection)
			{
				int stagedField = (int)numericField;
				if (stagedField >= 0 &&
					stagedField < AiNumeric.FieldCount &&
					pendingNumericSetHas[stagedField])
					pendingNumeric = pendingNumericSet[stagedField];
				else
					pendingNumeric = AiNumeric.GetStored(selectedType,
						numericField, scope);
			}
			RefreshNumericDetail();
		}

		private void ClearPendingNumericSet()
		{
			for (int f = 0; f < AiNumeric.FieldCount; f++)
			{
				pendingNumericSet[f] = null;
				pendingNumericSetHas[f] = false;
			}
		}

		private void RecordPendingNumericSet(NumericField field,
			float? value)
		{
			int f = (int)field;
			if (f < 0 || f >= AiNumeric.FieldCount)
				return;
			pendingNumericSet[f] = value;
			pendingNumericSetHas[f] = true;
		}

		private void StepPendingNumeric(int direction)
		{
			float current = pendingNumeric ??
				AiNumeric.Resolve(selectedType, numericField).Value;
			float stepped = current +
				direction * AiNumeric.StepValue(numericField);
			pendingNumeric = AiNumeric.TryClamp(numericField,
				stepped, out float clamped) ? clamped : current;
			RecordPendingNumericSet(numericField, pendingNumeric);
			RefreshNumericDetail();
		}

		private void ApplyPendingNumeric()
		{
			if (!hasSelection)
				return;
			// Server owns the decision (#77 pattern): the
			// request travels only on an explicit Apply, and
			// the server revalidates type, field, bounds,
			// finiteness and revision before anything lands.
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				MutationResult result = AiNumeric.TryApply(selectedType,
					numericField, scope, pendingNumeric,
					AiPolicy.Revision, Main.myPlayer);
				lastUndoWasNumericBatch = false;
				SetStatus("Numeric: " + result);
			}
			else
			{
				AiMutationSystem.SendNumericApply(selectedType,
					numericField, scope, pendingNumeric,
					AiPolicy.Revision);
				SetStatus("Numeric sent to the host.");
			}
			lastRevision = -1;
			LoadPendingNumeric();
		}

		// Atomic batch apply (#115): every sparse edit the
		// user has staged for the selected type goes out as
		// one validated batch. The server owns the decision:
		// it revalidates type, fields, bounds, finiteness,
		// duplicates and revision, then publishes once or
		// rejects whole. Client-supplied type only; no
		// per-frame sends, only this explicit Apply.
		private void ApplyPendingNumericBatch()
		{
			if (!hasSelection)
				return;
			var staged = new List<NumericChange>();
			for (int f = 0; f < AiNumeric.FieldCount; f++)
			{
				if (!pendingNumericSetHas[f])
					continue;
				staged.Add(new NumericChange
				{
					Type = selectedType,
					Field = (NumericField)f,
					Scope = scope,
					Value = pendingNumericSet[f]
				});
			}
			if (staged.Count == 0)
			{
				SetStatus(Loc.T("NumericBatchNothing"));
				return;
			}
			NumericChange[] batch = staged.ToArray();
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				MutationResult result = AiNumeric.TryApplyBatch(
					batch, AiPolicy.Revision, Main.myPlayer);
				lastUndoWasNumericBatch =
					result == MutationResult.Applied;
				SetStatus(Loc.T("NumericBatchStatus",
					"" + result));
			}
			else
			{
				lastUndoWasNumericBatch = true;
				AiMutationSystem.SendNumericBatchApply(batch,
					AiPolicy.Revision);
				SetStatus(Loc.T("NumericBatchSent"));
			}
			lastRevision = -1;
			ClearPendingNumericSet();
			LoadPendingNumeric();
		}

		private void RefreshNumericDetail()
		{
			if (numericDetail == null)
				return;
			string fieldLabel = numericField switch
			{
				NumericField.HungerRate => "Hunger rate",
				NumericField.PreyPreferenceWeight => "Prey weight",
				_ => "Home radius"
			};
			string unit = numericField switch
			{
				NumericField.HungerRate => " pts/s",
				NumericField.PreyPreferenceWeight => "",
				_ => " tiles"
			};
			EffectiveNumeric effective = hasSelection
				? AiNumeric.Resolve(selectedType, numericField)
				: new EffectiveNumeric();
			float? stored = pendingNumeric;
			string pendingText = stored.HasValue
				? stored.Value.ToString("0.00") + unit
				: Loc.T("NumericBatchInherit");
			int stagedCount = 0;
			for (int f = 0; f < AiNumeric.FieldCount; f++)
				if (pendingNumericSetHas[f])
					stagedCount++;
			numericDetail.SetText(hasSelection
				? fieldLabel + ": " + pendingText +
					" (now " + effective.Value.ToString("0.00") +
					unit + ")" +
					(stagedCount > 0
						? "  " + Loc.T("NumericBatchStaged",
							stagedCount)
						: "")
				: Loc.T("NumericBatchSelect"));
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
