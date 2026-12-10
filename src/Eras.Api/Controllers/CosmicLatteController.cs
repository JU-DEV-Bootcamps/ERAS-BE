using Eras.Application.Contracts.Services;
using Eras.Application.Dtos;
using Eras.Application.DTOs;
using Eras.Application.Features.Configurations.Queries.GetConfiguration;
using Eras.Application.Features.FeatureFlags;
using Eras.Application.Models;
using Eras.Application.Services;
using Eras.Infrastructure.Authorization;

using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Eras.Api.Controllers;

[ApiController]
[Route("api/v1/cosmic-latte")]
[Authorize(Policy = ErasPolicies.AdminOrOfficer)]
public class CosmicLatteController(
    IMediator Mediator,
    ICosmicLatteAPIService CosmicLatteService,
    IImportJobService ImportJobService,
    IFeatureFlagService FeatureFlagService) : ControllerBase
{
    private readonly ICosmicLatteAPIService _cosmicLatteService = CosmicLatteService;
    private readonly IMediator _mediator = Mediator;
    private readonly IImportJobService _importJobService = ImportJobService;
    private readonly IFeatureFlagService _featureFlagService = FeatureFlagService;

    [HttpGet("polls")]
    public async Task<IActionResult> GetPreviewPollsAsync(
        [FromQuery] string EvaluationSetName = "",
        [FromQuery] string StartDate = "",
        [FromQuery] string EndDate = "",
        [FromQuery] int ConfigurationId = 0
    )
    {
        if (EvaluationSetName.Length > 100)
            return Problem(detail: "There was an error during the import: Poll Name exceeds the maximum length of 100 characters.", statusCode: StatusCodes.Status400BadRequest);

        try
        {
            GetConfigurationQuery getConfigurationQuery = new GetConfigurationQuery { ConfigurationId = ConfigurationId };
            var configuration = await _mediator.Send(getConfigurationQuery);
            return Ok(await _cosmicLatteService.GetAllPollsPreview(EvaluationSetName, StartDate, EndDate, configuration.EncryptedKey, configuration.BaseURL));
        }
        catch (ArgumentException ex)
        {
            if (EvaluationSetName.Length == 100 && ex.Message.Contains("Evaluation not found"))
            {
                return Problem(detail: "There was an error during the import: Poll Name exceeds the maximum length of 100 characters.", statusCode: StatusCodes.Status400BadRequest);
            }
            return Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
        catch (InvalidCastException ex)
        {
            return BadRequest(new { message = "Error deserializing response from Cosmic Latte API", detailed = ex.StackTrace });
        }
    }

    [HttpGet("health")]
    public async Task<IActionResult> IsCosmicLatteApiHealthyAsync([FromQuery] int ConfigurationId)
    {
        GetConfigurationQuery getConfigurationQuery = new GetConfigurationQuery { ConfigurationId = ConfigurationId };
        var configuration = await _mediator.Send(getConfigurationQuery);
        return Ok(await _cosmicLatteService.CosmicApiIsHealthy(configuration.EncryptedKey, configuration.BaseURL));
    }

    [HttpPost("polls/{EvaluationId}")]
    public async Task<IActionResult> SavePreviewPollsAsync([FromBody] List<PollDTO> PollsInstances, int EvaluationId)
    {
        try
        {
            if (await _featureFlagService.UseEnhancedEvaluationImport())
            {
                // Queue the import for background processing and return immediately; the client polls
                // GET imports/{importJobId} for progress instead of waiting for the whole import.
                int importJobId = await _importJobService.QueueImportAsync(PollsInstances, EvaluationId);
                return Accepted(new { importJobId, status = "Queued" });
            }
            else
            {
                return Ok(await _cosmicLatteService.SavePreviewPolls(PollsInstances, EvaluationId));
            }
        }
        catch (ArgumentException ex)
        {
            return Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    [HttpPost("imports/extract")]
    public async Task<IActionResult> StartExtractionAsync([FromBody] StartExtractionRequest Request)
    {
        try
        {
            // Extract respondents from Cosmic Latte in the background; the client polls
            // GET imports/{id} + /items and confirms the selection later (no payload round-trip).
            int importJobId = await _importJobService.StartExtractionAsync(
                Request.EvaluationSetName, Request.ConfigurationId, Request.StartDate, Request.EndDate, Request.EvaluationId, Request.PollId);
            return Accepted(new { importJobId, status = "Extracting" });
        }
        catch (ArgumentException ex)
        {
            return Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    [HttpPost("imports/{ImportJobId}/confirm")]
    public async Task<IActionResult> ConfirmImportAsync(int ImportJobId, [FromBody] ConfirmImportRequest Request)
    {
        if (Request?.ItemIds == null || Request.ItemIds.Count == 0)
        {
            return Problem(detail: "No items selected to import.", statusCode: StatusCodes.Status400BadRequest);
        }
        bool found = await _importJobService.ConfirmImportAsync(ImportJobId, Request.ItemIds);
        if (!found)
        {
            return Problem(detail: $"Import job {ImportJobId} not found", statusCode: StatusCodes.Status404NotFound);
        }
        return Accepted(new { importJobId = ImportJobId, status = "Importing" });
    }

    [HttpGet("imports/{ImportJobId}")]
    public async Task<IActionResult> GetImportStatusAsync(int ImportJobId)
    {
        var status = await _importJobService.GetStatusAsync(ImportJobId);
        if (status == null)
        {
            return Problem(detail: $"Import job {ImportJobId} not found", statusCode: StatusCodes.Status404NotFound);
        }
        return Ok(status);
    }

    [HttpGet("imports/{ImportJobId}/items")]
    public async Task<IActionResult> GetImportItemsAsync(int ImportJobId)
    {
        var status = await _importJobService.GetStatusAsync(ImportJobId);
        if (status == null)
        {
            return Problem(detail: $"Import job {ImportJobId} not found", statusCode: StatusCodes.Status404NotFound);
        }
        return Ok(await _importJobService.GetItemsAsync(ImportJobId));
    }

    [HttpPost("imports/{ImportJobId}/retry")]
    public async Task<IActionResult> RetryImportItemsAsync(int ImportJobId, [FromBody] RetryImportItemsRequest Request)
    {
        if (Request?.ItemIds == null || Request.ItemIds.Count == 0)
        {
            return Problem(detail: "No items provided to retry.", statusCode: StatusCodes.Status400BadRequest);
        }
        bool found = await _importJobService.RetryItemsAsync(ImportJobId, Request.ItemIds);
        if (!found)
        {
            return Problem(detail: $"Import job {ImportJobId} not found", statusCode: StatusCodes.Status404NotFound);
        }
        return Accepted(new { importJobId = ImportJobId, status = "Queued" });
    }

    [HttpGet("polls/names")]
    public async Task<IActionResult> GetPollsNameListAsync([FromQuery] int ConfigurationId)
    {
        try
        {
            GetConfigurationQuery getConfigurationQuery = new GetConfigurationQuery { ConfigurationId = ConfigurationId };
            var configuration = await _mediator.Send(getConfigurationQuery);
            return Ok(await _cosmicLatteService.GetPollsNameList(configuration.BaseURL, configuration.EncryptedKey));
        }
        catch (InvalidCastException ex)
        {
            return BadRequest(new { message = "Error deserializing response from Cosmic Latte API", detailed = ex.StackTrace });
        }
    }
}