using System.Text.Json;

namespace DesktopPet.Services.XiaoZhi;

public interface IXiaoZhiMcpTool
{
    string Name { get; }
    ValueTask<JsonElement> InvokeAsync(JsonElement? arguments, CancellationToken cancellationToken);
}

public sealed class XiaoZhiMcpToolRegistry
{
    private readonly Dictionary<string, IXiaoZhiMcpTool> tools = new(StringComparer.Ordinal);

    public bool HasTools => tools.Count > 0;

    public void Register(IXiaoZhiMcpTool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        if (string.IsNullOrWhiteSpace(tool.Name)) throw new ArgumentException("An MCP tool must have a name.", nameof(tool));
        tools[tool.Name] = tool;
    }

    public bool TryGet(string name, out IXiaoZhiMcpTool? tool) => tools.TryGetValue(name, out tool);
}
