namespace IisOps.Core;

public interface IDiagnosticLog
{
    void Write(string level, string category, string message);

    void WriteException(Exception exception);
}
