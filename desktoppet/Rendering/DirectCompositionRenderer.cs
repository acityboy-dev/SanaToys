using System.Numerics;
using DesktopPet.Character;
using DesktopPet.Configuration;
using DesktopPet.Interaction;
using DesktopPet.Diagnostics;
using SharpGen.Runtime;
using Vortice;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice.WIC;
using static Vortice.Direct2D1.D2D1;
using static Vortice.Direct3D11.D3D11;
using static Vortice.DirectComposition.DComp;

namespace DesktopPet.Rendering;

public sealed class DirectCompositionRenderer : IDisposable
{
    private readonly AppConfig config;
    private readonly ID3D11Device d3dDevice;
    private readonly IDXGIDevice dxgiDevice;
    private readonly ID2D1Factory1 d2dFactory;
    private readonly ID2D1Device d2dDevice;
    private readonly ID2D1DeviceContext d2dContext;
    private readonly IWICImagingFactory wicFactory;
    private readonly IDCompositionDevice compositionDevice;
    private readonly IDCompositionTarget compositionTarget;
    private readonly IDCompositionVisual visual;
    private readonly IDXGISwapChain1 swapChain;
    private readonly ID2D1Bitmap1 renderTarget;
    private readonly ID2D1SolidColorBrush resizeHandleBrush;
    private readonly ID2D1GradientStopCollection deformationGradientStops;
    private readonly ID2D1RadialGradientBrush deformationOpacityBrush;
    private readonly ID2D1Layer deformationLayer;
    private readonly ExpressionManager expressions = new();
    private Matrix3x2 lastTransform = Matrix3x2.Identity;
    private LocalDeformationState lastLocalDeformation;
    private bool disposed;
    private BodyHitMap? bodyHitMap;
    private bool resizeHandleVisible;

    public DirectCompositionRenderer(IntPtr hwnd, int contentWidth, int contentHeight, AppConfig config)
    {
        this.config = config;
        ContentWidth = contentWidth;
        ContentHeight = contentHeight;
        PaddingX = Math.Max(24, (int)Math.Ceiling(contentWidth * .10));
        PaddingY = Math.Max(32, (int)Math.Ceiling(contentHeight * .08));
        PixelWidth = contentWidth + PaddingX * 2;
        PixelHeight = contentHeight + PaddingY * 2;

        d3dDevice = D3D11CreateDevice(DriverType.Hardware, DeviceCreationFlags.BgraSupport,
            [Vortice.Direct3D.FeatureLevel.Level_11_1, Vortice.Direct3D.FeatureLevel.Level_11_0, Vortice.Direct3D.FeatureLevel.Level_10_1]);
        dxgiDevice = d3dDevice.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetParent<IDXGIAdapter>();
        using var factory = adapter.GetParent<IDXGIFactory2>();

        d2dFactory = D2D1CreateFactory<ID2D1Factory1>(FactoryType.SingleThreaded, DebugLevel.None);
        d2dDevice = d2dFactory.CreateDevice(dxgiDevice);
        d2dContext = d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        d2dContext.UnitMode = UnitMode.Pixels;
        wicFactory = new IWICImagingFactory();

        var description = new SwapChainDescription1((uint)PixelWidth, (uint)PixelHeight,
            Format.B8G8R8A8_UNorm, false, Usage.RenderTargetOutput, 2, Scaling.Stretch,
            SwapEffect.FlipSequential, Vortice.DXGI.AlphaMode.Premultiplied, SwapChainFlags.None);
        swapChain = factory.CreateSwapChainForComposition(d3dDevice, description, null!);
        renderTarget = CreateRenderTarget();
        resizeHandleBrush = d2dContext.CreateSolidColorBrush(new Color4(.25f, .86f, 1f, .92f));
        deformationGradientStops = d2dContext.CreateGradientStopCollection(
            [
                new GradientStop(0, new Color4(1, 1, 1, 1)),
                new GradientStop(.50f, new Color4(1, 1, 1, .96f)),
                new GradientStop(.78f, new Color4(1, 1, 1, .42f)),
                new GradientStop(1, new Color4(1, 1, 1, 0))
            ], Gamma.StandardRgb, ExtendMode.Clamp);
        deformationOpacityBrush = d2dContext.CreateRadialGradientBrush(
            new RadialGradientBrushProperties(Vector2.Zero, Vector2.Zero, 1, 1),
            new BrushProperties(1, Matrix3x2.Identity), deformationGradientStops);
        deformationLayer = d2dContext.CreateLayer(null);

        compositionDevice = DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice);
        compositionDevice.CreateTargetForHwnd(hwnd, true, out compositionTarget).CheckError();
        visual = compositionDevice.CreateVisual();
        visual.SetContent(swapChain).CheckError();
        compositionTarget.SetRoot(visual).CheckError();
        compositionDevice.Commit().CheckError();

