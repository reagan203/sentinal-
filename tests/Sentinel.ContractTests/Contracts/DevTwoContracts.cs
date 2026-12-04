namespace Sentinel.ContractTests.Contracts;

// CT-11 (ILlmProvider replay is deterministic) and CT-12 (IOrchestrator.StartInvestigation is idempotent per incident)
// are written by Dev 2 in AI-01 and AI-02. These placeholders keep the ids visible in test reports until then.
[Trait("Category", "Contract")]
public sealed class DevTwoContractPlaceholders
{
    [Fact(Skip = "TODO(Dev 2, AI-01): ReplayLlmProvider contract body.")]
    [Trait("Id", "CT-11")]
    public void LlmProvider_Replay_IsDeterministic()
    {
    }

    [Fact(Skip = "TODO(Dev 2, AI-02): orchestrator idempotency contract body.")]
    [Trait("Id", "CT-12")]
    public void Orchestrator_StartInvestigationTwice_IsIdempotent()
    {
    }
}
