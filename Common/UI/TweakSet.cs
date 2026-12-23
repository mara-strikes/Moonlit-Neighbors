using System;
using System.Collections.Generic;
using System.Text;
using MoonlitNeighbors.Common.Systems;

namespace MoonlitNeighbors.Common.UI
{
	// A named set of personal creature tweaks (#178): only
	// settings the player explicitly selected, keyed by stable
	// mod + creature name (never by live type id, which
	// reorders when the mod list changes), serialized as plain
	// text for a local profile. No sharing service and no
	// automatic world writes: applying is a previewed,
	// confirmed batch through the #77/#80 mutation path
	// (batch cap, host permission, one-step undo), defaulting
	// to Session scope. Planning is a read: cancelling a
	// preview changes nothing, and a preview built before a
	// concurrent edit applies as StaleRevision, whole.
	public sealed class TweakSet
	{
		// One entry becomes one change in the apply batch, so
		// the set is bounded by the mutation batch cap: an
		// oversized set is refused, never truncated.
		public const int MaxEntries = AiMutation.MaxBatchChanges;
		public const int MaxNameLength = 64;

		public struct Entry
		{
			public string Mod; // "" for vanilla
			public string Name; // stable internal creature name
			public AiRuleKind Kind;
			public int Setting;
		}

		public enum AddResult
		{
			Added,
			Duplicate, // same creature, kind and setting
			Conflict, // same creature and kind, other setting
			Full,
			Invalid
		}

		public enum SkipReason
		{
			MissingMod, // the entry's mod is not loaded
			MissingCreature, // vanilla name no longer resolves
			Conflict, // resolves onto an earlier entry's rule
			Duplicate
		}

		public struct Skip
		{
			public Entry Entry;
			public SkipReason Reason;
		}

		private readonly List<Entry> entries = new List<Entry>();

		public string Name { get; private set; }
		public int Count => entries.Count;
		public Entry EntryAt(int index) => entries[index];

		public TweakSet(string name)
		{
			Name = (name ?? "").Trim();
		}

		public bool HasValidName =>
			Name.Length > 0 && Name.Length <= MaxNameLength &&
			Name.IndexOfAny(new[] { '\t', '\n', '\r' }) < 0;

		// Save one explicitly selected setting for a live type.
		// Identity is captured now, by stable name, so the set
		// survives type-id reordering in another world.
		public AddResult AddExplicit(int type, AiRuleKind kind,
			int setting)
		{
			if (!AiSettingsSystem.TryIdentity(type,
					out string mod, out string name))
				return AddResult.Invalid;
			return AddEntry(mod, name, kind, setting);
		}

		public AddResult AddEntry(string mod, string name,
			AiRuleKind kind, int setting)
		{
			if (string.IsNullOrEmpty(name) ||
				!Enum.IsDefined(typeof(AiRuleKind), kind) ||
				!AiMutation.SettingInRange(kind, setting) ||
				HasControl(mod) || HasControl(name))
				return AddResult.Invalid;
			mod = mod ?? "";
			for (int i = 0; i < entries.Count; i++)
			{
				Entry e = entries[i];
				if (e.Mod == mod && e.Name == name &&
					e.Kind == kind)
					return e.Setting == setting
						? AddResult.Duplicate
						: AddResult.Conflict;
			}
			if (entries.Count >= MaxEntries)
				return AddResult.Full;
			entries.Add(new Entry
			{
				Mod = mod,
				Name = name,
				Kind = kind,
				Setting = setting
			});
			return AddResult.Added;
		}

		private static bool HasControl(string s) =>
			s != null && s.IndexOfAny(
				new[] { '\t', '\n', '\r' }) >= 0;

