{{#if (eq IncludeAuthentication "True")}}using Microsoft.AspNetCore.Authorization;{{/if}}
using Microsoft.AspNetCore.Mvc;
using {{RootNamespace}}.ServiceContracts.Features.__moduleNamespace__;

namespace __projectNamespace__;

{{#if (eq IncludeAuthentication "True")}}__authorizeAttribute__{{/if}}
[ApiController]
[Route("api/[controller]")]
public class __ComponentPrefix__SelectListController : ControllerBase, I__ComponentPrefix__SelectListDataService
{
    private readonly I__ComponentPrefix__SelectListDataService _service;

    public __ComponentPrefix__SelectListController(I__ComponentPrefix__SelectListDataService service)
    {
        _service = service;
    }

    [HttpGet("GetSelectList")]
    public async Task<IActionResult> GetSelectListAsync([FromQuery] __ComponentPrefix__SelectListFilterBusinessModel filter)
    {
        var result = await _service.GetSelectListAsync(filter);
        return Ok(result);
    }
}
