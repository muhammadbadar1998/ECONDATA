using System.Text;
using EconData.Core.Ai;
using EconData.Core.Catalog;

namespace EconData.TestSupport;

/// <summary>
/// Deterministic embedder. By default it hashes each text into the 768-dimension space
/// (the suite's historical fake); pass a custom vector factory to specialize it.
/// </summary>
public sealed class StubEmbedder : IEmbedder
{
    private readonly Func<string, float[]> _vector;

    public StubEmbedder(
        int batchSize = 32,
        bool online = true,
        Func<string, float[]>? vector = null,
        string model = "stub-embedder")
    {
        BatchSize = batchSize;
        Online = online;
        _vector = vector ?? HashVector;
        Model = model;
    }

    public int BatchSize { get; }

    public bool Online { get; }

    public string Model { get; }

    public static StubEmbedder Zero(int batchSize = 32)
        => new(batchSize, vector: _ => new float[VectorStore.EmbeddingDim]);

    public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(Online);

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_vector).ToList());

    public Task<float[]> EmbedQueryAsync(string text, CancellationToken cancellationToken = default)
        => Task.FromResult(_vector(text));

    private static float[] HashVector(string text)
    {
        var hash = 17;
        foreach (var value in Encoding.UTF8.GetBytes(text))
        {
            hash = ((hash * 31) + value) & 0x7fffffff;
        }

        var vector = new float[VectorStore.EmbeddingDim];
        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = (((hash >> (i % 7)) + i) % 1000 + 1) / 1000f;
        }

        return vector;
    }
}
