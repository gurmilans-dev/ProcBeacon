using System.ComponentModel;
using ProcBeacon.Core.Models;

namespace ProcBeacon.Windows.Collectors;

internal static class ProcessReadGuard
{
    internal static T Read<T>(Func<T> read, T unavailable, List<CollectionIssue> issues,
        int? pid, string field)
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException
            or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            issues.Add(ToIssue(exception, pid, field));
            return unavailable;
        }
    }

    internal static CollectionIssue ToIssue(Exception exception, int? pid, string field)
    {
        int? code = (exception as Win32Exception)?.NativeErrorCode;
        var kind = exception switch
        {
            UnauthorizedAccessException => CollectionIssueKind.AccessDenied,
            Win32Exception when code == 5 => CollectionIssueKind.AccessDenied,
            // OpenProcess explicitly rejects Idle (PID 0) with ERROR_INVALID_PARAMETER;
            // this does not mean the Idle process exited or is absent.
            Win32Exception when code == 87 && pid == 0 => CollectionIssueKind.InformationUnavailable,
            InvalidOperationException or ArgumentException => CollectionIssueKind.ProcessUnavailable,
            Win32Exception when code is 6 or 87 or 1168 => CollectionIssueKind.ProcessUnavailable,
            NotSupportedException => CollectionIssueKind.Unsupported,
            _ => CollectionIssueKind.NativeError
        };
        return new(field, kind, exception.Message, pid, code);
    }
}
