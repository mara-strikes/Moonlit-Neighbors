using System;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.NPCs;
using MoonlitNeighbors.Common.Systems;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.Ecology
{
	// Bounded rotating ecology scheduler (#135).
	//
	// This is scheduling infrastructure only: it decides WHICH
	// spawned creatures a future ecology behaviour may look at,
	// and how much work that look may cost. It issues no steering
	// and changes no NPC behaviour, so with the master switch off
	// (the default) the mod behaves exactly as it does today and
	// this code performs zero scans.
	//
	// Budgets, per simulation tick, at the proposed ~1,200 NPC
	// ceiling:
	//  - at most SubjectsPerTick subjects are selected;
	//  - at most CandidatesPerSubject candidate inspections per
	//    subject, counting every rejected candidate (including
	//    the subject itself appearing in its own bucket chain);
	//  - at most SlotReadsPerTick NPC slot reads to find subjects
	//    (inactive/ineligible slots are skipped within this);
	//  - at most IndexMovesPerTick bucket index updates (insert,
	//    rebucket, or removal). Index maintenance is counted and
	//    bounded separately from subject work; work that does not
	//    fit is deferred to a later visit, never caught up in a
	//    burst. There is no catch-up loop.
	// Rotation is a plain cursor over the slot array: under
	// saturation a tick selects the next subjects after the ones
	// the previous tick selected, so every subject is revisited
	// after roughly population/subjects-per-tick ticks and no
	// slot range is starved. The bucket index is a fixed-size
	// intrusive hash over 256px cells, maintained only for
	// visited subjects; candidate inspection walks one bucket
	// chain and stops at the per-subject cap. No all-pairs scan,
	// no per-tick allocation (arrays are preallocated/grown on
	// capacity change only), and live per-slot state ends when a
	// slot is observed inactive, ineligible, type-changed (slot
	// reuse), or when the system is disabled / the world unloads.
	public sealed class EcologyScheduler
	{
		public const int SubjectsPerTick = 20;
		public const int CandidatesPerSubject = 8;
		public const int SlotReadsPerTick = 160;
		public const int IndexMovesPerTick = 40;
		public const int BucketCount = 1024;
		// 256px cells: cell = pixel >> BucketCellShift.
		public const int BucketCellShift = 8;

		private int[] heads = new int[0];
		private int[] next = new int[0];
		private int[] prev = new int[0];
		private int[] bucketOf = new int[0];
		private int[] cellX = new int[0];
		private int[] cellY = new int[0];
		private int[] slotType = new int[0];
		private int[] lastVisitTick = new int[0];
		private int[] visitCount = new int[0];
		private bool[] indexed = new bool[0];
		private bool[] dirty = new bool[0];

		private int cursor;
		private int tickSubjects;
		private int tickSlotReads;
		private int tickIndexMoves;
		private int tickCandidateChecks;
		private int currentSubject = -1;
		private int candidateNode = -1;
		private int candidatesLeft;

		public EcologyScheduler()
		{
			heads = new int[BucketCount];
			for (int i = 0; i < heads.Length; i++)
				heads[i] = -1;
		}

		public int SubjectsThisTick => tickSubjects;
		public int SlotReadsThisTick => tickSlotReads;
		public int IndexMovesThisTick => tickIndexMoves;
		public int CandidateChecksThisTick => tickCandidateChecks;
		public long TotalSubjects { get; private set; }
		public long TotalSlotReads { get; private set; }
		public long TotalCandidateChecks { get; private set; }
		public long TotalIndexMoves { get; private set; }
		public long DeferredIndexMoves { get; private set; }
		public int MaxRevisitDelay { get; private set; }
		public int IndexedCount { get; private set; }
		public int Cursor => cursor;

		public static int HashCell(int x, int y)
		{
			unchecked
			{
				int h = x * 73856093 ^ y * 19349663;
				h ^= h >> 13;
				return h & (BucketCount - 1);
			}
		}

		public void EnsureCapacity(int slots)
		{
			if (slots <= cellX.Length)
				return;
			next = Grow(next, slots, -1);
			prev = Grow(prev, slots, -1);
			bucketOf = Grow(bucketOf, slots, -1);
			cellX = Grow(cellX, slots, 0);
			cellY = Grow(cellY, slots, 0);
			slotType = Grow(slotType, slots, -1);
			lastVisitTick = Grow(lastVisitTick, slots, -1);
			visitCount = Grow(visitCount, slots, 0);
			indexed = Grow(indexed, slots, false);
			dirty = Grow(dirty, slots, false);
		}

		private static T[] Grow<T>(T[] source, int size, T fill)
		{
			if (source.Length >= size)
				return source;
			var nextArr = new T[size];
			Array.Copy(source, nextArr, source.Length);
			for (int i = source.Length; i < size; i++)
				nextArr[i] = fill;
			return nextArr;
		}

		public void Clear()
		{
			for (int i = 0; i < heads.Length; i++)
				heads[i] = -1;
			for (int i = 0; i < cellX.Length; i++)
			{
				next[i] = -1;
				prev[i] = -1;
				bucketOf[i] = -1;
				cellX[i] = 0;
				cellY[i] = 0;
				slotType[i] = -1;
				lastVisitTick[i] = -1;
				visitCount[i] = 0;
				indexed[i] = false;
				dirty[i] = false;
			}
			cursor = 0;
			currentSubject = -1;
			candidateNode = -1;
			candidatesLeft = 0;
			tickSubjects = 0;
			tickSlotReads = 0;
			tickIndexMoves = 0;
			tickCandidateChecks = 0;
			TotalSubjects = 0;
			TotalSlotReads = 0;
			TotalCandidateChecks = 0;
			TotalIndexMoves = 0;
			DeferredIndexMoves = 0;
			MaxRevisitDelay = 0;
			IndexedCount = 0;
		}

		public void BeginTick()
		{
			tickSubjects = 0;
			tickSlotReads = 0;
			tickIndexMoves = 0;
			tickCandidateChecks = 0;
			currentSubject = -1;
			candidateNode = -1;
			candidatesLeft = 0;
		}

		// Next slot to read, honouring the per-tick slot budget
		// and never reading the same slot twice in one tick.
		public bool TryReadSlot(int slotCount, out int slot)
		{
			slot = -1;
			if (slotCount <= 0)
				return false;
			int limit = SlotReadsPerTick < slotCount
				? SlotReadsPerTick : slotCount;
			if (tickSlotReads >= limit)
				return false;
			if (cursor < 0 || cursor >= slotCount)
				cursor = 0;
			slot = cursor;
			cursor++;
			if (cursor >= slotCount)
				cursor = 0;
			tickSlotReads++;
			TotalSlotReads++;
			return true;
		}

		// Present one read slot. Returns true when the slot was
		// selected as a subject this tick. Ineligible slots lose
		// their live state (despawn / release ends it); eligible
		// slots past the subject cap are simply not selected and
		// keep their state untouched.
		public bool ConsiderSlot(int slot, bool eligible, int cx, int cy,
			int type, int tick)
		{
			if (slot < 0)
				return false;
			EnsureCapacity(slot + 1);
			if (!eligible)
			{
				if (indexed[slot])
				{
					if (tickIndexMoves < IndexMovesPerTick)
					{
						Unlink(slot);
						tickIndexMoves++;
						TotalIndexMoves++;
					}
					else
					{
						dirty[slot] = true;
						DeferredIndexMoves++;
					}
				}
				lastVisitTick[slot] = -1;
				visitCount[slot] = 0;
				slotType[slot] = -1;
				return false;
			}
			if (tickSubjects >= SubjectsPerTick)
				return false;

			// Slot reuse: a different inhabitant starts fresh, so
			// no stale revisit delay is charged to the new NPC.
			if (slotType[slot] != type)
			{
				visitCount[slot] = 0;
				lastVisitTick[slot] = -1;
			}
			if (lastVisitTick[slot] >= 0)
			{
				int delay = tick - lastVisitTick[slot];
				if (delay > MaxRevisitDelay)
					MaxRevisitDelay = delay;
			}
			visitCount[slot]++;
			lastVisitTick[slot] = tick;
			tickSubjects++;
			TotalSubjects++;

			bool needsIndex = !indexed[slot] || dirty[slot] ||
				slotType[slot] != type ||
				cellX[slot] != cx || cellY[slot] != cy;
			if (needsIndex)
			{
				if (tickIndexMoves < IndexMovesPerTick)
				{
					if (indexed[slot])
						Unlink(slot);
					cellX[slot] = cx;
					cellY[slot] = cy;
					slotType[slot] = type;
					Link(slot);
					tickIndexMoves++;
					TotalIndexMoves++;
				}
				else
				{
					dirty[slot] = true;
					DeferredIndexMoves++;
				}
			}

			currentSubject = slot;
			candidatesLeft = CandidatesPerSubject;
			// Only walk a bucket this slot is current in: with a
			// deferred move the slot still sits in its old bucket,
			// whose candidates are not this subject's locality (and
			// other subjects reject dirty candidates via IsStale).
			candidateNode = indexed[slot] && !dirty[slot] &&
				slotType[slot] == type
				? heads[bucketOf[slot]] : -1;
			return true;
		}

		// Next candidate for the current subject. Every node read
		// counts as one inspection, including the subject itself
		// and candidates the caller goes on to reject.
		public bool TryNextCandidate(out int slot)
		{
			slot = -1;
			while (candidatesLeft > 0 && candidateNode >= 0)
			{
				int node = candidateNode;
				candidateNode = next[node];
				candidatesLeft--;
				tickCandidateChecks++;
				TotalCandidateChecks++;
				if (node == currentSubject)
					continue;
				slot = node;
				return true;
			}
			return false;
		}

		private void Link(int slot)
		{
			int bucket = HashCell(cellX[slot], cellY[slot]);
			bucketOf[slot] = bucket;
			prev[slot] = -1;
			next[slot] = heads[bucket];
			if (heads[bucket] >= 0)
				prev[heads[bucket]] = slot;
			heads[bucket] = slot;
			indexed[slot] = true;
			dirty[slot] = false;
			IndexedCount++;
		}

		private void Unlink(int slot)
		{
			int bucket = bucketOf[slot];
			int p = prev[slot];
			int n = next[slot];
			if (p >= 0)
				next[p] = n;
			else if (bucket >= 0 && bucket < heads.Length)
				heads[bucket] = n;
			if (n >= 0)
				prev[n] = p;
			next[slot] = -1;
			prev[slot] = -1;
			bucketOf[slot] = -1;
			indexed[slot] = false;
			dirty[slot] = false;
			IndexedCount--;
		}

		public bool IsIndexed(int slot) =>
			slot >= 0 && slot < indexed.Length && indexed[slot];

		// True while a deferred index move has not landed: the
		// slot's old cell/type must not be read as current.
		public bool IsStale(int slot) =>
			slot >= 0 && slot < dirty.Length && dirty[slot];

		public int IndexedType(int slot) =>
			slot >= 0 && slot < slotType.Length ? slotType[slot] : -1;

		public int VisitCount(int slot) =>
			slot >= 0 && slot < visitCount.Length ? visitCount[slot] : 0;

		public int LastVisitTick(int slot) =>
			slot >= 0 && slot < lastVisitTick.Length
				? lastVisitTick[slot] : -1;
	}

	// Server-owned sampler driver. Runs only while the master
	// switch is on and the level is not Calm. When off it does
	// one config read and returns: zero ecology scans, zero
	// index maintenance, and any state from a previous enabled
	// period is cleared on the transition. Clients never run it
	// (server owns decisions; clients receive synced NPCs).
	public class EcologySystem : ModSystem
	{
		public static readonly EcologyScheduler Scheduler =
			new EcologyScheduler();

		private static bool wasActive;
		// Own tick counter, incremented once per active tick.
		// Main.GameUpdateCount does not advance when a driver calls
		// PostUpdateWorld manually (the rig harness does), which
		// would freeze revisit-delay measurement at zero there.
		private int ecoTick;

		public override void PostUpdateWorld()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null)
				return;
			bool active = config.EcologyEnabled &&
				config.Level != MoonlitNeighborsLevel.Calm;
			if (!active)
			{
				if (wasActive)
				{
					Scheduler.Clear();
					wasActive = false;
					ecoTick = 0;
				}
				return;
			}
			wasActive = true;

			Scheduler.EnsureCapacity(Main.maxNPCs);
			int tick = ++ecoTick;
			Scheduler.BeginTick();
			using (PerfProbe.Start(PerfProbe.Path.EcologySample))
			{
				while (Scheduler.SubjectsThisTick <
						EcologyScheduler.SubjectsPerTick &&
					Scheduler.TryReadSlot(Main.maxNPCs, out int slot))
				{
					NPC npc = Main.npc[slot];
					bool eligible = false;
					int cx = 0, cy = 0, type = -1;
					if (npc != null && npc.active)
					{
						type = npc.type;
						cx = (int)npc.Center.X >>
							EcologyScheduler.BucketCellShift;
						cy = (int)npc.Center.Y >>
							EcologyScheduler.BucketCellShift;
						eligible = Eligible(npc);
					}
					bool selected;
					using (PerfProbe.Start(PerfProbe.Path.EcologyIndex))
						selected = Scheduler.ConsiderSlot(slot,
							eligible, cx, cy, type, tick);
					if (!selected)
						continue;
					// Candidate inspection only (#135): validate
					// who is near, issue nothing. Predator
					// behaviour, when it lands, consumes exactly
					// these bounded candidates.
					while (Scheduler.TryNextCandidate(out int cand))
					{
						if (cand < 0 || cand >= Main.maxNPCs)
							continue;
						NPC other = Main.npc[cand];
						if (other == null || !other.active ||
							Scheduler.IsStale(cand) ||
							other.type != Scheduler.IndexedType(cand))
							continue;
					}
				}
			}
		}

		// Existing eligibility, unchanged: usable (active, not
		// boss/friendly/town, alive, not retreating), a known
		// steerable handling, not a segment or event enemy, not
		// dumb, and not released to Vanilla by any policy layer
		// (#73/#75/#76 editor rules therefore gate sampling too).
		private static bool Eligible(NPC npc)
		{
			if (!BehaviourSystem.Usable(npc))
				return false;
			EnemyTraits traits = TraitClassifier.Classify(npc);
			if (traits.Handling != Handling.Steerable &&
				traits.Handling != Handling.MayFlee)
				return false;
			if (traits.IsSegment || traits.IsEventEnemy)
				return false;
			// One resolver call covers both checks (TierFor and
			// IsReleased are its Tier/Released fields): this runs
			// per slot read, so do not resolve the policy twice.
			var policy = AiPolicy.Resolve(npc, traits);
			return !policy.Released &&
				policy.Tier != Intelligence.Dumb;
		}

		public override void OnWorldUnload()
		{
			Scheduler.Clear();
			wasActive = false;
			ecoTick = 0;
		}

		public override void ClearWorld()
		{
			Scheduler.Clear();
			wasActive = false;
			ecoTick = 0;
		}
	}
}
