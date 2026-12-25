using System;
using MoonlitNeighbors.Common.Ledger;

namespace MoonlitNeighbors.Common.Features
{
	// Siege door choice (#134): Inherit / Prefer / Avoid for an
	// already eligible barricaded door, inside the existing door
	// objective selection. Pure selection and invalidation only:
	// no tile reads, no tile edits, no protection override. The
	// caller (DefenceSystem) supplies candidates it has already
	// validated against the live tiles and the interaction
	// owner's permission; this evaluator only scores them.
	//
	// Inherit is exactly the pre-#134 selection: the nearest
	// eligible door wins, barricade or ordinary. Prefer takes
	// the nearest eligible barricade even when an ordinary door
	// is closer, falling back to the nearest ordinary door.
	// Avoid never selects a barricade; with only barricades on
	// offer it selects nothing and the attacker keeps its
	// ordinary objective. Disabled (or an invalid setting)
	// resolves to Inherit, so the experiment ships identical
	// to current behaviour until a host turns it on.
	public struct DoorCandidate
	{
		public bool IsBarricade;
		// The tile snapshot still matches what was recorded:
		// removal or replacement clears this, never re-scores.
		public bool Validated;
		// The interaction owner permits this door. A protected
		// build is simply never permitted; nothing here can
		// widen that.
		public bool Permitted;
		// A clear approach on the attacker's own side exists.
		public bool Reachable;
		public float DistanceSquared;
		public int CellX;
		public int CellY;
		// Identity of the recorded tile snapshot, so an
		// objective can tell "same door" from "a door".
		public int Snapshot;
	}

	// One attacker's held door objective. Owned state only:
	// cleared on raid end, defence disable, slot reuse and
	// world exit by the owner; this struct just carries the
	// identity the invalidation check compares against.
	public struct DoorObjective
	{
		public bool Active;
		public bool IsBarricade;
		public int CellX;
		public int CellY;
		public int Snapshot;
		public int RaidId;
		public int Attempts;
	}

	public static class DoorChoice
	{
		// Same reach cap the candidate probe already used.
		public const float MaxDistance = 320f;
		// Bounded retries: after this many failed approaches
		// the objective is dropped for the rest of the raid
		// instead of pinning the attacker to a door it
		// cannot use.
		public const int MaxAttempts = 3;

		public static DoorChoiceSetting Resolve(bool enabled,
			DoorChoiceSetting all, DoorChoiceSetting perType)
		{
			if (!enabled)
				return DoorChoiceSetting.Inherit;
			DoorChoiceSetting chosen =
				perType != DoorChoiceSetting.Inherit ? perType : all;
			return Enum.IsDefined(typeof(DoorChoiceSetting), chosen)
				? chosen : DoorChoiceSetting.Inherit;
		}

		public static bool Eligible(DoorCandidate candidate) =>
			candidate.Validated && candidate.Permitted
			&& candidate.Reachable
			&& candidate.DistanceSquared >= 0f
			&& candidate.DistanceSquared
				<= MaxDistance * MaxDistance;

		// Index of the selected candidate, or -1 for none.
		// Ties keep the earlier candidate, so selection is
		// deterministic for a given probe order.
		public static int Select(DoorChoiceSetting setting,
			DoorCandidate[] candidates, int count)
		{
			if (candidates == null)
				return -1;
			int n = Math.Min(count, candidates.Length);
			int bestAny = -1, bestBarricade = -1, bestOrdinary = -1;
			float anyDist = float.MaxValue;
			float barricadeDist = float.MaxValue;
			float ordinaryDist = float.MaxValue;
			for (int i = 0; i < n; i++)
			{
				DoorCandidate c = candidates[i];
				if (!Eligible(c))
					continue;
				if (c.DistanceSquared < anyDist)
				{
					anyDist = c.DistanceSquared;
					bestAny = i;
				}
				if (c.IsBarricade)
				{
					if (c.DistanceSquared < barricadeDist)
					{
						barricadeDist = c.DistanceSquared;
						bestBarricade = i;
					}
				}
				else if (c.DistanceSquared < ordinaryDist)
				{
					ordinaryDist = c.DistanceSquared;
					bestOrdinary = i;
				}
			}
			switch (setting)
			{
				case DoorChoiceSetting.Prefer:
					return bestBarricade >= 0
						? bestBarricade : bestOrdinary;
				case DoorChoiceSetting.Avoid:
					return bestOrdinary;
				default:
					// Inherit, and any invalid value, keep
					// the pre-#134 nearest-eligible rule.
					return bestAny;
			}
		}

		public static DoorObjective Begin(DoorCandidate candidate,
			int raidId) => new DoorObjective {
				Active = true,
				IsBarricade = candidate.IsBarricade,
				CellX = candidate.CellX,
				CellY = candidate.CellY,
				Snapshot = candidate.Snapshot,
				RaidId = raidId,
				Attempts = 0
			};

		// An objective survives only while everything it was
		// selected under still holds: same raid, defence
		// still enabled, the recorded snapshot still matches
		// the live tile (removal and replacement both fail
		// this), permission still granted, and the setting
		// has not turned to Avoid under a held barricade.
		// Raid end fails the raid check, so withdrawal is
		// immediate on the next evaluation, never timed.
		public static bool StillValid(DoorObjective objective,
			DoorChoiceSetting setting, bool defenceEnabled,
			bool raidActive, int raidId, int currentSnapshot,
			bool stillValidated, bool stillPermitted) =>
			objective.Active && defenceEnabled && raidActive
			&& raidId != 0 && raidId == objective.RaidId
			&& currentSnapshot == objective.Snapshot
			&& stillValidated && stillPermitted
			&& objective.Attempts < MaxAttempts
			&& !(setting == DoorChoiceSetting.Avoid
				&& objective.IsBarricade);

		// Record one failed approach. Returns true while the
		// objective may be retried; at the cap the objective
		// is cleared and false is returned, so the caller
		// falls back to its ordinary objective.
		public static bool NoteFailedAttempt(
			ref DoorObjective objective)
		{
			if (!objective.Active)
				return false;
			objective.Attempts++;
			if (objective.Attempts >= MaxAttempts)
			{
				objective = default;
				return false;
			}
			return true;
		}

		// Per-tick held-objective gate (#134): only an explicit
		// Prefer in a live raid outside Calm may keep steering
		// toward a barricade. Turning the experiment off,
		// resolving to Inherit/Avoid, raid end and a mid-raid
		// switch to Calm all withdraw on the tick seen, never
		// on the phased revalidation timer. Selection already
		// refuses Calm for new picks; this closes the held
		// objective that predates the switch.
		public static bool MustWithdraw(
			DoorChoiceSetting setting, bool raidActive,
			bool calm) =>
			setting != DoorChoiceSetting.Prefer
			|| !raidActive || calm;

		public static void Withdraw(ref DoorObjective objective) =>
			objective = default;
	}
}
