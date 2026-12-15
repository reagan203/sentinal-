using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Sentinel.AgentTests.Fakes;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.AgentTests.Contracts;

[Trait("Category", "Agent")]
public sealed class EventSchemaTests
{
    private static readonly Lazy<JsonSchema> Schema = new(() => JsonSchema.FromText(File.ReadAllText(Locate())));

    private static string Locate()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "contracts", "events.schema.json");
            if (File.Exists(path)) return path;
        }

        throw new FileNotFoundException("contracts/events.schema.json");
    }

    private static void AssertAllValid(OrchestrationHarness h)
    {
        var keys = h.Store.All().ToDictionary(i => i.Id, i => i.Key);
        var failures = new List<string>();
        foreach (var evt in h.Events.Events)
        {
            var envelope = new JsonObject
            {
                ["incidentId"] = evt.IncidentId.ToString(),
                ["incidentKey"] = keys[evt.IncidentId],
                ["sequence"] = evt.Sequence,
                ["type"] = evt.Type,
                ["occurredAt"] = evt.CreatedAt.ToString("O"),
                ["payload"] = JsonNode.Parse(evt.Payload),
            };
            using var doc = JsonDocument.Parse(envelope.ToJsonString());
            var result = Schema.Value.Evaluate(doc.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
            if (!result.IsValid)
            {
                var errors = (result.Details ?? []).Where(d => d.Errors is not null).SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}"));
                failures.Add($"{evt.Type} {evt.Payload} => {string.Join(" | ", errors)}");
            }
        }

        failures.ShouldBeEmpty(string.Join("\n", failures));
    }

    [Fact]
    [Trait("Id", "AI-C01")]
    public async Task HappyPath_EveryEvent_MatchesSchema()
    {
        var h = new OrchestrationHarness();
        await h.ResolvedAsync();
        h.Events.Events.Select(e => e.Type).Distinct().Count().ShouldBeGreaterThan(10);
        AssertAllValid(h);
    }

    [Fact]
    [Trait("Id", "AI-C02")]
    public async Task RetryRejectAndEscalation_EveryEvent_MatchesSchema()
    {
        var h = new OrchestrationHarness();
        h.Sandbox.Then(ValidationOutcome.Failed);
        var id = await h.NewIncidentAsync();
        await h.RunUntilAsync(id, IncidentState.AwaitingApproval, 40);
        await h.RejectAsync(id);
        await h.RunUntilAsync(id, IncidentState.AwaitingApproval, 40);
        await h.ApproveAsync(id);
        await h.CiAsync(id, PipelineConclusion.Failure);
        await h.RunUntilAsync(id, IncidentState.Escalated, 40);
        AssertAllValid(h);
    }

    [Fact]
    [Trait("Id", "AI-C03")]
    public async Task RollbackPath_EveryEvent_MatchesSchema()
    {
        var h = new OrchestrationHarness();
        var id = await h.AwaitingApprovalAsync();
        await h.ApproveAsync(id);
        await h.CiAsync(id, PipelineConclusion.Success);
        await h.DeployAsync(id, "staging");
        await h.RunAsync(id);
        await h.DeployAsync(id, "production");
        h.Verifier.Then(VerificationResultKind.Failed);
        await h.RunAsync(id);

        var inc = h.Get(id);
        var rollback = new Remediation
        {
            Id = Guid.NewGuid(), IncidentId = id, Kind = RemediationKind.Rollback, Diff = string.Empty, Explanation = "roll back",
            Risks = string.Empty, Attempt = 1, Status = RemediationStatus.Proposed, CreatedAt = h.Clock.UtcNow,
        };
        inc.Remediations.Add(rollback);
        await h.Store.SaveAsync(inc, CancellationToken.None);
        await h.Sut.OnApprovalAsync(rollback.Id, ApprovalDecision.Approved, CancellationToken.None);
        await h.PipelineAsync(id, h.Options.cfgRollbackWorkflow, PipelineRunStatus.Completed, PipelineConclusion.Success, remediationId: rollback.Id);

        h.State(id).ShouldBe(IncidentState.Escalated);
        AssertAllValid(h);
    }

    [Fact]
    [Trait("Id", "AI-C04")]
    public async Task OversizedAgentText_IsClipped_AndStillValid()
    {
        var h = new OrchestrationHarness();
        var huge = string.Concat(Enumerable.Repeat("é\U0001F600", 20_000));
        h.Diagnosis.Default = ctx => new AgentResult("DiagnosisAgent", true, huge, [], [new AgentFinding(FindingKind.Hypothesis, huge, 0.5m, [], huge)], []);
        await h.ResolvedAsync();
        h.Events.Events.ShouldAllBe(e => System.Text.Encoding.UTF8.GetByteCount(e.Payload) <= 16 * 1024);
        AssertAllValid(h);
    }
}
