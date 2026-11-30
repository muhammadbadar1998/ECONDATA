namespace EconData.TestSupport;

/// <summary>
/// A disposable, unique temporary directory for database and lake artifacts. Tests use it
/// instead of fixed paths so parallel runs never share files or leak into the repo.
/// </summary>
public sealed class TempStore : IDisposable
{
    private bool _disposed;

    public TempStore()
    {
        Root = Path.Combine(Path.GetTempPath(), "econdata-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string DatabasePath => Path.Combine(Root, "econdata.db");

    public string LakeRoot => Path.Combine(Root, "lake");

    public string PathFor(string name) => Path.Combine(Root, name);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (IOException)
        {
            // A lingering pooled SQLite handle can keep a file open on some platforms;
            // the unique path still prevents cross-test interference.
        }
    }
}
