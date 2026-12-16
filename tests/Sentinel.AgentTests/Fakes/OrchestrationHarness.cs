using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sentinel.Agents.Llm;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.AgentTests.Fakes;

public sealed class ScriptedAgent(string name) : IIncidentAgent
{
    private readonly Queue<Func<AgentContext, AgentResult>> _script = new();

    public string Name { get; } = name;
    public List<AgentContext> Calls { get; } = [];
    public Func<AgentContext, AgentResult>? Default { get; set; }

    public ScriptedAgent Then(Func<AgentContext, AgentResult> step)
    {
        _script.Enqueue(step);
        return this;
    }

    public Task<AgentResult> ExecuteAsync(AgentContext ctx, CancellationToken ct)
    {
        Calls.Add(ctx);
        var step = _script.Count > 0 ? _script.Dequeue() : Default ?? throw new InvalidOperationException($"{Name} has no scripted result");
        return Task.FromResult(step(ctx));
    }
}

public sealed class RecordingRollbackProposer : IRollbackProposer
{
    public List<(Guid ServiceId, string Environment, string Reason)> Calls { get; } = [];

    public Task<string?> ProposeAsync(Guid serviceId, string environment, string reason, CancellationToken ct)
    {
        Calls.Add((serviceId, environment, reason));
        return Task.FromResult<string?>("rb-1");
    }
}

public sealed class ScriptedSandbox : ISandboxRunner
{
    private readonly Queue<ValidationOutcome> _outcomes = new();
    public List<SandboxRequest> Requests { get; } = [];
    public ValidationOutcome Default { get; set; } = ValidationOutcome.Passed;

    public ScriptedSandbox Then(ValidationOutcome outcome)
    {
        _outcomes.Enqueue(outcome);
        return this;
    }

    public Task<SandboxResult> RunAsync(SandboxRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        var outcome = _outcomes.Count > 0 ? _outcomes.Dequeue() : Default;
        return Task.FromResult(outcome switch
        {
            ValidationOutcome.Passed => new SandboxResult(outcome, 42, 0, 1, [], "all green", 1200),
            ValidationOutcome.Failed => new SandboxResult(outcome, 40, 2, 1, ["PaymentTests.Leaks", "PaymentTests.Disposes"], "2 tests failed", 1300),
            _ => new SandboxResult(outcome, 0, 0, 0, [], "docker unavailable", 50),
        });
    }
}

public sealed class FakePipelineGateway : IPipelineGateway
{
    public List<OpenPrRequest> Opened { get; } = [];

    public Task<PullRequestInfo> OpenPullRequestAsync(OpenPrRequest request, CancellationToken ct)
    {
        Opened.Add(request);
        return Task.FromResult(new PullRequestInfo(17, "https://github.com/acme/payments/pull/17", request.BranchName, "abc1234"));
    }

    public Task DispatchWorkflowAsync(string? repository, string workflow, IReadOnlyDictionary<string, string> inputs, CancellationToken ct) => Task.CompletedTask;

    public Task<PipelineRunInfo> GetRunAsync(string? repository, long runId, CancellationToken ct) => throw new NotSupportedException();
}

public sealed class ScriptedVerifier : IDeploymentVerifier
{
    private readonly Queue<VerificationResultKind> _results = new();
    public List<Guid> Calls { get; } = [];
    public VerificationResultKind Default { get; set; } = VerificationResultKind.Passed;

    public ScriptedVerifier Then(VerificationResultKind result)
    {
        _results.Enqueue(result);
        return this;
    }

    public Task<VerificationResult> VerifyAsync(Guid deploymentId, CancellationToken ct)
    {
        Calls.Add(deploymentId);
        var result = _results.Count > 0 ? _results.Dequeue() : Default;
        return Task.FromResult(new VerificationResult(result,
            new Dictionary<string, double> { ["errorRate"] = 0.4 },
            new Dictionary<string, double> { ["errorRate"] = 0.002 },
            $"scripted {result}"));
    }
}

public sealed class InMemoryDirectory(InMemoryIncidentStore store) : IIncidentLocator, IDeploymentCatalog
{
    public List<DeploymentFacts> Deployments { get; } = [];

