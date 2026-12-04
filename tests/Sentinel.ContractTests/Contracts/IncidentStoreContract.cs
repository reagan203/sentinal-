using System.Text.Json.Nodes;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.ContractTests.Contracts;

/// <summary>CT-08, CT-09. Shared by InMemoryIncidentStore and EfIncidentStore (PL-04).</summary>
[Trait("Category", "Contract")]
public abstract class IncidentStoreContract
{
    protected static readonly DateTimeOffset T0 = new(2026, 11, 28, 14, 31, 5, TimeSpan.Zero);

    protected abstract Task<IIncidentStore> CreateSutAsync();

    /// <summary>Returns a ServiceId the store accepts (the EF store needs an existing Services row).</summary>
    protected virtual Task<Guid> CreateServiceAsync() => Task.FromResult(Guid.NewGuid());

    public static Incident NewAggregate(Guid serviceId, int evidenceCount = 3)
    {
        var id = Guid.NewGuid();
        var incident = new Incident
        {
            Id = id,
            Key = $"INC-{Random.Shared.Next(10_000, 99_999)}",
            ServiceId = serviceId,
            Title = "payments-api error rate 42.8% in production",
            Severity = Severity.Critical,
            State = IncidentState.Investigating,
            Fingerprint = "payments-api:ErrorRate",
            StartedAt = T0,
        };
        for (var i = 0; i < evidenceCount; i++)
        {
            incident.Evidence.Add(new EvidenceItem(Guid.NewGuid(), id, (EvidenceType)(i % 6), "prometheus", $"toolu_{i:00}",
                $$"""{"metric":"pool_usage_pct","value":{{100 - i}},"tags":["a","é"],"big":12345678901234}""", T0.AddSeconds(i)));
        }

        var investigation = new Investigation { Id = Guid.NewGuid(), IncidentId = id, Status = InvestigationStatus.Completed, StartedAt = T0, CompletedAt = T0.AddMinutes(2) };
        for (var i = 0; i < 2; i++)
        {
            investigation.AgentRuns.Add(new AgentRun
            {
                Id = Guid.NewGuid(), InvestigationId = investigation.Id, Agent = i == 0 ? "Investigation" : "Diagnosis",
                Status = AgentRunStatus.Succeeded, Model = "replay", Input = """{"prompt":"x"}""", Output = """{"answer":[1,2]}""",
                InputTokens = 1000 + i, OutputTokens = 200 + i, DurationMs = 4100, StartedAt = T0.AddSeconds(10 * i),
            });
        }

        incident.Investigations.Add(investigation);
        incident.Findings.Add(new Finding
        {
            Id = Guid.NewGuid(), IncidentId = id, AgentRunId = investigation.AgentRuns[1].Id, Kind = FindingKind.Hypothesis,
            Description = "DB connections are not released in ProcessPaymentAsync", Confidence = 0.91m,
            Disproof = "Pool usage stays < 50% while errors persist", EvidenceIds = incident.Evidence.Select(e => e.Id).Take(2).ToList(),
        });
        var remediation = new Remediation
        {
            Id = Guid.NewGuid(), IncidentId = id, Kind = RemediationKind.CodePatch, BranchName = "sentinel/fix-" + incident.Key,
            Diff = "diff --git a/x b/x", Explanation = "Dispose the connection", Risks = "Low", Attempt = 1,
            Status = RemediationStatus.Validated, CreatedAt = T0.AddMinutes(3),
        };
        remediation.ValidationRuns.Add(new ValidationRun
        {
            Id = Guid.NewGuid(), RemediationId = remediation.Id, Outcome = ValidationOutcome.Passed, Passed = 48, Failed = 0,
            Report = """{"tests":[{"name":"t1","outcome":"Passed"}]}""", Logs = "ok", DurationMs = 41000, ExecutedAt = T0.AddMinutes(4),
        });
        incident.Remediations.Add(remediation);
        return incident;
    }

    protected static void ShouldMatch(Incident actual, Incident expected)
    {
        actual.Id.ShouldBe(expected.Id);
        actual.Key.ShouldBe(expected.Key);
        actual.State.ShouldBe(expected.State);
        actual.Severity.ShouldBe(expected.Severity);
        actual.Title.ShouldBe(expected.Title);
        actual.StartedAt.ShouldBe(expected.StartedAt);
        actual.LastSequence.ShouldBe(expected.LastSequence);
        actual.WorkflowVersion.ShouldBe(expected.WorkflowVersion);

        actual.Evidence.Count.ShouldBe(expected.Evidence.Count);
        foreach (var e in expected.Evidence)
        {
            var a = actual.Evidence.Single(x => x.Id == e.Id);
            a.Type.ShouldBe(e.Type);
            a.Source.ShouldBe(e.Source);
            a.ToolCallId.ShouldBe(e.ToolCallId);
            a.ObservedAt.ShouldBe(e.ObservedAt);
            JsonNode.DeepEquals(JsonNode.Parse(a.Content), JsonNode.Parse(e.Content)).ShouldBeTrue();
        }

        actual.Findings.Select(f => (f.Id, f.Kind, f.Description, f.Confidence, f.Disproof, string.Join(",", f.EvidenceIds.Order())))
            .OrderBy(x => x.Id)
            .ShouldBe(expected.Findings.Select(f => (f.Id, f.Kind, f.Description, f.Confidence, f.Disproof, string.Join(",", f.EvidenceIds.Order()))).OrderBy(x => x.Id));
        actual.Investigations.SelectMany(i => i.AgentRuns).Select(r => (r.Id, r.Agent, r.InputTokens, r.OutputTokens)).OrderBy(x => x.Id)
            .ShouldBe(expected.Investigations.SelectMany(i => i.AgentRuns).Select(r => (r.Id, r.Agent, r.InputTokens, r.OutputTokens)).OrderBy(x => x.Id));
        actual.Remediations.Select(r => (r.Id, r.Status, r.Diff, r.ValidationRuns.Count)).OrderBy(x => x.Id)
            .ShouldBe(expected.Remediations.Select(r => (r.Id, r.Status, r.Diff, r.ValidationRuns.Count)).OrderBy(x => x.Id));
    }

