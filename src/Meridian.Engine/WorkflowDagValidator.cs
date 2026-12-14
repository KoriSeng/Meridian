using System.Collections;

namespace Meridian.Engine;

/// <summary>
/// The result of DAG validation. Implements <see cref="IReadOnlyList{T}"/> so
/// callers can treat it as the list of errors directly, or inspect
/// <see cref="IsValid"/>/<see cref="Errors"/>.
/// </summary>
public sealed class WorkflowDagValidationResult : IReadOnlyList<string>
{
    private readonly IReadOnlyList<string> _errors;

    public WorkflowDagValidationResult(IEnumerable<string> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        _errors = errors.ToArray();
    }

    public IReadOnlyList<string> Errors => _errors;

    public bool IsValid => _errors.Count == 0;

    public int Count => _errors.Count;

    public string this[int index] => _errors[index];

    public IEnumerator<string> GetEnumerator() => _errors.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public override string ToString() =>
        IsValid ? "Valid" : string.Join(Environment.NewLine, _errors);
}

public sealed class WorkflowValidationException : InvalidOperationException
{
    public WorkflowValidationException(IReadOnlyList<string> errors)
        : base(
            "Workflow definition is invalid:" + Environment.NewLine +
            string.Join(Environment.NewLine, errors))
    {
        Errors = errors;
    }

    public IReadOnlyList<string> Errors { get; }
}

/// <summary>
/// Validates the engine-owned execution graph. Canvas is intentionally not
/// inspected.
/// </summary>
public class WorkflowDagValidator
{
    public WorkflowDagValidationResult Validate(
        WorkflowDefinitionDocument definition) => ValidateCore(definition);

    public WorkflowDagValidationResult Validate(
        WorkflowExecutionGraph? graph) => ValidateCore(graph);

    public static WorkflowDagValidationResult Validate(
        WorkflowDefinitionDocument definition,
        bool _ = true) => ValidateCore(definition);

    public static WorkflowDagValidationResult Validate(
        WorkflowExecutionGraph? graph,
        bool _ = true) => ValidateCore(graph);

    public void EnsureValid(WorkflowDefinitionDocument definition) =>
        EnsureValidCore(definition);

    public void EnsureValid(WorkflowExecutionGraph? graph) =>
        EnsureValidCore(graph);

    public static void EnsureValid(
        WorkflowDefinitionDocument definition,
        bool _ = true) => EnsureValidCore(definition);

    public static void EnsureValid(
        WorkflowExecutionGraph? graph,
        bool _ = true) => EnsureValidCore(graph);

    private static WorkflowDagValidationResult ValidateCore(
        WorkflowDefinitionDocument definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return ValidateCore(definition.Execution);
    }

    private static void EnsureValidCore(WorkflowDefinitionDocument definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        EnsureValidCore(definition.Execution);
    }

    private static void EnsureValidCore(WorkflowExecutionGraph? graph)
    {
        var result = ValidateCore(graph);
        if (!result.IsValid)
        {
            throw new WorkflowValidationException(result.Errors);
        }
    }

