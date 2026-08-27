using System.Numerics;
using DesktopPet.Interaction;

namespace DesktopPet.Character;

public readonly record struct Reaction(string ExpressionId, double DurationSeconds, Vector2 VelocityImpulse, float DeformationImpulse);

public sealed class ReactionManager
{
    public Reaction? ForInteraction(in InteractionEvent interaction)
    {
        if (interaction.Kind is not (InteractionKind.Click or InteractionKind.DoubleClick)) return null;
        var multiplier = interaction.Kind == InteractionKind.DoubleClick ? 1.35f : 1f;
        return interaction.BodyRegion switch
        {
            BodyRegion.Face or BodyRegion.Cheek => new Reaction("pout", 1.0, new Vector2(-18, -42) * multiplier, .06f),
            BodyRegion.Chest => new Reaction("shame", 1.15, new Vector2(10, -32) * multiplier, .045f),
            BodyRegion.Leg or BodyRegion.Foot => new Reaction("shame", 1.15, new Vector2(12, -28) * multiplier, .045f),
            BodyRegion.Head or BodyRegion.Hair => new Reaction("happy", 1.25, new Vector2(0, -65) * multiplier, .07f),
            _ => new Reaction("happy", 1.05, new Vector2(0, -46) * multiplier, .055f)
        };
    }
}
