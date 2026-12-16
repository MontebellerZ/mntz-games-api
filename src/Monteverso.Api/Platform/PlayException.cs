using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Data.SqlClient;

namespace Monteverso.Platform;

public sealed class PlayException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

internal sealed class PlayExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception error, CancellationToken ct)
    {
        var problem = error switch
        {
            PlayException ex => (ex.Status, ex.Message),
            SqlException { Number: 51001 or 1205 } => (503, "Mesa ocupada. Atualize e tente novamente."),
            _ => (0, "")
        };
        if (problem.Item1 == 0) return false;
        await Results.Problem(statusCode: problem.Item1, detail: problem.Item2).ExecuteAsync(context);
        return true;
    }
}
