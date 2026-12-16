namespace Sentinel.Domain;

/// <summary>Thrown when a state transition is not one of the 49 in <see cref="IncidentTransitions"/> (SRS section 6).</summary>
public sealed class InvalidTransitionException : Exception
{
    /// <summary>Creates the exception for a rejected transition.</summary>
    /// <param name="from">Current state.</param>
    /// <param name="to">Requested state.</param>
    public InvalidTransitionException(IncidentState from, IncidentState to)
        : base($"Transition {from} -> {to} is not allowed.")
    {
        From = from;
        To = to;
    }

    /// <summary>Current state.</summary>
    public IncidentState From { get; }

    /// <summary>Requested state.</summary>
    public IncidentState To { get; }
}

/// <summary>
/// Thrown when a write is based on a stale version of an aggregate (optimistic concurrency, deep-end O2 fencing).
/// Callers must reload and re-decide; never blindly retry the same write.
/// </summary>
public sealed class ConcurrencyException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">Message naming the aggregate id.</param>
    /// <param name="inner">Underlying provider exception, if any.</param>
    public ConcurrencyException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Thrown when a referenced entity does not exist. The API maps it to 404 problem+json.</summary>
public sealed class NotFoundException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="entity">Entity name, e.g. "Incident".</param>
    /// <param name="id">The id or key that was not found.</param>
    public NotFoundException(string entity, object id) : base($"{entity} '{id}' was not found.")
    {
        Entity = entity;
        Id = id.ToString() ?? string.Empty;
    }

    /// <summary>Entity name.</summary>
    public string Entity { get; }

    /// <summary>The id or key that was not found.</summary>
    public string Id { get; }
}

/// <summary>Thrown when a finding references evidence ids that do not exist for the incident (SRS 9 rule).</summary>
public sealed class UnknownEvidenceException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="incidentId">Incident id.</param>
    /// <param name="missingIds">Evidence ids that were not found.</param>
    public UnknownEvidenceException(Guid incidentId, IReadOnlyList<Guid> missingIds)
        : base($"Incident {incidentId}: findings reference unknown evidence ids {string.Join(", ", missingIds)}.")
    {
        MissingIds = missingIds;
    }

    /// <summary>Evidence ids that were not found.</summary>
    public IReadOnlyList<Guid> MissingIds { get; }
}
