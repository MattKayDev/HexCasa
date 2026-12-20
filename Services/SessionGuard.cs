using HexCasa.Models;

namespace HexCasa.Services;

/// <summary>
/// Central service-layer authorization guard so stores and scoped services enforce RBAC
/// regardless of how or where they are invoked.
/// </summary>
public static class SessionGuard
{
    public static void RequireAuthenticated(CasaOsSessionState? session, string action = "perform this action")
    {
        if (session is null || !session.IsAuthenticated)
            throw new UnauthorizedAccessException($"Authentication is required to {action}.");
    }

    public static void RequireAdmin(CasaOsSessionState? session, string action = "perform this administrative action")
    {
        if (session is null || !session.IsAdmin)
            throw new UnauthorizedAccessException($"Administrator privileges are required to {action}.");
    }

    public static void RequirePermission(
        CasaOsSessionState? session,
        Func<HexCasaPermissions, bool> predicate,
        string action)
    {
        RequireAuthenticated(session, action);
        if (!session!.IsAdmin && !predicate(session.Permissions))
            throw new UnauthorizedAccessException($"Insufficient permissions to {action}.");
    }

    public static void RequirePathAllowed(
        CasaOsSessionState? session,
        string path,
        string action = "access this path")
    {
        RequireAuthenticated(session, action);
        if (!session!.Permissions.IsPathAllowed(path))
            throw new UnauthorizedAccessException($"Access denied to '{path}'.");
    }
}
