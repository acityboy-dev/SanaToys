using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using DesktopPet.Configuration;
using DesktopPet.Physics;
using DesktopPet.Rendering;
using DesktopPet.Interaction;
using DesktopPet.Character;
using DesktopPet.Services.XiaoZhi;
using Microsoft.UI.Xaml;

namespace DesktopPet.Windowing;

public sealed class NativePetWindow : IDisposable
{
    private const string WindowClass = "DesktopPet.NativeGpuWindow.v1";
    private const uint SpiGetWorkArea = 0x0030;
    private const nuint RenderTimerId = 1;
    private const float FixedStep = 1f / 120f;
    private static readonly NativeMethods.WndProc WindowProc = StaticWndProc;
    private static NativePetWindow? active;

    private readonly AppConfig config = AppConfig.Load();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private DirectCompositionRenderer? renderer;
    private DragPhysics? physics;
    private readonly LocalPullPhysics localPull = new();
    private IntPtr hwnd;
    private long previousTicks;
    private float accumulator;
    private double elapsed;
    private bool pointerDown;
    private PointerOperation pointerOperation;
    private Vector2 pointerDownScreen;
    private float resizeStartScale;
    private int resizeStartWidth;
    private int resizeStartHeight;
    private Vector2 grabOffset;
    private Vector2 deformationPivot = new(.5f, .72f);
    private BodyRegion deformationRegion = BodyRegion.GenericCharacter;
    private float opacity;
    private bool closing;
    private double closeStartedAt;
    private bool disposed;
    private readonly double automaticCloseAfterSeconds;
    private readonly float automaticTestScale;
    private readonly bool automaticLocalDeformationTest;
    private readonly bool automaticSettingsTest;
    private readonly bool automaticChatTest;
    private bool automaticTestScaleApplied;
    private bool automaticLocalDeformationApplied;
    private bool automaticSettingsOpened;
    private bool automaticChatOpened;
    private bool trackingMouseLeave;
    private float userScale = 1f;
    private float dpiScale = 1f;
    private readonly int baseContentWidth;
    private readonly int baseContentHeight;
    private readonly InteractionManager interactionManager = new();
    private readonly ReactionManager reactionManager = new();
    private readonly CharacterStateMachine characterState = new();
    private readonly CharacterCommandQueue characterCommands = new();
    private readonly XiaoZhiSessionService xiaoZhiSession;
    private readonly XiaoZhiCharacterBridge xiaoZhiBridge;
    private readonly XiaoZhiAudioTransport xiaoZhiAudio;
    private readonly CancellationTokenSource windowLifetime = new();
    private readonly CharacterMemoryDatabase memory;
    private readonly NativeSpeechBubbleWindow speechBubble = new();

    public NativePetWindow(CharacterMemoryDatabase memory)
    {
        this.memory = memory;
        baseContentWidth = config.Window.Width;
        baseContentHeight = config.Window.Height;
        interactionManager.Interaction += OnInteraction;
        xiaoZhiSession = new XiaoZhiSessionService(config.XiaoZhi, config.Audio);
        xiaoZhiBridge = new XiaoZhiCharacterBridge(xiaoZhiSession.Connection, characterCommands);
        xiaoZhiAudio = new XiaoZhiAudioTransport(xiaoZhiSession.Connection, config.Audio);
        automaticCloseAfterSeconds = int.TryParse(Environment.GetEnvironmentVariable("DESKTOP_PET_TEST_AUTOCLOSE_MS"), out var closeMs)
            && closeMs >= 100 ? closeMs / 1000d : double.PositiveInfinity;
        automaticTestScale = float.TryParse(Environment.GetEnvironmentVariable("DESKTOP_PET_TEST_SCALE"),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var testScale)
            ? Math.Clamp(testScale, (float)config.Window.MinScale, (float)config.Window.MaxScale) : 0;
        automaticLocalDeformationTest = Environment.GetEnvironmentVariable("DESKTOP_PET_TEST_LOCAL_DEFORM") == "1";
        automaticSettingsTest = Environment.GetEnvironmentVariable("DESKTOP_PET_TEST_OPEN_SETTINGS") == "1";
        automaticChatTest = Environment.GetEnvironmentVariable("DESKTOP_PET_TEST_OPEN_CHAT") == "1";
    }

