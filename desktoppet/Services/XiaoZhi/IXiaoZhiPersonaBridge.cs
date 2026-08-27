using DesktopPet.Character;

namespace DesktopPet.Services.XiaoZhi;

public interface IXiaoZhiPersonaBridge
{
    bool PersonaSyncSupported { get; }
    bool ContextSyncSupported { get; }
    string CapabilityReason { get; }
    Task<XiaoZhiPersonaSyncResult> SynchronizeAsync(CharacterProfile profile, CharacterContext context, CancellationToken cancellationToken);
}

public sealed record XiaoZhiPersonaSyncResult(bool Sent, string Reason);

public sealed class UnsupportedOfficialXiaoZhiPersonaBridge : IXiaoZhiPersonaBridge
{
    public bool PersonaSyncSupported => false;
    public bool ContextSyncSupported => false;
    public string CapabilityReason => "The current official XiaoZhi client protocol has no runtime persona or context injection mechanism.";

    public Task<XiaoZhiPersonaSyncResult> SynchronizeAsync(CharacterProfile profile, CharacterContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new XiaoZhiPersonaSyncResult(false, CapabilityReason));
    }
}
