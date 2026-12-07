using System.Security.Claims;
using Assets.SecurityMaintenance;
using AssetManagement.Services;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Controllers;

[ApiController]
[Route("api/security-maintenance")]
public sealed class SecurityMaintenanceController(
    SecurityMaintenanceService maintenance,
    AuthenticationSessionService authentication) : ControllerBase
{
    [HttpGet("users")]
    public Task<IActionResult> GetUsers([FromQuery] string? search = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 25) =>
        Run(async () => await maintenance.GetUsersAsync(search, page, pageSize));

    [HttpGet("users/{id:int}")]
    public Task<IActionResult> GetUser(int id) => Run(async () => await maintenance.GetUserAsync(id));

    [HttpPost("users")]
    public async Task<IActionResult> CreateUser([FromBody] UserSaveRequest? request)
    {
        if (!ModelState.IsValid || request is null) return InvalidBody();
        return await Run(async () => await maintenance.SaveUserAsync(null, request, await GetActorIdAsync()));
    }

    [HttpPut("users/{id:int}")]
    public async Task<IActionResult> UpdateUser(int id, [FromBody] UserSaveRequest? request)
    {
        if (!ModelState.IsValid || request is null) return InvalidBody();
        return await Run(async () => await maintenance.SaveUserAsync(id, request, await GetActorIdAsync()));
    }

    [HttpGet("roles")]
    public Task<IActionResult> GetRoles([FromQuery] string? search = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 25) =>
        Run(async () => await maintenance.GetRolesAsync(search, page, pageSize));

    [HttpGet("roles/choices")]
    public Task<IActionResult> GetRoleChoices() => Run(async () => await maintenance.GetRoleChoicesAsync());

    [HttpGet("roles/{id:int}")]
    public Task<IActionResult> GetRole(int id) => Run(async () => await maintenance.GetRoleAsync(id));

    [HttpPost("roles")]
    public async Task<IActionResult> CreateRole([FromBody] RoleSaveRequest? request)
    {
        if (!ModelState.IsValid || request is null) return InvalidBody();
        return await Run(async () => await maintenance.SaveRoleAsync(null, request, await GetActorIdAsync()));
    }

    [HttpPut("roles/{id:int}")]
    public async Task<IActionResult> UpdateRole(int id, [FromBody] RoleSaveRequest? request)
    {
        if (!ModelState.IsValid || request is null) return InvalidBody();
        return await Run(async () => await maintenance.SaveRoleAsync(id, request, await GetActorIdAsync()));
    }

    [HttpGet("permissions")]
    public Task<IActionResult> GetPermissions() => Run(async () => await maintenance.GetPermissionsAsync());

    [HttpGet("departments")]
    public Task<IActionResult> GetDepartments() => Run(async () => await maintenance.GetDepartmentsAsync());

    private async Task<int> GetActorIdAsync()
    {
        var status = await authentication.GetStatusAsync();
        if (!status.Enabled)
            return AuthenticationSessionService.OpenAccessUser().Id;

        var identity = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return int.TryParse(identity, out var userId) && userId > 0
            ? userId
            : throw new SecurityMaintenanceException(StatusCodes.Status401Unauthorized,
                "Authentication is required.");
    }

    private IActionResult InvalidBody() =>
        BadRequest(new { error = "The request body is invalid." });

    private async Task<IActionResult> Run(Func<Task<object>> operation)
    {
        try
        {
            return Ok(await operation());
        }
        catch (SecurityMaintenanceException ex)
        {
            return StatusCode(ex.StatusCode, new { error = ex.Message });
        }
        catch
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { error = "Security maintenance is temporarily unavailable." });
        }
    }
}