namespace Sentinel.Application.Orchestration;

public sealed class OrchestrationOptions
{
    public const string SectionName = "Sentinel:Orchestration";

    /// <summary>The name, repository, code and workflow settings below only feed <see cref="ConfiguredServiceDirectory"/>;
    /// with a database each service carries its own (Services.Delivery_*).</summary>
    public string cfgServiceName { get; set; } = "payments-api";
    public string cfgRepositoryId { get; set; } = "5e6d0a2b-0000-4000-8000-000000000301";
    public string cfgCodePath { get; set; } = "demo/PaymentsApi";
    public string cfgPatchFolders { get; set; } = "src,tests";
    public string cfgSandboxImage { get; set; } = "sentinel-sandbox-payments:current";
    public string cfgCiWorkflow { get; set; } = "payments-ci";
    public string cfgCdWorkflow { get; set; } = "payments-cd";
    public string cfgRollbackWorkflow { get; set; } = "rollback.yml";

    /// <summary>"HEAD" (default) is the newest commit on the default branch when the fix is written; a sha pins it.</summary>
    public string cfgBaseRef { get; set; } = HeadRef;
    public const string HeadRef = "HEAD";
    public string cfgProductionJob { get; set; } = "production";
    public string cfgStagingEnvironment { get; set; } = "staging";
    public string cfgProductionEnvironment { get; set; } = "production";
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
