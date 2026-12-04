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
    /// <summary>Environments (staging, production).</summary>
    public List<ServiceEnvironment> Environments { get; set; } = [];
    /// <summary>Detection rules.</summary>
    public List<DetectionRule> DetectionRules { get; set; } = [];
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
    /// <summary>Default branch, e.g. "main".</summary>
    public string DefaultBranch { get; set; } = "main";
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