    public XiaoZhiSessionService XiaoZhiSession => xiaoZhiSession;
    public void Say(string text)
    {
        if (!string.IsNullOrWhiteSpace(text)) speechBubble.Show(text.Trim());
    }

    public void Show()
    {
        active = this;
        var instance = NativeMethods.GetModuleHandle(null);
        var windowClass = new NativeMethods.WNDCLASSEX
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.WNDCLASSEX>(),
            style = NativeMethods.CS_HREDRAW | NativeMethods.CS_VREDRAW,
            lpfnWndProc = WindowProc,
            hInstance = instance,
            hCursor = NativeMethods.LoadCursor(IntPtr.Zero, new IntPtr(32512)),
            hbrBackground = IntPtr.Zero,
            lpszClassName = WindowClass
        };
        var atom = NativeMethods.RegisterClassEx(ref windowClass);
        if (atom == 0 && System.Runtime.InteropServices.Marshal.GetLastWin32Error() != 1410)
            throw new Win32Exception();

        var storedState = WindowState.TryLoad();
        userScale = storedState?.UserScale ?? 1f;
        dpiScale = Math.Clamp(NativeMethods.GetDpiForSystem() / 96f, 1f, 4f);
        var contentWidth = ScaledContentWidth;
        var contentHeight = ScaledContentHeight;
        var paddingX = Math.Max(24, (int)Math.Ceiling(contentWidth * .10));
        var paddingY = Math.Max(32, (int)Math.Ceiling(contentHeight * .08));
        var width = contentWidth + paddingX * 2;
        var height = contentHeight + paddingY * 2;
        NativeMethods.SystemParametersInfo(SpiGetWorkArea, 0, out var workArea, 0);
        var initial = storedState is null
            ? new Vector2(workArea.Right - width - 28, workArea.Bottom - height - 18)
            : new Vector2(storedState.X, storedState.Y);
        initial = RecoverPosition(initial, width, height);
        var x = (int)initial.X;
        var y = (int)initial.Y;

        var extendedStyle = NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_NOREDIRECTIONBITMAP;
        if (config.AlwaysOnTop) extendedStyle |= NativeMethods.WS_EX_TOPMOST;
        hwnd = NativeMethods.CreateWindowEx(
            extendedStyle,
            WindowClass, "Desktop Pet", NativeMethods.WS_POPUP, x, y, width, height,
            IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) throw new Win32Exception();

        var windowDpiScale = Math.Clamp(NativeMethods.GetDpiForWindow(hwnd) / 96f, 1f, 4f);
        if (Math.Abs(windowDpiScale - dpiScale) > .001f)
        {
            dpiScale = windowDpiScale;
            contentWidth = ScaledContentWidth;
            contentHeight = ScaledContentHeight;
            paddingX = Math.Max(24, (int)Math.Ceiling(contentWidth * .10));
            paddingY = Math.Max(32, (int)Math.Ceiling(contentHeight * .08));
            width = contentWidth + paddingX * 2;
            height = contentHeight + paddingY * 2;
            initial = RecoverPosition(initial, width, height);
            x = (int)initial.X;
            y = (int)initial.Y;
            NativeMethods.SetWindowPos(hwnd, config.AlwaysOnTop ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_TOP,
                x, y, width, height, NativeMethods.SWP_NOACTIVATE);
        }

