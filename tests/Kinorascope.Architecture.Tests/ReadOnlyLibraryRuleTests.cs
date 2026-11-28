using System.IO;
using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace Kinorascope.Architecture.Tests;

/// <summary>
/// Rule #1: the media libraries are strictly read-only. File-mutating APIs may only appear in the
/// whitelisted writer types, which route every target path through <c>IReadOnlyLibraryGuard</c>.
/// This is a source-level scan so that it also catches code paths that are hard to reach in tests.
/// </summary>
public sealed partial class ReadOnlyLibraryRuleTests
{
    /// <summary>Source files that are allowed to call file-mutating APIs (all of them guard their target paths).</summary>
    private static readonly string[] WhitelistedWriterFiles =
    [
        @"src\Kinorascope.Infrastructure\FileSystem\GuardedFileSystem.cs",
    ];

    [Fact]
    public void File_mutating_apis_are_only_used_in_whitelisted_writer_types()
    {
        var root = RepositoryRoot.Find();
        var violations = new List<string>();

        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
                     .Concat(Directory.EnumerateFiles(Path.Combine(root, "tools"), "*.cs", SearchOption.AllDirectories)))
        {
            var relative = Path.GetRelativePath(root, file);
            if (relative.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase) ||
                relative.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase) ||
                relative.Contains(@"\Migrations\", StringComparison.OrdinalIgnoreCase) ||
                WhitelistedWriterFiles.Contains(relative, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var lineNumber = 0;
            foreach (var line in File.ReadLines(file))
            {
                lineNumber++;
                var code = StripComment(line);
                if (MutatingApiPattern().IsMatch(code))
                {
                    violations.Add($"{relative}:{lineNumber}: {line.Trim()}");
                }
            }
        }

        violations.ShouldBeEmpty("File-mutating APIs outside the guarded writer (Rule #1)");
    }

    private static string StripComment(string line)
    {
        var index = line.IndexOf("//", StringComparison.Ordinal);
        return index >= 0 ? line[..index] : line;
    }

    [GeneratedRegex(
        @"\b(File\.(Delete|Move|Copy|Replace|WriteAll\w*|AppendAll\w*|AppendText|Create|CreateText|OpenWrite|SetAttributes|SetLastWriteTime\w*|SetCreationTime\w*|Encrypt|Decrypt)|" +
        @"Directory\.(Delete|Move|CreateDirectory|SetLastWriteTime\w*)|" +
        @"new\s+FileStream\s*\(|new\s+StreamWriter\s*\(|FileMode\.(Create|CreateNew|Append|Truncate|OpenOrCreate)|" +
        @"FileAccess\.(Write|ReadWrite)|\.MoveTo\s*\(|\.Delete\s*\(\s*(true|false)?\s*\))",
        RegexOptions.CultureInvariant)]
    private static partial Regex MutatingApiPattern();
}
