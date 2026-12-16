using System;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Ledger;
using MoonlitNeighbors.Common.NPCs;
using MoonlitNeighbors.Common.Systems;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.Features
{
	public enum PvEDamageScope
	{
		Neutral,
		World,
		Personal,
		PersonalClamped,
		WorldDenied
	}

	public readonly struct EffectiveDamageValue
	{
		public readonly int Percent;
		public readonly PvEDamageScope Scope;
		public readonly int MinLimit;
		public readonly int MaxLimit;

		public bool IsNeutral => Percent == 100;

		public EffectiveDamageValue(int percent, PvEDamageScope scope, int minLimit = 50, int maxLimit = 150)
		{
			Percent = percent;
			Scope = scope;
			MinLimit = minLimit;
			MaxLimit = maxLimit;
		}
	}

	/// <summary>
	/// Resolves world and host-permitted personal PvE damage multipliers
	/// without compounding them, enforcing exclusions and server authority.
	/// </summary>
	public static class DamageControl
	{
		private static MoonlitNeighborsServerConfig ServerConfig =>
			ModContent.GetInstance<MoonlitNeighborsServerConfig>();

		public static bool IsActivePvEWorld(MoonlitNeighborsServerConfig config) =>
			config != null && config.Level != MoonlitNeighborsLevel.Calm;

		public static bool IsEligibleNpc(NPC npc)
		{
			if (npc == null || !npc.active || npc.boss || npc.friendly || npc.townNPC || npc.catchItem != 0)
				return false;
			if (AiPolicy.TypeSetToVanilla(npc.type))
				return false;
			if (TraitClassifier.Classify(npc).Handling == Handling.Exempt)
				return false;
			return true;
		}

		public static bool IsVerifiedPlayer(Player player) =>
			player != null && player.active && player.whoAmI >= 0 && player.whoAmI < Main.maxPlayers;

		public static EffectiveDamageValue ResolveOutgoing(Player attacker)
		{
			if (!IsVerifiedPlayer(attacker))
				return new EffectiveDamageValue(100, PvEDamageScope.Neutral);
			bool hasState = attacker.TryGetModPlayer(out MoonlitNeighborsPlayer mp);
			return ResolveOutgoing(
				hasState && mp.OverrideOutgoingPvEDamage,
				hasState ? mp.PersonalOutgoingPvEDamage : 100);
		}

		public static EffectiveDamageValue ResolveOutgoing(bool playerOverride, int playerPercent)
		{
			var config = ServerConfig;
			if (!IsActivePvEWorld(config))
				return new EffectiveDamageValue(100, PvEDamageScope.Neutral);
			return ResolvePercentage(
				config.OutgoingPvEDamage,
				config.AllowPersonalOutgoingPvEDamage,
				config.PersonalOutgoingPvEDamageMin,
				config.PersonalOutgoingPvEDamageMax,
				playerOverride,
				playerPercent);
		}

		public static EffectiveDamageValue ResolveIncoming(Player victim)
		{
			if (!IsVerifiedPlayer(victim))
				return new EffectiveDamageValue(100, PvEDamageScope.Neutral);
			bool hasState = victim.TryGetModPlayer(out MoonlitNeighborsPlayer mp);
			return ResolveIncoming(
				hasState && mp.OverrideIncomingPvEDamage,
				hasState ? mp.PersonalIncomingPvEDamage : 100);
		}

		public static EffectiveDamageValue ResolveIncoming(bool playerOverride, int playerPercent)
		{
			var config = ServerConfig;
			if (!IsActivePvEWorld(config))
				return new EffectiveDamageValue(100, PvEDamageScope.Neutral);
			return ResolvePercentage(
				config.IncomingPvEDamage,
				config.AllowPersonalIncomingPvEDamage,
				config.PersonalIncomingPvEDamageMin,
				config.PersonalIncomingPvEDamageMax,
				playerOverride,
				playerPercent);
		}

		private static EffectiveDamageValue ResolvePercentage(
			int worldSetting,
			bool hostAllowsPersonal,
			int hostMin,
			int hostMax,
			bool playerOverride,
			int playerPercent)
		{
			int world = Math.Clamp(worldSetting, 50, 150);
			if (!playerOverride)
				return new EffectiveDamageValue(world, world == 100 ? PvEDamageScope.Neutral : PvEDamageScope.World);

			if (!hostAllowsPersonal)
				return new EffectiveDamageValue(world, PvEDamageScope.WorldDenied);

			int lo = Math.Clamp(hostMin, 50, 150);
			int hi = Math.Clamp(hostMax, 50, 150);
			if (lo > hi)
			{
				int tmp = lo;
				lo = hi;
				hi = tmp;
			}

			int requested = Math.Clamp(playerPercent, 50, 150);
			int effective = Math.Clamp(requested, lo, hi);
			PvEDamageScope scope = effective != requested
				? PvEDamageScope.PersonalClamped
				: PvEDamageScope.Personal;
			return new EffectiveDamageValue(effective, scope, lo, hi);
		}

		public static int ScaleDamage(int damage, int percent)
		{
			if (damage <= 0 || percent == 100)
				return damage;
			float mult = percent / 100f;
			return Math.Max(1, (int)Math.Round(damage * mult));
		}

		public static void ApplyIncomingDamage(Player victim, ref Player.HurtInfo info)
		{
			if (info.PvP || info.Damage <= 0)
				return;

			EffectiveDamageValue effective = ResolveIncoming(victim);
			if (effective.IsNeutral)
				return;

			int npcIndex = info.DamageSource?.SourceNPCIndex ?? -1;
			if (npcIndex >= 0 && npcIndex < Main.maxNPCs)
			{
				NPC npc = Main.npc[npcIndex];
				if (IsEligibleNpc(npc))
					info.Damage = ScaleDamage(info.Damage, effective.Percent);
				return;
			}

			if ((info.DamageSource?.SourcePlayerIndex ?? -1) >= 0)
				return;

			int projIndex = info.DamageSource?.SourceProjectileIndex ?? -1;
			if (projIndex >= 0 && projIndex < Main.maxProjectiles)
			{
				Projectile proj = Main.projectile[projIndex];
				if (proj != null && proj.active && proj.hostile && !proj.friendly && !proj.trap)
					info.Damage = ScaleDamage(info.Damage, effective.Percent);
			}
		}

		public static string FormatEffective(EffectiveDamageValue value, MoonlitNeighborsServerConfig config)
		{
			if (config != null && config.Level == MoonlitNeighborsLevel.Calm)
				return Loc.T("DamageScopeNeutralCalm");
			return value.Scope switch
			{
				PvEDamageScope.World => Loc.T("DamageScopeWorld", value.Percent),
				PvEDamageScope.Personal => Loc.T("DamageScopePersonal", value.Percent),
				PvEDamageScope.PersonalClamped => Loc.T("DamageScopePersonalClamped", value.Percent, value.MinLimit, value.MaxLimit),
				PvEDamageScope.WorldDenied => Loc.T("DamageScopeWorldDenied", value.Percent),
				_ => Loc.T("DamageScopeNeutral", value.Percent)
			};
		}

		public static string FormatClientEffectiveOutgoing(MoonlitNeighborsClientConfig client, Player localPlayer)
		{
			bool over = client != null && client.OverrideOutgoingPvEDamage;
			int pct = client != null ? client.PersonalOutgoingPvEDamage : 100;
			if (localPlayer != null && localPlayer.active && localPlayer.TryGetModPlayer(out MoonlitNeighborsPlayer mp)
				&& client == null)
			{
				over = mp.OverrideOutgoingPvEDamage;
				pct = mp.PersonalOutgoingPvEDamage;
			}
			return FormatEffective(ResolveOutgoing(over, pct), ServerConfig);
		}

		public static string FormatClientEffectiveIncoming(MoonlitNeighborsClientConfig client, Player localPlayer)
		{
			bool over = client != null && client.OverrideIncomingPvEDamage;
			int pct = client != null ? client.PersonalIncomingPvEDamage : 100;
			if (localPlayer != null && localPlayer.active && localPlayer.TryGetModPlayer(out MoonlitNeighborsPlayer mp)
				&& client == null)
			{
				over = mp.OverrideIncomingPvEDamage;
				pct = mp.PersonalIncomingPvEDamage;
			}
			return FormatEffective(ResolveIncoming(over, pct), ServerConfig);
		}
	}

	public class DamageControlGlobalNPC : GlobalNPC
	{
		public override bool InstancePerEntity => false;

		public override void ModifyHitByItem(NPC npc, Player player, Item item, ref NPC.HitInfo hit, ref int damageDone)
		{
			if (hit.PvP || hit.Damage <= 0)
				return;
			if (!DamageControl.IsVerifiedPlayer(player) || !DamageControl.IsEligibleNpc(npc))
				return;

			EffectiveDamageValue effective = DamageControl.ResolveOutgoing(player);
			if (effective.IsNeutral)
				return;

			hit.Damage = DamageControl.ScaleDamage(hit.Damage, effective.Percent);
		}

		public override void ModifyHitByProjectile(NPC npc, Projectile projectile, ref NPC.HitInfo hit, ref int damageDone)
		{
			if (hit.PvP || hit.Damage <= 0)
				return;
			if (projectile == null || !projectile.active || projectile.hostile || projectile.trap || projectile.npcProj)
				return;
			if (projectile.owner < 0 || projectile.owner >= Main.maxPlayers)
				return;

			Player player = Main.player[projectile.owner];
			if (!DamageControl.IsVerifiedPlayer(player) || !DamageControl.IsEligibleNpc(npc))
				return;

			EffectiveDamageValue effective = DamageControl.ResolveOutgoing(player);
			if (effective.IsNeutral)
				return;

			hit.Damage = DamageControl.ScaleDamage(hit.Damage, effective.Percent);
		}
	}

	/// <summary>
	/// Clears transient player-slot state when a server slot disconnects
	/// or across world boundaries so reused slots never inherit prior tuning.
	/// </summary>
	public class DamageControlSystem : ModSystem
	{
		private static readonly bool[] WasActive = new bool[Main.maxPlayers];

		public override void ClearWorld() => ResetTracking();

		public override void OnWorldUnload() => ResetTracking();

		public override void PostUpdatePlayers()
		{
			if (Main.netMode != NetmodeID.Server)
				return;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player p = Main.player[i];
				bool active = p != null && p.active;
				if (WasActive[i] && !active && p != null && p.TryGetModPlayer(out MoonlitNeighborsPlayer mp))
				{
					mp.ResetForSlotReuse(clearIdentity: true);
					MoonlitNeighborsPlayer.ClearSyncRateLimit(i);
				}
				WasActive[i] = active;
			}
		}

		private static void ResetTracking()
		{
			Array.Clear(WasActive, 0, WasActive.Length);
			MoonlitNeighborsPlayer.ClearAllSyncRateLimits();
		}
	}
}
