using System;

namespace MoonlitNeighbors.Common.NPCs
{
	// Verdict for one extra-rush reservation request (#189).
	// Granted: this NPC may start its voluntary rush now.
	// Queued: bounded FIFO wait for this target; the NPC
	// keeps ordinary behaviour and polls again.
	// Denied: queue full or bad ids; ordinary behaviour,
	// the episode is consumed, nothing is owed.
	public enum RushVerdict
	{
		Granted,
		Queued,
		Denied
	}

	// Bounded per-target reservation gate for voluntary
	// extra rushes (#189): at most one committed rush
	// around the same player at a time, a brief gap after
	// it, then the longest-waiting queued enemy. Other
	// enemies keep ordinary behaviour while queued --
	// nothing here touches native attacks, bosses (never
	// eligible upstream) or escape/panic, which return
	// before any request is made.
	//
	// State is fixed-size: one slot per player index,
	// one holder plus at most MaxQueued waiters per
	// target, each waiter expiring after WaitExpiryTicks.
	// A request only ever touches its own target's slot
	// (O(MaxQueued)), so there is no crowd-wide scan and
	// no allocation after construction. The holder's
	// reservation also expires on its own (reserveTicks
	// covers brace + commit), so a despawn that misses
	// Release still frees the target, gap included.
	// Server-owned by construction: the only caller runs
	// in PostAI, which returns on multiplayer clients.
	public sealed class RushGapGate
	{
		public const int MaxTargets = 256;
		public const int MaxQueued = 6;
		// Brief recovery gap between one rush ending and
		// the next grant around the same player.
		public const int GapTicks = 24;
		// A queued rush older than this is stale: the
		// wound episode that asked for it is over.
		public const int WaitExpiryTicks = 600;

		private readonly int[] activeNpc = new int[MaxTargets];
		private readonly int[] activeUntil = new int[MaxTargets];
		private readonly int[] gapUntil = new int[MaxTargets];
		private readonly int[,] queueNpc =
			new int[MaxTargets, MaxQueued];
		private readonly int[,] queueExpiry =
			new int[MaxTargets, MaxQueued];
		private readonly int[] queueCount = new int[MaxTargets];

		public RushGapGate() => Clear();

		public void Clear()
		{
			for (int t = 0; t < MaxTargets; t++)
			{
				activeNpc[t] = -1;
				activeUntil[t] = 0;
				gapUntil[t] = 0;
				queueCount[t] = 0;
			}
		}

		private static bool Valid(int target, int npc) =>
			target >= 0 && target < MaxTargets && npc >= 0;

		// Lazy expiry for one target only: a lapsed holder
		// frees the slot but its gap still runs from the
		// reservation end, never from whenever someone
		// next polls, so a late poll cannot extend it and
		// an early one cannot skip it. Expired waiters
		// compact out, preserving FIFO order.
		private void Prune(int target, int now)
		{
			if (activeNpc[target] >= 0 &&
				now >= activeUntil[target])
			{
				gapUntil[target] = Math.Max(gapUntil[target],
					activeUntil[target] + GapTicks);
				activeNpc[target] = -1;
			}
			int kept = 0;
			for (int i = 0; i < queueCount[target]; i++)
			{
				if (now >= queueExpiry[target, i])
					continue;
				queueNpc[target, kept] = queueNpc[target, i];
				queueExpiry[target, kept] =
					queueExpiry[target, i];
				kept++;
			}
			queueCount[target] = kept;
		}

		private int QueueIndex(int target, int npc)
		{
			for (int i = 0; i < queueCount[target]; i++)
				if (queueNpc[target, i] == npc)
					return i;
			return -1;
		}

		private void DequeueAt(int target, int index)
		{
			for (int i = index + 1; i < queueCount[target]; i++)
			{
				queueNpc[target, i - 1] = queueNpc[target, i];
				queueExpiry[target, i - 1] =
					queueExpiry[target, i];
			}
			queueCount[target]--;
		}

		// Ask to start a voluntary rush at `target`.
		// reserveTicks bounds the whole commitment (brace
		// + commit); the caller releases at lunge end, or
		// expiry frees it. Fair rotation: when the slot is
		// free and the gap has passed, only the queue head
		// (or a newcomer facing an empty queue) is granted,
		// so a fresh arrival can never jump a waiter and
		// grants can never burst -- each grant re-arms the
		// holder + gap for everyone else. Re-polling while
		// queued does not refresh the wait expiry.
		public RushVerdict TryRequest(int target, int npc,
			int now, int reserveTicks)
		{
			if (!Valid(target, npc))
				return RushVerdict.Denied;
			Prune(target, now);
			if (activeNpc[target] == npc)
				return RushVerdict.Granted;
			bool headOrEmpty = queueCount[target] == 0 ||
				queueNpc[target, 0] == npc;
			if (activeNpc[target] < 0 && now >= gapUntil[target] &&
				headOrEmpty)
			{
				if (queueCount[target] > 0)
					DequeueAt(target, 0);
				activeNpc[target] = npc;
				activeUntil[target] =
					now + Math.Max(1, reserveTicks);
				return RushVerdict.Granted;
			}
			if (QueueIndex(target, npc) >= 0)
				return RushVerdict.Queued;
			if (queueCount[target] >= MaxQueued)
				return RushVerdict.Denied;
			int slot = queueCount[target]++;
			queueNpc[target, slot] = npc;
			queueExpiry[target, slot] = now + WaitExpiryTicks;
			return RushVerdict.Queued;
		}

		// End a commitment or cancel a wait (lunge spent,
		// despawn, invalidation, slot reuse). Releasing
		// the holder starts the gap from now, so even a
		// mid-rush despawn leaves the player an opening
		// instead of an instant replacement rush.
		// Releasing a stranger is a no-op: it must not
		// manufacture a gap nobody earned.
		public void Release(int target, int npc, int now)
		{
			if (!Valid(target, npc))
				return;
			Prune(target, now);
			if (activeNpc[target] == npc)
			{
				activeNpc[target] = -1;
				gapUntil[target] = Math.Max(gapUntil[target],
					now + GapTicks);
			}
			int index = QueueIndex(target, npc);
			if (index >= 0)
				DequeueAt(target, index);
		}

		public int ActiveNpc(int target) =>
			target >= 0 && target < MaxTargets
				? activeNpc[target] : -1;

		public int QueuedCount(int target) =>
			target >= 0 && target < MaxTargets
				? queueCount[target] : 0;

		public int GapUntil(int target) =>
			target >= 0 && target < MaxTargets
				? gapUntil[target] : 0;

		public bool IsQueued(int target, int npc) =>
			Valid(target, npc) && QueueIndex(target, npc) >= 0;
	}

	// The one shared gate. BehaviourGlobalNPC is the only
	// production caller; fixtures use their own
	// RushGapGate instances so they cannot disturb it.
	public static class RushGap
	{
		private static readonly RushGapGate Shared =
			new RushGapGate();

		public static RushVerdict TryRequest(int target,
			int npc, int now, int reserveTicks) =>
			Shared.TryRequest(target, npc, now, reserveTicks);

		public static void Release(int target, int npc,
			int now) => Shared.Release(target, npc, now);

		// Encounter state does not survive the world.
		public static void Clear() => Shared.Clear();
	}
}
