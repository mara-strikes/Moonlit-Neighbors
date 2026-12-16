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

	public static class AiNumeric
	{
		public const int FieldCount = 3;
		// Version written for the numeric world keys. Version 1
		// saves have no numeric keys and load as "no overrides".
		public const int WorldDataVersion = 2;
		private const int MaxStoredRules =
			AiSettingsSystem.MaxTypeRules * FieldCount;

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
		}

		public static void ClearSession()
		{
			SessionRules.Clear();
			for (int f = 0; f < FieldCount; f++)
				SessionAll[f] = -1f;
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
