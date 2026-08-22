using System.Reflection;
using BankOps.Shared.Kernel.Results;
using FluentValidation;
using MediatR;

namespace BankOps.Shared.Kernel.Behaviors;

/// <summary>
/// FluentValidation hatalarini exception yerine <see cref="Result"/> olarak dondurur;
/// boylece controller'lar tek bir hata haritalamasi kullanir.
/// </summary>
public sealed class ValidationBehavior<TRequest, TResponse>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
    where TResponse : Result
{
    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        var validatorList = validators.ToList();
        if (validatorList.Count == 0) return await next();

        var context = new ValidationContext<TRequest>(request);
        var failures = (await Task.WhenAll(validatorList.Select(v => v.ValidateAsync(context, cancellationToken))))
            .SelectMany(result => result.Errors)
            .Where(failure => failure is not null)
            .ToList();

        if (failures.Count == 0) return await next();

        var message = string.Join(" | ", failures.Select(f => $"{f.PropertyName}: {f.ErrorMessage}"));
        var error = Error.Validation("validation.failed", message);

        return CreateFailure<TResponse>(error);
    }

    private static TResult CreateFailure<TResult>(Error error) where TResult : Result
    {
        if (typeof(TResult) == typeof(Result))
            return (TResult)Result.Failure(error);

        // Result<T> icin generic Failure<T>() metodunu reflection ile cagir.
        var valueType = typeof(TResult).GetGenericArguments()[0];
        var method = typeof(Result)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .First(m => m.Name == nameof(Result.Failure) && m.IsGenericMethodDefinition)
            .MakeGenericMethod(valueType);

        return (TResult)method.Invoke(null, [error])!;
    }
}
