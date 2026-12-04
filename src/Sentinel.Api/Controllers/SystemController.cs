using System.Reflection;
using Microsoft.AspNetCore.Mvc;

namespace Sentinel.Api.Controllers;

/// <summary>Liveness and build information. Anonymous by design (SRS 10).</summary>
[ApiController]
public sealed class SystemController(IConfiguration configuration) : ControllerBase
{
    [HttpGet("/health")]
    [HttpGet("/api/v1/health")]
    public IActionResult Health() => Ok(new { status = "ok" });

    [HttpGet("/version")]
    [HttpGet("/api/v1/version")]
    public IActionResult Version()
    {
        var version = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var sha = configuration["SENTINEL_GIT_SHA"];
        return Ok(new { version, gitSha = string.IsNullOrWhiteSpace(sha) ? "dev" : sha });
    }
}
