namespace DesktopPet.Services.XiaoZhi;

public enum XiaoZhiCapabilityStatus { Supported, Unsupported, Unconfirmed }

public sealed record XiaoZhiCloudCapabilities(
    XiaoZhiCapabilityStatus OfficialCloudConnection,
    XiaoZhiCapabilityStatus DesktopDeviceActivation,
    XiaoZhiCapabilityStatus PersistentDeviceBinding,
    XiaoZhiCapabilityStatus WebSocketAuthentication,
    XiaoZhiCapabilityStatus VoiceInput,
    XiaoZhiCapabilityStatus TtsOutput,
    XiaoZhiCapabilityStatus RuntimeTextInput,
    XiaoZhiCapabilityStatus RuntimePersonaInjection,
    XiaoZhiCapabilityStatus RuntimeContextInjection,
    XiaoZhiCapabilityStatus AgentPersonaConfigurationApi,
    XiaoZhiCapabilityStatus Mcp,
    XiaoZhiCapabilityStatus ConversationMemory)
{
    public static XiaoZhiCloudCapabilities OfficialSourceReview { get; } = new(
        XiaoZhiCapabilityStatus.Supported,
        XiaoZhiCapabilityStatus.Unconfirmed,
        XiaoZhiCapabilityStatus.Unconfirmed,
        XiaoZhiCapabilityStatus.Supported,
        XiaoZhiCapabilityStatus.Supported,
        XiaoZhiCapabilityStatus.Supported,
        XiaoZhiCapabilityStatus.Unsupported,
        XiaoZhiCapabilityStatus.Unsupported,
        XiaoZhiCapabilityStatus.Unsupported,
        XiaoZhiCapabilityStatus.Unconfirmed,
        XiaoZhiCapabilityStatus.Supported,
        XiaoZhiCapabilityStatus.Unconfirmed);
}