		// ---- local-profile text form ----
		// moonlit-tweakset/1<TAB><set name>
		// <mod><TAB><creature><TAB><kind><TAB><setting>
		// Fields escape backslash and tab; names with control
		// characters are refused at Add time, so a round trip
		// is exact or the whole text is rejected.
		public string Serialize()
		{
			var sb = new StringBuilder();
			sb.Append("moonlit-tweakset/1\t").Append(Escape(Name));
			for (int i = 0; i < entries.Count; i++)
			{
				Entry e = entries[i];
				sb.Append('\n').Append(Escape(e.Mod)).Append('\t')
					.Append(Escape(e.Name)).Append('\t')
					.Append(e.Kind.ToString()).Append('\t')
					.Append(e.Setting);
			}
			return sb.ToString();
		}

		// Parse a stored set. Any malformed, oversized,
		// duplicate or conflicting line rejects the whole
		// text: a half-loaded set would silently remap the
		// player's intent, which is the failure #178 forbids.
		public static bool TryDeserialize(string text,
			out TweakSet set, out string error)
		{
			set = null;
			error = null;
			if (string.IsNullOrEmpty(text))
			{
				error = "empty";
				return false;
			}
			string[] lines = text.Replace("\r\n", "\n")
				.Split('\n');
			string[] head = lines[0].Split('\t');
			if (head.Length != 2 ||
				head[0] != "moonlit-tweakset/1" ||
				!TryUnescape(head[1], out string setName))
			{
				error = "bad header";
				return false;
			}
			var parsed = new TweakSet(setName);
			if (!parsed.HasValidName)
			{
				error = "bad name";
				return false;
			}
			if (lines.Length - 1 > MaxEntries)
			{
				error = "oversized: " + (lines.Length - 1) +
					" entries, max " + MaxEntries;
				return false;
			}
			for (int i = 1; i < lines.Length; i++)
			{
				string[] f = lines[i].Split('\t');
				if (f.Length != 4 ||
					!TryUnescape(f[0], out string mod) ||
					!TryUnescape(f[1], out string name) ||
					!Enum.TryParse(f[2], out AiRuleKind kind) ||
					!int.TryParse(f[3], out int setting))
				{
					error = "bad line " + (i + 1);
					return false;
				}
				AddResult added = parsed.AddEntry(
					mod, name, kind, setting);
				if (added != AddResult.Added)
				{
					error = "line " + (i + 1) + ": " + added;
					return false;
				}
			}
			set = parsed;
			return true;
		}

		private static string Escape(string s) =>
			(s ?? "").Replace("\\", "\\\\").Replace("\t", "\\t");

		private static bool TryUnescape(string s, out string value)
		{
			value = null;
			var sb = new StringBuilder();
			for (int i = 0; i < s.Length; i++)
			{
				if (s[i] != '\\')
				{
					sb.Append(s[i]);
					continue;
				}
				if (++i >= s.Length)
					return false;
				if (s[i] == '\\')
					sb.Append('\\');
				else if (s[i] == 't')
					sb.Append('\t');
				else
					return false;
			}
			value = sb.ToString();
			return true;
		}

		// ---- preview / apply ----

		// A resolved, previewable apply plan. Entries whose
		// mod or creature is absent in this world, and
		// entries that resolve onto a rule an earlier entry
		// already writes, are named skips, never silent
		// remaps. Preview lines carry before/after values at
		// the chosen scope; Overwrites counts lines that
		// replace a different explicit setting (the conflict
		// the player must see before confirming).
		public sealed class Plan
		{
			public string SetName;
			public AiScope Scope;
			public AiChangeRequest[] Batch;
			public string[] BatchNames; // stable mod/name per change
			public CatalogClipboard.PreviewLine[] Preview;
			public Skip[] Skips;
			public int Overwrites;

