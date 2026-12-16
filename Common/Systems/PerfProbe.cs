using System;
using System.Diagnostics;
using System.Text;

namespace MoonlitNeighbors.Common.Systems
{
	// Per-path percentile + allocation instrumentation (#69).
	//
	// PerfSystem.FrameMsEma is a whole-frame average: it cannot say
	// WHICH system owns a p99 spike, and an average hides the spike
	// entirely. This probe times named hot paths individually with
	// a stopwatch and a per-thread GC allocation delta, keeps the
	// raw samples, and reports p50/p95/p99/max plus allocation
	// totals, so later fixes grade against a baseline instead of
	// a vibe.
	//
	// Cost when disabled: one bool check per scope. The probe is
	// only enabled by the test harness (HYSTEST_PERF); normal play
	// never pays for sample storage. Vanilla compatibility is
	// untouched: this observes the systems, it does not change
	// what they do.
	public static class PerfProbe
	{
		public enum Path
		{
			ScentSystem,
			ScentThink,
			BehaviourLeaders,
			BehaviourSkirmishes,
			BehaviourFarPressure,
			RaidSystem,
			EcologySample,
			EcologyIndex,
			Count
		}

		private const int MaxSamples = 1 << 18;

		private static readonly long[][] ElapsedTicks =
			new long[(int)Path.Count][];
		private static readonly long[][] AllocBytes =
			new long[(int)Path.Count][];
		private static readonly int[] SampleCount =
			new int[(int)Path.Count];
		private static readonly long[] Dropped =
			new long[(int)Path.Count];

		static PerfProbe()
		{
			for (int i = 0; i < (int)Path.Count; i++)
			{
				ElapsedTicks[i] = new long[MaxSamples];
				AllocBytes[i] = new long[MaxSamples];
			}
		}

		public static bool Enabled;

		public static void Reset()
		{
			Array.Clear(SampleCount, 0, SampleCount.Length);
			Array.Clear(Dropped, 0, Dropped.Length);
		}

		public static PerfScope Start(Path path) =>
			Enabled ? new PerfScope(path) : default;

		internal static void Record(Path path, long elapsed, long alloc)
		{
			int i = (int)path;
			int n = SampleCount[i];
			if (n >= MaxSamples)
			{
				Dropped[i]++;
				return;
			}
			ElapsedTicks[i][n] = elapsed;
			AllocBytes[i][n] = alloc;
			SampleCount[i] = n + 1;
		}

		private static double Percentile(long[] sorted, double p)
		{
			if (sorted.Length == 0)
				return 0;
			int rank = (int)Math.Ceiling(p / 100.0 * sorted.Length);
			if (rank < 1)
				rank = 1;
			if (rank > sorted.Length)
				rank = sorted.Length;
			return sorted[rank - 1] * 1000000.0 / Stopwatch.Frequency;
		}

		// One line per path with samples:
		// perfbase path=X samples=N p50us=A p95us=B p99us=C maxUs=D
		//   allocTotal=B0 allocPerCall=B1 dropped=D1
		public static string Report()
		{
			var sb = new StringBuilder();
			for (int i = 0; i < (int)Path.Count; i++)
			{
				int n = SampleCount[i];
				if (n == 0)
					continue;
				long[] sorted = new long[n];
				Array.Copy(ElapsedTicks[i], sorted, n);
				Array.Sort(sorted);
				long allocTotal = 0;
				for (int k = 0; k < n; k++)
					allocTotal += AllocBytes[i][k];
				if (sb.Length > 0)
					sb.Append('\n');
				sb.Append("perfbase path=").Append(((Path)i).ToString());
				sb.Append(" samples=").Append(n);
				sb.Append(" p50us=").Append(Percentile(sorted, 50).ToString("F1"));
				sb.Append(" p95us=").Append(Percentile(sorted, 95).ToString("F1"));
				sb.Append(" p99us=").Append(Percentile(sorted, 99).ToString("F1"));
				sb.Append(" maxUs=").Append(
					(sorted[n - 1] * 1000000.0 / Stopwatch.Frequency)
						.ToString("F1"));
				sb.Append(" allocTotal=").Append(allocTotal);
				sb.Append(" allocPerCall=").Append(
					(allocTotal / (double)n).ToString("F1"));
				sb.Append(" dropped=").Append(Dropped[i]);
			}
			return sb.ToString();
		}
	}

	// Timing scope: construct via PerfProbe.Start, dispose at the
	// end of the measured block. A default (disabled) scope is a
	// no-op on Dispose.
	public struct PerfScope : IDisposable
	{
		private readonly PerfProbe.Path path;
		private readonly long startTicks;
		private readonly long startAlloc;
		private readonly bool active;

		internal PerfScope(PerfProbe.Path path)
		{
			this.path = path;
			active = true;
			startAlloc = GC.GetAllocatedBytesForCurrentThread();
			startTicks = Stopwatch.GetTimestamp();
		}

		public void Dispose()
		{
			if (!active)
				return;
			long elapsed = Stopwatch.GetTimestamp() - startTicks;
			long alloc = GC.GetAllocatedBytesForCurrentThread() - startAlloc;
			PerfProbe.Record(path, elapsed, alloc);
		}
	}
}
