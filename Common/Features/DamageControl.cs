using System;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using MoonlitNeighbors.Common.Config;

namespace MoonlitNeighbors.Common.Features
{
	public class DamageControlGlobalNPC : GlobalNPC
	{
		public override bool InstancePerEntity => false;

		private static MoonlitNeighborsServerConfig Config =>
			ModContent.GetInstance<MoonlitNeighborsServerConfig>();

		public override void ModifyHitByItem(NPC npc, Player player, Item item, ref NPC.HitInfo hit, ref int damageDone)
		{
			var config = Config;
			if (config == null || config.OutgoingPvEDamage == 100)
				return;
			if (player == null || !player.active)
				return;
			if (npc == null || !npc.active || npc.boss || npc.friendly || npc.townNPC || npc.catchItem != 0)
				return;
			if (hit.PvP)
				return;

			float mult = config.OutgoingPvEDamage / 100f;
			hit.Damage = Math.Max(1, (int)Math.Round(hit.Damage * mult));
		}

		public override void ModifyHitByProjectile(NPC npc, Projectile projectile, ref NPC.HitInfo hit, ref int damageDone)
		{
			var config = Config;
			if (config == null || config.OutgoingPvEDamage == 100)
				return;
			if (projectile == null || !projectile.active || projectile.owner < 0 || projectile.owner >= Main.maxPlayers)
				return;
			Player player = Main.player[projectile.owner];
			if (player == null || !player.active)
				return;
			if (npc == null || !npc.active || npc.boss || npc.friendly || npc.townNPC || npc.catchItem != 0)
				return;
			if (hit.PvP)
				return;

			float mult = config.OutgoingPvEDamage / 100f;
			hit.Damage = Math.Max(1, (int)Math.Round(hit.Damage * mult));
		}
	}
}
