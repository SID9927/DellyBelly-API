using Microsoft.AspNetCore.Mvc;

namespace DellyBelly.API.Controllers;

[ApiController]
[Route("api/admin-users/{id:int}/permissions")]
public sealed class PermissionsController(PermissionManager manager, IGrantStore store, PermissionChanges changes) : ControllerBase
{
    [HttpGet]
    [Authorize(Access.Administration)]
    public async Task<IActionResult> Get(int id)
    {
        if (!store.Enabled) return NotFound();
        var panel = await manager.Read(User, id);
        return panel == null ? Forbid() : Ok(panel);
    }

    [HttpPut]
    [Authorize(Access.Administration)]
    public async Task<IActionResult> Put(int id, PermissionEdit edit)
    {
        if (!store.Enabled) return NotFound();
        var status = await manager.Save(User, id, edit);
        if (status == 204) changes.Notify(id);
        return StatusCode(status);
    }

    [HttpGet("history")]
    [Authorize(Permissions.Audit)]
    public async Task<IActionResult> History(int id) =>
        store.Enabled ? Ok(await store.History(id)) : NotFound();
}