        renderer = new DirectCompositionRenderer(hwnd, contentWidth, contentHeight, config);
        physics = new DragPhysics(config.Physics, new Vector2(x, y));
        previousTicks = clock.ElapsedTicks;
        renderer.Render(new RenderPose(0, Vector2.UnitX, deformationPivot, deformationRegion, 0, 0, 0, Vector2.Zero, 0));
        NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWNOACTIVATE);
        NativeMethods.SetTimer(hwnd, RenderTimerId, (uint)Math.Max(8, 1000 / config.Rendering.TargetFps), IntPtr.Zero);
        xiaoZhiSession.Start();
    }

    public void RequestClose()
    {
        if (closing) return;
        closing = true;
        closeStartedAt = elapsed;
    }

    private void Tick()
    {
        if (renderer is null || physics is null) return;
        var nowTicks = clock.ElapsedTicks;
        var frameDt = Math.Clamp((nowTicks - previousTicks) / (double)Stopwatch.Frequency, 0, .1);
        previousTicks = nowTicks;
        elapsed += frameDt;
        if (!automaticTestScaleApplied && automaticTestScale > 0 && elapsed >= .25)
        {
            automaticTestScaleApplied = true;
            userScale = automaticTestScale;
            RecreateRendererAtScale(physics.Position + new Vector2(renderer.PixelWidth / 2f, renderer.PixelHeight / 2f));
            DesktopPet.Diagnostics.AppLog.Info($"Automated scale test recreated the GPU renderer at {userScale:0.##}x.");
        }
        if (!automaticLocalDeformationApplied && automaticLocalDeformationTest && elapsed >= .4)
        {
            automaticLocalDeformationApplied = true;
            deformationRegion = BodyRegion.Chest;
            if (renderer is not null)
            {
                var pivotPixels = new Vector2(renderer.PaddingX + renderer.ContentWidth * .585f,
                    renderer.PaddingY + renderer.ContentHeight * .40f);
                deformationPivot = new Vector2(pivotPixels.X / renderer.PixelWidth, pivotPixels.Y / renderer.PixelHeight);
                var radius = LocalDeformationField.RadiusFor(BodyRegion.Chest, .40f,
                    renderer.ContentWidth, renderer.ContentHeight).Length() * .5f;
                localPull.Begin(radius);
                localPull.SetPointerDelta(new Vector2(renderer.ContentWidth * .38f, -renderer.ContentHeight * .055f));
            }
            DesktopPet.Diagnostics.AppLog.Info("Automated local-deformation GPU path activated.");
        }
        if (!automaticSettingsOpened && automaticSettingsTest && elapsed >= .7)
        {
            automaticSettingsOpened = true;
            if (Application.Current is App app) app.ShowSettings();
            DesktopPet.Diagnostics.AppLog.Info("Automated settings-window path activated.");
        }
        if (!automaticChatOpened && automaticChatTest && elapsed >= .7)
        {
            automaticChatOpened = true;
            if (Application.Current is App app) app.ShowChat();
            Say("텍스트 채팅과 말풍선 표시 경로를 확인하고 있어.");
            DesktopPet.Diagnostics.AppLog.Info("Automated silent chat and speech-bubble path activated.");
        }
        if (!closing && elapsed >= automaticCloseAfterSeconds) RequestClose();
        DrainCharacterCommands();
        characterState.Update(elapsed);
        renderer!.SetExpression(characterState.CurrentExpression, elapsed);
        accumulator = Math.Min(accumulator + (float)frameDt, .15f);
        while (accumulator >= FixedStep)
        {
            physics.Step(FixedStep);
            localPull.Step(FixedStep);
            accumulator -= FixedStep;
        }

        if (closing)
        {
            opacity = Math.Clamp(1f - (float)((elapsed - closeStartedAt) / .28), 0, 1);
            if (opacity <= 0)
            {
                NativeMethods.DestroyWindow(hwnd);
                return;
            }
        }
        else
        {
            opacity = Math.Min(1, opacity + (float)(frameDt / .32));
        }

        var position = physics.Position;
        NativeMethods.SetWindowPos(hwnd, config.AlwaysOnTop ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_TOP,
            (int)MathF.Round(position.X), (int)MathF.Round(position.Y),
            0, 0, NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        speechBubble.Update((int)MathF.Round(position.X), (int)MathF.Round(position.Y), renderer.PixelWidth, renderer.PixelHeight);
        var renderStretch = automaticLocalDeformationTest ? .018f : physics.Stretch;
        var renderSquash = automaticLocalDeformationTest ? .004f : physics.PressSquash;
        var renderRotation = automaticLocalDeformationTest ? .012f : physics.RotationRadians;
        var renderAxis = localPull.Offset.LengthSquared() > .01f ? Vector2.Normalize(localPull.Offset) : physics.DeformationAxis;
        renderer.Render(new RenderPose(elapsed, renderAxis, deformationPivot, deformationRegion, renderStretch,
            renderSquash, renderRotation, localPull.Offset, opacity));
    }

    private IntPtr HandleMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case NativeMethods.WM_TIMER when (nuint)wParam == RenderTimerId:
                Tick();
                return IntPtr.Zero;

            case NativeMethods.WM_NCHITTEST:
            {
                if (renderer is null) return new IntPtr(NativeMethods.HTTRANSPARENT);
                var point = new NativeMethods.POINT
                {
                    X = NativeMethods.SignedLowWord(lParam),
                    Y = NativeMethods.SignedHighWord(lParam)
                };
                NativeMethods.ScreenToClient(window, ref point);
                return new IntPtr(renderer.IsResizeHandleZone(point.X, point.Y) || renderer.HitTest(point.X, point.Y)
                    ? NativeMethods.HTCLIENT : NativeMethods.HTTRANSPARENT);
            }

            case NativeMethods.WM_LBUTTONDOWN:
                BeginPointer();
                return IntPtr.Zero;

            case NativeMethods.WM_MOUSEMOVE:
                MovePointer();
                return IntPtr.Zero;

            case NativeMethods.WM_MOUSELEAVE:
                trackingMouseLeave = false;
                LeavePointer();
                return IntPtr.Zero;

            case NativeMethods.WM_LBUTTONUP:
                EndPointer();
                return IntPtr.Zero;

            case NativeMethods.WM_RBUTTONUP:
                if (Application.Current is App app) app.ShowSettings();
                return IntPtr.Zero;

            case NativeMethods.WM_MOUSEWHEEL:
                ResizeForScale(NativeMethods.SignedHighWord(wParam));
                return IntPtr.Zero;

            case NativeMethods.WM_DPICHANGED:
                dpiScale = Math.Clamp(NativeMethods.UnsignedLowWord(wParam) / 96f, 1f, 4f);
                var suggested = System.Runtime.InteropServices.Marshal.PtrToStructure<NativeMethods.RECT>(lParam);
                RecreateRendererAtScale(new Vector2(suggested.Left, suggested.Top));
                return IntPtr.Zero;

            case NativeMethods.WM_DISPLAYCHANGE:
                if (renderer is not null && physics is not null)
                    physics.SettleAt(RecoverPosition(physics.Position, renderer.PixelWidth, renderer.PixelHeight));
                return IntPtr.Zero;

            case NativeMethods.WM_CLOSE:
                RequestClose();
                return IntPtr.Zero;

            case NativeMethods.WM_DESTROY:
                DesktopPet.Diagnostics.AppLog.Info("Native pet window destroyed.");
                Dispose();
                Application.Current.Exit();
                return IntPtr.Zero;
        }
        return NativeMethods.DefWindowProc(window, message, wParam, lParam);
    }

    private void BeginPointer()
    {
        if (physics is null || !NativeMethods.GetCursorPos(out var point)) return;
        pointerDown = true;
        pointerDownScreen = new Vector2(point.X, point.Y);
        grabOffset = pointerDownScreen - physics.Position;
        if (renderer?.IsResizeHandleZone((int)grabOffset.X, (int)grabOffset.Y) == true)
        {
            pointerOperation = PointerOperation.Resize;
            resizeStartScale = userScale;
            resizeStartWidth = renderer.PixelWidth;
            resizeStartHeight = renderer.PixelHeight;
            renderer.SetResizeHandleVisible(true);
            NativeMethods.SetCapture(hwnd);
            return;
        }
        if (renderer is not null)
            deformationPivot = new Vector2(grabOffset.X / renderer.PixelWidth, grabOffset.Y / renderer.PixelHeight);
        var local = pointerDownScreen - physics.Position;
        var region = renderer?.HitTestRegion((int)local.X, (int)local.Y) ?? BodyRegion.GenericCharacter;
        deformationRegion = region;
        pointerOperation = NativeMethods.GetKeyState(NativeMethods.VK_SHIFT) < 0 ||
            !BodyRegionCapabilities.SupportsLocalPull(region)
            ? PointerOperation.MoveWindow
            : PointerOperation.LocalPull;
        interactionManager.Begin(region, local, pointerDownScreen, elapsed, PointerButton.Left);
        NativeMethods.SetCapture(hwnd);
    }

    private void MovePointer()
    {
        if (physics is null || !NativeMethods.GetCursorPos(out var point)) return;
        var pointer = new Vector2(point.X, point.Y);
        var local = pointer - physics.Position;
        var handleHover = renderer?.IsResizeHandleZone((int)local.X, (int)local.Y) == true;
        renderer?.SetResizeHandleVisible(handleHover || pointerOperation == PointerOperation.Resize);
        if (!trackingMouseLeave)
        {
            trackingMouseLeave = true;
            var tracking = new NativeMethods.TRACKMOUSEEVENT
            {
                cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.TRACKMOUSEEVENT>(),
                dwFlags = NativeMethods.TME_LEAVE,
                hwndTrack = hwnd
            };
            NativeMethods.TrackMouseEvent(ref tracking);
            var region = renderer?.HitTestRegion((int)local.X, (int)local.Y) ?? BodyRegion.GenericCharacter;
            interactionManager.Enter(region, local, pointer, elapsed);
        }
        if (!pointerDown) return;
        if (pointerOperation == PointerOperation.Resize)
        {
            var startDiagonal = MathF.Sqrt(resizeStartWidth * resizeStartWidth + resizeStartHeight * resizeStartHeight);
            var current = pointer - physics.Position;
            var currentDiagonal = MathF.Sqrt(MathF.Max(1, current.X * current.X + current.Y * current.Y));
            var nextScale = Math.Clamp(resizeStartScale * currentDiagonal / startDiagonal,
                (float)config.Window.MinScale, (float)config.Window.MaxScale);
            if (MathF.Abs(nextScale - userScale) >= .003f)
            {
                userScale = nextScale;
                RecreateRendererAtScale(physics.Position);
                renderer?.SetResizeHandleVisible(true);
            }
            return;
        }
        interactionManager.Move(local, pointer, elapsed, PointerButton.Left);
    }

    private void LeavePointer()
    {
        if (physics is null || !NativeMethods.GetCursorPos(out var point)) return;
        var pointer = new Vector2(point.X, point.Y);
        renderer?.SetResizeHandleVisible(false);
        interactionManager.Leave(pointer - physics.Position, pointer, elapsed);
    }

    private void EndPointer()
    {
        if (!pointerDown) return;
        pointerDown = false;
        NativeMethods.ReleaseCapture();
        if (pointerOperation == PointerOperation.Resize)
        {
            pointerOperation = PointerOperation.None;
            renderer?.SetResizeHandleVisible(false);
            return;
        }
        if (NativeMethods.GetCursorPos(out var point) && physics is not null)
        {
            var screen = new Vector2(point.X, point.Y);
            interactionManager.End(screen - physics.Position, screen, elapsed, PointerButton.Left);
        }
        pointerOperation = PointerOperation.None;
    }

    private void OnInteraction(InteractionEvent interaction)
    {
        if (physics is null) return;
        if (interaction.Kind is InteractionKind.Click or InteractionKind.DoubleClick or InteractionKind.DragEnd)
            _ = memory.RecordInteractionAsync(interaction.BodyRegion, interaction.Kind, windowLifetime.Token);
        switch (interaction.Kind)
        {
            case InteractionKind.DragStart:
                if (pointerOperation == PointerOperation.MoveWindow)
                    physics.BeginDrag(interaction.ScreenPointerPosition - grabOffset);
                else
                {
                    var radius = renderer is null ? 96 : LocalDeformationField.RadiusFor(deformationRegion,
                        deformationPivot.Y, renderer.ContentWidth, renderer.ContentHeight).Length() * .5f;
                    localPull.Begin(radius);
                    localPull.SetPointerDelta(interaction.ScreenPointerPosition - pointerDownScreen);
                }
                break;
            case InteractionKind.Drag:
                if (pointerOperation == PointerOperation.MoveWindow)
                    physics.SetDragTarget(interaction.ScreenPointerPosition - grabOffset);
                else
                    localPull.SetPointerDelta(interaction.ScreenPointerPosition - pointerDownScreen);
                break;
            case InteractionKind.DragEnd:
                if (pointerOperation == PointerOperation.MoveWindow && renderer is not null)
                {
                    var recovered = RecoverPosition(physics.Position, renderer.PixelWidth, renderer.PixelHeight);
                    physics.SettleAt(recovered);
                }
                if (pointerOperation == PointerOperation.MoveWindow) physics.EndDrag();
                else localPull.End();
                break;
            case InteractionKind.Click:
            case InteractionKind.DoubleClick:
                if (renderer is not null)
                {
                    deformationPivot = new Vector2(
                        interaction.LocalPointerPosition.X / renderer.PixelWidth,
                        interaction.LocalPointerPosition.Y / renderer.PixelHeight);
                    deformationRegion = interaction.BodyRegion;
                }
                var reaction = reactionManager.ForInteraction(interaction);
                if (reaction is { } value)
                {
                    characterState.PlayReaction(value.ExpressionId, elapsed, value.DurationSeconds);
                    physics.ApplyReaction(value.VelocityImpulse, value.DeformationImpulse);
                }
                if (interaction.Kind == InteractionKind.DoubleClick && Application.Current is App app)
                    app.ShowChat();
                break;
        }
    }

    private async Task ToggleVoiceListeningSafeAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (xiaoZhiSession.Voice.IsListening)
            {
                await xiaoZhiSession.Voice.StopListeningAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            if (xiaoZhiSession.Connection.State == XiaoZhiConnectionState.Speaking)
            {
                xiaoZhiAudio.StopPlayback();
                await xiaoZhiSession.Connection.SendAbortAsync("wake_word_detected", cancellationToken).ConfigureAwait(false);
            }
            await xiaoZhiSession.Voice.StartListeningAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            DesktopPet.Diagnostics.AppLog.Error("XiaoZhi voice toggle failed; desktop pet remains active", exception);
        }
    }

    private void DrainCharacterCommands()
    {
        while (characterCommands.TryDequeue(out var command))
        {
            if (command.Kind == CharacterCommandKind.SetBaseState) characterState.SetBaseState(command.BaseState);
            else if (command.Expression is not null) characterState.PlayReaction(command.Expression, elapsed, command.DurationSeconds);
        }
    }

    private static IntPtr StaticWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        => active?.HandleMessage(hwnd, msg, wParam, lParam) ?? NativeMethods.DefWindowProc(hwnd, msg, wParam, lParam);

    private int ScaledContentWidth => Math.Max(24, (int)MathF.Round(baseContentWidth * userScale * dpiScale));
    private int ScaledContentHeight => Math.Max(36, (int)MathF.Round(baseContentHeight * userScale * dpiScale));

    private void ResizeForScale(int wheelDelta)
    {
        if (wheelDelta == 0) return;
        var steps = wheelDelta / 120f;
        userScale = Math.Clamp(userScale * MathF.Pow(1.115f, steps),
            (float)config.Window.MinScale, (float)config.Window.MaxScale);
        RecreateRendererAtScale(null);
    }

    private void RecreateRendererAtScale(Vector2? anchorScreen)
    {
        if (renderer is null || physics is null) return;
        var oldWidth = renderer.PixelWidth;
        var oldHeight = renderer.PixelHeight;
        var oldPosition = physics.Position;
        var anchor = anchorScreen ?? (NativeMethods.GetCursorPos(out var point)
            ? new Vector2(point.X, point.Y)
            : oldPosition + new Vector2(oldWidth / 2f, oldHeight / 2f));
        var relative = new Vector2(
            Math.Clamp((anchor.X - oldPosition.X) / oldWidth, 0, 1),
            Math.Clamp((anchor.Y - oldPosition.Y) / oldHeight, 0, 1));

        renderer.Dispose();
        renderer = null;
        var contentWidth = ScaledContentWidth;
        var contentHeight = ScaledContentHeight;
        var newWidth = contentWidth + Math.Max(24, (int)Math.Ceiling(contentWidth * .10)) * 2;
        var newHeight = contentHeight + Math.Max(32, (int)Math.Ceiling(contentHeight * .08)) * 2;
        var newPosition = anchor - relative * new Vector2(newWidth, newHeight);
        newPosition = RecoverPosition(newPosition, newWidth, newHeight);
        NativeMethods.SetWindowPos(hwnd, config.AlwaysOnTop ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_TOP,
            (int)newPosition.X, (int)newPosition.Y,
            newWidth, newHeight, NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        renderer = new DirectCompositionRenderer(hwnd, contentWidth, contentHeight, config);
        physics.Teleport(newPosition);
        renderer.Render(new RenderPose(elapsed, Vector2.UnitX, deformationPivot, deformationRegion, 0, 0, 0, Vector2.Zero, opacity));
    }

    private static Vector2 RecoverPosition(Vector2 position, int width, int height)
    {
        var center = new NativeMethods.POINT
        {
            X = (int)position.X + width / 2,
            Y = (int)position.Y + height / 2
        };
        var monitor = NativeMethods.MonitorFromPoint(center, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var info = new NativeMethods.MONITORINFO
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>()
        };
        if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info)) return position;

        const int minimumVisible = 96;
        var minX = info.rcWork.Left - width + minimumVisible;
        var maxX = info.rcWork.Right - minimumVisible;
        var minY = info.rcWork.Top - height + minimumVisible;
        var maxY = info.rcWork.Bottom - minimumVisible;
        return new Vector2(Math.Clamp(position.X, minX, maxX), Math.Clamp(position.Y, minY, maxY));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (hwnd != IntPtr.Zero) NativeMethods.KillTimer(hwnd, RenderTimerId);
        if (physics is not null && double.IsPositiveInfinity(automaticCloseAfterSeconds))
        {
            try
            {
                new WindowState((int)MathF.Round(physics.Position.X), (int)MathF.Round(physics.Position.Y), userScale).Save();
            }
            catch (Exception exception)
            {
                DesktopPet.Diagnostics.AppLog.Error("Window state could not be saved", exception);
            }
        }
        renderer?.Dispose();
        renderer = null;
        speechBubble.Dispose();
        if (ReferenceEquals(active, this)) active = null;
        interactionManager.Interaction -= OnInteraction;
        windowLifetime.Cancel();
        xiaoZhiBridge.Dispose();
        xiaoZhiAudio.Dispose();
        try
        {
            var shutdownTask = xiaoZhiSession.DisposeAsync().AsTask();
            if (!shutdownTask.Wait(TimeSpan.FromSeconds(2)))
                DesktopPet.Diagnostics.AppLog.Info("XiaoZhi shutdown exceeded the two-second budget; process shutdown will continue.");
        }
        catch (AggregateException exception)
        {
            DesktopPet.Diagnostics.AppLog.Error("XiaoZhi shutdown failed; native resources will still be released", exception.Flatten());
        }
        try
        {
            var seenUpdate = memory.UpdateLastSeenAsync(CancellationToken.None);
            if (!seenUpdate.Wait(TimeSpan.FromSeconds(1)))
                DesktopPet.Diagnostics.AppLog.Info("Last-seen update exceeded the one-second budget.");
            var memoryShutdown = memory.DisposeAsync().AsTask();
            if (!memoryShutdown.Wait(TimeSpan.FromSeconds(2)))
                DesktopPet.Diagnostics.AppLog.Info("Character-memory shutdown exceeded the two-second budget; process shutdown will continue.");
        }
        catch (AggregateException exception)
        {
            DesktopPet.Diagnostics.AppLog.Error("Character-memory shutdown failed", exception.Flatten());
        }
        windowLifetime.Dispose();
        DesktopPet.Diagnostics.AppLog.Info("Native pet resources disposed.");
    }

    private enum PointerOperation
    {
        None,
        LocalPull,
        MoveWindow,
        Resize
    }
}
