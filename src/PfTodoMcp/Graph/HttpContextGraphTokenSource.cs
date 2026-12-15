using PfTodoMcp.Auth;

namespace PfTodoMcp.Graph;

internal sealed class HttpContextGraphTokenSource(IHttpContextAccessor accessor) : IGraphTokenSource
{
    public string GetToken() =>
        accessor.HttpContext?.User.FindFirst(TodoBearerHandler.GraphTokenClaim)?.Value
        ?? throw new InvalidOperationException("La petición no trae un usuario autenticado.");
}
