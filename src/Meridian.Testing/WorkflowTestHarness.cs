using System.Text.Json;
using System.Text.Json.Nodes;
using Meridian.Abstractions.Activities;
using Meridian.Engine;
using Microsoft.Extensions.DependencyInjection;

namespace Meridian.Testing;

/// <summary>
/// In-memory workflow harness: no Docker, no database and no transport. It
/// wires the real <see cref="WorkflowExecutionEngine"/>, a fake clock and
/// activity registrations so tests exercise production execution semantics.
/// </summary>
public sealed class WorkflowTestHarness : IDisposable
{
    public static readonly Guid DefaultTenantId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly IServiceCollection _services;
    private readonly WorkflowDefinitionRegistry _definitions = new();
    private readonly InMemoryWorkflowRunStore _store = new();
    private ServiceProvider? _serviceProvider;
    private WorkflowExecutionEngine? _engine;
    private bool _built;

    public WorkflowTestHarness(
        TimeProvider? timeProvider = null,
        Guid? tenantId = null)
        : this(new ServiceCollection(), timeProvider, tenantId)
    {
    }

    public WorkflowTestHarness(
        IServiceCollection services,
        TimeProvider? timeProvider = null,
        Guid? tenantId = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        TimeProvider = timeProvider ?? new FakeTimeProvider();
        TenantId = tenantId ?? DefaultTenantId;
        _services.AddSingleton<IActivityRegistry, ActivityRegistry>();
    }

    public TimeProvider TimeProvider { get; }

    public Guid TenantId { get; }

    public IWorkflowRunStore Store => _store;

    public IServiceCollection ServiceCollection
    {
        get
        {
            EnsureNotBuilt();
            return _services;
        }
    }

    public WorkflowExecutionEngine Engine
    {
        get
        {
            EnsureEngine();
            return _engine!;
        }
    }

    public IActivityRegistry ActivityRegistry
    {
        get
        {
            EnsureEngine();
            return _serviceProvider!.GetRequiredService<IActivityRegistry>();
        }
    }

    public IServiceProvider Services
    {
        get
        {
            EnsureEngine();
            return _serviceProvider!;
        }
    }

    public WorkflowTestHarness AddActivity<TActivity>()
        where TActivity : class, IWorkflowActivity
    {
        EnsureNotBuilt();
        _services.AddMeridianActivity<TActivity>();
        return this;
    }
    public WorkflowTestHarness AddActivity(IWorkflowActivity instance)
    {
        EnsureNotBuilt();
        _services.AddMeridianActivity(instance);
        return this;
    }

    public WorkflowTestHarness ConfigureServices(
        Action<IServiceCollection> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        EnsureNotBuilt();
        configure(_services);
        return this;
    }

    public WorkflowTestHarness RegisterActivity<TActivity>()
        where TActivity : class, IWorkflowActivity => AddActivity<TActivity>();

    public WorkflowTestHarness RegisterActivity(IWorkflowActivity instance) =>
        AddActivity(instance);

    public WorkflowDefinitionDocument Publish(
        WorkflowDefinitionDocument definition)
    {
        return _definitions.Publish(definition);
    }

    public WorkflowDefinitionDocument PublishDefinition(
        WorkflowDefinitionDocument definition) => Publish(definition);

    public WorkflowDefinitionDocument PublishJson(string json)
    {
        return _definitions.Publish(WorkflowDefinitionJson.Parse(json));
    }

    public WorkflowDefinitionDocument Publish(string json) => PublishJson(json);

    public WorkflowDefinitionDocument Publish(JsonElement json) =>
        _definitions.Publish(WorkflowDefinitionJson.Parse(json));

    public WorkflowDefinitionDocument PublishDefinition(string json) =>
        PublishJson(json);

    public WorkflowDefinitionDocument Publish(
        string definitionKey,
        int version,
        WorkflowExecutionGraph execution,
        JsonElement? canvas = null)
    {
        var document = new WorkflowDefinitionDocument(
            definitionKey,
            version,
            execution,
            canvas ?? JsonDocument.Parse("{}").RootElement);
        return Publish(document);
    }

    public WorkflowDefinitionDocument GetDefinition(
        string definitionKey,
        int version) => _definitions.Get(definitionKey, version);

    public Task<WorkflowRunState> StartRunAsync(
        string definitionKey,
        object? input = null,
        ActorContext? actor = null,
        Guid? tenantId = null,
        string? traceParent = null,
        CancellationToken cancellationToken = default)
    {
        EnsureEngine();
        var definition = _definitions.GetLatest(definitionKey);
        return StartRunAsync(
            definition,
            input,
            actor,
            tenantId,
            traceParent,
            cancellationToken);
    }

    public Task<WorkflowRunState> StartRunAsync(
        WorkflowDefinitionDocument definition,
        object? input = null,
        ActorContext? actor = null,
        Guid? tenantId = null,
        string? traceParent = null,
        CancellationToken cancellationToken = default)
    {
        EnsureEngine();
        ArgumentNullException.ThrowIfNull(definition);

        if (actor is null && input is ActorContext suppliedActor)
        {
            actor = suppliedActor;
            input = null;
        }

        var run = _engine!.StartRunAsync(
            definition,
            ToElement(input),
            actor ?? new ActorContext("test-user", Array.Empty<string>()),
            tenantId ?? TenantId,
            traceParent,
            cancellationToken);
        return run;
    }

