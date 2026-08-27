namespace DesktopPet.Services.XiaoZhi;

public sealed record XiaoZhiWebSocketSettings(Uri Endpoint, string Token, int ProtocolVersion);

public sealed record XiaoZhiActivationInfo(string? Code, string? Message, string? Challenge, int TimeoutMilliseconds)
{
    public bool Required => !string.IsNullOrWhiteSpace(Code) || !string.IsNullOrWhiteSpace(Challenge);
}

public sealed record XiaoZhiBootstrapResult(
    XiaoZhiDeviceIdentity Identity,
    XiaoZhiActivationInfo? Activation,
    XiaoZhiWebSocketSettings? WebSocket,
    bool DesktopAcceptanceConfirmed = false);

public enum XiaoZhiActivationPollResult { Activated, Pending, Rejected }
