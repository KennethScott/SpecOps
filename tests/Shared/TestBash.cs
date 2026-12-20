using System.Diagnostics;

namespace SpecOps.Testing;

/// <summary>
/// The bash for tests of Bash scripts: bash on Linux and macOS, Git Bash on Windows. Without one, those tests skip,
/// unless SPECOPS_REQUIRE_BASH is set (CI sets it), when they fail instead: a skipped test would otherwise pass unnoticed.
/// </summary>
/// <remarks>Linked into each test project that needs it.</remarks>
internal static class TestBash
{
    private static readonly Lazy<string?> Interpreter = new(Find);

    /// <summary>The bash to run scripts with here.</summary>
    public static string? Command => Interpreter.Value;

    /// <summary>Skips the calling test if there's no bash, or fails it if SPECOPS_REQUIRE_BASH is set.</summary>
    public static void Require()
    {
        if (Interpreter.Value is not null)
        {
            return;
        }

        const string Missing = "bash isn't installed (on Windows, Git Bash).";
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SPECOPS_REQUIRE_BASH")))
        {
            Assert.Fail($"{Missing} SPECOPS_REQUIRE_BASH is set, so Bash tests must run.");
        }

        Assert.Skip(Missing);
    }

    private static string? Find()
    {
        var candidate = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe")
            : "bash";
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
            var version = process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 && version.Contains("bash", StringComparison.OrdinalIgnoreCase)
                ? candidate
                : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