    public async Task<WorkflowRunState> SubmitFormAsync(
        Guid runId,
        string nodeId,
        object? data,
        ActorContext actor,
        CancellationToken cancellationToken = default)
    {
        EnsureEngine();
        ArgumentNullException.ThrowIfNull(actor);
        return await _engine!.ResumeHumanFormAsync(
            runId,
            nodeId,
            ToElement(data),
            actor,
            cancellationToken).ConfigureAwait(false);
    }

    public Task<WorkflowRunState> SubmitFormAsync(
        Guid runId,
        string nodeId,
        ActorContext actor,
        object? data,
        CancellationToken cancellationToken = default) =>
        SubmitFormAsync(runId, nodeId, data, actor, cancellationToken);

    public Task<WorkflowRunState> SubmitHumanFormAsync(
        Guid runId,
        string nodeId,
        object? data,
        ActorContext actor,
        CancellationToken cancellationToken = default) =>
        SubmitFormAsync(runId, nodeId, data, actor, cancellationToken);

    public Task<WorkflowRunState> DrainAsync(
        Guid runId,
        CancellationToken cancellationToken = default)
    {
        EnsureEngine();
        return _engine!.DrainAsync(runId, cancellationToken);
    }

    public async Task<IReadOnlyList<WorkflowRunState>> DrainAsync(
        CancellationToken cancellationToken = default)
    {
        return await DrainAllAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<WorkflowRunState> StepAsync(
        Guid runId,
        CancellationToken cancellationToken = default) =>
        DrainAsync(runId, cancellationToken);

    public Task<WorkflowRunState> DrainRunAsync(
        Guid runId,
        CancellationToken cancellationToken = default) =>
        DrainAsync(runId, cancellationToken);

    public async Task<IReadOnlyList<WorkflowRunState>> DrainAllAsync(
        CancellationToken cancellationToken = default)
    {
        EnsureEngine();
        var runs = new List<WorkflowRunState>();
        foreach (var run in _store.List())
        {
            if (run.Status is WorkflowRunStatus.Running or WorkflowRunStatus.Pending)
            {
                runs.Add(await _engine!.DrainAsync(run.RunId, cancellationToken)
                    .ConfigureAwait(false));
            }
        }

        return runs;
    }

    public void AdvanceTime(TimeSpan duration)
    {
        if (TimeProvider is FakeTimeProvider fake)
        {
            fake.Advance(duration);
            return;
        }

        var advance = TimeProvider.GetType().GetMethod(
            "Advance",
            new[] { typeof(TimeSpan) });
        if (advance is null)
        {
            throw new InvalidOperationException(
                $"TimeProvider '{TimeProvider.GetType().FullName}' does not expose " +
                "an Advance(TimeSpan) method. Advance the provider directly, " +
                "then call DrainAsync.");
        }

        advance.Invoke(TimeProvider, new object[] { duration });
    }

    public async Task<WorkflowRunState> AdvanceTimeAsync(
        TimeSpan duration,
        Guid runId,
        CancellationToken cancellationToken = default)
    {
        AdvanceTime(duration);
        return await DrainAsync(runId, cancellationToken).ConfigureAwait(false);
    }

    public Task<WorkflowRunState> AdvanceTimeAsync(
        Guid runId,
        TimeSpan duration,
        CancellationToken cancellationToken = default) =>
        AdvanceTimeAsync(duration, runId, cancellationToken);

    public async Task AdvanceTimeAsync(TimeSpan duration)
    {
        AdvanceTime(duration);
        await DrainAllAsync().ConfigureAwait(false);
    }

    public WorkflowRunState GetRun(Guid runId) =>
        _store.Get(runId)
        ?? throw new KeyNotFoundException($"Workflow run '{runId}' was not found.");

    public WorkflowRunState GetRunState(Guid runId) => GetRun(runId);

    public WorkflowStepState GetStep(Guid runId, string nodeId)
    {
        var run = GetRun(runId);
        return run.GetStep(nodeId)
            ?? throw new KeyNotFoundException(
                $"Run '{runId}' has no step for node '{nodeId}'.");
    }

    public IReadOnlyList<WorkflowStepState> GetSteps(Guid runId) =>
        GetRun(runId).Steps.Values.ToArray();

    public IReadOnlyList<WorkflowAuditEvent> GetAuditEvents(Guid runId) =>
        _store.GetAuditEvents(runId);

    public IReadOnlyList<WorkflowAuditEvent> GetAuditTrail(Guid runId) =>
        GetAuditEvents(runId);

    public IReadOnlyList<WorkflowAuditEvent> AuditEvents(Guid runId) =>
        GetAuditEvents(runId);

    public IReadOnlyList<WorkflowRunState> Runs => _store.List();

    public void Dispose()
    {
        _serviceProvider?.Dispose();
        _serviceProvider = null;
    }

    private void EnsureEngine()
    {
        if (_engine is not null)
        {
            return;
        }

        _built = true;
        _serviceProvider = _services.BuildServiceProvider();
        var registry = _serviceProvider.GetRequiredService<IActivityRegistry>();
        _engine = new WorkflowExecutionEngine(registry, _store, TimeProvider);
    }

    private void EnsureNotBuilt()
    {
        if (_built)
        {
            throw new InvalidOperationException(
                "Activities must be registered before the harness starts a run.");
        }
    }

    private static JsonElement ToElement(object? value) =>
        value switch
        {
            null => JsonDocument.Parse("{}").RootElement.Clone(),
            JsonElement element => element.Clone(),
            JsonNode node => JsonSerializer.SerializeToElement(
                node,
                WorkflowJson.Options),
            _ => JsonSerializer.SerializeToElement(value, WorkflowJson.Options)
        };
}