			public string FormatPreview()
			{
				var sb = new StringBuilder();
				sb.Append("Tweak set '").Append(SetName)
					.Append("' preview (").Append(Scope)
					.Append("):");
				for (int i = 0; i < Preview.Length; i++)
				{
					sb.Append('\n').Append(
						CatalogClipboard.FormatPreviewLine(
							Preview[i], BatchNames[i]));
					if (Preview[i].Changed &&
						Preview[i].Current != 0)
						sb.Append(" (overwrites explicit)");
				}
				for (int i = 0; i < Skips.Length; i++)
				{
					Skip skip = Skips[i];
					sb.Append('\n').Append(
						skip.Entry.Mod.Length > 0
							? skip.Entry.Mod + "/"
							: "")
						.Append(skip.Entry.Name).Append(' ')
						.Append(skip.Entry.Kind)
						.Append(": skipped (")
						.Append(SkipReasonText(skip.Reason))
						.Append(')');
				}
				return sb.ToString();
			}

			// Host permission, batch cap, stale revision and
			// one-step undo are the mutation layer's, exactly
			// as for a paste batch.
			public MutationResult Apply(int sender) =>
				Batch.Length == 0
					? MutationResult.Invalid
					: AiMutation.ApplyBatch(Batch, sender);

			// Fixture form, mirroring AiMutation's split:
			// validation + apply without the host gate, so
			// the rig can exercise it on a dedicated server.
			public MutationResult ApplyValidated(int sender) =>
				Batch.Length == 0
					? MutationResult.Invalid
					: AiMutation.ApplyBatchValidated(
						Batch, sender);
		}

		public static string SkipReasonText(SkipReason reason)
		{
			switch (reason)
			{
				case SkipReason.MissingMod:
					return "mod not loaded";
				case SkipReason.MissingCreature:
					return "creature not found";
				case SkipReason.Conflict:
					return "conflicts with an earlier entry";
				case SkipReason.Duplicate:
					return "already in the set";
				default:
					return reason.ToString();
			}
		}

		// Resolve the set against this world's content.
		// Default scope is Session: a personal set never
		// writes the world unless the player chooses World.
		public Plan BuildPlan(int expectedRevision,
			AiScope scope = AiScope.Session)
		{
			var batch = new List<AiChangeRequest>();
			var batchNames = new List<string>();
			var skips = new List<Skip>();
			for (int i = 0; i < entries.Count; i++)
			{
				Entry e = entries[i];
				if (!AiSettingsSystem.TryResolveType(
						e.Mod, e.Name, out int type))
				{
					skips.Add(new Skip
					{
						Entry = e,
						Reason = e.Mod.Length > 0
							? SkipReason.MissingMod
							: SkipReason.MissingCreature
					});
					continue;
				}
				bool duplicate = false, conflict = false;
				for (int j = 0; j < batch.Count; j++)
				{
					if (batch[j].Type != type ||
						batch[j].Kind != e.Kind)
						continue;
					if (batch[j].Setting == e.Setting)
						duplicate = true;
					else
						conflict = true;
				}
				if (duplicate || conflict)
				{
					skips.Add(new Skip
					{
						Entry = e,
						Reason = conflict
							? SkipReason.Conflict
							: SkipReason.Duplicate
					});
					continue;
				}
				batchNames.Add(e.Mod.Length > 0
					? e.Mod + "/" + e.Name : e.Name);
				batch.Add(new AiChangeRequest
				{
					Type = type,
					Kind = e.Kind,
					Setting = e.Setting,
					Scope = scope,
					ExpectedRevision = expectedRevision
				});
			}
			AiChangeRequest[] requests = batch.ToArray();
			CatalogClipboard.PreviewLine[] preview =
				CatalogClipboard.BuildPreview(requests);
			int overwrites = 0;
			for (int i = 0; i < preview.Length; i++)
				if (preview[i].Changed &&
					preview[i].Current != 0)
					overwrites++;
			return new Plan
			{
				SetName = Name,
				Scope = scope,
				Batch = requests,
				BatchNames = batchNames.ToArray(),
				Preview = preview,
				Skips = skips.ToArray(),
				Overwrites = overwrites
			};
		}
	}
}
