using System.Diagnostics.CodeAnalysis;

using Eras.Application.DTOs.Views;
using Eras.Application.Features.Consolidator.Queries;
using Eras.Application.Features.Consolidator.Queries.Polls;
using Eras.Application.Features.Consolidator.Queries.Students;
using Eras.Application.Models.Consolidator;
using Eras.Application.Models.Response.Common;
using Eras.Application.Utils;
using Eras.Domain.Entities;
using Eras.Infrastructure.Authorization;

using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Eras.Api.Controllers;

[ApiController]
[Route("api/v1/reports")]
[Authorize(Policy = ErasPolicies.AdminOrOfficer)]
public class ReportsController(IMediator Mediator) : ControllerBase
{
    private const string InvalidPollId = "The poll id is not a valid UUID.";
    private const string InvalidVariableIds = "VariableIds must be a comma-separated list of numbers.";

    private readonly IMediator _mediator = Mediator;

    [HttpGet("students/top")]
    public async Task<IActionResult> GetHigherRiskStudentsByCohortAsync(
        [FromQuery] string CohortName,
        [FromQuery] string PollName,
        [FromQuery] int Take)
    {
        GetStudentTopQuery query = new() { CohortName = CohortName, PollName = PollName, Take = Take };
        GetQueryResponse<List<(Student Student, List<Answer> Answers, decimal RiskIndex)>> avgRisk = await _mediator.Send(query);
        List<(Student Student, List<Answer> Answers, decimal RiskIndex)> items = avgRisk.Body ?? [];
        var toprmessage = string.Join(", ", items.Select(St => $"{St.Student.Uuid} - {St.Student.Name} - RISK = {St.RiskIndex}").ToList());
        var result = items.Select(St => new
        {
            StudentUuid = St.Student.Uuid,
            StudentName = St.Student.Name,
            Answers = St.Answers?.Select((Ans) => new
            {
                answer = Ans.AnswerText,
                answerId = Ans.Id,
                answerRiskLevel = Ans.RiskLevel,
                variableId = Ans.PollVariableId,
                pollInstanceId = Ans.PollInstanceId
            }).ToList(),
            St.RiskIndex
        }).ToList();

        return avgRisk.Success
        ? Ok(new
        {
            status = "successful",
            message = $"Top risk students: {toprmessage}",
            body = result
        })
        : Problem(detail: avgRisk.Message, statusCode: StatusCodes.Status400BadRequest);
    }


    [HttpGet("polls/{Uuid}/top")]
    public async Task<IActionResult> GetHigherRiskStudentsByPollAsync(
    [FromRoute] string Uuid,
    [FromQuery] Pagination Pagination,
    [FromQuery] string VariableIds,
    [FromQuery] int? EvaluationId = null)
    {
        if (!Guid.TryParse(Uuid, out Guid pollUuid))
            return Problem(detail: InvalidPollId, statusCode: StatusCodes.Status400BadRequest);
        string[] variableIds = VariableIds.Split(',');
        if (!variableIds.All(Id => int.TryParse(Id, out _)))
            return Problem(detail: InvalidVariableIds, statusCode: StatusCodes.Status400BadRequest);

        List<int> VariableIdsAsInts = variableIds.Select(int.Parse).ToList();
        GetPollTopQuery query = new()
        {
            PollUuid = pollUuid,
            Pagination = Pagination,
            VariableIds = VariableIdsAsInts,
            EvaluationId = EvaluationId
        };
        PagedResult<ErasCalculationsByPollDTO>? avgRisk = await _mediator.Send(query);

        return
         Ok(new
         {
             status = "successful",
             message = "At-risk students retrieved sucessfully",
             body = avgRisk
         });
    }

    [HttpGet("polls/{Uuid}/avg")]
    public async Task<IActionResult> GetAvgRiskByPollAsync([FromRoute] string Uuid, [FromQuery] string CohortIds, [FromQuery] bool LastVersion, [FromQuery] int evaluationId)
    {
        if (!Guid.TryParse(Uuid, out Guid pollGuid))
            return Problem(detail: InvalidPollId, statusCode: StatusCodes.Status400BadRequest);
        List<int> CohortIdsAsInts = QueryParameterFilter.GetCohortIdsAsInts(CohortIds);

        if (CohortIdsAsInts.Count <= 0)
        {
            return Problem(detail: "Wrong format for cohortIds", statusCode: StatusCodes.Status400BadRequest);
        }
        var query = new PollAvgQuery() { PollUuid = pollGuid, EvaluationId = evaluationId, CohortIds = CohortIdsAsInts, LastVersion = LastVersion };
        GetQueryResponse<AvgReportResponseVm> avgRisk = await _mediator.Send(query);
        return avgRisk.Success
        ? Ok(new
        {
            status = "successful",
            body = avgRisk.Body,
        })
        : Problem(detail: avgRisk.Message, statusCode: StatusCodes.Status400BadRequest);
    }

    [HttpGet("polls/{Uuid}/count")]
    public async Task<IActionResult> GetPollResultsCountAsync([FromRoute] string Uuid,
        [FromQuery] int evaluationId,
        [FromQuery] string CohortIds,
        [FromQuery] string VariableIds,
        [FromQuery] bool LastVersion)
    {
        string[] variableIds = VariableIds.Split(',');
        if (!variableIds.All(Id => int.TryParse(Id, out _)))
            return Problem(detail: InvalidVariableIds, statusCode: StatusCodes.Status400BadRequest);

        var VariableIdsAsInts = variableIds.Select(int.Parse).ToList();
        var CohortIdsAsInts = QueryParameterFilter.GetCohortIdsAsInts(CohortIds);
        var query = new PollCountQuery() { PollUuid = Uuid, EvaluationId = evaluationId, CohortIds = CohortIdsAsInts, VariableIds = VariableIdsAsInts, LastVersion = LastVersion };
        var count = await _mediator.Send(query);
        return count.Success
        ? Ok(new
        {
            status = "successful",
            body = count.Body,
        })
        : Problem(detail: count.Message, statusCode: StatusCodes.Status400BadRequest);
    }
    [HttpGet("polls/{Uuid}/risk-count")]
    public async Task<IActionResult> GetComponentSummaryByPollAsync(
    [FromRoute] string Uuid)
    {
        if (!Guid.TryParse(Uuid, out Guid pollUuid))
            return Problem(detail: InvalidPollId, statusCode: StatusCodes.Status400BadRequest);

        GetRiskCountQuery query = new()
        {
            PollUuid = pollUuid
        };
        GetQueryResponse<RiskCountResponseVm> riskCountSummary = await _mediator.Send(query);
        return riskCountSummary.Success
        ? Ok(riskCountSummary)
        : Problem(detail: riskCountSummary.Message, statusCode: StatusCodes.Status404NotFound);
    }
    [HttpGet("count")]
    public async Task<IActionResult> GetCountSummaryAsync()
    {
        GetCountSummaryQuery query = new();
        GetQueryResponse<Dictionary<string, int>> answer = await _mediator.Send(query);
        return Ok(answer);
    }
}
