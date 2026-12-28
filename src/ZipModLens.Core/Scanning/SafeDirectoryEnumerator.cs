using System.Collections.Immutable;
using ZipModLens.Core.Domain;

namespace ZipModLens.Core.Scanning;

/// <summary>
/// Discovered file entry paired with its root-relative normalized path.
/// </summary>
public sealed record DiscoveredFile(string FullPath, string RelativePath);

/// <summary>
/// Result of recursively enumerating files under a root directory without following reparse points.
/// </summary>
public sealed record DirectoryEnumerationResult(
    ImmutableArray<DiscoveredFile> Files,
    int SkippedCount,
    bool IsComplete,
    ImmutableArray<Diagnostic> Diagnostics);

/// <summary>
/// Recursively enumerates files under a directory without following reparse points (junctions/symlinks),
/// isolating per-directory access or I/O errors into structured diagnostics.
/// </summary>
public static class SafeDirectoryEnumerator
{
    public static DirectoryEnumerationResult EnumerateFiles(
        string rootDirectory,
        Func<string, bool> filePredicate,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        ArgumentNullException.ThrowIfNull(filePredicate);

        cancellationToken.ThrowIfCancellationRequested();

        var fullRoot = Path.GetFullPath(rootDirectory);
        if (!Directory.Exists(fullRoot))
        {
            return new DirectoryEnumerationResult(
                Files: [],
                SkippedCount: 0,
                IsComplete: false,
                Diagnostics:
                [
                    new Diagnostic(
                        DiagnosticCode.IoError,
                        DiagnosticSeverity.Error,
                        fullRoot,
                        DiagnosticStage.Discovery,
                        $"Directory does not exist: '{fullRoot}'.")
                ]);
        }

        var files = ImmutableArray.CreateBuilder<DiscoveredFile>();
        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        var skippedCount = 0;
        var hadError = false;

        var pendingDirs = new Stack<string>();
        pendingDirs.Push(fullRoot);

        while (pendingDirs.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentDir = pendingDirs.Pop();

            string[] childDirs;
            string[] childFiles;

            try
            {
                childDirs = Directory.GetDirectories(currentDir);
                childFiles = Directory.GetFiles(currentDir);
            }
            catch (UnauthorizedAccessException ex)
            {
                hadError = true;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCode.AccessDenied,
                    DiagnosticSeverity.Error,
                    ToRelativePath(fullRoot, currentDir),
                    DiagnosticStage.Discovery,
                    $"Access denied while enumerating directory: {ex.Message}"));
                continue;
            }
            catch (IOException ex)
            {
                hadError = true;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCode.IoError,
                    DiagnosticSeverity.Error,
                    ToRelativePath(fullRoot, currentDir),
                    DiagnosticStage.Discovery,
                    $"I/O error while enumerating directory: {ex.Message}"));
                continue;
            }

            Array.Sort(childDirs, StringComparer.OrdinalIgnoreCase);
            for (var i = childDirs.Length - 1; i >= 0; i--)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var subDir = childDirs[i];
                if (IsReparsePoint(subDir))
                {
                    skippedCount++;
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCode.None,
                        DiagnosticSeverity.Info,
                        ToRelativePath(fullRoot, subDir),
                        DiagnosticStage.Discovery,
                        "Skipped reparse point directory without following it."));
                    continue;
                }

                pendingDirs.Push(subDir);
            }

            Array.Sort(childFiles, StringComparer.OrdinalIgnoreCase);
            foreach (var file in childFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!filePredicate(file))
                {
                    continue;
                }

                if (IsReparsePoint(file))
                {
                    skippedCount++;
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCode.None,
                        DiagnosticSeverity.Info,
                        ToRelativePath(fullRoot, file),
                        DiagnosticStage.Discovery,
                        "Skipped reparse point file without following it."));
                    continue;
                }

                files.Add(new DiscoveredFile(file, ToRelativePath(fullRoot, file)));
            }
        }

        files.Sort(static (a, b) =>
        {
            var cmp = StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.RelativePath, b.RelativePath);
        });

        return new DirectoryEnumerationResult(
            Files: files.ToImmutable(),
            SkippedCount: skippedCount,
            IsComplete: !hadError,
            Diagnostics: diagnostics.ToImmutable());
    }

    internal static string ToRelativePath(string rootDirectory, string fullPath) =>
        Path.GetRelativePath(rootDirectory, fullPath).Replace('\\', '/');

    private static bool IsReparsePoint(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }
}