    public Task<Guid?> FindIncidentIdByRemediationAsync(Guid remediationId, CancellationToken ct) =>
        Task.FromResult(store.All().FirstOrDefault(i => i.Remediations.Any(r => r.Id == remediationId))?.Id);

    public Task<DeploymentFacts?> GetAsync(Guid deploymentId, CancellationToken ct) =>
        Task.FromResult(Deployments.FirstOrDefault(d => d.Id == deploymentId));

    public Task<DeploymentFacts?> FindLatestForIncidentAsync(Guid incidentId, string environment, CancellationToken ct) =>
        Task.FromResult(Deployments.Where(d => d.IncidentId == incidentId && d.Environment == environment).OrderByDescending(d => d.DeployedAt).FirstOrDefault());

    public DeploymentFacts Add(Guid incidentId, string environment, DateTimeOffset at, DeploymentType type = DeploymentType.Fix)
    {
        var facts = new DeploymentFacts(Guid.NewGuid(), incidentId, "payments-api", environment, "1.4.3", type, at);
        Deployments.Add(facts);
        return facts;
    }
}

public sealed class OrchestrationHarness
{
    public const string Patch = ReplayLlmProvider.ReplayPatch;

    private readonly IServiceDirectory? _services;

    /// <param name="services">Replaces the directory that answers from the options.</param>
    public OrchestrationHarness(OrchestrationOptions? options = null, IServiceDirectory? services = null)
    {
        _services = services;
        Directory = new InMemoryDirectory(Store);
        Options = options ?? new OrchestrationOptions();
        Investigation = new ScriptedAgent(AgentNames.Investigation) { Default = ctx => Evidence(ctx) };
        Diagnosis = new ScriptedAgent(AgentNames.Diagnosis) { Default = ctx => Ok(AgentNames.Diagnosis, "leak", Finding(FindingKind.Hypothesis, ctx)) };
        CodeAnalysis = new ScriptedAgent(AgentNames.CodeAnalysis)
        {
            Default = ctx => Ok(AgentNames.CodeAnalysis, "found",
                Finding(FindingKind.RootCause, ctx),
                Finding(FindingKind.CodeLocation, ctx, "demo/PaymentsApi/src/Services/PaymentProcessor.cs:ProcessAsync lines 40-44")),
        };
        Remediation = new ScriptedAgent(AgentNames.Remediation) { Default = _ => Proposal(Patch) };
        Sut = Build();
    }

    public InMemoryIncidentStore Store { get; } = new();
    public RecordingEventPublisher Events { get; } = new();
    public NullJobScheduler Jobs { get; } = new();
    public ScriptedSandbox Sandbox { get; } = new();
    public FakePipelineGateway Gateway { get; } = new();
    public ScriptedVerifier Verifier { get; } = new();
    public ManualClock Clock { get; } = new();
    public InMemoryDirectory Directory { get; }
    public LlmUsageMeter Meter { get; } = new();
    public RecordingRollbackProposer Rollbacks { get; } = new();
    public OrchestrationOptions Options { get; }
    public ScriptedAgent Investigation { get; }
    public ScriptedAgent Diagnosis { get; }
    public ScriptedAgent CodeAnalysis { get; }
    public ScriptedAgent Remediation { get; }
    public IncidentOrchestrator Sut { get; private set; }

    public IncidentOrchestrator Build(IEnumerable<IIncidentAgent>? agents = null) => Sut = new IncidentOrchestrator(
        Store, Events, Jobs, agents ?? [Investigation, Diagnosis, CodeAnalysis, Remediation],
        Sandbox, Gateway, Verifier, Directory, Directory,
        _services ?? new ConfiguredServiceDirectory(Microsoft.Extensions.Options.Options.Create(Options)),
        Meter,
        Clock, Microsoft.Extensions.Options.Options.Create(Options), NullLogger<IncidentOrchestrator>.Instance, Rollbacks);

    public async Task<Guid> NewIncidentAsync(IncidentState state = IncidentState.Detected)
    {
        var inc = IncidentFactory.Make($"INC-{Random.Shared.Next(1000, 9999)}", state);
        inc.StartedAt = Clock.UtcNow;
        await Store.SaveAsync(inc, CancellationToken.None);
        return inc.Id;
    }

