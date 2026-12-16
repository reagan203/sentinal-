namespace Sentinel.Domain;

/// <summary>
/// How long stored text may be. The database columns, the request validators and the code that shortens text before it
/// is stored all read these, so they cannot drift apart. Changing one needs a migration and contracts/openapi.yaml.
/// </summary>
public static class FieldLimits
{
    /// <summary>A person's or a project's name.</summary>
    public const int Name = 200;
    /// <summary>An e-mail address (RFC 3696).</summary>
    public const int Email = 320;
    /// <summary>A service's name.</summary>
    public const int ServiceName = 100;
    /// <summary>A service's programming language.</summary>
    public const int Language = 50;
    /// <summary>Any URL.</summary>
    public const int Url = 500;
    /// <summary>An environment's name.</summary>
    public const int EnvironmentName = 20;
    /// <summary>A folder inside a repository.</summary>
    public const int Folder = 200;
    /// <summary>A sandbox image name.</summary>
    public const int SandboxImage = 200;
    /// <summary>A ConnectionStrings name.</summary>
    public const int ConnectionName = 60;
    /// <summary>A workflow or workflow job name.</summary>
    public const int Workflow = 100;
    /// <summary>A repository owner, repository name or branch.</summary>
    public const int RepositoryPart = 100;
    /// <summary>"owner/name".</summary>
    public const int RepositoryFullName = RepositoryPart + 1 + RepositoryPart;
    /// <summary>An incident's title.</summary>
    public const int IncidentTitle = 300;
    /// <summary>An incident's fingerprint.</summary>
    public const int Fingerprint = 200;
    /// <summary>An approver's comment or reason.</summary>
    public const int DecisionText = 2000;
    /// <summary>Why a deployment got its verdict.</summary>
    public const int VerdictReason = 1000;
    /// <summary>Free text inside a timeline event (the event schemas cap it too).</summary>
    public const int EventText = 500;
    /// <summary>A deployed version.</summary>
    public const int Version = 50;
    /// <summary>A full commit sha.</summary>
    public const int CommitSha = 40;
    /// <summary>A container image with its tag.</summary>
    public const int ImageTag = 300;
    /// <summary>X-GitHub-Delivery.</summary>
    public const int DeliveryId = 100;
    /// <summary>X-GitHub-Event.</summary>
    public const int DeliveryEvent = 50;
    /// <summary>A job kind.</summary>
    public const int JobKind = 100;
    /// <summary>The error kept on a failed job.</summary>
    public const int JobError = 4000;
    /// <summary>An LLM model name.</summary>
    public const int ModelName = 100;
    /// <summary>The environment label on stored telemetry.</summary>
    public const int TelemetryEnvironment = 50;
    /// <summary>A log record's severity.</summary>
    public const int LogSeverity = 20;
    /// <summary>A span's name.</summary>
    public const int SpanName = 300;

    /// <summary>The text, cut to at most <paramref name="max"/> characters and never in the middle of an emoji.</summary>
    /// <param name="text">Text to shorten.</param>
    /// <param name="max">Longest result.</param>
    public static string Truncate(this string text, int max)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length <= max)
        {
            return text;
        }

        return text[..(max > 0 && char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)];
    }
}
