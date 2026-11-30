using System.Runtime.CompilerServices;

namespace EconData.TestSupport;

/// <summary>
/// Points every test host at a throwaway output/lake directory so the suite never writes
/// into the repository's <c>output/</c> tree. Runs before any test assembly code.
/// </summary>
internal static class TestEnvironment
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        var root = Path.Combine(Path.GetTempPath(), "econdata-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("OUTPUT_DIR", Path.Combine(root, "output"));
        Environment.SetEnvironmentVariable("ECONDATA_LAKE_DIR", Path.Combine(root, "lake"));
        Environment.SetEnvironmentVariable("ECONDATA_LOG_DIR", Path.Combine(root, "logs"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (IOException)
            {
                // Best-effort cleanup; the directory is outside the repository.
            }
        };
    }
}
