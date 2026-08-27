using System.Numerics;
using DesktopPet.Interaction;

namespace DesktopPet.Rendering;

public readonly record struct RenderPose(
    double ElapsedSeconds,
    Vector2 DeformationAxis,
    Vector2 PivotNormalized,
    BodyRegion DeformationRegion,
    float Stretch,
    float PressSquash,
    float RotationRadians,
    Vector2 LocalPullOffset,
    float Opacity);
