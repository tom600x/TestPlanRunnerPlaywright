using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace TestPlanRunner.Services;

public sealed class DevOpsApiException(string message, int? statusCode = null) : Exception(message)
{
    public int? StatusCode { get; } = statusCode;
}

public sealed class DevOpsExceptionFilter(ILogger<DevOpsExceptionFilter> logger) : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is SignInRequiredException)
        {
            context.Result = new RedirectToActionResult("Login", "Account",
                new { message = "Your credential session expired. Sign in again." });
        }
        else if (context.Exception is DevOpsApiException api)
        {
            logger.LogWarning("Azure DevOps operation failed: {Message}; HTTP {StatusCode}", api.Message, api.StatusCode);
            context.Result = new ViewResult
            {
                ViewName = "~/Views/Shared/ApiError.cshtml",
                ViewData = new Microsoft.AspNetCore.Mvc.ViewFeatures.ViewDataDictionary<string>(
                    new Microsoft.AspNetCore.Mvc.ModelBinding.EmptyModelMetadataProvider(), context.ModelState)
                { Model = api.Message },
                StatusCode = api.StatusCode is 401 or 403 ? api.StatusCode : 400
            };
        }
        else return;
        context.ExceptionHandled = true;
    }
}
