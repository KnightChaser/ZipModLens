using ZipModLens.Core.Domain;

namespace ZipModLens.Core.IO;

/// <summary>
/// Exception raised when an input violates a structural, bounds, or safety limit.
/// Carries structured diagnostic metadata for conversion into a <see cref="Diagnostic"/>.
/// </summary>
public sealed class BoundedInputException : Exception
{
    public BoundedInputException(
        DiagnosticCode code,
        DiagnosticStage stage,
        string sourcePath,
        string message,
        long? offset = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        Stage = stage;
        SourcePath = sourcePath;
        Offset = offset;
    }

    public DiagnosticCode Code { get; }

    public DiagnosticStage Stage { get; }

    public string SourcePath { get; }

    public long? Offset { get; }

    /// <summary>
    /// Converts this exception into an immutable error <see cref="Diagnostic"/>.
    /// </summary>
    public Diagnostic ToDiagnostic(DiagnosticSeverity severity = DiagnosticSeverity.Error) =>
        new(Code, severity, SourcePath, Stage, Message, Offset);
}
