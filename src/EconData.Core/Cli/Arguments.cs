using System.Globalization;

namespace EconData.Core.Cli;

/// <summary>Minimal hand-rolled <c>--key value</c> / <c>--flag</c> parser (no preview dependencies).</summary>
public sealed class Arguments
{
    private readonly Dictionary<string, string?> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _present = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _repeated = new();

    public List<string> Positional { get; } = new();

    public IReadOnlyList<string> Repeated => _repeated;

    public bool SawSeparator { get; private set; }

    public static Arguments Parse(IReadOnlyList<string> args, int startIndex)
    {
        ArgumentNullException.ThrowIfNull(args);
        var result = new Arguments();
        for (var i = startIndex; i < args.Count; i++)
        {
            var token = args[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                result.Positional.Add(token);
                continue;
            }

            if (token == "--")
            {
                result.SawSeparator = true;
                for (i++; i < args.Count; i++)
                {
                    result.Positional.Add(args[i]);
                }

                break;
            }

            var name = token[2..];
            var equals = name.IndexOf('=');
            var key = equals >= 0 ? name[..equals] : name;
            if (!result._present.Add(key))
            {
                result._repeated.Add(key);
            }

            if (equals >= 0)
            {
                result._values[key] = name[(equals + 1)..];
                continue;
            }

            if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                result._values[key] = args[++i];
            }
            else
            {
                result._values[key] = null;
            }
        }

        return result;
    }

    public IReadOnlyCollection<string> Present => _present;

    public bool Has(string name) => _present.Contains(name);

    public string? Value(string name, string? fallback = null)
        => _values.TryGetValue(name, out var value) && value is not null ? value : fallback;

    public int IntValue(string name, int fallback)
        => _values.TryGetValue(name, out var value)
           && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;
}
