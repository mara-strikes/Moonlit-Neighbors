using System;
using System.Collections.Generic;

namespace MoonlitNeighbors.Common.UI
{
	// Local-profile storage for named tweak sets (#178):
	// the serialized sets live in the client config's
	// TweakSets list, one moonlit-tweakset/1 text per set,
	// so a set saved in one world is still there in the
	// next and no world file or sharing service is touched.
	// This layer is pure list logic over those texts: the
	// panel owns reading/writing the config, and a stored
	// text that no longer parses is reported, never
	// half-loaded or silently dropped.
	public static class TweakSetStore
	{
		public const int MaxSets = 32;

		public enum SaveResult
		{
			Saved,
			Replaced, // same name: the old set is overwritten
			Full,
			Invalid
		}

		// Save a named, non-empty set. Saving under a name
		// that already exists (any case) replaces that set
		// in place, so re-saving an edited draft updates it
		// instead of piling up near-duplicates.
		public static SaveResult Save(IList<string> stored,
			TweakSet set)
		{
			if (stored == null || set == null ||
				!set.HasValidName || set.Count == 0)
				return SaveResult.Invalid;
			for (int i = 0; i < stored.Count; i++)
			{
				if (TweakSet.TryDeserialize(stored[i],
						out TweakSet existing, out _) &&
					string.Equals(existing.Name, set.Name,
						StringComparison.OrdinalIgnoreCase))
				{
					stored[i] = set.Serialize();
					return SaveResult.Replaced;
				}
			}
			if (stored.Count >= MaxSets)
				return SaveResult.Full;
			stored.Add(set.Serialize());
			return SaveResult.Saved;
		}

		// Load the set at a stored index. A malformed entry
		// fails whole with the parser's reason, exactly as
		// TryDeserialize refuses a half-loaded set.
		public static bool TryLoad(IList<string> stored,
			int index, out TweakSet set, out string error)
		{
			set = null;
			error = null;
			if (stored == null || index < 0 ||
				index >= stored.Count)
			{
				error = "no such set";
				return false;
			}
			return TweakSet.TryDeserialize(stored[index],
				out set, out error);
		}

		// Display name per stored entry; unreadable entries
		// stay visible (and deletable) instead of vanishing
		// from the cycle.
		public static string NameAt(IList<string> stored,
			int index) =>
			TryLoad(stored, index, out TweakSet set, out _)
				? set.Name : "(unreadable set)";

		public static bool RemoveAt(IList<string> stored,
			int index)
		{
			if (stored == null || index < 0 ||
				index >= stored.Count)
				return false;
			stored.RemoveAt(index);
			return true;
		}

		// Next index in the saved-set cycle, wrapping;
		// -1 when nothing is saved.
		public static int NextIndex(int current, int count) =>
			count <= 0 ? -1
				: current < 0 || current + 1 >= count
					? 0 : current + 1;
	}
}
