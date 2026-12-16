namespace Sentinel.Domain.Entities;

/// <summary>A seeded user (table Users).</summary>
public class User
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Display name.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Unique e-mail used to log in.</summary>
    public string Email { get; set; } = string.Empty;
    /// <summary>ASP.NET Core Identity password hash. Never the password.</summary>
    public string PasswordHash { get; set; } = string.Empty;
    /// <summary>Role.</summary>
    public UserRole Role { get; set; }
    /// <summary>Creation time.</summary>
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>When an Approver turned the account off; null while it can sign in.</summary>
    public DateTimeOffset? DisabledAt { get; set; }
    /// <summary>Part of every token. Raising it signs the user out everywhere (role, password or access changed).</summary>
    public int TokenVersion { get; set; }
    /// <summary>The password is temporary (set by an Approver) and must be replaced before anything else works.</summary>
    public bool MustChangePassword { get; set; }
}

/// <summary>A project groups services and repositories (table Projects).</summary>
public class Project
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Project name, e.g. "Acme Payments".</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Creation time.</summary>
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Monitored services.</summary>
    public List<Service> Services { get; set; } = [];
    /// <summary>Connected repositories.</summary>
    public List<Repository> Repositories { get; set; } = [];
}

/// <summary>A monitored service, e.g. payments-api (table Services).</summary>
public class Service
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Owning project.</summary>
    public Guid ProjectId { get; set; }
    /// <summary>Service name; equals the OpenTelemetry service.name.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Implementation language, e.g. "C#".</summary>
    public string Language { get; set; } = string.Empty;
    /// <summary>Creation time.</summary>
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>The repository with this service's code. Null: the project's only repository.</summary>
    public Guid? RepositoryId { get; set; }
    /// <summary>How a fix for this service is written, tested and shipped. Empty: Sentinel diagnoses it only.</summary>
    public ServiceDelivery Delivery { get; set; } = new();
    /// <summary>Environments (staging, production).</summary>
    public List<ServiceEnvironment> Environments { get; set; } = [];
    /// <summary>Detection rules.</summary>
    public List<DetectionRule> DetectionRules { get; set; } = [];
}

/// <summary>
/// How a fix for a service is written, tested and shipped (PL-24; columns of table Services). Set by an Approver, never
/// by the LLM. A service without these settings is watched and diagnosed, and its incidents go to a human.
/// </summary>
public class ServiceDelivery
{
    /// <summary>Repository folder with the service's code, e.g. "demo/PaymentsApi"; "." is the repository root.</summary>
    public string? CodePath { get; set; }
    /// <summary>Folders below <see cref="CodePath"/> a fix may change, e.g. "src" and "tests". Nothing else is writable.</summary>
    public List<string> PatchFolders { get; set; } = [];
    /// <summary>Local sandbox image that builds and tests the service; always named sentinel-sandbox-*.</summary>
    public string? SandboxImage { get; set; }
    /// <summary>ConnectionStrings name of the throwaway test database, e.g. "Payments". Null: the tests need none.</summary>
    public string? DatabaseConnectionName { get; set; }
    /// <summary>Name of the GitHub workflow that tests a fix branch, e.g. "payments-ci".</summary>
    public string? CiWorkflow { get; set; }
    /// <summary>Name of the GitHub workflow that deploys staging, then production, e.g. "payments-cd".</summary>
    public string? CdWorkflow { get; set; }
    /// <summary>File name of the workflow that rolls an environment back, e.g. "rollback.yml". Null: no rollbacks.</summary>
    public string? RollbackWorkflow { get; set; }

    /// <summary>What is still missing before Sentinel can fix the service, in plain words. Empty: nothing.</summary>
    public IReadOnlyList<string> Missing()
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(CodePath)) missing.Add("code folder");
        if (PatchFolders.Count == 0) missing.Add("folders a fix may change");
        if (string.IsNullOrWhiteSpace(SandboxImage)) missing.Add("sandbox image");
        if (string.IsNullOrWhiteSpace(CiWorkflow)) missing.Add("CI workflow");
        if (string.IsNullOrWhiteSpace(CdWorkflow)) missing.Add("deployment workflow");
        return missing;
    }
}

/// <summary>A deployment environment of a service (table Environments).</summary>
public class ServiceEnvironment
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Owning service.</summary>
    public Guid ServiceId { get; set; }
    /// <summary>"staging" or "production".</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Base URL of the running service.</summary>
    public string BaseUrl { get; set; } = string.Empty;
    /// <summary>True when deploying here needs a GitHub Environment reviewer.</summary>
    public bool RequiresApproval { get; set; }
}

/// <summary>A connected source repository (table Repositories).</summary>
public class Repository
{
    /// <summary>Primary key; the repoId used by IRepositoryReader.</summary>
    public Guid Id { get; set; }
    /// <summary>Owning project.</summary>
    public Guid ProjectId { get; set; }
    /// <summary>Provider, e.g. "github".</summary>
    public string Provider { get; set; } = "github";
    /// <summary>Repository owner (user or organisation).</summary>
    public string Owner { get; set; } = string.Empty;
    /// <summary>Repository name.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>The branch a repository gets when nobody names one.</summary>
    public const string UsualBranch = "main";
    /// <summary>The only <see cref="Provider"/> so far.</summary>
    public const string GitHubProvider = "github";

    /// <summary>Default branch, e.g. "main".</summary>
    public string DefaultBranch { get; set; } = UsualBranch;
    /// <summary>GitHub App installation id.</summary>
    public long? InstallationId { get; set; }
}

/// <summary>A detection rule (table DetectionRules; FR-05).</summary>
public class DetectionRule
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Owning service.</summary>
    public Guid ServiceId { get; set; }
    /// <summary>Rule kind.</summary>
    public DetectionRuleKind Kind { get; set; }
    /// <summary>Threshold: ratio for ErrorRate and PoolUsage, milliseconds for LatencyP95.</summary>
    public double Threshold { get; set; }
    /// <summary>Minimum requests in the window for the rule to apply.</summary>
    public int MinRequests { get; set; }
    /// <summary>Consecutive breaching windows needed to open an incident.</summary>
    public int Windows { get; set; } = 2;
    /// <summary>Whether the rule is evaluated.</summary>
    public bool Enabled { get; set; } = true;
}
