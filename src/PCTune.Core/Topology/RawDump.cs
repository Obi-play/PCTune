using System.Text;
using PCTune.Core.Topology.Interop;

namespace PCTune.Core.Topology;

/// <summary>
/// Volcado del árbol PCI tal como lo da Windows. Sirve para depurar y para que los colaboradores
/// obtengan los IDs que hay que añadir a data/chipsets.json.
/// </summary>
public static class RawDump
{
    public static string Pci()
    {
        var nodes = DeviceTree.Enumerate("PCI");
        var byId = nodes.ToDictionary(n => n.InstanceId, StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();

        void Write(DeviceNode n, int depth)
        {
            var p = n.PciProps;
            string V(uint pid) => p.TryGetValue(pid, out var v) ? v.ToString() : "-";
            sb.Append(new string(' ', depth * 2))
              .Append(PciIds.Parse(n.InstanceId) is { } id ? $"[{id.Vendor}:{id.Device}] " : "")
              .Append(n.Name)
              .Append($"  tipo={V(1)} clase={V(3)}/{V(4)} actual=Gen{V(9)} x{V(10)} max=Gen{V(11)} x{V(12)}")
              .AppendLine();
            foreach (var child in nodes.Where(c => string.Equals(c.ParentId, n.InstanceId, StringComparison.OrdinalIgnoreCase)))
                Write(child, depth + 1);
        }

        foreach (var root in nodes.Where(n => n.ParentId is null || !byId.ContainsKey(n.ParentId)))
        {
            sb.AppendLine($"(bus raíz: {root.ParentId})");
            Write(root, 1);
        }
        return sb.ToString();
    }
}
