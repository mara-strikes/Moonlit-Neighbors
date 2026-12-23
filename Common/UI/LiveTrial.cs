namespace MoonlitNeighbors.Common.UI
{
	// Live tuning trial (#106): try one session rule for one
	// encounter, keep it only if it helps. Pure state, no
	// Terraria types, so the harness fixture can drive the
	// exact sequences the issue names. The panel owns the
	// mutation calls (the existing AiMutation validator is
	// the only write path, session scope only); this class
	// owns the one-trial rule, the simulation-tick countdown
	// and the ownership test that decides whether a revert
	// may touch the rule at all.
	//
	// Ownership: the trial owns the rule only while the
	// explicit session rule for its type/kind still equals
	// the trial setting. A superseding edit to a different
	// value therefore ends the trial with no revert, and an
	// unrelated edit (another type, kind or scope) never
	// ends it and is never erased by its revert. An explicit
	// same-type session edit through the panel -- even one
	// re-applying the same value, or a reset -- is reported
	// through NoteEdit and also ends the trial, because the
	// player has taken the rule back deliberately.
	//
	// Death and saving are deliberate no-ops here: neither
	// is an input, so neither can cancel or revive a trial.
	// The countdown runs on simulation ticks while dead
	// (respawn and retry the encounter inside the minute),
	// and nothing is persisted, so a reload cannot revive
	// one. A world boundary clears the trial without a
	// revert: the session layer itself is cleared on world
	// unload, so there is no rule left to restore.
	public sealed class LiveTrial
	{
		public const int DurationTicks = 60 * 60;

		public enum TickResult
		{
			Idle,
			Running,
			ExpiredRevert,
			Superseded,
		}

		public bool Active { get; private set; }
		public int Type { get; private set; }
		public int Kind { get; private set; }
		// The prior explicit session rule, Inherit (0)
		// included: reverting restores exactly this, never
		// the effective winner from another layer.
		public int PriorSetting { get; private set; }
		public int TrialSetting { get; private set; }
		public int TicksRemaining { get; private set; }

		// Whole seconds left, rounded up: the countdown
		// shows 60 until the first second of simulation
		// has actually elapsed, and 1 through the last.
		public int SecondsRemaining => Active
			? (TicksRemaining + 59) / 60
			: 0;

		// One trial at a time, and never a no-op trial of
		// the rule already in force at session scope.
		public bool TryStart(int type, int kind,
			int priorSetting, int trialSetting)
		{
			if (Active || priorSetting == trialSetting)
				return false;
			Active = true;
			Type = type;
			Kind = kind;
			PriorSetting = priorSetting;
			TrialSetting = trialSetting;
			TicksRemaining = DurationTicks;
			return true;
		}

		public bool Owns(int currentSessionSetting) =>
			Active && currentSessionSetting == TrialSetting;

		// Advance by simulation ticks only. The caller
		// passes the GameUpdateCount delta, so a paused
		// game (delta 0) consumes nothing, and a negative
		// delta (counter reset) is ignored rather than
		// rewinding or expiring the trial. Ownership is
		// re-tested every tick: a superseding edit ends
		// the trial at once, with no revert owed.
		public TickResult Tick(int simTicksDelta,
			int currentSessionSetting)
		{
			if (!Active)
				return TickResult.Idle;
			if (!Owns(currentSessionSetting))
			{
				End();
				return TickResult.Superseded;
			}
			if (simTicksDelta <= 0 || TicksRemaining == 0)
				return TickResult.Running;
			TicksRemaining = System.Math.Max(0, TicksRemaining - simTicksDelta);
			return TicksRemaining > 0 ? TickResult.Running : TickResult.ExpiredRevert;
		}

		// Keep for session: the rule stays, the timer goes.
		// False when the trial no longer owns the rule, so
		// a stale Keep click cannot bless a superseding
		// edit the player made after the trial started.
		public bool Keep(int currentSessionSetting)
		{
			if (!Active)
				return false;
			bool owns = Owns(currentSessionSetting);
			End();
			return owns;
		}

		// An expired or cancelled trial keeps its prior rule until the
		// validated restore succeeds. Failure pauses the countdown for
		// an explicit retry or Keep; never retries or erases other edits.
		public bool Revert(int currentSessionSetting, System.Func<bool> restore)
		{
			if (!Active)
				return false;
			if (!Owns(currentSessionSetting))
			{
				End();
				return false;
			}
			if (!restore())
			{
				TicksRemaining = 0;
				return false;
			}
			End();
			return true;
		}

		// An explicit panel edit (apply, reset or paste) at
		// session scope. Only the trial's own type/kind
		// supersedes it; world-scope edits and other types
		// are unrelated and leave the trial running.
		public bool NoteEdit(int type, int kind,
			bool sessionScope)
		{
			if (!Active || !sessionScope ||
				type != Type || kind != Kind)
				return false;
			End();
			return true;
		}

		// World switch / unload / reload: drop the trial
		// whole. No revert is owed (the session layer is
		// cleared with the world) and nothing is stored,
		// so the next world starts with no trial at all.
		public void ClearWorldBoundary() => End();

		private void End()
		{
			Active = false;
			TicksRemaining = 0;
		}
	}
}
