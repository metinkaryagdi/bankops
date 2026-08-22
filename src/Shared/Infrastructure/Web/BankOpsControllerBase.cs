using BankOps.Shared.Kernel.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace BankOps.Shared.Infrastructure.Web;

/// <summary>
/// Tum modul controller'lari icin ortak <see cref="Result"/> -> HTTP haritalamasi.
/// Hata kodlari (ornegin <c>ledger.insufficient_funds</c>) ProblemDetails icinde
/// stabil sozlesme olarak frontend'e tasinir.
/// </summary>
[ApiController]
[Produces("application/json")]
public abstract class BankOpsControllerBase : ControllerBase
{
    protected IActionResult FromResult(Result result) =>
        result.IsSuccess ? NoContent() : Problem(result.Error);

    protected IActionResult FromResult<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : Problem(result.Error);

    protected IActionResult FromResult<T>(Result<T> result, Func<T, IActionResult> onSuccess) =>
        result.IsSuccess ? onSuccess(result.Value) : Problem(result.Error);

    protected IActionResult Problem(Error error)
    {
        var status = error.Type switch
        {
            ErrorType.Validation => StatusCodes.Status400BadRequest,
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            ErrorType.Forbidden => StatusCodes.Status403Forbidden,
            ErrorType.BusinessRule => StatusCodes.Status422UnprocessableEntity,
            ErrorType.TooManyRequests => StatusCodes.Status429TooManyRequests,
            _ => StatusCodes.Status500InternalServerError
        };

        var problem = new ProblemDetails
        {
            Status = status,
            Title = error.Code,
            Detail = error.Message,
            Type = $"https://bankops.local/errors/{error.Code}",
            Instance = HttpContext.Request.Path
        };

        problem.Extensions["errorCode"] = error.Code;
        problem.Extensions["errorType"] = error.Type.ToString();
        problem.Extensions["correlationId"] = HttpContext.TraceIdentifier;

        return StatusCode(status, problem);
    }
}
