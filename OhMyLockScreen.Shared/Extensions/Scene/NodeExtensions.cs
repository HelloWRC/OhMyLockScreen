using OhMyLockScreen.Shared.Abstractions.Models.Scene;

namespace OhMyLockScreen.Shared.Extensions.Scene;

public static class NodeExtensions
{
    /// <summary>按子节点顺序深度优先枚举全部后代，不含起始节点。</summary>
    public static IEnumerable<INode> EnumerateDescendants(this INode node)
    {
        foreach (var child in node.EnumerateChildren())
        {
            yield return child;
            foreach (var descendant in child.EnumerateDescendants())
            {
                yield return descendant;
            }
        }
    }

    /// <summary>在当前节点及其后代中查找首个匹配的节点，未找到时返回 null。</summary>
    public static INode? FindNodeById(this INode node, Guid nodeId) =>
        node.NodeId == nodeId ? node : node.EnumerateDescendants().FirstOrDefault(child => child.NodeId == nodeId);

    public static void RegenerateNodeIds(this INode node)
    {
        node.NodeId = Guid.NewGuid();
        foreach (var descendant in node.EnumerateDescendants())
        {
            descendant.NodeId = Guid.NewGuid();
        }
    }
}