    public Incident Get(Guid id) => Store.All().Single(i => i.Id == id);

    public IncidentState State(Guid id) => Get(id).State;

    public Task RunAsync(Guid id) => Sut.StartInvestigationAsync(id, CancellationToken.None);

    public async Task RunUntilAsync(Guid id, IncidentState target, int maxSteps = 30)
    {
        for (var i = 0; i < maxSteps && State(id) != target; i++)
            await RunAsync(id);
        State(id).ShouldBe(target);
    }

    public async Task<Guid> AwaitingApprovalAsync()
    {
        var id = await NewIncidentAsync();
        await RunUntilAsync(id, IncidentState.AwaitingApproval);
        return id;
    }

    public Remediation Latest(Guid id) => Get(id).Remediations.OrderByDescending(r => r.Attempt).First();

    public Task ApproveAsync(Guid id) => Sut.OnApprovalAsync(Latest(id).Id, ApprovalDecision.Approved, CancellationToken.None);

    public async Task RejectAsync(Guid id, string reason = "This fix hides the leak instead of closing it")
    {
        var inc = Get(id);
        var rem = inc.Remediations.OrderByDescending(r => r.Attempt).First();
        rem.Approvals.Add(new Approval { Id = Guid.NewGuid(), RemediationId = rem.Id, Decision = ApprovalDecision.Rejected, Reason = reason, CreatedAt = Clock.UtcNow });
        await Store.SaveAsync(inc, CancellationToken.None);
        await Sut.OnApprovalAsync(rem.Id, ApprovalDecision.Rejected, CancellationToken.None);
    }

    public Task PipelineAsync(Guid id, string workflow, PipelineRunStatus status, PipelineConclusion? conclusion, string? job = null, Guid? remediationId = null) =>
        Sut.OnPipelineEventAsync(new PipelineEvent($"d-{Guid.NewGuid()}", 99, workflow, job, status, conclusion,
            "https://github.com/acme/payments/actions/runs/99", "sentinel/fix", remediationId ?? Latest(id).Id, Clock.UtcNow), CancellationToken.None);

    public Task CiAsync(Guid id, PipelineConclusion conclusion) =>
        PipelineAsync(id, Options.cfgCiWorkflow, PipelineRunStatus.Completed, conclusion);

    public async Task<DeploymentFacts> DeployAsync(Guid id, string environment, DeploymentType type = DeploymentType.Fix)
    {
        var dep = Directory.Add(id, environment, Clock.UtcNow, type);
        await Sut.OnDeploymentAsync(dep.Id, CancellationToken.None);
        return dep;
    }

    public async Task<Guid> ResolvedAsync()
    {
        var id = await AwaitingApprovalAsync();
        await ApproveAsync(id);
        await CiAsync(id, PipelineConclusion.Success);
        await DeployAsync(id, "staging");
        await RunAsync(id);
        await PipelineAsync(id, Options.cfgCdWorkflow, PipelineRunStatus.InProgress, null, Options.cfgProductionJob);
        await DeployAsync(id, "production");
        await RunAsync(id);
        return id;
    }

    public static AgentResult Ok(string agent, string summary, params AgentFinding[] findings) =>
        new(agent, true, summary, [], findings, []);

    public static AgentResult Failed(string agent, string summary = "could not do it") =>
        new(agent, false, summary, [], [], []);

    public static AgentResult Proposal(string diff) =>
        new(AgentNames.Remediation, true, new RemediationProposal("Dispose the connection", diff, "Closes the leak", "Low").ToJson(), [], [], []);

    public static AgentFinding Finding(FindingKind kind, AgentContext ctx, string description = "Connection leak in ProcessAsync") =>
        new(kind, description, 0.9m, ctx.Evidence.Select(e => e.Id).ToList(), "pool drops after restart");

    public static AgentResult Evidence(AgentContext ctx)
    {
        var item = new EvidenceItem(Guid.NewGuid(), ctx.IncidentId, EvidenceType.Metric, "prometheus", "metric:error_rate",
            JsonSerializer.Serialize(new { metric = "error_rate", latestValue = 0.47 }), DateTimeOffset.UtcNow);
        return new AgentResult(AgentNames.Investigation, true, "pool exhausted", [item], [], []);
    }
}
