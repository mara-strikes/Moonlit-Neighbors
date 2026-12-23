using MoonlitNeighbors.Common.NPCs;

namespace MoonlitNeighbors.Common.UI
{
	// Why a creature is handled the way it is (#172): the
	// winning restriction, kept distinct so "stayed on its
	// own AI" never reads as one undifferentiated refusal.
	public enum CompatibilityReasonKind
	{
		NativeBehavior, // known traits, no restriction wins
		AmbientOnly,    // unregistered modded: conservative cap
		AuthorOptOut,   // the source mod said hands off
		PlayerVanilla,  // the player's own Vanilla rule/cap
		RuntimeSafety   // boss/segment/event/passive exclusion
	}

	public struct CompatibilityReasonView
	{
		public CompatibilityReasonKind Kind;
		public bool LiveInstance;
		public string SourceLabel;
		public string TraitsLabel; // registered vs inferred
		public string EffectiveLabel;
		public string RestrictionLabel;
		public string Line; // two display lines, ready to render
	}

	// Pure view over the already-resolved traits + policy
	// (#100's resolved view: TraitClassifier + AiPolicy.Resolve).
	// No NPC reference, no SetDefaults probing, no list-wide
	// work: the caller supplies the one selected creature's
	// traits (live snapshot or the existing type preview) and
	// its EffectivePolicy, and this only words the result.
	// Unknown content stays conservative and opt-in; nothing
	// here suggests promoting past a restriction.
	public static class CompatibilityReason
	{
		public static CompatibilityReasonView Describe(
			EnemyTraits traits, EffectivePolicy policy,
			bool liveInstance)
		{
			CompatibilityReasonKind kind;
			string restriction;
			if (traits.IsOptedOut)
			{
				kind = CompatibilityReasonKind.AuthorOptOut;
				restriction = "author opt-out: the source mod " +
					"asked Moonlit to keep hands off entirely";
			}
			else if (traits.IsBoss || traits.IsFriendly ||
				traits.IsTown || traits.IsCritter ||
				policy.Clamp == PolicyClamp.Exempt)
			{
				kind = CompatibilityReasonKind.RuntimeSafety;
				restriction = "runtime safety: " +
					(traits.IsBoss ? "boss" :
					 traits.IsTown ? "town NPC" :
					 traits.IsCritter ? "critter" :
					 traits.IsFriendly ? "friendly" : "exempt") +
					" exclusion wins over every rule";
			}
			else if (policy.Clamp == PolicyClamp.Passive ||
				traits.Attack == AttackStyle.Passive)
			{
				kind = CompatibilityReasonKind.RuntimeSafety;
				restriction = "runtime safety: passive creature, " +
					"nothing to steer";
			}
			else if (policy.Released &&
				(policy.Requested == HostileSetting.Vanilla ||
				 policy.Clamp == PolicyClamp.PlayerCap))
			{
				kind = CompatibilityReasonKind.PlayerVanilla;
				restriction = "player Vanilla rule" +
					(policy.Layer != PolicyLayer.None
						? " (" + policy.Layer + " " +
							policy.SourceKind.ToString().ToLowerInvariant() +
							")"
						: " (player cap)") +
					": released to its own AI";
			}
			else if (traits.IsSegment || traits.IsEventEnemy)
			{
				kind = CompatibilityReasonKind.RuntimeSafety;
				restriction = "runtime safety: " +
					(traits.IsSegment ? "segmented actor" :
						"event enemy") +
					", never promoted above its native tier";
			}
			else if (traits.Handling == Handling.AmbientOnly)
			{
				kind = CompatibilityReasonKind.AmbientOnly;
				restriction = traits.IsModded && !traits.IsRegistered
					? "ambient-only: unregistered modded enemy, " +
						"conservative until its author registers it"
					: "ambient-only: safe weather-only behaviour " +
						"at most";
			}
			else
			{
				kind = CompatibilityReasonKind.NativeBehavior;
				restriction = "no restriction wins: native " +
					"trait-derived behaviour";
				if (policy.Clamp == PolicyClamp.PlayerCap)
					restriction = "player cap wins at tier " +
						policy.Tier;
				else if (policy.Clamp != PolicyClamp.None)
					restriction = "capability cap (" +
						policy.Clamp + ") wins at tier " +
						policy.Tier;
			}

			string source = string.IsNullOrEmpty(traits.SourceMod)
				? "Vanilla" : traits.SourceMod;
			string traitsLabel = traits.IsRegistered
				? "registered traits"
				: "inferred traits";
			string effective = policy.Released
				? "own AI (Moonlit hands off)"
				: traits.Handling + " / tier " + policy.Tier;
			string scope = liveInstance
				? "Inspected live instance (snapshot)"
				: "Type preview";
			return new CompatibilityReasonView
			{
				Kind = kind,
				LiveInstance = liveInstance,
				SourceLabel = source,
				TraitsLabel = traitsLabel,
				EffectiveLabel = effective,
				RestrictionLabel = restriction,
				Line = scope + ": source " + source + ", " +
					traitsLabel + " (" + traits.Movement + "/" +
					traits.Attack +
					(traits.Humanoid ? ", humanoid" : "") + ")" +
					"\nEffective: " + effective + " - " +
					restriction + "."
			};
		}
	}
}
