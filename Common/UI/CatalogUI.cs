using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Ledger;
using MoonlitNeighbors.Common.NPCs;
using MoonlitNeighbors.Common.Systems;
using Terraria;
using Terraria.GameContent.UI.Elements;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Config;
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
		// Live tuning trial (#106): one session rule on a
		// 60-second simulation-tick countdown, with its own
		// discreet bar so Keep/Revert stay reachable while
		// the catalog panel is closed and the encounter is
		// running. Nothing here polls while no trial is
		// active: UpdateUI and the draw layer test the one
		// Active flag and otherwise do nothing.
		private readonly LiveTrial trial = new LiveTrial();
		private UserInterface trialInterface;
		private TrialBarState trialBar;
		private uint lastTrialTick;
		private string trialName = "";
		// Escape is edge-triggered (#150): fed every frame so
		// one press is consumed once -- first press leaves
		// text entry, holding does nothing, second closes.
		private readonly CatalogSearchInput.EscapeGate escapeGate =
			new CatalogSearchInput.EscapeGate();

		public static CatalogUISystem Instance =>
			ModContent.GetInstance<CatalogUISystem>();

		public override void Load()
		{
			if (Main.dedServ)
				return;
			userInterface = new UserInterface();
			state = new CatalogUIState();
			state.Activate();
			trialInterface = new UserInterface();
			trialBar = new TrialBarState();
			trialBar.Activate();
			trialInterface.SetState(trialBar);
		}

		public override void Unload()
		{
			// Restore input ownership before dropping state.
			state?.BlurSearch();
			Terraria.GameInput.PlayerInput.WritingText = false;
			userInterface = null;
			state = null;
			trial.ClearWorldBoundary();
			trialInterface = null;
			trialBar = null;
			open = false;
		}

		public override void OnWorldUnload()
		{
			if (open)
			{
				userInterface.SetState(null);
				open = false;
			}
			// World-exit reset: catalog state is intentionally cleared on world unload
			// A trial never survives a world boundary and
			// is never revived by a reload (#106): the
			// session layer it wrote is cleared with the
			// world, so no revert is owed here.
			trial.ClearWorldBoundary();
			state?.ResetWorldBoundary();
			Terraria.GameInput.PlayerInput.WritingText = false;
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
			// A preview from a previous open is stale (#103):
			// the first Paste after reopening previews again
			// instead of applying the old confirmation.
			state.CancelPendingPaste();
			state.BlurSearch();
			state.Refresh(true);
			// First open after a world boundary (or load):
			// role status is judged now, in the new world,
			// not at unload in the old one (#152).
			state.ConsumeWorldBoundaryNotice();
			userInterface.SetState(state);
			open = true;
		}

		public void OpenForType(int type)
		{
			Open();
			state?.FocusInspect(type);
		}

		// Inspected live instance (#172): carry a traits
		// snapshot so the detail can say live instance, not
		// type preview, without holding the NPC slot.
		public void OpenForType(int type, EnemyTraits liveTraits,
			int liveAiStyle)
		{
			Open();
			state?.FocusInspect(type, liveTraits, liveAiStyle);
		}

		public void Close()
		{
			// Blur first: a closed panel must not keep owning
			// text entry (or reopen still focused). Closing
			// (including Escape) also cancels any paste
			// preview (#103): no confirmation survives it.
			state?.CancelPendingPaste();
			state?.BlurSearch();
			Terraria.GameInput.PlayerInput.WritingText = false;
			userInterface?.SetState(null);
			open = false;
		}

		public override void UpdateUI(GameTime gameTime)
		{
			if (Main.netMode == NetmodeID.Server)
				return;
			if (trial.Active)
			{
				TickTrial();
				trialInterface?.Update(gameTime);
			}
			bool wasOpen = open;
			bool searchFocused = CatalogSearchInput.OwnsTextEntry(
				open, state != null && state.SearchFocused);
			// Feed Escape every frame, open or closed, so a
			// held key is one press, never a cascade (#150).
			var escape = escapeGate.Frame(
				Keyboard.GetState().IsKeyDown(Keys.Escape),
				searchFocused);
			if (escape ==
				CatalogSearchInput.EscapeAction.LeaveTextEntry)
				state?.BlurSearch();
			// While search owns text entry every keystroke is
			// text, including rebound browser/inspect keys.
			if (CatalogSearchInput.ShortcutsAllowed(searchFocused) &&
				MoonlitNeighbors.BrowserKeybind != null &&
				MoonlitNeighbors.BrowserKeybind.JustPressed)
				Toggle();
			if (CatalogSearchInput.ShortcutsAllowed(searchFocused) &&
				MoonlitNeighbors.InspectKeybind != null &&
				MoonlitNeighbors.InspectKeybind.JustPressed)
				InspectAtCursor();
			if (open)
			{
				state?.PollAck();
				userInterface.Update(gameTime);
				// The panel is modal: while it is open the game
				// does not also swing weapons at the same clicks.
				if (Main.LocalPlayer != null)
					Main.LocalPlayer.mouseInterface = true;
				if (wasOpen && escape ==
					CatalogSearchInput.EscapeAction.ClosePanel)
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
			// Dead players open Recent instead (#79): the
			// cursor scan must not become ghost scouting
			// that names creatures the corpse cannot see.
			if (Main.LocalPlayer == null || Main.LocalPlayer.dead ||
				Main.LocalPlayer.ghost)
				return;
			Vector2 mouse = Main.MouseWorld;
			NPC best = null;
			float bestSq = float.MaxValue;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (npc == null ||
					!InspectPreview.IsInspectable(npc.active, npc.hide,
						npc.alpha,
						npc.Hitbox.Contains((int)mouse.X, (int)mouse.Y)))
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
			// Variant identity (#99): a negative vanilla
			// variant records/opens as its netID, matching
			// its catalog row, not the shared base type.
			int identity = CreatureCatalog.LiveIdentity(
				best.type, best.netID);
			RecentCreatures.Record(identity, true, (int)Main.GameUpdateCount);
			OpenForType(identity, TraitClassifier.Classify(best),
				best.aiStyle);
		}

		public bool TrialActive => trial.Active;

		public int TrialSecondsRemaining =>
			trial.SecondsRemaining;

		// Start the one trial (#106). The panel has already
		// applied the trial setting at session scope through
		// AiMutation; this only arms the countdown and the
		// bar. False when a trial is already running.
		public bool StartTrial(int type, AiRuleKind kind,
			int priorSetting, int trialSetting, string name)
		{
			if (!trial.TryStart(type, (int)kind, priorSetting,
					trialSetting))
				return false;
			trialName = name;
			lastTrialTick = (uint)Main.GameUpdateCount;
			trialBar?.SetCountdown(name,
				InspectPreview.SettingLabel(kind, trialSetting),
				trial.SecondsRemaining);
			return true;
		}

		// Keep for session: the rule stays exactly as tried,
		// only the countdown ends.
		public void KeepTrial()
		{
			if (!trial.Active)
				return;
			string name = trialName;
			bool kept = trial.Keep(CurrentTrialSetting());
			Main.NewText(kept
				? "Trial kept for this session: " + name + "."
				: "Trial ended: " + name +
					" was changed after the trial started.");
		}

		// Revert now, but only while the trial still owns
		// the rule: a superseding edit is never erased.
		public void RevertTrial()
		{
			if (!trial.Active)
				return;
			string name = trialName;
			int type = trial.Type;
			var kind = (AiRuleKind)trial.Kind;
			int prior = trial.PriorSetting;
			if (!trial.Revert(CurrentTrialSetting(), () => ApplyTrialRevert(type, kind, prior)))
			{
				Main.NewText(trial.Active
					? "Could not restore " + name + ". Keep the current rule or free a rule slot and retry Revert."
					: "Trial ended: " + name + " was changed after the trial started.");
				return;
			}
			Main.NewText("Trial reverted: " + name + " back to " +
				InspectPreview.SettingLabel(kind, prior) + ".");
		}

		// An explicit panel edit supersedes the trial only
		// when it touches the trial's own type/kind at
		// session scope; anything else is unrelated and
		// leaves the countdown running.
		public void NoteTrialEdit(int type, AiRuleKind kind,
			AiScope scope) =>
			trial.NoteEdit(type, (int)kind,
				scope == AiScope.Session);

		private int CurrentTrialSetting() =>
			AiMutation.CurrentSetting(trial.Type,
				(AiRuleKind)trial.Kind, AiScope.Session);

		private void TickTrial()
		{
			uint now = (uint)Main.GameUpdateCount;
			// Simulation ticks only: GameUpdateCount does
			// not advance while the game is paused, so a
			// paused minute consumes no trial time. Death
			// and saving are not inputs at all -- the
			// countdown simply runs on simulation ticks.
			int delta = unchecked((int)(now - lastTrialTick));
			lastTrialTick = now;
			string name = trialName;
			var kind = (AiRuleKind)trial.Kind;
			LiveTrial.TickResult result =
				trial.Tick(delta, CurrentTrialSetting());
			if (result == LiveTrial.TickResult.ExpiredRevert)
			{
				RevertTrial();
			}
			else if (result == LiveTrial.TickResult.Superseded)
			{
				Main.NewText("Trial ended: " + name +
					" was changed after the trial started.");
			}
			else if (result == LiveTrial.TickResult.Running)
			{
				// Redraw the seconds only when the displayed
				// second actually changes.
				trialBar?.SetCountdown(name,
					InspectPreview.SettingLabel(kind,
						trial.TrialSetting),
					trial.SecondsRemaining);
			}
		}

		// The revert goes through the same validated
		// mutation path as every other edit, at session
		// scope only: a trial never writes the world layer,
		// which stays opt-in through the scope selector.
		private bool ApplyTrialRevert(int type, AiRuleKind kind,
			int priorSetting)
		{
			MutationResult result = AiMutation.Apply(new AiChangeRequest
			{
				Type = type,
				Kind = kind,
				Scope = AiScope.Session,
				Setting = priorSetting,
				ExpectedRevision = AiPolicy.Revision
			}, Main.myPlayer);
			if (open)
				state?.Refresh(true);
			return result == MutationResult.Applied;
		}

		public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
		{
			int index = layers.FindIndex(l =>
				l.Name.Equals("Vanilla: Mouse Text"));
			if (index < 0)
				return;
			layers.Insert(index, new LegacyGameInterfaceLayer(
				"MoonlitNeighbors: Live Trial",
				() =>
				{
					if (trial.Active)
						trialInterface.Draw(Main.spriteBatch,
							new GameTime());
					return true;
				},
				InterfaceScaleType.UI));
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
		private UITextPanel<string> modButton;
		private UIText status;
		private UIText detail;
		private readonly UITextPanel<string>[] filterButtons =
			new UITextPanel<string>[6];
		private readonly RowElement[] rows = new RowElement[VisibleRows];
		private readonly UITextPanel<string>[] settingButtons =
			new UITextPanel<string>[5];
		private UITextPanel<string> scopeButton;
		private UITextPanel<string> applyButton;
		private UITextPanel<string> tryButton;
		private UITextPanel<string> undoButton;
		private UITextPanel<string> resetButton;
		private UITextPanel<string> copyButton;
		private UITextPanel<string> pasteButton;
		private UITextPanel<string> markButton;
		private UITextPanel<string> addSetButton;
		private UITextPanel<string> nameSetButton;
		private UITextPanel<string> saveSetButton;
		private UITextPanel<string> nextSetButton;
		private UITextPanel<string> useSetButton;
		private UITextPanel<string> deleteSetButton;
		private UITextPanel<string> clearSetButton;

		private string query = "";
		public bool SearchFocused { get; private set; }

		// Take text-entry ownership (#150). clrInput drops
		// keystrokes pressed before the click so they are not
		// captured as the first search characters.
		public void FocusSearch()
		{
			editingSetName = false;
			if (SearchFocused)
				return;
			SearchFocused = true;
			Main.clrInput();
		}

		// The set-name field (#178) shares the search
		// field's text-entry ownership: one focused field
		// at a time, same Escape/blur/shortcut rules.
		public void FocusSetName()
		{
			bool wasFocused = SearchFocused;
			editingSetName = true;
			SearchFocused = true;
			if (!wasFocused)
				Main.clrInput();
			SetStatus("Type a name for the tweak set, "
				+ "then Enter and Save.");
		}

		// Hand input ownership back (blur, close, unload).
		public void BlurSearch()
		{
			SearchFocused = false;
			editingSetName = false;
			Terraria.GameInput.PlayerInput.WritingText = false;
		}
		private CreatureCategory filterCategory = CreatureCategory.None;
		private bool filterRecent;
		private bool filterChanged;
		// Source-mod filter (#78): null = all sources,
		// "" = vanilla only, otherwise one mod.
		private string filterMod;
		private string lastFilterMod;
		private bool lastFilterModSet;
		private int scroll;
		private int selectedType;
		// Inspected live-instance snapshot (#172); liveType
		// -1 means the detail is a type preview.
		private int liveType = -1;
		private EnemyTraits liveTraits;
		private int liveAiStyle;
		private int selectedEntryIndex = -1;
		private bool hasSelection;
		private AiScope scope = AiScope.Session; // session is the safe default (#79)
		private int pendingSetting;
		// Policy revision at the last deliberate setting
		// click (#100); -1 = no edit armed. Apply/Try stay
		// disabled until this matches the live revision
		// and pending differs from the scope's explicit rule.
		private int editRevision = -1;
		// Built paste awaiting confirm (#103): the first Paste
		// press only previews it, the second press applies it.
		// Any selection, scope or copy change drops it.
		private AiChangeRequest[] pendingPaste;
		// Explicitly marked paste targets (#80): bounded,
		// marked one at a time, and untouched by search or
		// filter changes. Empty means one-to-one paste to
		// the selected creature, as before.
		private readonly CatalogClipboard.PasteSelection pasteSelection =
			new CatalogClipboard.PasteSelection();
		private int selectionVersion;
		// Named tweak sets (#178): the draft being built
		// entry by entry, its name, the saved set chosen
		// with Next, and a previewed apply awaiting its
		// confirming second press. Draft and name are
		// personal, not world state: they survive a world
		// boundary so a set can be built in one world and
		// saved or used in the next. Saved sets themselves
		// live in the client config (TweakSetStore).
		private TweakSet draftSet = new TweakSet("draft");
		private string setName = "";
		private bool editingSetName;
		private int savedSetIndex = -1;
		private TweakSet.Plan pendingSetPlan;
		private int lastRowSelectionVersion = -1;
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
		private bool lastDetailEmpty;
		private int lastIndexRevision = -1;
		private string lastSearchQuery;
		private bool lastSearchFocused;
		private bool searchTextBound;
		// Setting-button labels last bound (#102): the
		// static label sets only change with category or
		// protected/limited state, so RefreshDetail does
		// not rewrite them on every detail rebuild.
		private CreatureCategory lastSettingCategory;
		private bool lastSettingBlocked;
		private bool settingButtonsBound;
		private int lastSettingPending = -1;
		private bool lastSettingCanApply;
		// Guest read-only notice owed on the first open
		// after load / a world boundary (#152). Deferred
		// because netMode at unload still describes the
		// world being left: showing it there would carry
		// the old role's status into the next world, and
		// the reset's status clear wiped it anyway.
		// Same-world reopen never re-arms it, so a status
		// verdict survives deliberate reopen as before.
		private bool editAccessNoticePending = true;
		// Host acknowledgement tracking (#79): the operation
		// awaiting an ack, and the last ack serial consumed,
		// so "sent" is replaced by the host's actual verdict.
		private string lastSentOperation = "Apply";
		private AiRuleKind lastSentKind = AiRuleKind.Hostile;
		private int lastAckSerial;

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
			filterMod = null;
			lastFilterModSet = false;
			scroll = 0;
			selectedType = 0;
			selectedEntryIndex = -1;
			hasSelection = false;
			liveType = -1;
			// The inspected live-instance snapshot is world
			// state too: drop it, not just its type gate, so
			// nothing from the previous world is retained.
			liveTraits = default;
			liveAiStyle = 0;
			scope = AiScope.Session;
			pendingSetting = 0;
			editRevision = -1;
			pasteSelection.Clear();
			selectionVersion++;
			editingSetName = false;
			ClearPendingPaste();
			lastRevision = -1;
			lastQuery = null;
			lastRecentRevision = -1;
			results.Clear();
			lastSentOperation = "Apply";
			lastSentKind = AiRuleKind.Hostile;
			// Sync to the current ack serial so an ack from
			// the previous world (or previous server role)
			// is never replayed as this world's verdict.
			lastAckSerial = AiMutationSystem.AckSerial;
			editAccessNoticePending = true;
			previousKeys = new KeyboardState();
			// Render caches describe the previous world's
			// rows/detail/search text. Invalidate them so
			// the first refresh in the new world cannot
			// skip repainting stale selection or detail,
			// even if it is not a forced refresh.
			lastFilterMod = null;
			lastRowScroll = -1;
			lastRowSelected = -1;
			lastRowRevision = -1;
			lastRowQuery = null;
			lastRowSelectionVersion = -1;
			lastDetailSelected = -1;
			lastDetailRevision = -1;
			lastDetailScope = AiScope.Session;
			lastDetailEmpty = false;
			lastIndexRevision = -1;
			lastSearchQuery = null;
			lastSearchFocused = false;
			searchTextBound = false;
			settingButtonsBound = false;
			foreach (RowElement row in rows)
			{
				if (row == null)
					continue;
				row.Selected = false;
				row.SetEntry(-1, "");
			}
			searchBox?.SetText("Search: ");
			modButton?.SetText("Mod: All");
			status?.SetText("");
			detail?.SetText("Select a creature to see and change its behaviour.");
			scopeButton?.SetText("Session");
			SetSettingButtons(CreatureCategory.None, null, 0);
		}

		// Cancel a previewed paste without writing (#103);
		// called on close/reopen so a stale confirmation
		// can never be the first Paste after reopening.
		public void CancelPendingPaste() => ClearPendingPaste();

		private void ClearPendingPaste()
		{
			pendingPaste = null;
			pendingPreview = "";
			if (pasteButton != null)
				pasteButton.SetText("Paste");
			ClearPendingSetPlan();
		}

		// Cancel a previewed tweak-set apply (#178)
		// without writing; selection, scope, close and
		// world-boundary changes all drop it, exactly as
		// they drop a paste preview.
		private void ClearPendingSetPlan()
		{
			if (pendingSetPlan == null)
				return;
			pendingSetPlan = null;
			pendingPreview = "";
			if (useSetButton != null)
				useSetButton.SetText("Use set");
		}

		public override void OnInitialize()
		{
			panel = new UIPanel();
			panel.Width.Set(560f, 0f);
			panel.Height.Set(540f, 0f);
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
			searchBox.Width.Set(382f, 0f);
			searchBox.Height.Set(30f, 0f);
			searchBox.OnLeftClick += (evt, el) => FocusSearch();
			panel.Append(searchBox);

			// Source-mod cycle (#78): All -> Vanilla -> each
			// loaded mod -> All. The list comes from the
			// built index, so an unloaded mod drops out on
			// the next content rebuild.
			modButton = new UITextPanel<string>("Mod: All", 0.8f);
			modButton.Left.Set(402f, 0f);
			modButton.Top.Set(38f, 0f);
			modButton.Width.Set(140f, 0f);
			modButton.Height.Set(30f, 0f);
			modButton.OnLeftClick += (evt, el) => CycleModFilter();
			panel.Append(modButton);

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
				row.Top.Set(106f + i * 20f, 0f);
				row.Width.Set(530f, 0f);
				row.Height.Set(20f, 0f);
				row.OnLeftClick += (evt, el) =>
				{
					BlurSearch();
					if (row.EntryIndex >= 0)
						SelectEntry(row.EntryIndex);
				};
				panel.Append(row);
				rows[i] = row;
			}

			detail = new UIText("", 0.85f);
			detail.Left.Set(12f, 0f);
			detail.Top.Set(350f, 0f);
			detail.Width.Set(530f, 0f);
			detail.Height.Set(66f, 0f);
			panel.Append(detail);

			for (int i = 0; i < settingButtons.Length; i++)
			{
				int captured = i;
				var button = new UITextPanel<string>("", 0.8f);
				button.Left.Set(12f + i * 66f, 0f);
				button.Top.Set(420f, 0f);
				button.Width.Set(62f, 0f);
				button.Height.Set(26f, 0f);
				button.OnLeftClick += (evt, el) =>
				{
					BlurSearch();
					EditSetting(captured);
					// Show old -> new before Apply (#79): the
					// setting click is action two of three, and
					// its effect must be visible before action
					// three confirms it.
					RefreshDetail();
				};
				panel.Append(button);
				settingButtons[i] = button;
			}

			scopeButton = MakeButton(346f, "Scope: Session", (evt, el) =>
			{
				scope = scope == AiScope.Session ? AiScope.World : AiScope.Session;
				editRevision = -1;
				ClearPendingPaste();
				// A pending choice made for one scope never
				// carries into the other: switching to World
				// starts from World's own rule, so a Session
				// experiment cannot become a saved world edit
				// by one stray click (#79).
				if (hasSelection)
					pendingSetting = CurrentScopeSetting(selectedType);
				RefreshDetail();
			});
			applyButton = MakeButton(346f + 66f, "Apply", (evt, el) => ApplyPending());
			// Try for 60 seconds (#106), beside Apply: the
			// same pending choice, applied at session scope
			// only and reverted on expiry unless kept.
			tryButton = MakeButton(346f + 132f, "Try 60s",
				(evt, el) => TryPending());
			undoButton = MakeButton(12f, "Undo", (evt, el) =>
			{
				// Same verdict line in single-player,
				// host-and-play and as a guest (#97): local
				// authorities get it now, guests when the
				// host's ack lands (PollAck).
				lastSentOperation = "Undo";
				MutationResult? local = AiMutationSystem.SendUndo();
				SetStatus(local.HasValue
					? InspectPreview.AckLine("Undo", local.Value)
					: "Undo sent; waiting for host acknowledgement...");
				lastRevision = -1;
			});
			resetButton = MakeButton(78f, "Reset", (evt, el) =>
			{
				pendingSetting = 0;
				editRevision = AiPolicy.Revision;
				RefreshDetail();
				ApplyPending("Reset");
			});
			copyButton = MakeButton(144f, "Copy", (evt, el) =>
			{
				if (!hasSelection)
					return;
				bool copied = CatalogClipboard.CopyFrom(
					selectedType, CategoryOf(selectedType));
				ClearPendingPaste();
				// Empty copy is disabled, not a silent clear
				// (#103): name the source and its layer, or
				// say there is nothing explicit to copy.
				SetStatus(copied
					? "Copied " + CatalogClipboard.DescribeCopy(
						NameOf(selectedType)) + "."
					: "Nothing explicit to copy from "
						+ NameOf(selectedType)
						+ "; Reset is how a rule is cleared.");
			});
			pasteButton = MakeButton(210f, "Paste", (evt, el) => PasteToSelection());
			markButton = MakeButton(276f, "Mark", (evt, el) => ToggleMark());
			// Action row sits under the setting row.
			foreach (var b in new[] { undoButton, resetButton, copyButton, pasteButton, markButton })
				b.Top.Set(452f, 0f);
			scopeButton.Top.Set(452f, 0f);
			applyButton.Top.Set(452f, 0f);
			tryButton.Top.Set(452f, 0f);

			// Named tweak-set row (#178): Add the selected
			// creature's explicit setting to a draft, Name
			// and Save it to the client profile, then Next
			// through saved sets and Use one (preview, then
			// confirm) in any world. Del removes the chosen
			// saved set; Clear empties the draft.
			addSetButton = MakeButton(12f, "Add",
				(evt, el) => AddToDraftSet());
			nameSetButton = MakeButton(78f, "Name",
				(evt, el) => FocusSetName());
			saveSetButton = MakeButton(144f, "Save",
				(evt, el) => SaveDraftSet());
			nextSetButton = MakeButton(210f, "Next",
				(evt, el) => CycleSavedSet());
			useSetButton = MakeButton(276f, "Use set",
				(evt, el) => UseSavedSet());
			deleteSetButton = MakeButton(342f, "Del",
				(evt, el) => DeleteSavedSet());
			clearSetButton = MakeButton(408f, "Clear",
				(evt, el) => ClearDraftSet());
			foreach (var b in new[] { addSetButton, nameSetButton,
				saveSetButton, nextSetButton, useSetButton,
				deleteSetButton, clearSetButton })
				b.Top.Set(484f, 0f);

			status = new UIText("", 0.8f);
			status.Left.Set(12f, 0f);
			status.Top.Set(514f, 0f);
			panel.Append(status);
		}

		private UITextPanel<string> MakeButton(float left, string text,
			MouseEvent handler)
		{
			// Any other control takes the click: search blurs.
			MouseEvent inner = handler;
			handler = (evt, el) => { BlurSearch(); inner(evt, el); };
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
			BlurSearch();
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

		private void CycleModFilter()
		{
			BlurSearch();
			string[] mods = CreatureCatalog.SourceMods;
			if (filterMod == null)
				filterMod = "";
			else if (filterMod == "")
				filterMod = mods.Length > 0 ? mods[0] : null;
			else
			{
				int at = Array.IndexOf(mods, filterMod);
				filterMod = at >= 0 && at + 1 < mods.Length
					? mods[at + 1] : null;
			}
			string label = filterMod == null ? "All"
				: filterMod == "" ? "Vanilla" : filterMod;
			if (label.Length > 14)
				label = label.Substring(0, 13) + "..";
			modButton?.SetText("Mod: " + label);
			scroll = 0;
			lastRevision = -1;
		}

		public void Refresh(bool force)
		{
			if (!CreatureCatalog.IsBuilt)
				return;
			// Content/language rebuild check (#102): two
			// field compares inside EnsureIndex; a rebuild
			// bumps IndexRevision, which is what rebinds
			// rows/detail below. Idle frames rebuild
			// nothing and allocate nothing here.
			CreatureCatalog.EnsureIndex();
			int indexRevision = CreatureCatalog.IndexRevision;
			if (indexRevision != lastIndexRevision &&
				hasSelection &&
				CreatureCatalog.TryEntryIndex(selectedType,
					out int reindexed))
				selectedEntryIndex = reindexed;
			bool dirty = CatalogRefresh.NeedsFilter(force,
				lastRevision < 0, lastQuery, query,
				lastFilterModSet, lastFilterMod, filterMod,
				filterChanged, lastRevision,
				AiPolicy.Revision, filterRecent,
				lastRecentRevision, RecentCreatures.Revision,
				lastIndexRevision, indexRevision);
			if (dirty)
			{
				CreatureCatalog.Filter(query, filterCategory,
					filterChanged, filterRecent,
					filterRecent ? RecentCreatures.Types : null,
					filterMod, results);
				lastRevision = AiPolicy.Revision;
				lastQuery = query;
				lastFilterMod = filterMod;
				lastFilterModSet = true;
				lastRecentRevision = RecentCreatures.Revision;
			}
			scroll = CatalogRefresh.ClampScroll(scroll,
				results.Count, VisibleRows);

			int renderedSelected = hasSelection ? selectedType : -1;
			bool rowLabels = CatalogRefresh.NeedsRowLabels(
				force, dirty, lastRowScroll, scroll,
				lastRowRevision, AiPolicy.Revision,
				lastRowQuery, query,
				lastRowSelectionVersion, selectionVersion,
				lastIndexRevision, indexRevision);
			if (rowLabels)
			{
				for (int i = 0; i < VisibleRows; i++)
				{
					int resultIndex = scroll + i;
					if (resultIndex < results.Count)
					{
						int entryIndex = results[resultIndex];
						CatalogEntry e = CreatureCatalog.EntryAt(entryIndex);
						// Source always shown (#78): same-name
						// creatures from vanilla and mods, or
						// from two mods, stay distinguishable.
						rows[i].SetEntry(entryIndex,
							(pasteSelection.Contains(e.Type) ? "[x] " : "") +
							e.DisplayName + " (" +
							(e.ModName.Length > 0 ? e.ModName : "vanilla") + ")" +
							"  -  " + EffectiveSummary(e));
						rows[i].Selected = hasSelection && e.Type == selectedType;
					}
					else if (i == 0 && results.Count == 0)
					{
						rows[i].SetEntry(-1,
							"No creatures match - clear search or filters.");
						rows[i].Selected = false;
					}
					else
					{
						rows[i].SetEntry(-1, "");
						rows[i].Selected = false;
					}
				}
				lastRowScroll = scroll;
				lastRowRevision = AiPolicy.Revision;
				lastRowQuery = query;
				lastRowSelectionVersion = selectionVersion;
			}
			else if (lastRowSelected != renderedSelected)
			{
				// Selection-only change (#102): flip the
				// highlight flags on the recycled rows;
				// no label string is rebuilt.
				for (int i = 0; i < VisibleRows; i++)
				{
					int entryIndex = rows[i].EntryIndex;
					rows[i].Selected = hasSelection &&
						entryIndex >= 0 &&
						entryIndex < CreatureCatalog.Count &&
						CreatureCatalog.EntryAt(entryIndex).Type ==
							selectedType;
				}
			}
			lastRowSelected = renderedSelected;

			if (CatalogRefresh.NeedsSearchText(lastSearchQuery,
				lastSearchFocused, query, SearchFocused,
				searchTextBound))
			{
				lastSearchQuery = query;
				lastSearchFocused = SearchFocused;
				searchTextBound = true;
				searchBox.SetText("Search: " + query +
					(SearchFocused ? "|" : ""));
			}

			bool detailDirty = CatalogRefresh.NeedsDetail(
				force, lastDetailSelected, renderedSelected,
				lastDetailRevision, AiPolicy.Revision,
				(int)lastDetailScope, (int)scope, hasSelection,
				lastDetailEmpty, results.Count == 0,
				lastIndexRevision, indexRevision);
			if (detailDirty)
			{
				lastDetailSelected = renderedSelected;
				lastDetailRevision = AiPolicy.Revision;
				lastDetailScope = scope;
				lastDetailEmpty = results.Count == 0;
				RefreshDetail();
			}
			lastIndexRevision = indexRevision;
		}

		// Row summary from the one shared resolver (#100):
		// the old WinningHostile walk checked every type
		// rule before every All rule and ignored group
		// rules and safety clamps, so a world All=Vanilla
		// release still read as a server type rule's tier.
		private string EffectiveSummary(CatalogEntry e)
		{
			if ((e.Category & CreatureCategory.Town) != 0)
				return "Town: "
					+ FriendlyPolicy.EffectiveTownFor(e.PolicyType);
			if ((e.Category & CreatureCategory.Critter) != 0)
				return "Critter: "
					+ FriendlyPolicy.EffectiveCritterFor(e.PolicyType);
			if (e.Category == CreatureCategory.None)
				return "No AI controls";
			EffectivePolicy policy = e.ResolvePreview();
			return policy.Released ? "Vanilla" : policy.Tier.ToString();
		}

		private static bool IsBlocked(string restriction) =>
			restriction != null
				&& (restriction.StartsWith("Protected:",
						StringComparison.Ordinal)
					|| restriction.StartsWith("Limited:",
						StringComparison.Ordinal));

		// Deliberate setting click (#100): only a real,
		// editable choice arms Apply. Blank/blocked slots
		// and out-of-range indices change nothing.
		private void EditSetting(int setting)
		{
			if (!hasSelection
				|| !EntryOf(selectedType, out CatalogEntry entry)
				|| IsBlocked(ControlRestriction(entry))
				|| setting < 0
				|| setting >= InspectPreview.SettingCount(
					KindOf(selectedType)))
				return;
			pendingSetting = setting;
			editRevision = AiPolicy.Revision;
		}

		// O(1) through the type index (#102), never a
		// catalog scan: this runs inside RefreshDetail
		// and every edit path.
		private CreatureCategory CategoryOf(int type) =>
			CreatureCatalog.TryEntry(type, out CatalogEntry e)
				? e.Category : CreatureCategory.None;

		// Focused inspection (#79): every inspect starts at
		// the safe Session scope, whatever scope a previous
		// browse left selected, and drops any paste preview.
		// World remains one explicit toggle away.
		public void FocusInspect(int type)
		{
			scope = AiScope.Session;
			ClearPendingPaste();
			SelectType(type);
		}

		public void FocusInspect(int type, EnemyTraits traits,
			int aiStyle)
		{
			FocusInspect(type);
			liveType = type;
			liveTraits = traits;
			liveAiStyle = aiStyle;
			RefreshDetail();
		}

		// First open in a world: show the guest notice
		// only if this world's role earns it, exactly
		// once. Later same-world opens leave whatever
		// status the panel already carries untouched.
		public void ConsumeWorldBoundaryNotice()
		{
			if (!editAccessNoticePending)
				return;
			editAccessNoticePending = false;
			ShowEditAccessNotice();
		}

		// Read-only guests see why up front (#97), not only
		// after a denied edit: browsing stays open, editing
		// belongs to the host, and a sent edit still gets
		// the host's authoritative verdict via PollAck.
		private void ShowEditAccessNotice()
		{
			if (status != null &&
				Main.netMode == NetmodeID.MultiplayerClient)
				SetStatus("Read-only: only the host can edit " +
					"these settings. You can browse; edits " +
					"you send will be denied.");
		}

		// Consume a host ack for the last sent operation.
		public void PollAck()
		{
			if (AiMutationSystem.AckSerial == lastAckSerial)
				return;
			lastAckSerial = AiMutationSystem.AckSerial;
			string line = InspectPreview.AckLine(lastSentOperation,
				AiMutationSystem.LastAckResult);
			// A rejected edit reports the value actually in
			// force (#77), so review starts from the host's
			// current setting, not the stale panel copy.
			if (AiMutationSystem.LastAckResult != MutationResult.Applied &&
				AiMutationSystem.LastAckCurrentSetting >= 0)
				line += " Current: " + InspectPreview.SettingLabel(
					lastSentKind, AiMutationSystem.LastAckCurrentSetting) + ".";
			SetStatus(line);
			lastRevision = -1;
		}

		private AiRuleKind KindOf(int type)
		{
			CreatureCategory category = CategoryOf(type);
			return (category & CreatureCategory.Town) != 0
				? AiRuleKind.Town
				: (category & CreatureCategory.Critter) != 0
					? AiRuleKind.Critter
					: AiRuleKind.Hostile;
		}

		private int CurrentScopeSetting(int type) =>
			AiMutation.CurrentSetting(
				EntryOf(type, out CatalogEntry entry)
					? entry.PolicyType : type,
				KindOf(type), scope);

		public void SelectType(int type)
		{
			if (CreatureCatalog.TryEntryIndex(type,
				out int entryIndex))
				SelectEntry(entryIndex);
		}

		private string NameOf(int type) =>
			CreatureCatalog.TryEntry(type, out CatalogEntry e)
				? e.DisplayName : "";

		private void SelectEntry(int entryIndex)
		{
			liveType = -1;
			ClearPendingPaste();
			CatalogEntry e = CreatureCatalog.EntryAt(entryIndex);
			selectedType = e.Type;
			selectedEntryIndex = entryIndex;
			hasSelection = true;
			// Pending starts at the chosen scope's own rule,
			// not the effective winner: Apply with no setting
			// click is then a visible no-change, never a
			// silent pin of an inherited value (#79).
			pendingSetting = CurrentScopeSetting(e.Type);
			editRevision = -1;
			RefreshDetail();
		}

		// Click paths call RefreshDetail directly; sync
		// the Refresh-side cache so the next frame does
		// not rebuild the same detail a second time
		// (#102). The mismatch early-return below does
		// not sync: that detail was never rendered.
		private void SyncDetailCache()
		{
			lastDetailSelected = hasSelection ? selectedType : -1;
			lastDetailRevision = AiPolicy.Revision;
			lastDetailScope = scope;
			lastDetailEmpty = results.Count == 0;
		}

		private void RefreshDetail()
		{
			if (!hasSelection)
			{
				detail.SetText((results.Count == 0
					? "No creatures match. Try clearing the search or filter."
					: "Select a creature to see and change its behaviour.")
					+ "\n" + TweakSetSummary() + pendingPreview);
				SetSettingButtons(CreatureCategory.None, null, 0);
				SyncDetailCache();
				return;
			}
			if (selectedEntryIndex < 0 ||
				selectedEntryIndex >= CreatureCatalog.Count ||
				CreatureCatalog.EntryAt(selectedEntryIndex).Type != selectedType)
				return;
			CatalogEntry e = CreatureCatalog.EntryAt(selectedEntryIndex);
			AiRuleKind kind = KindOf(e.Type);
			int explicitSetting = CurrentScopeSetting(e.Type);
			// An external policy change disarms a pending edit
			// and reloads this scope's explicit rule (#100):
			// a stale pending choice never overwrites a rule
			// that landed while the panel was open.
			if (editRevision != AiPolicy.Revision)
			{
				editRevision = -1;
				pendingSetting = explicitSetting;
			}
			// Live snapshot only while it is the selected
			// type; otherwise the stored type preview (#100).
			// Neither path probes SetDefaults or touches the
			// live trait cache from the panel.
			bool live = liveType == e.Type;
			EnemyTraits traits = live ? liveTraits : e.PreviewTraits;
			int aiStyle = live ? liveAiStyle : e.PreviewAiStyle;
			string restriction = e.IsPolicyAlias
				? ControlRestriction(e)
				: ControlRestriction(traits);
			string reason = "";
			string effectiveLine;
			if (kind == AiRuleKind.Town)
			{
				TownSetting setting = FriendlyPolicy.EffectiveTownFor(
					e.PolicyType, out PolicyLayer layer,
					out PolicySourceKind sourceKind);
				effectiveLine = "Effective: Town " + setting
					+ "   Source: "
					+ InspectPreview.SourceLabel(layer, sourceKind);
			}
			else if (kind == AiRuleKind.Critter)
			{
				CritterSetting setting =
					FriendlyPolicy.EffectiveCritterFor(e.PolicyType,
						out PolicyLayer layer,
						out PolicySourceKind sourceKind);
				effectiveLine = "Effective: Critter " + setting
					+ "   Source: "
					+ InspectPreview.SourceLabel(layer, sourceKind);
			}
			else
			{
				EffectivePolicy policy = live
					? AiPolicy.Resolve(e.PolicyType, aiStyle, traits,
						Behaviour.NativeTierFor(aiStyle, traits),
						false, HostileSetting.Inherit)
					: e.ResolvePreview();
				effectiveLine =
					InspectPreview.EffectiveHostileLine(policy);
				reason = "\n" + CompatibilityReason.Describe(
					traits, policy, live).Line;
			}
			string cleanup = InspectPreview.RoleCleanupLine(kind,
				pendingSetting, AiPolicy.TypeSetToVanilla(e.PolicyType));
			// Siege door choice (#134): read-only server config
			// display. CatalogUI has no config persistence or
			// authority path, so this text never edits anything.
			var doorConfig = ModContent
				.GetInstance<MoonlitNeighborsServerConfig>();
			bool doorEnabled = doorConfig != null
				&& doorConfig.DoorChoiceEnabled;
			DoorChoiceSetting doorAll = doorConfig == null
				? DoorChoiceSetting.Inherit
				: doorConfig.DoorChoiceAll;
			DoorChoiceSetting doorPerType = DoorChoiceSetting.Inherit;
			if (doorConfig != null && doorConfig.DoorChoiceTypeRules != null)
				foreach (DoorChoiceTypeRule rule in doorConfig.DoorChoiceTypeRules)
					if (rule != null && rule.Npc != null &&
						!rule.Npc.IsUnloaded && rule.Npc.Type == e.Type)
					{
						doorPerType = rule.Setting;
						break;
					}
			DoorChoiceSetting doorEffective = doorConfig == null
				? DoorChoiceSetting.Inherit
				: doorConfig.DoorChoiceFor(e.Type);
			string doorLine = "\nDoor choice (read-only): enabled "
				+ (doorEnabled ? "On" : "Off") + ", all-types "
				+ doorAll + ", type rule " + doorPerType
				+ ", effective " + doorEffective;
			detail.SetText(e.DisplayName + " (" + e.InternalName + ")" +
				(e.ModName.Length > 0 ? " from " + e.ModName : " (vanilla)") +
				"\n" + (scope == AiScope.World ? "World" : "Session")
				+ (e.IsPolicyAlias
					? " shared base-type rule: "
					: " explicit rule: ")
				+ InspectPreview.SettingLabel(kind, explicitSetting)
				+ "   Scope: " + InspectPreview.ScopeLabel(scope) +
				(pasteSelection.Count > 0
					? "   Marked: " + pasteSelection.Count +
						"/" + CatalogClipboard.PasteSelection.MaxTargets
					: "") +
				// Hostile reason line below already carries
				// the live/preview label (#172).
				"\n" + (kind == AiRuleKind.Hostile ? ""
					: live ? "Inspected live instance (snapshot): "
					: "Type preview: ") + effectiveLine + reason +
				"\n" + InspectPreview.ChangeLine(kind, scope,
					explicitSetting, pendingSetting) +
				"\n" + InspectPreview.PermissionLine(
					Main.netMode == NetmodeID.SinglePlayer) +
				(cleanup.Length > 0 ? " " + cleanup : "") +
				"\n" + TweakSetSummary() +
				pendingPreview +
				(restriction == null ? "" : "\n" + restriction) +
				doorLine);
			scopeButton.SetText(scope == AiScope.Session ? "Session" : "World");
			SetSettingButtons(e.Category, restriction, explicitSetting);
			SyncDetailCache();
		}

		private string ControlRestriction(CatalogEntry entry)
		{
			// Negative variants share the base type's rule
			// (#100): editing the alias would write a rule
			// the runtime never resolves. Point at the base.
			if (entry.IsPolicyAlias)
			{
				string baseName = NameOf(entry.PolicyType);
				return "Protected: shared base-type rule. Edit "
					+ (baseName.Length > 0
						? baseName : "NPC " + entry.PolicyType)
					+ " instead.";
			}
			// Stored preview traits: no SetDefaults probe and
			// no live-cache priming from the panel (#100).
			return ControlRestriction(entry.PreviewTraits);
		}

		private string ControlRestriction(EnemyTraits traits)
		{
			if (traits.IsBoss)
				return "Protected: boss AI and stats are not controlled.";
			if (traits.IsTown)
				return "Supported: town shelter reactions only.";
			if (traits.IsCritter)
				return "Supported: critter warning reactions only.";
			if (traits.Handling == Handling.Exempt)
				return "Protected: exempt enemy; no steering or recruitment controls apply.";
			if (traits.Handling == Handling.AmbientOnly)
				return "Limited: unknown content may use safe weather-only behavior.";
			if (traits.Handling == Handling.MayFlee)
				return "Supported: movement, panic and injury controls may apply.";
			return "Supported: faction AI controls may apply.";
		}

		private void SetSettingButtons(CreatureCategory category,
			string restriction, int explicitSetting)
		{
			bool blocked = IsBlocked(restriction)
				|| category == CreatureCategory.None;
			bool canApply = InspectPreview.CanApplyPending(
				hasSelection, blocked, explicitSetting,
				pendingSetting, editRevision, AiPolicy.Revision);
			// Apply/Try arm only on a deliberate edit (#100);
			// update every call, outside the label cache.
			if (applyButton != null)
			{
				applyButton.IgnoresMouseInteraction = !canApply;
				applyButton.BackgroundColor = canApply
					? new Color(70, 90, 140, 220)
					: new Color(30, 34, 48, 180);
			}
			if (tryButton != null)
			{
				tryButton.IgnoresMouseInteraction = !canApply;
				tryButton.BackgroundColor = canApply
					? new Color(70, 90, 140, 220)
					: new Color(30, 34, 48, 180);
			}
			// Static label sets (#102): rewrite only when
			// category/blocked/pending/arm state changes.
			// Never cache a bind against uninitialized
			// (null) buttons, or the first real panel
			// would keep its blank labels.
			if (settingButtonsBound &&
				lastSettingCategory == category &&
				lastSettingBlocked == blocked &&
				lastSettingPending == pendingSetting &&
				lastSettingCanApply == canApply)
				return;
			if (settingButtons[0] != null)
			{
				settingButtonsBound = true;
				lastSettingCategory = category;
				lastSettingBlocked = blocked;
				lastSettingPending = pendingSetting;
				lastSettingCanApply = canApply;
			}
			string[] labels;
			if ((category & CreatureCategory.Town) != 0)
				labels = TownSettingLabels;
			else if ((category & CreatureCategory.Critter) != 0)
				labels = CritterSettingLabels;
			else
				labels = HostileSettingLabels;
			for (int i = 0; i < settingButtons.Length; i++)
			{
				var button = settingButtons[i];
				if (button == null)
					continue;
				// No active blank fifth choice (#100), and
				// no setting buttons at all when blocked:
				// remove from the panel, not just blank text.
				if (blocked || i >= labels.Length)
				{
					button.Remove();
					continue;
				}
				if (button.Parent == null)
					panel.Append(button);
				button.SetText(labels[i]);
				button.BackgroundColor = i == pendingSetting
					? new Color(70, 90, 140, 220)
					: new Color(30, 34, 48, 180);
			}
		}

		private void ApplyPending(string operation = "Apply")
		{
			if (!hasSelection)
				return;
			int policyType = selectedType;
			if (CreatureCatalog.TryEntry(selectedType,
				out CatalogEntry entry))
			{
				policyType = entry.PolicyType;
				string restriction = ControlRestriction(entry);
				if (restriction != null &&
					(restriction.StartsWith("Protected:", StringComparison.Ordinal) ||
					 restriction.StartsWith("Limited:", StringComparison.Ordinal)))
				{
					SetStatus(restriction);
					return;
				}
			}
			AiRuleKind kind = KindOf(selectedType);
			// Disabled until a deliberate edit (#100); Reset
			// is its own deliberate click, armed above.
			bool armed = operation == "Reset"
				? editRevision == AiPolicy.Revision
				: InspectPreview.CanApplyPending(hasSelection,
					false, CurrentScopeSetting(selectedType),
					pendingSetting, editRevision,
					AiPolicy.Revision);
			if (!armed)
			{
				SetStatus("Choose a setting first; nothing to "
					+ operation.ToLowerInvariant() + ".");
				return;
			}
			var request = new AiChangeRequest
			{
				Type = policyType,
				Kind = kind,
				Scope = scope,
				Setting = pendingSetting,
				// Remote editors expect the host's revision,
				// not this client's local compile counter.
				ExpectedRevision = AiMutationSystem.ExpectedRevisionForUi
			};
			lastSentOperation = operation;
			lastSentKind = kind;
			MutationResult? localResult = operation == "Reset"
				? AiMutationSystem.SendReset(request)
				: AiMutationSystem.SendApply(request);
			if (localResult.HasValue)
			{
				// An explicit apply/reset of the trial's own
				// rule takes it back from the trial (#106);
				// unrelated edits leave the trial running.
				if (localResult.Value == MutationResult.Applied)
					CatalogUISystem.Instance?.NoteTrialEdit(
						policyType, kind, scope);
				SetStatus(InspectPreview.AckLine(operation,
					localResult.Value));
			}
			else
			{
				SetStatus(operation +
					" sent; waiting for host acknowledgement...");
			}
			lastRevision = -1;
		}

		// Try the pending choice for one encounter (#106).
		// Single-player only to start, and session scope
		// only whatever the scope selector says: world
		// writes stay opt-in through Apply at World scope,
		// and no second permissions path is created. The
		// prior explicit session rule (Inherit included) is
		// stored before the trial setting is applied, and
		// both writes go through AiMutation validation.
		private void TryPending()
		{
			if (!hasSelection)
				return;
			if (Main.netMode != NetmodeID.SinglePlayer)
			{
				SetStatus("Trials are single-player only for now.");
				return;
			}
			var system = CatalogUISystem.Instance;
			if (system != null && system.TrialActive)
			{
				SetStatus("A trial is already running (" +
					system.TrialSecondsRemaining +
					"s left). Keep or revert it first.");
				return;
			}
			int policyType = selectedType;
			if (EntryOf(selectedType, out CatalogEntry entry))
			{
				policyType = entry.PolicyType;
				string restriction = ControlRestriction(entry);
				if (restriction != null &&
					(restriction.StartsWith("Protected:",
						StringComparison.Ordinal) ||
					 restriction.StartsWith("Limited:",
						StringComparison.Ordinal)))
				{
					SetStatus(restriction);
					return;
				}
			}
			if (editRevision != AiPolicy.Revision)
			{
				SetStatus("Choose a setting first; nothing to try.");
				return;
			}
			AiRuleKind kind = KindOf(selectedType);
			int prior = AiMutation.CurrentSetting(policyType,
				kind, AiScope.Session);
			if (pendingSetting == prior)
			{
				SetStatus("No session change to try: " +
					InspectPreview.SettingLabel(kind, prior) +
					" already set.");
				return;
			}
			var request = new AiChangeRequest
			{
				Type = policyType,
				Kind = kind,
				Scope = AiScope.Session,
				Setting = pendingSetting,
				ExpectedRevision =
					AiMutationSystem.ExpectedRevisionForUi
			};
			MutationResult result =
				AiMutation.Apply(request, Main.myPlayer);
			if (result != MutationResult.Applied || system == null ||
				!system.StartTrial(policyType, kind, prior,
					pendingSetting, NameOf(selectedType)))
			{
				// Applied but unarmed (unreachable after the
				// checks above, kept honest anyway): put the
				// prior rule back rather than leaving a
				// permanent change the player only tried.
				if (result == MutationResult.Applied)
				{
					request.Setting = prior;
					request.ExpectedRevision = AiPolicy.Revision;
					MutationResult restored = AiMutation.Apply(request, Main.myPlayer);
					SetStatus(restored == MutationResult.Applied
						? "Trial not started; previous rule restored."
						: "Trial not started; " + InspectPreview.AckLine("Restore", restored));
				}
				else
					SetStatus(InspectPreview.AckLine("Try", result));
				lastRevision = -1;
				return;
			}
			SetStatus("Trying " +
				InspectPreview.SettingLabel(kind, pendingSetting) +
				" for 60s (session only, world unchanged). " +
				"Keep or revert in the trial bar.");
			lastRevision = -1;
		}

		private bool EntryOf(int type, out CatalogEntry entry) =>
			CreatureCatalog.TryEntry(type, out entry);

		// Mark/unmark the selected creature as a paste
		// target (#80). Marks are explicit and bounded;
		// protected/limited types can be marked so the
		// preview can name them as skipped, but they never
		// receive the paste.
		private void ToggleMark()
		{
			if (!hasSelection || !EntryOf(selectedType, out CatalogEntry entry))
			{
				SetStatus("Select a creature to mark for paste.");
				return;
			}
			string restriction = ControlRestriction(entry);
			bool excluded = restriction != null &&
				(restriction.StartsWith("Protected:", StringComparison.Ordinal) ||
				 restriction.StartsWith("Limited:", StringComparison.Ordinal));
			CatalogClipboard.MarkResult result = pasteSelection.Toggle(
				new CatalogClipboard.PasteTarget
				{
					Type = entry.Type,
					Category = entry.Category,
					Excluded = excluded,
					Known = true
				});
			ClearPendingPaste();
			selectionVersion++;
			SetStatus(result == CatalogClipboard.MarkResult.Marked
				? "Marked " + entry.DisplayName + " for paste (" +
					pasteSelection.Count + "/" +
					CatalogClipboard.PasteSelection.MaxTargets + ")."
				: result == CatalogClipboard.MarkResult.Unmarked
					? "Unmarked " + entry.DisplayName + " (" +
						pasteSelection.Count + " marked)."
					: "Paste selection is full (" +
						CatalogClipboard.PasteSelection.MaxTargets +
						" max). Unmark one first.");
			RefreshDetail();
		}

		private void PasteToSelection()
		{
			// Second press applies the previewed batch (#103).
			if (pendingPaste != null)
			{
				AiChangeRequest[] batch = pendingPaste;
				ClearPendingPaste();
				// Fully unchanged preview confirms as a true
				// no-op (#103): no batch apply, so no revision
				// bump and no undo entry for a paste that
				// changed nothing. Recomputed now, not cached
				// from preview time, so a destination edited
				// during the preview still applies (and is
				// stale-rejected) instead of being waved off.
				if (CatalogClipboard.PreviewIsNoOp(batch))
				{
					SetStatus("Paste confirmed: copied settings already in force; nothing changed.");
					RefreshDetail();
					return;
				}
				ApplyPasteBatch(batch);
				RefreshDetail();
				return;
			}
			ClearPendingSetPlan();
			if (!CatalogClipboard.Copied.Has)
			{
				SetStatus("Nothing copied yet.");
				return;
			}
			CatalogClipboard.PasteTarget[] targets;
			if (pasteSelection.Count > 0)
			{
				// Marked targets: re-check each against the
				// live catalog so content that vanished since
				// marking is previewed as skipped, and a
				// protected type stays excluded.
				targets = pasteSelection.Snapshot();
				for (int i = 0; i < targets.Length; i++)
				{
					if (!EntryOf(targets[i].Type, out CatalogEntry entry))
					{
						targets[i].Known = false;
						continue;
					}
					targets[i].Category = entry.Category;
					string restriction = ControlRestriction(entry);
					targets[i].Excluded = restriction != null &&
						(restriction.StartsWith("Protected:", StringComparison.Ordinal) ||
						 restriction.StartsWith("Limited:", StringComparison.Ordinal));
				}
			}
			else
			{
				// One-to-one paste to the selected creature.
				if (!hasSelection)
				{
					SetStatus("Select a creature, or mark targets, to paste.");
					return;
				}
				if (EntryOf(selectedType, out CatalogEntry entry))
				{
					string restriction = ControlRestriction(entry);
					if (restriction != null &&
						(restriction.StartsWith("Protected:", StringComparison.Ordinal) ||
						 restriction.StartsWith("Limited:", StringComparison.Ordinal)))
					{
						SetStatus(restriction);
						return;
					}
				}
				targets = new[]
				{
					new CatalogClipboard.PasteTarget
					{
						Type = selectedType,
						Category = CategoryOf(selectedType),
						Known = true
					}
				};
			}
			var skipped = new List<CatalogClipboard.PasteSkip>();
			AiChangeRequest[] pasteBatch = CatalogClipboard.BuildPaste(
				targets, scope, AiMutationSystem.ExpectedRevisionForUi, skipped);
			if (pasteBatch == null)
			{
				SetStatus(skipped.Count > 0
					? "Paste skipped: " + NameOf(skipped[0].Type) +
						" (" + CatalogClipboard.SkipReasonText(skipped[0].Reason) + ")."
					: "Nothing to paste for this creature.");
				return;
			}
			// Preview first (#103): show exactly what paste would
			// write at the chosen scope, what each target
			// currently inherits, and every skipped target with
			// its reason; apply only on the confirming second
			// Paste press. Cancelling (any selection, scope,
			// copy or mark change) drops the preview and
			// changes nothing.
			CatalogClipboard.PreviewLine[] lines =
				CatalogClipboard.BuildPreview(pasteBatch);
			pendingPaste = pasteBatch;
			pendingPreview = "\nPaste preview (" + scope + ") from "
				+ CatalogClipboard.DescribeCopy(
					NameOf(CatalogClipboard.Copied.SourceType)) + ":";
			bool anyChange = false;
			foreach (CatalogClipboard.PreviewLine line in lines)
			{
				pendingPreview += "\n" + CatalogClipboard.FormatPreviewLine(line, NameOf(line.Type));
				anyChange |= line.Changed;
			}
			foreach (CatalogClipboard.PasteSkip skip in skipped)
				pendingPreview += "\n" + CatalogClipboard.FormatSkipLine(skip, NameOf(skip.Type));
			pasteButton.SetText("Confirm");
			RefreshDetail();
			SetStatus(anyChange
				? "Paste previewed. Press Paste again or Enter to apply; Escape cancels."
				: "Preview: copied settings already in force. Press Paste again or Enter to confirm; Escape cancels.");
			return;
		}

		private void ApplyPasteBatch(AiChangeRequest[] batch,
			string operation = "Paste")
		{
			if (AiMutationSystem.LocalAuthority)
			{
				MutationResult result = AiMutation.ApplyBatch(batch,
					Main.netMode == NetmodeID.SinglePlayer
						? Main.myPlayer : 0);
				if (result == MutationResult.Applied)
				{
					var system = CatalogUISystem.Instance;
					foreach (AiChangeRequest change in batch)
						system?.NoteTrialEdit(change.Type,
							change.Kind, change.Scope);
					// Host-and-play observers get the same
					// coalesced delta a remote edit would
					// publish (#97); no-op single-player.
					AiMutationSystem.BroadcastAppliedBatch(batch);
				}
				SetStatus(InspectPreview.AckLine(operation, result));
			}
			else
			{
				// Batch packets are a second protocol; remote
				// paste sends the single-type batch as one Apply
				// per kind only when it is a single change.
				if (batch.Length == 1)
				{
					lastSentOperation = operation;
					lastSentKind = batch[0].Kind;
					AiMutationSystem.SendApply(batch[0]);
					SetStatus(operation + " sent; waiting for host acknowledgement...");
				}
				else
					SetStatus("Multi-change " + operation.ToLowerInvariant()
						+ " is host/single-player only for now.");
			}
			lastRevision = -1;
		}

		// ---- named tweak sets (#178) ----

		private static List<string> StoredTweakSets()
		{
			var config = ModContent
				.GetInstance<MoonlitNeighborsClientConfig>();
			return config?.TweakSets == null
				? new List<string>()
				: new List<string>(config.TweakSets);
		}

		private string TweakSetSummary()
		{
			List<string> stored = StoredTweakSets();
			string selected = savedSetIndex >= 0
					&& savedSetIndex < stored.Count
				? " selected '" + TweakSetStore.NameAt(
					stored, savedSetIndex) + "'"
				: "";
			return "Tweak draft: " + draftSet.Count
				+ " entries, name '"
				+ (setName.Trim().Length > 0
					? setName.Trim() : "(unnamed)") + "'"
				+ "   Saved sets: " + stored.Count + selected;
		}

		// Persist a replacement stored list through the
		// client config's own save path, so the sets land
		// in the local profile file, never a world file.
		private bool PersistTweakSets(List<string> next,
			out string message)
		{
			message = null;
			var config = ModContent
				.GetInstance<MoonlitNeighborsClientConfig>();
			if (config == null)
			{
				message = "client config unavailable";
				return false;
			}
			var pending = (MoonlitNeighborsClientConfig)
				ConfigManager.GeneratePopulatedClone(config);
			pending.TweakSets = new List<string>(next);
			string saveMessage = null;
			ConfigSaveResult result = config.SaveChanges(pending,
				(text, color) => saveMessage = text);
			message = saveMessage;
			return result == ConfigSaveResult.Success;
		}

		// Add the selected creature's explicitly selected
		// setting to the draft: the armed pending choice
		// when there is one, otherwise the current scope's
		// explicit rule. Inherit is not a tweak and is
		// refused, as are protected/limited creatures.
		private void AddToDraftSet()
		{
			if (!hasSelection
				|| !EntryOf(selectedType, out CatalogEntry entry))
			{
				SetStatus("Select a creature to add to the tweak draft.");
				return;
			}
			string restriction = ControlRestriction(entry);
			if (restriction != null
				&& (restriction.StartsWith("Protected:", StringComparison.Ordinal)
					|| restriction.StartsWith("Limited:", StringComparison.Ordinal)))
			{
				SetStatus(restriction);
				return;
			}
			AiRuleKind kind = KindOf(selectedType);
			int explicitSetting = CurrentScopeSetting(selectedType);
			int setting = editRevision == AiPolicy.Revision
					&& pendingSetting != explicitSetting
				? pendingSetting : explicitSetting;
			if (setting == 0)
			{
				SetStatus("Nothing explicit to add for "
					+ entry.DisplayName
					+ "; choose a setting first.");
				return;
			}
			TweakSet.AddResult result = draftSet.AddExplicit(
				entry.PolicyType, kind, setting);
			SetStatus(result == TweakSet.AddResult.Added
				? "Added " + entry.DisplayName + " "
					+ InspectPreview.SettingLabel(kind, setting)
					+ " to the draft (" + draftSet.Count
					+ " entries). Name and Save when ready."
				: result == TweakSet.AddResult.Duplicate
					? entry.DisplayName + " is already in the draft "
						+ "with that setting."
					: result == TweakSet.AddResult.Conflict
						? entry.DisplayName + " is already in the draft "
							+ "with a different setting; Clear to redo it."
						: result == TweakSet.AddResult.Full
							? "Tweak draft is full (" + TweakSet.MaxEntries
								+ " max). Save or Clear it first."
							: "Could not add " + entry.DisplayName
								+ " to the draft.");
			RefreshDetail();
		}

		private void ClearDraftSet()
		{
			draftSet = new TweakSet("draft");
			SetStatus("Tweak draft cleared.");
			RefreshDetail();
		}

		// Save the draft under its typed name into the
		// client profile; re-saving a name replaces it.
		private void SaveDraftSet()
		{
			string name = setName.Trim();
			if (name.Length == 0)
			{
				SetStatus("Name the set first (Name button), then Save.");
				return;
			}
			if (draftSet.Count == 0)
			{
				SetStatus("Draft is empty; Add a creature setting first.");
				return;
			}
			var named = new TweakSet(name);
			for (int i = 0; i < draftSet.Count; i++)
			{
				TweakSet.Entry e = draftSet.EntryAt(i);
				if (named.AddEntry(e.Mod, e.Name, e.Kind,
						e.Setting) != TweakSet.AddResult.Added)
				{
					SetStatus("Draft could not be saved as '" + name + "'.");
					return;
				}
			}
			List<string> stored = StoredTweakSets();
			TweakSetStore.SaveResult result =
				TweakSetStore.Save(stored, named);
			if (result == TweakSetStore.SaveResult.Full)
			{
				SetStatus("Saved sets are full (" + TweakSetStore.MaxSets
					+ " max); Del one first.");
				return;
			}
			if (result == TweakSetStore.SaveResult.Invalid)
			{
				SetStatus("'" + name + "' is not a usable set name.");
				return;
			}
			if (!PersistTweakSets(stored, out string message))
			{
				SetStatus("Could not save tweak set '" + name + "'"
					+ (message == null ? "." : ": " + message));
				return;
			}
			for (int i = 0; i < stored.Count; i++)
				if (TweakSetStore.NameAt(stored, i) == name)
					savedSetIndex = i;
			SetStatus((result == TweakSetStore.SaveResult.Replaced
					? "Replaced saved set '" : "Saved tweak set '")
				+ name + "' (" + named.Count
				+ " entries) to your client profile.");
			RefreshDetail();
		}

		private void CycleSavedSet()
		{
			ClearPendingSetPlan();
			List<string> stored = StoredTweakSets();
			if (stored.Count == 0)
			{
				savedSetIndex = -1;
				SetStatus("No saved tweak sets yet; Add, Name and Save one.");
				RefreshDetail();
				return;
			}
			savedSetIndex = TweakSetStore.NextIndex(
				savedSetIndex, stored.Count);
			if (TweakSetStore.TryLoad(stored, savedSetIndex,
					out TweakSet set, out string error))
				SetStatus("Saved set " + (savedSetIndex + 1) + "/"
					+ stored.Count + ": '" + set.Name + "' ("
					+ set.Count + " entries). Use set to preview.");
			else
				SetStatus("Saved set " + (savedSetIndex + 1) + "/"
					+ stored.Count + " is unreadable (" + error
					+ "); Del removes it.");
			RefreshDetail();
		}

		private void DeleteSavedSet()
		{
			List<string> stored = StoredTweakSets();
			if (savedSetIndex < 0 || savedSetIndex >= stored.Count)
			{
				SetStatus("Next to a saved set first, then Del.");
				return;
			}
			string name = TweakSetStore.NameAt(stored, savedSetIndex);
			ClearPendingSetPlan();
			TweakSetStore.RemoveAt(stored, savedSetIndex);
			if (!PersistTweakSets(stored, out string message))
			{
				SetStatus("Could not delete '" + name + "'"
					+ (message == null ? "." : ": " + message));
				return;
			}
			savedSetIndex = stored.Count == 0 ? -1
				: Math.Min(savedSetIndex, stored.Count - 1);
			SetStatus("Deleted saved tweak set '" + name + "'.");
			RefreshDetail();
		}

		// Preview the chosen saved set at the panel scope
		// (Session unless World was deliberately chosen),
		// then apply on the confirming second press. The
		// plan names missing mods/creatures, conflicts and
		// before/after values; cancelling writes nothing,
		// and the batch itself keeps the cap, host
		// permission and one-step undo of a paste.
		private void UseSavedSet()
		{
			if (pendingSetPlan != null)
			{
				TweakSet.Plan plan = pendingSetPlan;
				ClearPendingSetPlan();
				if (plan.Batch.Length == 0)
				{
					SetStatus("Tweak set '" + plan.SetName
						+ "': nothing applies in this world.");
					RefreshDetail();
					return;
				}
				if (CatalogClipboard.PreviewIsNoOp(plan.Batch))
				{
					SetStatus("Tweak set '" + plan.SetName
						+ "' already in force; nothing changed.");
					RefreshDetail();
					return;
				}
				ApplyPasteBatch(plan.Batch, "Tweak set");
				RefreshDetail();
				return;
			}
			ClearPendingPaste();
			List<string> stored = StoredTweakSets();
			if (stored.Count == 0)
			{
				SetStatus("No saved tweak sets yet; Add, Name and Save one.");
				return;
			}
			if (savedSetIndex < 0 || savedSetIndex >= stored.Count)
				savedSetIndex = 0;
			if (!TweakSetStore.TryLoad(stored, savedSetIndex,
					out TweakSet set, out string error))
			{
				SetStatus("Saved set is unreadable (" + error
					+ "); Del removes it.");
				return;
			}
			pendingSetPlan = set.BuildPlan(
				AiMutationSystem.ExpectedRevisionForUi, scope);
			pendingPreview = "\n" + pendingSetPlan.FormatPreview();
			useSetButton.SetText("Confirm");
			RefreshDetail();
			SetStatus("Tweak set '" + set.Name + "' previewed ("
				+ scope + "): " + pendingSetPlan.Batch.Length
				+ " to apply, " + pendingSetPlan.Skips.Length
				+ " skipped, " + pendingSetPlan.Overwrites
				+ " overwriting explicit rules. "
				+ "Press Use set again or Enter to apply; "
				+ "Escape cancels.");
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
				// The game's supported text path (#150):
				// WritingText suppresses gameplay triggers,
				// HandleIME/GetInputText supply localized and
				// IME-composed names, shift/case, backspace
				// repeat and paste -- none of which a raw
				// A-Z key scan can see. Escape is owned by
				// the system's edge gate, not handled here.
				Terraria.GameInput.PlayerInput.WritingText = true;
				Main.instance.HandleIME();
				string current = editingSetName ? setName : query;
				string entered = CatalogSearchInput.SanitizeQuery(
					Main.GetInputText(current));
				if (entered != current)
				{
					if (editingSetName)
					{
						setName = entered;
						SetStatus("Set name: " + setName
							+ " (Enter to finish, then Save)");
					}
					else
					{
						query = entered;
						scroll = 0;
						lastQuery = null;
					}
				}
				if (keys.IsKeyDown(Keys.Enter) &&
					!previousKeys.IsKeyDown(Keys.Enter))
					BlurSearch();
			}
			else if ((pendingPaste != null || pendingSetPlan != null)
				&& keys.IsKeyDown(Keys.Enter)
				&& !previousKeys.IsKeyDown(Keys.Enter))
			{
				// Enter confirms a previewed paste (#103)
				// or tweak-set apply (#178); Escape cancels
				// by closing the panel. While a text field
				// owns entry Enter only blurs, above, and
				// never confirms.
				if (pendingSetPlan != null)
					UseSavedSet();
				else
					PasteToSelection();
			}
			previousKeys = keys;
			Refresh(false);
		}

		private class RowElement : UIPanel
		{
			public int EntryIndex = -1;
			public bool Selected;
			private readonly UIText label;
			private string boundText;

			public RowElement()
			{
				label = new UIText("", 0.8f);
				label.Left.Set(4f, 0f);
				label.Top.Set(2f, 0f);
				Append(label);
			}

			public void SetEntry(int entryIndex, string text)
			{
				// Identical rebind is a no-op (#102): a
				// forced refresh does not rewrite labels
				// that already show this entry and text.
				if (EntryIndex == entryIndex &&
					boundText == text)
					return;
				EntryIndex = entryIndex;
				boundText = text;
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

	// The one discreet trial countdown (#106): a small bar
	// shown only while a trial runs, so Keep/Revert stay one
	// click away with the catalog closed and the encounter
	// live. The seconds text is rewritten only when the
	// displayed second changes; while no trial is active
	// the system neither updates nor draws this state.
	public class TrialBarState : UIState
	{
		private UIPanel panel;
		private UIText label;
		private string lastLabel = "";
		private int lastSeconds = -1;

		public override void OnInitialize()
		{
			panel = new UIPanel();
			panel.Width.Set(430f, 0f);
			panel.Height.Set(36f, 0f);
			panel.HAlign = 0.5f;
			panel.Top.Set(64f, 0f);
			Append(panel);

			label = new UIText("", 0.8f);
			label.Left.Set(10f, 0f);
			label.Top.Set(9f, 0f);
			label.Width.Set(200f, 0f);
			panel.Append(label);

			var keep = new UITextPanel<string>(
				"Keep for session", 0.8f);
			keep.Left.Set(214f, 0f);
			keep.Top.Set(5f, 0f);
			keep.Width.Set(128f, 0f);
			keep.Height.Set(26f, 0f);
			keep.OnLeftClick += (evt, el) =>
				CatalogUISystem.Instance?.KeepTrial();
			panel.Append(keep);

			var revert = new UITextPanel<string>("Revert", 0.8f);
			revert.Left.Set(348f, 0f);
			revert.Top.Set(5f, 0f);
			revert.Width.Set(72f, 0f);
			revert.Height.Set(26f, 0f);
			revert.OnLeftClick += (evt, el) =>
				CatalogUISystem.Instance?.RevertTrial();
			panel.Append(revert);
		}

		public void SetCountdown(string name, string setting,
			int seconds)
		{
			string shown = name.Length > 18
				? name.Substring(0, 17) + ".." : name;
			string text = "Trying " + setting + ": " + shown;
			if (text == lastLabel && seconds == lastSeconds)
				return;
			lastLabel = text;
			lastSeconds = seconds;
			label?.SetText(seconds == 0 ? "Restore blocked" : text + "  " + seconds + "s");
		}

		public override void Update(GameTime gameTime)
		{
			base.Update(gameTime);
			// Clicks on the bar are UI clicks, not weapon
			// swings; everywhere else the game keeps the
			// mouse, so fighting through the trial works.
			if (panel != null && panel.IsMouseHovering &&
				Main.LocalPlayer != null)
				Main.LocalPlayer.mouseInterface = true;
		}
	}
}
