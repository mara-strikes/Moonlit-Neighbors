using System.Collections.Generic;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Systems;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.NPCs
{
	public class PreyGroupRule
	{
		public AiGroup Predator;
		public bool WildCritters;
		public bool WeakerHostiles;
	}

	// A read-only decision for an already sampled pair. No scanning,
	// target changes or damage permissions are introduced here.
	internal static class PreyMatrix
	{
		private const byte Wild = 1, Weaker = 2;
		private static byte[] categories = new byte[(int)AiGroup.Summoner + 1];

		internal static byte[] Build(List<PreyGroupRule> rules)
		{
			var table = new byte[(int)AiGroup.Summoner + 1];
			if (rules != null)
				foreach (var rule in rules)
				{
					if (rule == null || (int)rule.Predator <= 0 ||
						(int)rule.Predator >= table.Length) continue;
					table[(int)rule.Predator] = (byte)((rule.WildCritters ? Wild : 0) |
						(rule.WeakerHostiles ? Weaker : 0));
				}
			return table;
		}

		internal static void Compile(List<PreyGroupRule> rules) => categories = Build(rules);

		internal static bool Allows(byte[] table, AiGroup group, bool wild,
			EnemyTraits predator, EnemyTraits prey)
		{
			if ((uint)group >= (uint)table.Length || group == AiGroup.None) return false;
			byte mask = table[(int)group];
			if (wild) return (mask & Wild) != 0;
			// Strict ordering on both base stats prevents reciprocal
			// predation, even if both groups opt in. Current HP is irrelevant.
			return (mask & Weaker) != 0 && prey.LifeMax > 0 && prey.Damage > 0 &&
				prey.LifeMax < predator.LifeMax && prey.Damage < predator.Damage;
		}

		private static bool Live(NPC npc) => npc != null && npc.active && npc.life > 0 &&
			npc.type > 0 && npc.type < NPCLoader.NPCCount && !npc.boss && !npc.townNPC &&
			!npc.SpawnedFromStatue && !npc.dontTakeDamage && !npc.immortal;

		private static bool Ordinary(NPC npc, EnemyTraits traits) =>
			!traits.NeverFlees && !traits.IsFriendly && !traits.IsCritter && !traits.IsTown &&
			(!traits.IsModded || traits.IsRegistered) && traits.Attack != AttackStyle.Passive &&
			!Behaviour.IsReleased(npc, traits);

		internal static float Weight(NPC predator, NPC prey)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient || predator == prey ||
				!Live(predator) || !Live(prey) || SteerGlobalNPC.IsYielded(predator) ||
				SteerGlobalNPC.IsYielded(prey)) return 0f;
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null || !config.PreyPreferencesEnabled ||
				config.Level == MoonlitNeighborsLevel.Calm) return 0f;
			var hunter = TraitClassifier.Classify(predator);
			if (!Ordinary(predator, hunter)) return 0f;
			var candidate = TraitClassifier.Classify(prey);
			hunter.Damage = predator.defDamage;
			candidate.Damage = prey.defDamage;
			hunter.LifeMax = predator.lifeMax;
			candidate.LifeMax = prey.lifeMax;
			if (candidate.IsCritter && !config.CritterWarningsEnabled) return 0f;
			if (candidate.IsSegment || candidate.IsEventEnemy || candidate.IsTown ||
				!Allows(categories, AiPolicy.GroupFor(hunter), candidate.IsCritter, hunter, candidate))
				return 0f;
			if (candidate.IsCritter ? !CritterWarnings.IsWildPrey(prey) : !Ordinary(prey, candidate))
				return 0f;
			return AiSettingsSystem.TryResolveNumericValue(predator.type,
				NumericAiField.PreyPreferenceWeight, out var weight) && weight.Value > 0f
				? weight.Value : 0f;
		}
	}
}
