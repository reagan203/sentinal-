using Sentinel.Domain;
namespace Sentinel.Application.Orchestration;

public sealed class OrchestrationOptions
{
    public const string SectionName = "Sentinel:Orchestration";

    /// <summary>"HEAD" (default) is the newest commit on the default branch when the fix is written; a sha pins it.</summary>
    public string cfgBaseRef { get; set; } = HeadRef;
    public const string HeadRef = "HEAD";
    public string cfgProductionJob { get; set; } = EnvironmentNames.Production;
    public string cfgStagingEnvironment { get; set; } = EnvironmentNames.Staging;
    public string cfgProductionEnvironment { get; set; } = EnvironmentNames.Production;
    public int cfgMaxAttempts { get; set; } = 3;
    public int cfgMaxAgentRuns { get; set; } = 40;
    public int cfgSandboxTimeoutSecs { get; set; } = 180;
    public int cfgVerifyPollSecs { get; set; } = 15;
    public int cfgVerifyDeadlineSecs { get; set; } = 600;
    public int cfgTokenBudget { get; set; } = 150_000;
    public int cfgLlmTimeoutSecs { get; set; } = 60;
    public int cfgHealthyMinutes { get; set; } = 3;
    public double cfgHealthyErrorRate { get; set; } = 0.01;
    public double cfgHealthyPoolPct { get; set; } = 70;
    public int cfgGuardWindowSecs { get; set; } = 600;
}