    private static WorkflowDagValidationResult ValidateCore(
        WorkflowExecutionGraph? graph)
    {
        var errors = new List<string>();
        if (graph is null)
        {
            errors.Add("Execution graph is required.");
            return new WorkflowDagValidationResult(errors);
        }

        if (graph.Nodes is null || graph.Nodes.Count == 0)
        {
            errors.Add("Execution graph must contain at least one node.");
            return new WorkflowDagValidationResult(errors);
        }

        if (string.IsNullOrWhiteSpace(graph.EntryNodeId))
        {
            errors.Add("entryNodeId must be non-empty.");
        }
        else if (!graph.Nodes.ContainsKey(graph.EntryNodeId))
        {
            errors.Add(
                $"entryNodeId '{graph.EntryNodeId}' does not exist in nodes.");
        }

        var edges = graph.Edges ?? Array.Empty<WorkflowEdge>();
        foreach (var edge in edges)
        {
            if (edge is null)
            {
                errors.Add("Edge entries must not be null.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(edge.From) ||
                !graph.Nodes.ContainsKey(edge.From))
            {
                errors.Add($"Edge 'from' node '{edge.From}' does not exist in nodes.");
            }

            if (string.IsNullOrWhiteSpace(edge.To) ||
                !graph.Nodes.ContainsKey(edge.To))
            {
                errors.Add($"Edge 'to' node '{edge.To}' does not exist in nodes.");
            }
        }

        ValidateNodes(graph.Nodes, errors);
        ValidateAcyclic(graph.Nodes, edges, errors);
        ValidateReachability(graph, edges, errors);

        return new WorkflowDagValidationResult(errors);
    }

    private static void ValidateNodes(
        IReadOnlyDictionary<string, WorkflowNode> nodes,
        List<string> errors)
    {
        foreach (var (nodeId, node) in nodes)
        {
            if (string.IsNullOrWhiteSpace(nodeId))
            {
                errors.Add("Node ids must be non-empty.");
            }

            if (node is null)
            {
                errors.Add($"Node '{nodeId}' must not be null.");
                continue;
            }

            switch (node.Type)
            {
                case WorkflowNodeTypes.HumanForm:
                    if (string.IsNullOrWhiteSpace(node.FormKey))
                    {
                        errors.Add(
                            $"human.form node '{nodeId}' requires a non-empty formKey.");
                    }

                    if (node.FormVersion is null or <= 0)
                    {
                        errors.Add(
                            $"human.form node '{nodeId}' requires formVersion > 0.");
                    }

                    ValidateMapEntries(
                        node.InputMapOrEmpty,
                        $"human.form node '{nodeId}' inputMap",
                        errors);

                    break;

                case WorkflowNodeTypes.Activity:
                    if (string.IsNullOrWhiteSpace(node.ActivityKey))
                    {
                        errors.Add(
                            $"activity node '{nodeId}' requires a non-empty activityKey.");
                    }

                    if (node.Retry is not null)
                    {
                        if (node.Retry.MaxAttempts < 1)
                        {
                            errors.Add(
                                $"activity node '{nodeId}' retry.maxAttempts must be >= 1.");
                        }

                        if (node.Retry.BackoffSeconds < 0)
                        {
                            errors.Add(
                                $"activity node '{nodeId}' retry.backoffSeconds must be >= 0.");
                        }
                    }

                    ValidateMapEntries(
                        node.InputMapOrEmpty,
                        $"activity node '{nodeId}' inputMap",
                        errors);

                    break;

                case WorkflowNodeTypes.Transform:
                    if (node.OutputMapOrEmpty.Count == 0)
                    {
                        errors.Add(
                            $"transform node '{nodeId}' requires a non-empty outputMap.");
                    }

                    ValidateMapEntries(
                        node.OutputMapOrEmpty,
                        $"transform node '{nodeId}' outputMap",
                        errors);

                    break;

                default:
                    errors.Add(
                        $"Node '{nodeId}' has unknown type '{node.Type}'.");
                    break;
            }
        }
    }

    private static void ValidateMapEntries(
        IReadOnlyDictionary<string, string> map,
        string mapDescription,
        List<string> errors)
    {
        if (map.Count > 0 &&
            map.Any(pair =>
                string.IsNullOrWhiteSpace(pair.Key) ||
                string.IsNullOrWhiteSpace(pair.Value)))
        {
            errors.Add(
                $"{mapDescription} entries must have non-empty keys and expressions.");
        }
    }

    private static void ValidateAcyclic(
        IReadOnlyDictionary<string, WorkflowNode> nodes,
        IReadOnlyList<WorkflowEdge> edges,
        List<string> errors)
    {
        // White = 0 (unvisited), Gray = 1 (on the current DFS stack),
        // Black = 2 (fully explored).
        var colors = nodes.Keys.ToDictionary(
            nodeId => nodeId,
            _ => 0,
            StringComparer.Ordinal);
        var adjacency = nodes.Keys.ToDictionary(
            nodeId => nodeId,
            _ => new List<string>(),
            StringComparer.Ordinal);

        foreach (var edge in edges)
        {
            if (edge is not null &&
                adjacency.TryGetValue(edge.From, out var targets) &&
                nodes.ContainsKey(edge.To))
            {
                targets.Add(edge.To);
            }
        }

        foreach (var nodeId in nodes.Keys)
        {
            if (colors[nodeId] == 0 && Visit(nodeId))
            {
                errors.Add(
                    "Execution graph contains a cycle; a DAG is required.");
                return;
            }
        }

        bool Visit(string nodeId)
        {
            colors[nodeId] = 1;
            foreach (var target in adjacency[nodeId])
            {
                if (colors[target] == 1)
                {
                    return true;
                }

                if (colors[target] == 0 && Visit(target))
                {
                    return true;
                }
            }

            colors[nodeId] = 2;
            return false;
        }
    }

    private static void ValidateReachability(
        WorkflowExecutionGraph graph,
        IReadOnlyList<WorkflowEdge> edges,
        List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(graph.EntryNodeId) ||
            !graph.Nodes.ContainsKey(graph.EntryNodeId))
        {
            return;
        }

        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(graph.EntryNodeId);
        reachable.Add(graph.EntryNodeId);

        var adjacency = graph.Nodes.Keys.ToDictionary(
            nodeId => nodeId,
            _ => new List<string>(),
            StringComparer.Ordinal);
        foreach (var edge in edges)
        {
            if (edge is not null &&
                adjacency.TryGetValue(edge.From, out var targets) &&
                graph.Nodes.ContainsKey(edge.To))
            {
                targets.Add(edge.To);
            }
        }

        while (queue.Count > 0)
        {
            var nodeId = queue.Dequeue();
            foreach (var target in adjacency[nodeId])
            {
                if (reachable.Add(target))
                {
                    queue.Enqueue(target);
                }
            }
        }

        foreach (var nodeId in graph.Nodes.Keys)
        {
            if (!reachable.Contains(nodeId))
            {
                errors.Add(
                    $"Node '{nodeId}' is unreachable from entry node " +
                    $"'{graph.EntryNodeId}'.");
            }
        }
    }
}