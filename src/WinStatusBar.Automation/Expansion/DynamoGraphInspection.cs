using System.Text.Json;

namespace WinStatusBar.ExecutorExpansion;

public sealed record DynamoNode(string Id, string Type, string? PythonEngine, string? Function);
public sealed record DynamoGraphReport(string? Version, int? NodeCount, int? ConnectorCount,
    IReadOnlyList<DynamoNode> Nodes, string[] PackageDependencies, bool? HasBindings, string[] Diagnostics, string Status);
public static class DynamoGraphInspection
{
    public static async Task<DynamoGraphReport> ReadAsync(string path, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(path) || !path.EndsWith(".dyn", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Informe arquivo .dyn absoluto.");
        var file = new FileInfo(path);
        if (!file.Exists || file.Length > 20 * 1024 * 1024) throw new ArgumentException("Arquivo ausente ou maior que 20 MiB.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > 20 * 1024 * 1024) throw new ArgumentException("Arquivo maior que 20 MiB.");
        try
        {
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            return Inspect(document.RootElement);
        }
        catch (JsonException)
        {
            stream.Position = 0;
            using var reader = new StreamReader(stream);
            int first;
            do { ct.ThrowIfCancellationRequested(); first = reader.Read(); } while (first >= 0 && char.IsWhiteSpace((char)first));
            return Unsupported(first == '<' ? "Formato XML antigo não suportado." : "Arquivo sem JSON válido.");
        }
    }
    private const string Caution = "Nós ausentes e pacotes instalados não foram verificados em runtime. Nenhum grafo executado.";
    private static DynamoGraphReport Unsupported(string why) =>
        new(null, null, null, [], [], null, [why, Caution], "unsupported");

    public static DynamoGraphReport Inspect(JsonElement graph)
    {
        if (graph.ValueKind != JsonValueKind.Object) return Unsupported("A raiz não é um objeto Dynamo.");
        var diagnostics = new List<string>(); var nodes = new List<DynamoNode>(); var ids = new HashSet<string>();
        bool hasNodes = graph.TryGetProperty("Nodes", out var array) && array.ValueKind == JsonValueKind.Array;
        bool hasConnectors = graph.TryGetProperty("Connectors", out var c) && c.ValueKind == JsonValueKind.Array;
        bool completeNodes = hasNodes;
        if (hasNodes)
            foreach (var n in array.EnumerateArray())
            {
                if (n.ValueKind != JsonValueKind.Object) { completeNodes = false; continue; }
                string id = Text(n, "Id") ?? ""; string type = Text(n, "ConcreteType") ?? Text(n, "NodeType") ?? "unknown";
                if (id.Length == 0 || !ids.Add(id)) diagnostics.Add("Nó sem ID ou ID duplicado: " + id);
                if (type == "unknown") diagnostics.Add("Tipo não declarado no nó " + id);
                string? engine = Text(n, "Engine");
                if (type.Contains("Python", StringComparison.OrdinalIgnoreCase) && engine is null)
                    diagnostics.Add("Engine Python não declarada no nó " + id + "; não inferir compatibilidade.");
                nodes.Add(new(id, type, engine, Text(n, "FunctionSignature")));
            }
        if (!completeNodes) diagnostics.Add("Nodes ausente ou inválido. Total desconhecido.");
        int? connectors = hasConnectors && c.EnumerateArray().All(item => item.ValueKind == JsonValueKind.Object)
            ? c.GetArrayLength() : null;
        if (connectors is null) diagnostics.Add("Connectors ausente ou inválido. Total desconhecido.");
        string[] packages = [];
        if (graph.TryGetProperty("NodeLibraryDependencies", out var dependencies))
        {
            if (dependencies.ValueKind == JsonValueKind.Array)
                packages = dependencies.EnumerateArray().Select(x => x.GetRawText()).ToArray();
            else diagnostics.Add("NodeLibraryDependencies inválido.");
        }
        bool? bindings = null;
        if (graph.TryGetProperty("Bindings", out var b))
        {
            if (b.ValueKind == JsonValueKind.Array) bindings = b.GetArrayLength() > 0;
            else diagnostics.Add("Bindings inválido.");
        }
        string? version = Text(graph, "Version");
        if (graph.TryGetProperty("View", out var view))
        {
            if (view.ValueKind != JsonValueKind.Object) diagnostics.Add("View inválido.");
            else if (view.TryGetProperty("Dynamo", out var dyn))
            {
                if (dyn.ValueKind != JsonValueKind.Object) diagnostics.Add("View.Dynamo inválido.");
                else version = Text(dyn, "Version") ?? version;
            }
        }
        string status = !hasNodes && !hasConnectors ? "unsupported" : diagnostics.Count > 0 ? "partial" : "ok";
        if (bindings == true) diagnostics.Add("Bindings existentes: preservar ao executar para evitar duplicação de elementos.");
        diagnostics.Add(Caution);
        return new(version, completeNodes ? nodes.Count : null, connectors, nodes, packages, bindings, diagnostics.ToArray(), status);
    }
    private static string? Text(JsonElement element, string key) =>
        element.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;
}
