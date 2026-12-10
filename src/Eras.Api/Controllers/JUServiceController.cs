using System.Diagnostics.CodeAnalysis;

using Eras.Application.DTOs;
using Eras.Application.Features.JUServices.Commands.CreateJUService;
using Eras.Application.Features.JUServices.Queries.GetJUServices;
using Eras.Application.Utils;
using Eras.Infrastructure.Authorization;

using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Eras.Api.Controllers;

[ApiController]
[Route("api/v1/ju_services")]
[Authorize(Policy = ErasPolicies.AdminOrOfficer)]
public class JUServiceController(IMediator Mediator, ILogger<JUServiceController> Logger) : ControllerBase
{
    private readonly IMediator _mediator = Mediator;
    private readonly ILogger<JUServiceController> _logger = Logger;

    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetServicesAsync([FromQuery] Pagination Query)
    {
        return Ok(await _mediator.Send(new GetJUServicesQuery() { Query = Query }));
    }

    [HttpPost]
    [Authorize(Policy = ErasPolicies.AdminOnly)]
    public async Task<IActionResult> CreateServiceAsync([FromBody] JUServiceDTO Service)
    {
        if (Service == null)
        {
            _logger.LogError("Service is null");
            return Problem(detail: "Service cannot be null", statusCode: StatusCodes.Status400BadRequest);
        }
        CreateJUServiceCommand createJUServiceCommand = new CreateJUServiceCommand()
        {
            Service = Service
        };
        var result = await _mediator.Send(createJUServiceCommand);

        if (result.Success)
        {
            return Ok(result);
        }

        return Problem(detail: result.Message, statusCode: StatusCodes.Status400BadRequest);
    }
}