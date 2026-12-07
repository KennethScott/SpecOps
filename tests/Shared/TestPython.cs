using System.Diagnostics;

namespace SpecOps.Testing;

/// <summary>
/// The Python 3 interpreter for tests of Python scripts. Without one, those tests skip, unless SPECOPS_REQUIRE_PYTHON
/// is set (CI sets it), when they fail instead: a skipped test would otherwise pass unnoticed.
/// </summary>
/// <remarks>Linked into each test project that needs it.</remarks>
internal static class TestPython
{
    private static readonly Lazy<string?> Interpreter = new(Find);

    /// <summary>The command that runs Python 3 here, e.g. python3 (or python on Windows).</summary>
    public static string? Command => Interpreter.Value;

    /// <summary>Skips the calling test if Python 3 isn't installed, or fails it if SPECOPS_REQUIRE_PYTHON is set.</summary>
    public static void Require()
    {
        if (Interpreter.Value is not null)
        {
            return;
        }

        const string Missing = "Python 3 isn't installed (or isn't on the PATH).";
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SPECOPS_REQUIRE_PYTHON")))
        {
            Assert.Fail($"{Missing} SPECOPS_REQUIRE_PYTHON is set, so Python tests must run.");
        }

        Assert.Skip(Missing);
    }

    /// <summary>python3, or python/py on Windows, if it really is Python 3 (not the Microsoft Store placeholder).</summary>
    private static string? Find()
    {
        foreach (var candidate in OperatingSystem.IsWindows() ? ["python", "py"] : new[] { "python3" })
        {
            try
            {
                using var process = Process.Start(
                    new ProcessStartInfo(candidate, "--version")
                    {
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                    }
                )!;
                var version = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode == 0 && version.StartsWith("Python 3", StringComparison.Ordinal))
                {
                    return candidate;
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Not installed.
            }
        }

        return null;
    }
}
