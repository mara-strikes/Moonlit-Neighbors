using System;
using System.Collections.Generic;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.NPCs;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace MoonlitNeighbors.Common.Systems
{
	// Sparse per-creature numeric overrides (#114): the shared
	// numeric resolver the #115/#116 consumers will read. Each
	// field resolves independently through Session > World >
	// Server > built-in default, the same layer order as the
	// enum policy (#73/#74), and within a layer a per-type
	// exception beats that layer's All default without touching
	// any other type. Unset inherits; zero is a stored value
	// wherever the field permits it (all three do). Stored at
	// rest by stable identity (mod + internal name) exactly
	// like StoredAiRule, compiled to flat type-indexed tables
	// on change: warmed reads are array indexing only, no
	// dictionaries, no strings, no allocation.
	//
	// Nothing reads these values yet, and the feature is off
	// by default (NumericRulesEnabled): with it off, or on
	// Calm, or for a type set to Vanilla, every resolve returns
	// the built-in default, identical to today.
	public enum NumericField
	{
		HungerRate,
		PreyPreferenceWeight,
		HomeRadiusTiles
	}

	// One stored override, stable identity form (#74).
	public struct StoredNumericRule
	{
		public string Mod;
		public string Name;
		public int Field; // NumericField
		public float Value;
	}

	public struct EffectiveNumeric
	{
		public float Value;
		public PolicyLayer Layer;
		public PolicySourceKind SourceKind;
	}

	// One sparse field edit inside an atomic batch (#115):
	// set a value, or null to clear back to Inherit.
	public struct NumericChange
	{
		public int Type;
		public NumericField Field;
		public AiScope Scope;
		public float? Value;
	}

	public static class AiNumeric
	{
		public const int FieldCount = 3;
		// Version written for the numeric world keys. Version 1
		// saves have no numeric keys and load as "no overrides".
		public const int WorldDataVersion = 2;
		private const int MaxStoredRules =
			AiSettingsSystem.MaxTypeRules * FieldCount;

		// Atomic batches (#115) reuse the enum editor's bound
		// (#80) and snapshot cap, so a paste/sync packet stays
		// the same size class as the enum snapshot.
		public const int MaxBatchChanges = 64;
		public const int MaxSnapshotRules = 1536;

		private struct NumericUndoEntry
		{
			// One accepted batch, reverted together or not at
			// all, mirroring AiMutation's undo entries (#80).
			public NumericChange[] Changes;
			public float?[] PreviousValues;
			public int RevisionAfter;
		}

		private static readonly Dictionary<int, NumericUndoEntry>
			UndoBySender = new Dictionary<int, NumericUndoEntry>();

		private sealed class NumericLayer
		{
			// Per-field All default; -1 means unset (all field
			// bounds start at 0, so -1 can never be a value).
			public readonly float[] All = { -1f, -1f, -1f };
			private float[][] values = new float[0][];
			private bool[][] has = new bool[0][];

			public void Compile(int capacity, int[] typeIds, int[] fields,
				float[] settings)
			{
				int size = Math.Max(capacity - PolicyLayerRules.MinType, 0);
				var nextValues = new float[FieldCount][];
				var nextHas = new bool[FieldCount][];
				for (int f = 0; f < FieldCount; f++)
				{
					nextValues[f] = new float[size];
					nextHas[f] = new bool[size];
				}
				if (typeIds != null && fields != null && settings != null)
				{
					int n = Math.Min(typeIds.Length,
						Math.Min(fields.Length, settings.Length));
					for (int i = 0; i < n; i++)
					{
						int field = fields[i];
						if (field < 0 || field >= FieldCount)
							continue;
						if (!TryClamp((NumericField)field, settings[i], out float v))
							continue; // NaN/Infinity never compiles in
						int idx = typeIds[i] - PolicyLayerRules.MinType;
						if (idx < 0 || idx >= size)
							continue; // unloaded content: stored, inactive
						nextValues[field][idx] = v;
						nextHas[field][idx] = true;
					}
				}
				values = nextValues;
				has = nextHas;
			}

			public bool TryType(int type, int field, out float value)
			{
				value = 0f;
				int idx = type - PolicyLayerRules.MinType;
				if (field < 0 || field >= FieldCount ||
					field >= has.Length || idx < 0 ||
					idx >= has[field].Length || !has[field][idx])
					return false;
				value = values[field][idx];
				return true;
			}

			public void Clear()
			{
				for (int f = 0; f < FieldCount; f++)
					All[f] = -1f;
				values = new float[0][];
				has = new bool[0][];
			}
		}

		private static readonly NumericLayer ServerLayer = new NumericLayer();
		private static readonly NumericLayer WorldLayer = new NumericLayer();
		private static readonly NumericLayer SessionLayer = new NumericLayer();

		private static readonly List<StoredNumericRule> WorldRules =
			new List<StoredNumericRule>();
		private static readonly List<StoredNumericRule> SessionRules =
			new List<StoredNumericRule>();
		private static readonly float[] WorldAll = { -1f, -1f, -1f };
		private static readonly float[] SessionAll = { -1f, -1f, -1f };

		public static int WorldStoredCount => WorldRules.Count;

		// ---- field definitions (#114) ----
		// HungerRate: hunger points gained per second while a
		// future consumer tracks hunger. 0 is permitted and
		// means "never gets hungry", distinct from unset.
		// PreyPreferenceWeight: dimensionless 0..4 weight a
		// future prey-choice consumer applies; 0 is permitted
		// and means "no preference", 1 is the neutral built-in.
		// HomeRadiusTiles: home-territory radius in tiles;
		// 0 is permitted and means "no home territory".
		// Reset semantics everywhere: clearing an override
		// (Inherit) removes the stored entry and falls through
		// to the next layer; there is no reset-to-zero shortcut
		// because zero is a real value, not the absence of one.

		public static float MinValue(NumericField field) => 0f;

		public static float MaxValue(NumericField field) => field switch
		{
			NumericField.HungerRate => 10f,          // points per second
			NumericField.PreyPreferenceWeight => 4f, // dimensionless
			NumericField.HomeRadiusTiles => 300f,    // tiles
			_ => 0f
		};

		public static float BuiltInDefault(NumericField field) => field switch
		{
			NumericField.HungerRate => 0.2f,
			NumericField.PreyPreferenceWeight => 1f,
			NumericField.HomeRadiusTiles => 24f,
			_ => 0f
		};

		public static float StepValue(NumericField field) => field switch
		{
			NumericField.HungerRate => 0.05f,
			NumericField.PreyPreferenceWeight => 0.1f,
			NumericField.HomeRadiusTiles => 2f,
			_ => 0f
		};

		// Finite values clamp into bounds; NaN and Infinity are
		// rejected outright so a corrupt save or packet can
		// never poison a consumer's maths.
		public static bool TryClamp(NumericField field, float value,
			out float clamped)
		{
			clamped = 0f;
			if (!Enum.IsDefined(typeof(NumericField), field) ||
				float.IsNaN(value) || float.IsInfinity(value))
				return false;
			clamped = Math.Clamp(value, MinValue(field), MaxValue(field));
			return true;
		}

		private static bool TryClampAll(int field, float value,
			out float clamped)
		{
			clamped = -1f;
			if (field < 0 || field >= FieldCount ||
				float.IsNaN(value) || float.IsInfinity(value) ||
				value < 0f)
				return false; // -1 (and any negative) means unset
			clamped = Math.Clamp(value,
				MinValue((NumericField)field),
				MaxValue((NumericField)field));
			return true;
		}

		// ---- warmed read path: no allocation, no strings ----

		public static EffectiveNumeric Resolve(int type, NumericField field)
		{
			float builtin = BuiltInDefault(field);
			var result = new EffectiveNumeric
			{
				Value = builtin,
				Layer = PolicyLayer.None,
				SourceKind = PolicySourceKind.Inherited
			};
			if (field < NumericField.HungerRate ||
				field > NumericField.HomeRadiusTiles)
				return result;
			// Off path: rules disabled, Calm, or a Vanilla
			// release all resolve exactly to the built-in
			// default, so enabling nothing changes nothing.
			var config = ModContent.GetInstance<
				MoonlitNeighborsServerConfig>();
			if (config == null || !config.NumericRulesEnabled ||
				config.Level == MoonlitNeighborsLevel.Calm)
				return result;
			if (AiPolicy.TypeSetToVanilla(type))
				return result;
			int f = (int)field;
			if (TryLayer(SessionLayer, PolicyLayer.Session, type, f,
					ref result))
				return result;
			if (TryLayer(WorldLayer, PolicyLayer.World, type, f,
					ref result))
				return result;
			TryLayer(ServerLayer, PolicyLayer.Server, type, f,
				ref result);
			return result;
		}

		private static bool TryLayer(NumericLayer layer, PolicyLayer which,
			int type, int field, ref EffectiveNumeric result)
		{
			if (layer.TryType(type, field, out float byType))
			{
				result.Value = byType;
				result.Layer = which;
				result.SourceKind = PolicySourceKind.Type;
				return true;
			}
			float all = layer.All[field];
			if (all >= 0f)
			{
				result.Value = all;
				result.Layer = which;
				result.SourceKind = PolicySourceKind.All;
				return true;
			}
			return false;
		}

		// ---- stored-rule writes (validated, compiled once) ----

		private static bool SetInList(List<StoredNumericRule> rules,
			int type, NumericField field, float? value)
		{
			if (!Enum.IsDefined(typeof(NumericField), field))
				return false;
			float clamped = 0f;
			if (value.HasValue &&
				!TryClamp(field, value.Value, out clamped))
				return false;
			if (!AiSettingsSystem.TryIdentity(type,
					out string mod, out string name))
				return false;
			int f = (int)field;
			for (int i = 0; i < rules.Count; i++)
			{
				StoredNumericRule r = rules[i];
				if (r.Field == f && r.Mod == mod && r.Name == name)
				{
					if (!value.HasValue)
						rules.RemoveAt(i); // clear: back to inherit
					else
					{
						r.Value = clamped;
						rules[i] = r;
					}
					return true;
				}
			}
			if (!value.HasValue)
				return true;
			if (rules.Count >= MaxStoredRules)
				return false;
			rules.Add(new StoredNumericRule
			{
				Mod = mod, Name = name, Field = f, Value = clamped
			});
			return true;
		}

		public static bool TrySetWorld(int type, NumericField field,
			float? value)
		{
			if (!SetInList(WorldRules, type, field, value))
				return false;
			CompileWorld();
			return true;
		}

		public static bool TrySetSession(int type, NumericField field,
			float? value)
		{
			if (!SetInList(SessionRules, type, field, value))
				return false;
			CompileSession();
			return true;
		}

		public static bool TrySet(int type, NumericField field,
			AiScope scope, float? value)
		{
			if (!Enum.IsDefined(typeof(AiScope), scope))
				return false;
			return scope == AiScope.World
				? TrySetWorld(type, field, value)
				: TrySetSession(type, field, value);
		}

		// Stored value at one layer, or null when unset there.
		// Editor-facing only: never on the warmed read path.
		public static float? GetStored(int type, NumericField field,
			AiScope scope)
		{
			if (!Enum.IsDefined(typeof(NumericField), field) ||
				!AiSettingsSystem.TryIdentity(type,
					out string mod, out string name))
				return null;
			List<StoredNumericRule> rules =
				scope == AiScope.World ? WorldRules : SessionRules;
			int f = (int)field;
			for (int i = 0; i < rules.Count; i++)
			{
				StoredNumericRule r = rules[i];
				if (r.Field == f && r.Mod == mod && r.Name == name)
					return r.Value;
			}
			return null;
		}

		public static bool SetWorldAll(NumericField field, float? value)
		{
			if (!Enum.IsDefined(typeof(NumericField), field))
				return false;
			int f = (int)field;
			if (!value.HasValue)
				WorldAll[f] = -1f;
			else if (TryClampAll(f, value.Value, out float clamped))
				WorldAll[f] = clamped;
			else
				return false;
			CompileWorld();
			return true;
		}

		public static bool SetSessionAll(NumericField field, float? value)
		{
			if (!Enum.IsDefined(typeof(NumericField), field))
				return false;
			int f = (int)field;
			if (!value.HasValue)
				SessionAll[f] = -1f;
			else if (TryClampAll(f, value.Value, out float clamped))
				SessionAll[f] = clamped;
			else
				return false;
			CompileSession();
			return true;
		}

		// ---- validated mutation entry points (#114) ----
		// Mirrors AiMutation's split: TryApply authorizes like
		// the enum editor (host/single-player only, server owns
		// the decision); TryApplyValidated is the core the rig
		// fixtures drive on a dedicated server.

		public static MutationResult TryApply(int type, NumericField field,
			AiScope scope, float? value, int expectedRevision, int sender)
		{
			if (!AiMutation.CanEdit(sender))
				return MutationResult.Denied;
			return TryApplyValidated(type, field, scope, value,
				expectedRevision);
		}

		public static MutationResult TryApplyValidated(int type,
			NumericField field, AiScope scope, float? value,
			int expectedRevision)
		{
			if (!Enum.IsDefined(typeof(NumericField), field) ||
				!Enum.IsDefined(typeof(AiScope), scope))
				return MutationResult.Invalid;
			if (value.HasValue &&
				!TryClamp(field, value.Value, out _))
				return MutationResult.Invalid;
			if (!AiSettingsSystem.TryIdentity(type, out _, out _))
				return MutationResult.Invalid;
			if (expectedRevision != AiPolicy.Revision)
				return MutationResult.StaleRevision;
			return TrySet(type, field, scope, value)
				? MutationResult.Applied : MutationResult.Invalid;
		}

		// Server-validated delta applied on a client (#114):
		// ranges rechecked, non-finite values dropped.
		public static void ApplyDeltaValidated(int type,
			NumericField field, AiScope scope, float? value)
		{
			if (!Enum.IsDefined(typeof(NumericField), field) ||
				!Enum.IsDefined(typeof(AiScope), scope))
				return;
			if (value.HasValue &&
				!TryClamp(field, value.Value, out _))
				return;
			TrySet(type, field, scope, value);
		}

		// ---- atomic batches (#115) ----
		// Bounded sparse field edits validated as one unit:
		// identity, field, scope, finiteness and a single
		// expected revision are all checked before any field
		// is applied, so a stale, unauthorized, oversized or
		// malformed batch changes nothing, including the
		// revision. One accepted batch compiles each touched
		// layer once (one revision bump per layer) and
		// leaves one undo entry covering the whole batch
		// (#80 pattern).
		// Unknown payloads are rejected, never partially read
		// into fields: callers must not hand us a batch whose
		// length or members they have not fully parsed.

		public static MutationResult TryApplyBatch(
			NumericChange[] changes, int expectedRevision, int sender)
		{
			if (!AiMutation.CanEdit(sender))
				return MutationResult.Denied;
			return TryApplyBatchValidated(changes, expectedRevision,
				sender);
		}

		public static MutationResult TryApplyBatchValidated(
			NumericChange[] changes, int expectedRevision, int sender)
		{
			if (!ValidateBatch(changes, out _))
				return MutationResult.Invalid;
			if (expectedRevision != AiPolicy.Revision)
				return MutationResult.StaleRevision;
			// Capture previous values before touching anything,
			// so undo restores the exact pre-batch state.
			var previous = new float?[changes.Length];
			for (int i = 0; i < changes.Length; i++)
				previous[i] = GetStored(changes[i].Type,
					changes[i].Field, changes[i].Scope);
			if (!ApplyBatch(changes))
			{
				// Capacity can only fail at this point if the
				// stored lists are already full; roll back.
				ApplyBatchValues(changes, previous);
				return MutationResult.Invalid;
			}
			UndoBySender[sender] = new NumericUndoEntry
			{
				Changes = changes,
				PreviousValues = previous,
				RevisionAfter = AiPolicy.Revision
			};
			return MutationResult.Applied;
		}

		// Client-side mirror of an accepted server batch:
		// the whole batch is validated first, then applied
		// with one compile per touched layer. A malformed
		// mirror changes nothing locally either.
		public static void ApplyBatchDeltaValidated(
			NumericChange[] changes)
		{
			if (!ValidateBatch(changes, out _))
				return;
			ApplyBatch(changes);
		}

		public static MutationResult UndoBatchValidated(int sender) =>
			UndoBatchValidated(sender, out _);

		// The reverted batch is handed back so the server can
		// publish it once as a delta (#115), exactly like an
		// accepted apply.
		public static MutationResult UndoBatchValidated(int sender,
			out NumericChange[] reverted)
		{
			reverted = null;
			if (!UndoBySender.TryGetValue(sender,
				out NumericUndoEntry entry))
				return MutationResult.Invalid;
			// Undo only reverts the sender's own last accepted
			// batch, and only while it is still current: any
			// later accepted change (enum or numeric, they
			// share the revision) makes it stale.
			if (entry.RevisionAfter != AiPolicy.Revision)
				return MutationResult.StaleRevision;
			var undoChanges = new NumericChange[entry.Changes.Length];
			for (int i = entry.Changes.Length - 1; i >= 0; i--)
			{
				NumericChange c = entry.Changes[i];
				c.Value = entry.PreviousValues[i];
				undoChanges[entry.Changes.Length - 1 - i] = c;
			}
			if (!ApplyBatch(undoChanges))
				return MutationResult.Invalid;
			reverted = undoChanges;
			UndoBySender.Remove(sender);
			return MutationResult.Applied;
		}

		public static MutationResult UndoBatch(int sender) =>
			UndoBatch(sender, out _);

		public static MutationResult UndoBatch(int sender,
			out NumericChange[] reverted)
		{
			reverted = null;
			if (!AiMutation.CanEdit(sender))
				return MutationResult.Denied;
			return UndoBatchValidated(sender, out reverted);
		}

		public static void ClearUndo(int sender) =>
			UndoBySender.Remove(sender);

		public static void ClearAllUndo() => UndoBySender.Clear();

		// Whole-batch validation with no side effects: bound,
		// non-empty, every member's field/scope/identity and
		// value finiteness, no duplicate (type, field, scope)
		// key, and room in the stored lists for every new
		// entry. Duplicate keys are malformed: which of two
		// values for one field should win is not ours to guess.
		private static bool ValidateBatch(NumericChange[] changes,
			out bool[] isNew)
		{
			isNew = null;
			if (changes == null || changes.Length == 0 ||
				changes.Length > MaxBatchChanges)
				return false;
			isNew = new bool[changes.Length];
			int worldNew = 0;
			int sessionNew = 0;
			for (int i = 0; i < changes.Length; i++)
			{
				NumericChange c = changes[i];
				if (!Enum.IsDefined(typeof(NumericField), c.Field) ||
					!Enum.IsDefined(typeof(AiScope), c.Scope))
					return false;
				if (c.Value.HasValue &&
					!TryClamp(c.Field, c.Value.Value, out _))
					return false;
				if (!AiSettingsSystem.TryIdentity(c.Type,
						out _, out _))
					return false;
				for (int j = 0; j < i; j++)
				{
					NumericChange other = changes[j];
					if (other.Type == c.Type &&
						other.Field == c.Field &&
						other.Scope == c.Scope)
						return false;
				}
				if (c.Value.HasValue &&
					!GetStored(c.Type, c.Field, c.Scope).HasValue)
				{
					isNew[i] = true;
					if (c.Scope == AiScope.World)
						worldNew++;
					else
						sessionNew++;
				}
			}
			if (WorldRules.Count + worldNew > MaxStoredRules ||
				SessionRules.Count + sessionNew > MaxStoredRules)
				return false;
			return true;
		}

		// Apply a validated batch: stored lists change first,
		// then each touched layer compiles exactly once, so
		// one compile per touched layer publishes the batch.
		// A batch spanning both scopes compiles each layer
		// once (two revision bumps in total): the revision is
		// shared with the enum editor, so a cross-scope batch
		// is two layer publishes, never a half-visible one,
		// because the stored lists already changed together
		// before either compile ran. The fixture's valid
		// batches are single-scope and publish exactly once.
		private static bool ApplyBatch(NumericChange[] changes)
		{
			bool ok = true;
			for (int i = 0; i < changes.Length; i++)
			{
				NumericChange c = changes[i];
				if (!SetInList(c.Scope == AiScope.World
						? WorldRules : SessionRules,
					c.Type, c.Field, c.Value))
					ok = false;
			}
			CompileBatch(changes);
			return ok;
		}

		private static void ApplyBatchValues(NumericChange[] changes,
			float?[] values)
		{
			var restore = new NumericChange[changes.Length];
			for (int i = 0; i < changes.Length; i++)
			{
				restore[i] = changes[i];
				restore[i].Value = values[i];
			}
			ApplyBatch(restore);
		}

		private static void CompileBatch(NumericChange[] changes)
		{
			bool world = false;
			bool session = false;
			for (int i = 0; i < changes.Length; i++)
			{
				if (changes[i].Scope == AiScope.World)
					world = true;
				else
					session = true;
			}
			if (world)
				CompileWorld();
			if (session)
				CompileSession();
		}

		// Stored world rules for the late-joiner snapshot
		// (#115): bounded by the stored-rule cap, world
		// values only. Session rules are host-scoped state
		// and never travel in the snapshot section.
		public static int SnapshotWorldRules(StoredNumericRule[] into)
		{
			if (into == null)
				return 0;
			int n = Math.Min(into.Length, WorldRules.Count);
			n = Math.Min(n, MaxSnapshotRules);
			for (int i = 0; i < n; i++)
				into[i] = WorldRules[i];
			return n;
		}

		// One world rule from a snapshot section (#115),
		// revalidated exactly like a delta value. Identity
		// is by live type id here; the stored form resolves
		// through CompileWorld's mod+name path. The packet
		// path uses the whole-section form below; this stays
		// for fixtures and single-entry callers.
		public static void ApplySnapshotRule(int type,
			NumericField field, float value)
		{
			if (!Enum.IsDefined(typeof(NumericField), field))
				return;
			if (!TryClamp(field, value, out float clamped))
				return;
			if (type < PolicyLayerRules.MinType)
				return; // unknown id from a foreign snapshot
			if (!SetInList(WorldRules, type, field, clamped))
				return;
		}

		public static void CompileWorldAfterSnapshot() => CompileWorld();

		// Whole snapshot section (#115), parsed by the caller
		// before this runs: bounded by the stored-rule cap,
		// not the interactive batch cap (a late joiner may
		// legitimately receive far more than 64 stored world
		// rules). Every entry is validated first; a malformed
		// section changes nothing, a valid one compiles once.
		public static void ApplySnapshotValidated(
			NumericChange[] entries)
		{
			if (entries == null || entries.Length == 0 ||
				entries.Length > MaxSnapshotRules)
				return;
			int worldFresh = 0;
			int sessionFresh = 0;
			for (int i = 0; i < entries.Length; i++)
			{
				NumericChange c = entries[i];
				if (!Enum.IsDefined(typeof(NumericField), c.Field) ||
					!Enum.IsDefined(typeof(AiScope), c.Scope) ||
					!c.Value.HasValue ||
					!TryClamp(c.Field, c.Value.Value, out _))
					return;
				if (!AiSettingsSystem.TryIdentity(c.Type,
						out _, out _))
					return;
				for (int j = 0; j < i; j++)
				{
					NumericChange other = entries[j];
					if (other.Type == c.Type &&
						other.Field == c.Field &&
						other.Scope == c.Scope)
						return;
				}
				if (!GetStored(c.Type, c.Field, c.Scope).HasValue)
				{
					if (c.Scope == AiScope.World)
						worldFresh++;
					else
						sessionFresh++;
				}
			}
			if (WorldRules.Count + worldFresh > MaxStoredRules ||
				SessionRules.Count + sessionFresh > MaxStoredRules)
				return;
			ApplyBatch(entries);
		}

		// ---- compilation (once per change, never per tick) ----

		private static void CompileList(NumericLayer layer,
			List<StoredNumericRule> rules)
		{
			int capacity = Math.Max(NPCLoader.NPCCount, 0);
			var ids = new int[rules.Count];
			var fields = new int[rules.Count];
			var settings = new float[rules.Count];
			int n = 0;
			for (int i = 0; i < rules.Count; i++)
			{
				StoredNumericRule r = rules[i];
				// Missing content stays stored and inactive;
				// if the mod returns, the next compile
				// reactivates the rule untouched (#74).
				if (!AiSettingsSystem.TryResolveType(r.Mod, r.Name,
						out int type))
					continue;
				ids[n] = type;
				fields[n] = r.Field;
				settings[n] = r.Value;
				n++;
			}
			layer.Compile(capacity,
				n == ids.Length ? ids : Trim(ids, n),
				n == fields.Length ? fields : Trim(fields, n),
				n == settings.Length ? settings : Trim(settings, n));
		}

		private static T[] Trim<T>(T[] source, int n)
		{
			var result = new T[n];
			Array.Copy(source, result, n);
			return result;
		}

		public static void CompileWorld()
		{
			for (int f = 0; f < FieldCount; f++)
			{
				WorldLayer.All[f] = TryClampAll(f, WorldAll[f],
					out float clamped) ? clamped : -1f;
			}
			CompileList(WorldLayer, WorldRules);
			AiPolicy.BumpRevision();
		}

		public static void CompileSession()
		{
			for (int f = 0; f < FieldCount; f++)
			{
				SessionLayer.All[f] = TryClampAll(f, SessionAll[f],
					out float clamped) ? clamped : -1f;
			}
			CompileList(SessionLayer, SessionRules);
			AiPolicy.BumpRevision();
		}

		// Server layer compile entry, shared by the native
		// config refresh and the rig fixtures (the same shape
		// as AiPolicy's layer Compile calls in fixtures).
		// allValues is per-field, -1 for unset.
		public static void CompileServerLayer(int capacity, int[] typeIds,
			int[] fields, float[] settings, float[] allValues)
		{
			ServerLayer.Clear();
			if (allValues != null)
			{
				for (int f = 0; f < FieldCount &&
					f < allValues.Length; f++)
				{
					if (TryClampAll(f, allValues[f], out float clamped))
						ServerLayer.All[f] = clamped;
				}
			}
			ServerLayer.Compile(capacity, typeIds, fields, settings);
			AiPolicy.BumpRevision();
		}

		public static void RefreshServer()
		{
			var config = ModContent.GetInstance<
				MoonlitNeighborsServerConfig>();
			if (config == null)
			{
				ServerLayer.Clear();
				return;
			}
			int capacity = NPCLoader.NPCCount;
			int count = config.NumericTypeRules?.Count ?? 0;
			if (count > AiSettingsSystem.MaxTypeRules)
				count = AiSettingsSystem.MaxTypeRules;
			var ids = new int[count];
			var fields = new int[count];
			var settings = new float[count];
			int n = 0;
			if (config.NumericTypeRules != null)
			{
				for (int i = 0; i < count; i++)
				{
					var rule = config.NumericTypeRules[i];
					if (rule == null || rule.Npc == null ||
						!rule.HasValue)
						continue;
					int type = rule.Npc.Type;
					if (type < 0)
						continue; // unloaded content: inactive
					if (!Enum.IsDefined(typeof(NumericField),
							rule.Field))
						continue;
					if (!TryClamp(rule.Field, rule.Value, out float v))
						continue;
					ids[n] = type;
					fields[n] = (int)rule.Field;
					settings[n] = v;
					n++;
				}
			}
			var alls = new[]
			{
				config.HungerRateAll,
				config.PreyPreferenceWeightAll,
				config.HomeRadiusAll
			};
			CompileServerLayer(capacity,
				n == ids.Length ? ids : Trim(ids, n),
				n == fields.Length ? fields : Trim(fields, n),
				n == settings.Length ? settings : Trim(settings, n),
				alls);
		}

		// ---- lifecycle (AiSettingsSystem funnels here) ----

		public static void ClearWorldData()
		{
			WorldRules.Clear();
			for (int f = 0; f < FieldCount; f++)
				WorldAll[f] = -1f;
			ClearAllUndo();
		}

		public static void ClearSession()
		{
			SessionRules.Clear();
			for (int f = 0; f < FieldCount; f++)
				SessionAll[f] = -1f;
			ClearAllUndo();
			CompileSession();
		}

		public static void AppendWorldData(TagCompound tag)
		{
			tag["aiNumericVersion"] = WorldDataVersion;
			var list = new List<TagCompound>();
			for (int i = 0; i < WorldRules.Count; i++)
			{
				StoredNumericRule r = WorldRules[i];
				list.Add(new TagCompound
				{
					["mod"] = r.Mod ?? "",
					["name"] = r.Name ?? "",
					["field"] = r.Field,
					["value"] = r.Value
				});
			}
			tag["aiNumericRules"] = list;
			for (int f = 0; f < FieldCount; f++)
				tag["aiNumericAll" + f] = WorldAll[f];
		}

		public static void LoadWorldData(TagCompound tag)
		{
			WorldRules.Clear();
			for (int f = 0; f < FieldCount; f++)
				WorldAll[f] = -1f;
			// Unknown future versions load as zero overrides
			// rather than misreading a changed layout.
			if (tag.ContainsKey("aiNumericVersion") &&
				tag.GetInt("aiNumericVersion") != WorldDataVersion)
				return;
			for (int f = 0; f < FieldCount; f++)
			{
				string key = "aiNumericAll" + f;
				if (tag.ContainsKey(key) &&
					TryClampAll(f, tag.GetFloat(key), out float clamped))
					WorldAll[f] = clamped;
			}
			if (!tag.ContainsKey("aiNumericRules"))
				return;
			foreach (TagCompound entry in
				tag.GetList<TagCompound>("aiNumericRules"))
			{
				if (WorldRules.Count >= MaxStoredRules)
					break;
				string name = entry.GetString("name");
				if (string.IsNullOrEmpty(name))
					continue;
				int field = entry.GetInt("field");
				if (field < 0 || field >= FieldCount)
					continue;
				// Corrupt or hand-edited values are dropped
				// to inherit, never clamped into play:
				// NaN/Infinity fail TryClamp outright, and
				// finite out-of-range values clamp at
				// compile like every other path.
				if (!TryClamp((NumericField)field,
						entry.GetFloat("value"), out float clamped))
					continue;
				WorldRules.Add(new StoredNumericRule
				{
					Mod = entry.GetString("mod") ?? "",
					Name = name,
					Field = field,
					Value = clamped
				});
			}
		}
	}
}
