using System.Diagnostics.CodeAnalysis;

using Eras.Application.DTOs;
using Eras.Application.Features.Professionals.Commands.CreateProfessional;
using Eras.Application.Features.Professionals.Queries.GetProfessionals;
using Eras.Application.Utils;
using Eras.Infrastructure.Authorization;

using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Eras.Api.Controllers;

[ApiController]
[Route("api/v1/professionals")]
[Authorize(Policy = ErasPolicies.AdminOrOfficer)]
public class ProfessionalsController(IMediator Mediator, ILogger<ProfessionalsController> Logger) : ControllerBase
{
    private readonly IMediator _mediator = Mediator;
    private readonly ILogger<ProfessionalsController> _logger = Logger;

    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetProfessionalsAsync([FromQuery] Pagination Query)
    {
        return Ok(await _mediator.Send(new GetProfessionalsQuery() { Query = Query }));
    }

    [HttpPost]
    [Authorize(Policy = ErasPolicies.AdminOnly)]
    public async Task<IActionResult> CreateProfessionalAsync([FromBody] JUProfessionalDTO Professional)
    {
        if (Professional == null)
        {
            _logger.LogError("Professional is null");
            return Problem(detail: "Professional cannot be null", statusCode: StatusCodes.Status400BadRequest);
        }
        CreateProfessionalCommand createProfessionalCommand = new CreateProfessionalCommand()
        {
            Professional = Professional
        };
        var result = await _mediator.Send(createProfessionalCommand);

        if (result.Success)
        {
            return Ok(result);
        }

        return Problem(detail: result.Message, statusCode: StatusCodes.Status400BadRequest);
    }
}