        LoadExpressions();
    }

    public int ContentWidth { get; }
    public int ContentHeight { get; }
    public int PaddingX { get; }
    public int PaddingY { get; }
    public int PixelWidth { get; }
    public int PixelHeight { get; }
    public string CurrentExpression => expressions.CurrentId;
    public bool IsResizeHandleZone(int x, int y)
    {
        var size = Math.Clamp(Math.Min(PixelWidth, PixelHeight) / 8, 24, 52);
        return x >= PixelWidth - size && y >= PixelHeight - size;
    }

    public void SetResizeHandleVisible(bool visible) => resizeHandleVisible = visible;

    public void SetExpression(string id, double elapsedSeconds) => expressions.Set(id, elapsedSeconds);

    public void Render(RenderPose pose)
    {
        d2dContext.Target = renderTarget;
        d2dContext.BeginDraw();
        d2dContext.Clear(new Color4(0, 0, 0, 0));

        lastTransform = BuildTransform(pose);
        var pivot = new Vector2(
            Math.Clamp(pose.PivotNormalized.X, 0, 1) * PixelWidth,
            Math.Clamp(pose.PivotNormalized.Y, 0, 1) * PixelHeight);
        var fieldOrigin = pivot - new Vector2(PaddingX, PaddingY);
        lastLocalDeformation = LocalDeformationField.Create(fieldOrigin, pose.DeformationAxis,
            pose.DeformationRegion, ContentWidth, ContentHeight, pose.Stretch, pose.PressSquash, pose.RotationRadians,
            pose.LocalPullOffset,
            (float)config.Rendering.LocalDeformationRadiusScale)
            with { PivotPixels = pivot };
        var transition = expressions.TransitionProgress(pose.ElapsedSeconds);
        if (expressions.Previous is { } previous && transition < 1)
            DrawExpression(previous, pose.Opacity * (1 - transition), lastLocalDeformation);
        DrawExpression(expressions.Current, pose.Opacity * transition, lastLocalDeformation);
        d2dContext.Transform = Matrix3x2.Identity;
        if (resizeHandleVisible)
        {
            var inset = 9f;
            var end = new Vector2(PixelWidth - inset, PixelHeight - inset);
            d2dContext.DrawLine(end - new Vector2(23, 0), end, resizeHandleBrush, 3);
            d2dContext.DrawLine(end - new Vector2(0, 23), end, resizeHandleBrush, 3);
            d2dContext.DrawLine(end - new Vector2(13, 0), end - new Vector2(0, 13), resizeHandleBrush, 2);
        }
        d2dContext.EndDraw().CheckError();
        swapChain.Present(1, PresentFlags.None).CheckError();
    }

    private void DrawExpression(ExpressionTexture texture, float opacity, in LocalDeformationState deformation)
    {
        var bitmap = texture.Bitmap;
        var offset = new Vector2(
            texture.AlignmentOffsetSourcePixels.X / bitmap.PixelSize.Width * ContentWidth,
            texture.AlignmentOffsetSourcePixels.Y / bitmap.PixelSize.Height * ContentHeight);
        if (!deformation.IsActive)
        {
            DrawUndeformed(bitmap, opacity, offset);
            return;
        }

        // A continuous source remains below one feathered, transformed patch.
        // No independent cells are used: this avoids cracks and fourth-corner
        // discontinuities even under a strong pull.
        DrawUndeformed(bitmap, opacity, offset);
        DrawFeatheredPatch(texture, opacity, offset, deformation);
    }

    private void DrawUndeformed(ID2D1Bitmap1 bitmap, float opacity, Vector2 offset)
    {
        d2dContext.Transform = lastTransform;
        var destination = new RawRectF(PaddingX + offset.X, PaddingY + offset.Y,
            PaddingX + ContentWidth + offset.X, PaddingY + ContentHeight + offset.Y);
        var source = new RawRectF(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height);
        d2dContext.DrawBitmap(bitmap, destination, opacity, Vortice.Direct2D1.InterpolationMode.HighQualityCubic, source, null);
    }

    private void DrawFeatheredPatch(ExpressionTexture texture, float opacity, Vector2 offset,
        in LocalDeformationState deformation)
    {
        var bitmap = texture.Bitmap;
        var axis = deformation.Axis.LengthSquared() < .25f ? Vector2.UnitX : Vector2.Normalize(deformation.Axis);
        var axisAngle = MathF.Atan2(axis.Y, axis.X);
        var pull = deformation.PullOffsetPixels;
        var normalizedPull = Math.Clamp(pull.Length() / MathF.Max(24, deformation.RadiusPixels.Length() * .5f), 0, 1);
        var alongScale = 1 + deformation.Stretch + normalizedPull * .26f - deformation.PressSquash * .55f;
        var acrossScale = 1 - deformation.Stretch * .42f - normalizedPull * .045f + deformation.PressSquash * .22f;
        var anchoredPivot = deformation.PivotPixels - axis * deformation.RadiusPixels.X * .72f;
        var visualTranslation = pull * .10f;
        var patchTransform = Matrix3x2.CreateTranslation(-anchoredPivot)
            * Matrix3x2.CreateRotation(-axisAngle)
            * Matrix3x2.CreateScale(alongScale, acrossScale)
            * Matrix3x2.CreateRotation(axisAngle + deformation.RotationRadians)
            * Matrix3x2.CreateTranslation(anchoredPivot + visualTranslation);

        var maskCenter = Vector2.Transform(deformation.PivotPixels + visualTranslation, lastTransform);
        deformationOpacityBrush.Center = maskCenter;
        deformationOpacityBrush.GradientOriginOffset = Vector2.Zero;
        deformationOpacityBrush.RadiusX = deformation.RadiusPixels.X * 1.12f;
        deformationOpacityBrush.RadiusY = deformation.RadiusPixels.Y * 1.12f;
        var layerParameters = new LayerParameters1
        {
            ContentBounds = new RawRectF(0, 0, PixelWidth, PixelHeight),
            GeometricMask = null,
            MaskAntialiasMode = AntialiasMode.PerPrimitive,
            MaskTransform = Matrix3x2.Identity,
            Opacity = 1,
            OpacityBrush = deformationOpacityBrush,
            LayerOptions = LayerOptions1.None
        };
        d2dContext.Transform = Matrix3x2.Identity;
        d2dContext.PushLayer(ref layerParameters, deformationLayer);
        d2dContext.Transform = patchTransform * lastTransform;
        var destination = new RawRectF(PaddingX + offset.X, PaddingY + offset.Y,
            PaddingX + ContentWidth + offset.X, PaddingY + ContentHeight + offset.Y);
        var source = new RawRectF(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height);
        d2dContext.DrawBitmap(bitmap, destination, opacity, Vortice.Direct2D1.InterpolationMode.HighQualityCubic, source, null);
        d2dContext.PopLayer();
    }

    public bool HitTest(int clientX, int clientY)
        => HitTestRegion(clientX, clientY) is not BodyRegion.None;

    public BodyRegion HitTestRegion(int clientX, int clientY)
    {
        if (!Matrix3x2.Invert(lastTransform, out var inverse)) return BodyRegion.None;
        var local = Vector2.Transform(new Vector2(clientX, clientY), inverse);
        local = LocalDeformationField.Inverse(local, lastLocalDeformation);
        var texture = expressions.Current;
        var offset = new Vector2(
            texture.AlignmentOffsetSourcePixels.X / texture.Bitmap.PixelSize.Width * ContentWidth,
            texture.AlignmentOffsetSourcePixels.Y / texture.Bitmap.PixelSize.Height * ContentHeight);
        var x = (local.X - PaddingX - offset.X) / ContentWidth;
        var y = (local.Y - PaddingY - offset.Y) / ContentHeight;
        if (x is < 0 or >= 1 || y is < 0 or >= 1) return BodyRegion.None;
        var mask = texture.Mask;
        if (!mask.Hit((int)(x * mask.Width), (int)(y * mask.Height), config.Rendering.AlphaHitThreshold))
            return BodyRegion.None;
        if (bodyHitMap is not null)
            return bodyHitMap.GetRegion((int)(x * bodyHitMap.Width), (int)(y * bodyHitMap.Height));
        return BodyRegionClassifier.Classify(x, y);
    }

    private Matrix3x2 BuildTransform(RenderPose pose)
    {
        var breath = config.Breathing;
        var phase = pose.ElapsedSeconds * Math.Tau / Math.Max(.5, breath.CycleSeconds);
        var wave = (float)(Math.Sin(phase) + Math.Sin(phase * breath.SecondaryRatio + .83) * breath.SecondaryStrength);
        var breathX = 1 + wave * (float)breath.ScaleX;
        var breathY = 1 + wave * (float)breath.ScaleY;
        var breathOffset = wave * (float)breath.PositionY;

        var breathingPivot = new Vector2(PixelWidth * .5f, PaddingY + ContentHeight * .72f);
        return Matrix3x2.CreateTranslation(-breathingPivot)
            * Matrix3x2.CreateScale(breathX, breathY)
            * Matrix3x2.CreateTranslation(breathingPivot + new Vector2(0, breathOffset));
    }

    private ID2D1Bitmap1 CreateRenderTarget()
    {
        var properties = new BitmapProperties1(
            new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
            96, 96, BitmapOptions.Target | BitmapOptions.CannotDraw);
        using var surface = swapChain.GetBuffer<IDXGISurface>(0);
        return d2dContext.CreateBitmapFromDxgiSurface(surface, properties);
    }

    private void LoadExpressions()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "Assets", "Expressions");
        // Offsets align the lower-body alpha centroid to normal. They are source-pixel values,
        // so the correction remains proportional at every DPI and user scale.
        var assets = new Dictionary<string, (string FileName, Vector2 Alignment)>(StringComparer.OrdinalIgnoreCase)
        {
            ["normal"] = ("normal.png", Vector2.Zero),
            ["happy"] = ("happy.png", new Vector2(.35f, 1.97f)),
            ["shame"] = ("shame.png", new Vector2(-10.98f, 7.73f)),
            ["pout"] = ("pout.png", new Vector2(4.48f, 1.66f)),
            ["cry"] = ("cry.png", new Vector2(-16.76f, -1.74f))
        };

        foreach (var (id, asset) in assets)
        {
            var path = Path.Combine(directory, asset.FileName);
            if (!File.Exists(path)) continue;
            using var decoder = wicFactory.CreateDecoderFromFileName(path, FileAccess.Read, DecodeOptions.CacheOnLoad);
            using var frame = decoder.GetFrame(0);
            using var converter = wicFactory.CreateFormatConverter();
            converter.Initialize(frame, Vortice.WIC.PixelFormat.Format32bppPBGRA).CheckError();
            var bitmap = d2dContext.CreateBitmapFromWicBitmap(converter, null);
            var size = converter.Size;
            var bgra = new byte[size.Width * size.Height * 4];
            converter.CopyPixels((uint)(size.Width * 4), bgra);
            var alpha = new byte[size.Width * size.Height];
            for (var i = 0; i < alpha.Length; i++) alpha[i] = bgra[i * 4 + 3];
            expressions.Add(id, bitmap, new AlphaMask(size.Width, size.Height, alpha), asset.Alignment);
        }

        if (!File.Exists(Path.Combine(directory, "normal.png")))
            throw new FileNotFoundException("The required normal expression asset was not found.");

        var hitMapPath = Path.Combine(AppContext.BaseDirectory, "Assets", "HitMaps", "character_hit_map.png");
        if (File.Exists(hitMapPath))
        {
            bodyHitMap = LoadBodyHitMap(hitMapPath);
            AppLog.Info($"Loaded authored body HitMap: {bodyHitMap.Width}x{bodyHitMap.Height}.");
        }
    }

    private BodyHitMap LoadBodyHitMap(string path)
    {
        using var decoder = wicFactory.CreateDecoderFromFileName(path, FileAccess.Read, DecodeOptions.CacheOnLoad);
        using var frame = decoder.GetFrame(0);
        using var converter = wicFactory.CreateFormatConverter();
        converter.Initialize(frame, Vortice.WIC.PixelFormat.Format32bppBGRA).CheckError();
        var size = converter.Size;
        var pixels = new byte[size.Width * size.Height * 4];
        converter.CopyPixels((uint)(size.Width * 4), pixels);
        return new BodyHitMap(size.Width, size.Height, pixels);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        expressions.Dispose();
        deformationLayer.Dispose();
        deformationOpacityBrush.Dispose();
        deformationGradientStops.Dispose();
        resizeHandleBrush.Dispose();
        renderTarget.Dispose();
        visual.SetContent(null!).CheckError();
        compositionTarget.SetRoot(null!).CheckError();
        compositionDevice.Commit();
        swapChain.Dispose();
        visual.Dispose();
        compositionTarget.Dispose();
        compositionDevice.Dispose();
        wicFactory.Dispose();
        d2dContext.Dispose();
        d2dDevice.Dispose();
        d2dFactory.Dispose();
        dxgiDevice.Dispose();
        d3dDevice.Dispose();
    }
}
