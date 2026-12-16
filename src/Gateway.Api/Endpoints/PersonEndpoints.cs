using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

using Gateway.Api.Audit;
using Gateway.Api.Auth;
using Gateway.Api.Contracts;
using Gateway.Api.Mapping;
using Gateway.Core.Corrections;
using Gateway.Core.Models;
using Gateway.Core.Ports;
using Gateway.Core.Services;

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.OpenApi;

namespace Gateway.Api.Endpoints;

public static partial class PersonEndpoints
{
    private const int DefaultPageSize = 20;
    private const int MaxPageSize = 50;
    private const int MaxPage = 10_000;
    private const string KeyPattern = "^[A-Za-z0-9._:-]{1,128}$";

    private sealed record CorrectionRoutes(string Create, string Get);

    public static void Map(RouteGroupBuilder v1, RouteGroupBuilder v2)
    {
        MapSummary(v1, "v1", "GetPersonV1");
        MapSummary(v2, "v2", "GetPersonV2");
        MapExposuresV1(v1);
        MapExposuresV2(v2);
        MapSearch(v1, "v1", "SearchPersonsV1");
        MapSearch(v2, "v2", "SearchPersonsV2");
        MapCorrections(v1, "v1", "CreateCorrectionV1", "GetCorrectionV1");
        MapCorrections(v2, "v2", "CreateCorrectionV2", "GetCorrectionV2");
    }

