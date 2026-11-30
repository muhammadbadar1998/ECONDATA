namespace EconData.Web.Endpoints;

/// <summary>Shared endpoint results so error payloads stay identical across the API.</summary>
public static class EndpointResults
{
    public static IResult DatabaseUnavailable()
        => Results.Json(new { error = "database not initialized" }, statusCode: StatusCodes.Status503ServiceUnavailable);
}
