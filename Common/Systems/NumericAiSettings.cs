using System;
using MoonlitNeighbors.Common.NPCs;

namespace MoonlitNeighbors.Common.Systems
{
	public enum NumericAiField
	{
		HungerRatePer60Ticks,
		PreyPreferenceWeight,
		HomeRadiusTiles,
		PursuitTicks
	}

	public enum NumericAiSource
	{
		BuiltIn,
		Server,
		World,
		Session
	}

	public struct NumericAiValue
	{
		public bool IsSet;
		public float Value;
	}

	public struct NumericAiValues
	{
		public NumericAiValue HungerRatePer60Ticks;
		public NumericAiValue PreyPreferenceWeight;
		public NumericAiValue HomeRadiusTiles;
		public NumericAiValue PursuitTicks;

		public NumericAiValue For(NumericAiField field) =>
			field switch
			{
				NumericAiField.HungerRatePer60Ticks => HungerRatePer60Ticks,
				NumericAiField.PreyPreferenceWeight => PreyPreferenceWeight,
				NumericAiField.HomeRadiusTiles => HomeRadiusTiles,
				NumericAiField.PursuitTicks => PursuitTicks,
				_ => default
			};

		public void Set(NumericAiField field, NumericAiValue value)
		{
			switch (field)
			{
				case NumericAiField.HungerRatePer60Ticks:
					HungerRatePer60Ticks = value;
					break;
				case NumericAiField.PreyPreferenceWeight:
					PreyPreferenceWeight = value;
					break;
				case NumericAiField.HomeRadiusTiles:
					HomeRadiusTiles = value;
					break;
				case NumericAiField.PursuitTicks:
					PursuitTicks = value;
					break;
			}
		}

		public bool IsEmpty =>
			!HungerRatePer60Ticks.IsSet &&
			!PreyPreferenceWeight.IsSet &&
			!HomeRadiusTiles.IsSet && !PursuitTicks.IsSet;
	}

	public struct ResolvedNumericAiValue
	{
		public float Value;
		public NumericAiSource Source;
	}

	public static class NumericAiSettings
	{
		public static float BuiltInDefault(NumericAiField field) =>
			field switch
			{
				NumericAiField.HungerRatePer60Ticks => 1f,
				NumericAiField.PreyPreferenceWeight => 1f,
				NumericAiField.HomeRadiusTiles => 32f,
				NumericAiField.PursuitTicks => Perception.LostTrackTicks,
				_ => 0f
			};

		public static bool IsValidField(NumericAiField field) =>
			field == NumericAiField.HungerRatePer60Ticks ||
			field == NumericAiField.PreyPreferenceWeight ||
			field == NumericAiField.HomeRadiusTiles ||
			field == NumericAiField.PursuitTicks;

		public static bool IsValidValue(NumericAiField field, float value)
		{
			if (float.IsNaN(value) || float.IsInfinity(value))
				return false;
			switch (field)
			{
				case NumericAiField.HungerRatePer60Ticks:
					return value >= 0f && value <= 10f;
				case NumericAiField.PreyPreferenceWeight:
					return value >= 0f && value <= 5f;
				case NumericAiField.HomeRadiusTiles:
					return value >= 0f && value <= 200f;
				case NumericAiField.PursuitTicks:
					return value >= 0f && value <= 3600f && value == MathF.Truncate(value);
				default:
					return false;
			}
		}
	}

	public sealed class NumericAiLayer
	{
		private NumericAiValues[] types = new NumericAiValues[0];

		public void Compile(int typeCapacity, int[] typeIds,
			NumericAiValues[] values)
		{
			var next = new NumericAiValues[
				Math.Max(typeCapacity - PolicyLayerRules.MinType, 0)];
			if (typeIds != null && values != null)
			{
				int count = Math.Min(typeIds.Length, values.Length);
				for (int i = 0; i < count; i++)
				{
					int index = typeIds[i] - PolicyLayerRules.MinType;
					if (index < 0 || index >= next.Length)
						continue;
					NumericAiValues valid = next[index];
					for (int fieldIndex = 0; fieldIndex <=
						(int)NumericAiField.PursuitTicks; fieldIndex++)
					{
						NumericAiField field = (NumericAiField)fieldIndex;
						NumericAiValue candidate = values[i].For(field);
						if (candidate.IsSet &&
							NumericAiSettings.IsValidValue(field, candidate.Value))
							valid.Set(field, candidate);
					}
					next[index] = valid;
				}
			}
			types = next;
		}

		public bool TryGet(int type, NumericAiField field, out float value)
		{
			int index = type - PolicyLayerRules.MinType;
			if (NumericAiSettings.IsValidField(field) &&
				index >= 0 && index < types.Length)
			{
				NumericAiValue candidate = types[index].For(field);
				if (candidate.IsSet &&
					NumericAiSettings.IsValidValue(field, candidate.Value))
				{
					value = candidate.Value;
					return true;
				}
			}
			value = 0f;
			return false;
		}

		public void Clear() => types = new NumericAiValues[0];
	}
}