    private static void MapSummary(RouteGroupBuilder group, string version, string operationName)
    {
        group.MapGet("/persons/{personId}", GetSummaryAsync)
            .WithName(operationName)
            .RequireAuthorization(ScopeClaims.RecordsReadPolicy)
            .WithSummary("Get a person summary")
            .WithDescription($"Returns the gateway-mapped person summary for API {version}.")
            .Produces<PersonSummaryResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static void MapExposuresV1(RouteGroupBuilder group)
    {
        group.MapGet("/persons/{personId}/exposures", GetExposuresV1Async)
            .WithName("GetPersonExposuresV1")
            .RequireAuthorization(ScopeClaims.RecordsReadPolicy)
            .WithSummary("Get a person's exposures")
            .WithDescription("Returns a flat exposure list.")
            .Produces<ExposureListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static void MapExposuresV2(RouteGroupBuilder group)
    {
        group.MapGet("/persons/{personId}/exposures", GetExposuresV2Async)
            .WithName("GetPersonExposuresV2")
            .RequireAuthorization(ScopeClaims.RecordsReadPolicy)
            .WithSummary("Get a person's exposures, grouped by type")
            .WithDescription("v2 breaking change: exposures are grouped by type.")
            .Produces<ExposureGroupsResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static void MapSearch(RouteGroupBuilder group, string version, string operationName)
    {
        group.MapGet("/persons", SearchAsync)
            .WithName(operationName)
            .RequireAuthorization(ScopeClaims.RecordsReadPolicy)
            .WithSummary("Search persons by name fragment")
            .WithDescription($"Search is entitlement-filtered before pagination for API {version}.")
            .Produces<SearchResponse>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static void MapCorrections(
        RouteGroupBuilder group,
        string version,
        string createOperationName,
        string getOperationName)
    {
        group.MapPost("/persons/{personId}/correction-requests", CreateCorrectionAsync)
            .WithName(createOperationName)
            .WithMetadata(new CorrectionRoutes(createOperationName, getOperationName))
            .RequireAuthorization(ScopeClaims.CorrectionsWritePolicy)
            .WithSummary("Submit a correction request")
            .WithDescription(
                $"Stores a correction request locally for API {version}. It is never written through to the upstream. " +
                "The same client, version, person, key and trimmed reason replay the original response for 24 hours. " +
                "Returns 201 with a Location header for the correction resource.")
            .Accepts<CorrectionRequest>("application/json")
            .Produces<CorrectionStatusResponse>(StatusCodes.Status201Created)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters ??= [];
                operation.Parameters.Add(new OpenApiParameter
                {
                    Name = "Idempotency-Key",
                    In = ParameterLocation.Header,
                    Required = true,
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String, Pattern = KeyPattern }
                });
                if (operation.Responses?["201"] is OpenApiResponse created)
                {
                    created.Headers = new Dictionary<string, IOpenApiHeader>
                    {
                        ["Location"] = new OpenApiHeader
                        {
                            Required = true,
                            Description = "Relative URL of the correction request.",
                            Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" }
                        },
                        ["Idempotency-Replayed"] = new OpenApiHeader
                        {
                            Description = "Present and true only when replaying a prior submission.",
                            Schema = new OpenApiSchema { Type = JsonSchemaType.Boolean }
                        }
                    };
                }

                return Task.CompletedTask;
            })
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/correction-requests/{requestId}", GetCorrectionAsync)
            .WithName(getOperationName)
            .RequireAuthorization(ScopeClaims.CorrectionsWritePolicy)
            .WithSummary("Get a correction request")
            .WithDescription($"Returns the local correction-request status for API {version}. Only the submitting client may read it.")
            .Produces<CorrectionStatusResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static Task<IResult> GetSummaryAsync(
        HttpContext httpContext,
        string personId,
        PersonQueryService service,
        AuditRecorder audit,
        CancellationToken cancellationToken) =>
        ReadPersonAsync(
            httpContext,
            personId,
            service,
            audit,
            result => Results.Ok(ApiMapper.ToResponse(result.Summary)),
            cancellationToken);

    private static Task<IResult> GetExposuresV1Async(
        HttpContext httpContext,
        string personId,
        PersonQueryService service,
        AuditRecorder audit,
        CancellationToken cancellationToken) =>
        ReadPersonAsync(
            httpContext,
            personId,
            service,
            audit,
            result => Results.Ok(ApiMapper.ToV1Response(personId, result.Exposures)),
            cancellationToken);

    private static Task<IResult> GetExposuresV2Async(
        HttpContext httpContext,
        string personId,
        PersonQueryService service,
        AuditRecorder audit,
        CancellationToken cancellationToken) =>
        ReadPersonAsync(
            httpContext,
            personId,
            service,
            audit,
            result => Results.Ok(ApiMapper.ToV2Response(personId, result.Exposures)),
            cancellationToken);

    private static async Task<IResult> ReadPersonAsync(
        HttpContext httpContext,
        string personId,
        PersonQueryService service,
        AuditRecorder audit,
        Func<PersonReadResult, IResult> map,
        CancellationToken cancellationToken)
    {
        if (!TryGetClientId(httpContext, out var clientId))
        {
            return ClientIdMissingProblem();
        }

        var result = await service.GetPersonAsync(clientId, personId, cancellationToken);
        if (result is null)
        {
            await audit.TryWriteAsync(clientId, personId, "not_found", StatusCodes.Status404NotFound);
            return PersonNotFoundProblem();
        }

        await audit.WriteAsync(
            clientId,
            personId,
            result.IsStale ? "stale" : "success",
            StatusCodes.Status200OK,
            result.IsStale ? result.StaleAgeSeconds : null);
        SetStaleHeaders(httpContext, result);
        return map(result);
    }

    private static async Task<IResult> SearchAsync(
        HttpContext httpContext,
        string? query,
        int? page,
        int? pageSize,
        PersonQueryService service,
        AuditRecorder audit,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(query) || query.Trim().Length < 2)
        {
            errors["query"] = ["A name fragment of at least 2 characters is required."];
        }

        var resolvedPage = page ?? 1;
        if (resolvedPage < 1)
        {
            errors["page"] = ["Page must be 1 or greater."];
        }
        else if (resolvedPage > MaxPage)
        {
            errors["page"] = [$"Page must be {MaxPage} or less."];
        }

        var resolvedPageSize = pageSize ?? DefaultPageSize;
        if (resolvedPageSize is < 1 or > MaxPageSize)
        {
            errors["pageSize"] = [$"Page size must be between 1 and {MaxPageSize}."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        if (!TryGetClientId(httpContext, out var clientId))
        {
            return ClientIdMissingProblem();
        }

        var result = await service.SearchAsync(
            clientId,
            query!.Trim(),
            resolvedPage,
            resolvedPageSize,
            cancellationToken);

        var auditPersonIds = result.Items.Count == 0
            ? new string?[] { null }
            : result.Items.Select(item => (string?)item.PersonId).ToArray();

        await audit.WriteManyAsync(clientId, auditPersonIds, "success", StatusCodes.Status200OK);
        return Results.Ok(ApiMapper.ToResponse(result));
    }

    private static async Task<IResult> CreateCorrectionAsync(
        HttpContext httpContext,
        string personId,
        CorrectionRequest? request,
        LinkGenerator links,
        IEntitlementStore entitlements,
        ICorrectionWriter correctionWriter,
        AuditRecorder audit,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Reason))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["reason"] = ["A reason is required."]
            });
        }

        var reason = request.Reason.Trim();
        if (reason.Length is < CorrectionRequest.MinReasonLength or > CorrectionRequest.MaxReasonLength)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["reason"] = [$"Reason must be between {CorrectionRequest.MinReasonLength} and {CorrectionRequest.MaxReasonLength} characters."]
            });
        }

        var idempotencyKey = httpContext.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Bad Request",
                detail: "The Idempotency-Key header is required.",
                extensions: new Dictionary<string, object?> { ["code"] = "idempotency_key_required" });
        }

        if (!IdempotencyKeyPattern().IsMatch(idempotencyKey))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Bad Request",
                detail: "The Idempotency-Key header is invalid.",
                extensions: new Dictionary<string, object?> { ["code"] = "idempotency_key_invalid" });
        }

        if (!TryGetClientId(httpContext, out var clientId))
        {
            return ClientIdMissingProblem();
        }

        if (!await entitlements.IsEntitledAsync(clientId, personId, cancellationToken))
        {
            await audit.TryWriteAsync(clientId, personId, "not_found", StatusCodes.Status404NotFound);
            return PersonNotFoundProblem();
        }

        var requestHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(reason))).ToLowerInvariant();

        var routes = httpContext.GetEndpoint()!.Metadata.GetRequiredMetadata<CorrectionRoutes>();
        var submission = new CorrectionSubmission(
            clientId,
            personId,
            reason,
            idempotencyKey,
            requestHash,
            httpContext.TraceIdentifier,
            routes.Create,
            httpContext.Request.Path);

        var result = await correctionWriter.CreateAsync(submission, cancellationToken);
        if (result.Replayed)
        {
            httpContext.Response.Headers["Idempotency-Replayed"] = "true";
        }

        httpContext.Response.Headers.Location = links.GetPathByName(httpContext, routes.Get, new { result.RequestId });

        return Results.Content(
            result.ResponseJson,
            "application/json",
            Encoding.UTF8,
            StatusCodes.Status201Created);
    }

    private static async Task<IResult> GetCorrectionAsync(
        HttpContext httpContext,
        string requestId,
        ICorrectionReader correctionReader,
        AuditRecorder audit,
        CancellationToken cancellationToken)
    {
        if (!TryGetClientId(httpContext, out var clientId))
        {
            return ClientIdMissingProblem();
        }

        var correction = await correctionReader.GetAsync(requestId, clientId, cancellationToken);
        if (correction is null)
        {
            await audit.TryWriteAsync(clientId, null, "not_found", StatusCodes.Status404NotFound);
            return CorrectionNotFoundProblem();
        }

        await audit.WriteAsync(
            clientId,
            correction.ConsumerPersonId,
            "success",
            StatusCodes.Status200OK);

        return Results.Ok(new CorrectionStatusResponse(
            correction.RequestId,
            correction.ConsumerPersonId,
            correction.Status,
            correction.CreatedAt));
    }

    private static void SetStaleHeaders(HttpContext httpContext, PersonReadResult result)
    {
        if (!result.IsStale)
        {
            return;
        }

        httpContext.Response.Headers["X-Data-Stale"] = "true";
        httpContext.Response.Headers["X-Data-Age"] = result.StaleAgeSeconds.ToString(CultureInfo.InvariantCulture);
    }

    private static bool TryGetClientId(HttpContext httpContext, out string clientId)
    {
        var value = ScopeClaims.GetClientId(httpContext.User);
        if (string.IsNullOrWhiteSpace(value))
        {
            clientId = string.Empty;
            return false;
        }

        clientId = value;
        return true;
    }

    private static ProblemHttpResult ClientIdMissingProblem() =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status403Forbidden,
            title: "Forbidden",
            detail: "The token does not identify a client.",
            extensions: new Dictionary<string, object?> { ["code"] = "client_id_missing" });

    private static ProblemHttpResult PersonNotFoundProblem() =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "Not Found",
            detail: "The requested person was not found.",
            extensions: new Dictionary<string, object?> { ["code"] = "person_not_found" });

    private static ProblemHttpResult CorrectionNotFoundProblem() =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "Not Found",
            detail: "The requested correction request was not found.",
            extensions: new Dictionary<string, object?> { ["code"] = "correction_not_found" });

    [GeneratedRegex(KeyPattern, RegexOptions.CultureInvariant)]
    private static partial Regex IdempotencyKeyPattern();
}