using DellyBelly.API.Mappings;
using DellyBelly.Application.Interfaces;
using DellyBelly.Domain.Entities;
using Microsoft.AspNetCore.Mvc;

namespace DellyBelly.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class EmployeesController : ControllerBase
    {
        private readonly IEmployeeService _employeeService;

        public EmployeesController(IEmployeeService employeeService)
        {
            _employeeService = employeeService;
        }

        [HttpGet]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetAll()
        {
            var employees = await _employeeService.GetAllAsync();
            var dtos = employees.Select(EmployeeMapper.ToDto);  // Map each employee to DTO
            return Ok(dtos);
        }

        [HttpGet("{id}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetById(int id)
        {
            var employee = await _employeeService.GetByIdAsync(id);
            if (employee == null) return NotFound();
            return Ok(EmployeeMapper.ToDto(employee));
        }

        private bool CanManage(string role) =>
            Access.IsWorkforce(role) && (User.IsInRole(Access.Super) || role is Access.Staff or Access.Manager);

        [HttpPost]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> Create(Employee employee)
        {
            if (!CanManage(employee.Role)) return Forbid();
            if (string.IsNullOrWhiteSpace(employee.PasswordHash) || employee.PasswordHash.Length < 8)
                return BadRequest(new { message = "Password must contain at least 8 characters." });
            employee.Id = 0;
            employee.CreatedAt = DateTime.UtcNow;
            var created = await _employeeService.CreateAsync(employee);
            return CreatedAtAction(nameof(GetById), new { id = created.Id }, EmployeeMapper.ToDto(created));
        }

        [HttpPut("{id}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> Update(int id, Employee employee)
        {
            if (id != employee.Id) return BadRequest();
            var current = await _employeeService.GetByIdAsync(id);
            if (current == null) return NotFound();
            if (!CanManage(current.Role) || !CanManage(employee.Role)) return Forbid();
            current.FullName = employee.FullName;
            current.Email = employee.Email;
            current.Role = employee.Role;
            if (!string.IsNullOrWhiteSpace(employee.PasswordHash))
            {
                if (employee.PasswordHash.Length < 8) return BadRequest();
                current.PasswordHash = new Microsoft.AspNetCore.Identity.PasswordHasher<Employee>()
                    .HashPassword(current, employee.PasswordHash);
            }
            var updated = await _employeeService.UpdateAsync(current);
            return Ok(EmployeeMapper.ToDto(updated));
        }

        [HttpDelete("{id}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> Delete(int id)
        {
            var current = await _employeeService.GetByIdAsync(id);
            if (current == null) return NotFound();
            if (!CanManage(current.Role)) return Forbid();
            var result = await _employeeService.DeleteAsync(id);
            if (!result) return NotFound();
            return NoContent();
        }
    }
}