    [Fact]
    [Trait("Id", "CT-08")]
    public async Task SaveThenGet_FullAggregate_RoundTrips()
    {
        var sut = await CreateSutAsync();
        var incident = NewAggregate(await CreateServiceAsync());

        await sut.SaveAsync(incident, CancellationToken.None);
        var loaded = await sut.GetAsync(incident.Id, CancellationToken.None);

        loaded.ShouldNotBeNull();
        ShouldMatch(loaded, incident);
    }

    [Fact]
    [Trait("Id", "CT-08")]
    public async Task Get_Missing_ReturnsNull()
    {
        var sut = await CreateSutAsync();
        (await sut.GetAsync(Guid.NewGuid(), CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    [Trait("Id", "CT-08")]
    public async Task Save_ChangedStoredEvidence_IsRejectedAndOriginalKept()
    {
        var sut = await CreateSutAsync();
        var incident = NewAggregate(await CreateServiceAsync());
        await sut.SaveAsync(incident, CancellationToken.None);
        var loaded = (await sut.GetAsync(incident.Id, CancellationToken.None))!;
        var original = loaded.Evidence[0];
        loaded.Evidence[0] = new EvidenceItem(original.Id, original.IncidentId, original.Type, "tampered", original.ToolCallId, """{"tampered":true}""", original.ObservedAt);

        Exception? error = null;
        try
        {
            await sut.SaveAsync(loaded, CancellationToken.None);
        }
        catch (Exception ex)
        {
            error = ex;
        }

        error.ShouldNotBeNull("changing stored evidence must fail");
        var reloaded = (await sut.GetAsync(incident.Id, CancellationToken.None))!;
        reloaded.Evidence.Single(e => e.Id == original.Id).Source.ShouldBe(original.Source);
    }

    [Fact]
    [Trait("Id", "CT-08")]
    public async Task AppendEvidence_DuplicateId_IgnoredNotUpdated()
    {
        var sut = await CreateSutAsync();
        var incident = NewAggregate(await CreateServiceAsync());
        await sut.SaveAsync(incident, CancellationToken.None);
        var existing = incident.Evidence[0];
        var fresh = new EvidenceItem(Guid.NewGuid(), incident.Id, EvidenceType.Log, "postgres:TelemetryLogs", "toolu_99", """{"count":312}""", T0.AddMinutes(1));

        await sut.AppendEvidenceAsync(incident.Id,
            [fresh, new EvidenceItem(existing.Id, incident.Id, existing.Type, "changed", "x", "{}", existing.ObservedAt)], CancellationToken.None);

        var loaded = (await sut.GetAsync(incident.Id, CancellationToken.None))!;
        loaded.Evidence.Count.ShouldBe(incident.Evidence.Count + 1);
        loaded.Evidence.Single(e => e.Id == existing.Id).Source.ShouldBe(existing.Source);
    }

    [Fact]
    [Trait("Id", "CT-08")]
    public async Task Save_FindingWithUnknownEvidence_Throws()
    {
        var sut = await CreateSutAsync();
        var incident = NewAggregate(await CreateServiceAsync());
        incident.Findings[0].EvidenceIds.Add(Guid.NewGuid());

        await Should.ThrowAsync<UnknownEvidenceException>(() => sut.SaveAsync(incident, CancellationToken.None));
    }

    [Fact]
    [Trait("Id", "CT-09")]
    public async Task Save_StaleVersion_ThrowsConcurrencyException()
    {
        var sut = await CreateSutAsync();
        var incident = NewAggregate(await CreateServiceAsync());
        await sut.SaveAsync(incident, CancellationToken.None);

        var first = (await sut.GetAsync(incident.Id, CancellationToken.None))!;
        var second = (await sut.GetAsync(incident.Id, CancellationToken.None))!;
        first.TransitionTo(IncidentState.Diagnosing);
        await sut.SaveAsync(first, CancellationToken.None);
        second.TransitionTo(IncidentState.Escalated);

        await Should.ThrowAsync<ConcurrencyException>(() => sut.SaveAsync(second, CancellationToken.None));
        (await sut.GetAsync(incident.Id, CancellationToken.None))!.State.ShouldBe(IncidentState.Diagnosing);
    }

    [Fact]
    [Trait("Id", "CT-09")]
    public async Task Save_SequentialWritesWithReload_AllSucceed()
    {
        var sut = await CreateSutAsync();
        var incident = NewAggregate(await CreateServiceAsync());
        await sut.SaveAsync(incident, CancellationToken.None);

        foreach (var next in new[] { IncidentState.Diagnosing, IncidentState.AnalyzingCode, IncidentState.Remediating })
        {
            var loaded = (await sut.GetAsync(incident.Id, CancellationToken.None))!;
            loaded.TransitionTo(next);
            await sut.SaveAsync(loaded, CancellationToken.None);
        }

        (await sut.GetAsync(incident.Id, CancellationToken.None))!.State.ShouldBe(IncidentState.Remediating);
    }
}
