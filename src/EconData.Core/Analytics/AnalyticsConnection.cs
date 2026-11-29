using System.Data.Common;
using System.Text;
using DuckDB.NET.Data;
using Microsoft.Data.Sqlite;

namespace EconData.Core.Analytics;

/// <summary>
/// Minimal read-only connection seam so the analytics queries are written once and run
/// against either SQLite (vector-era databases) or DuckDB (the gold tier). DuckDB binds
/// positional <c>?</c> placeholders only, so named parameters are rewritten before binding.
/// </summary>
internal sealed class AnalyticsConnection : IDisposable
{
    private readonly DbConnection _connection;
    private readonly bool _positional;
    private readonly Action<DbConnection>? _release;

    private AnalyticsConnection(DbConnection connection, bool positional, Action<DbConnection>? release = null)
    {
        _connection = connection;
        _positional = positional;
        _release = release;
    }

    public static AnalyticsConnection Sqlite(SqliteConnection connection)
        => new(connection, positional: false);

    public static AnalyticsConnection Gold(DuckDBConnection connection, Action<DbConnection> release)
        => new(connection, positional: true, release);

    public Command CreateCommand()
    {
        var command = _connection.CreateCommand();
        return new Command(command, _positional);
    }

    public void Dispose()
    {
        if (_release is null)
        {
            _connection.Dispose();
            return;
        }

        _release(_connection);
    }

    /// <summary>Creates a command and binds named parameters, translating for DuckDB.</summary>
    internal sealed class Command : IDisposable
    {
        private readonly DbCommand _command;
        private readonly bool _positional;
        private readonly List<(string Name, object Value)> _values = new();

        public Command(DbCommand command, bool positional)
        {
            _command = command;
            _positional = positional;
        }

        public string CommandText
        {
            set => _command.CommandText = value;
        }

        public void Bind(string name, object value) => _values.Add((name, value));

        public System.Data.Common.DbDataReader ExecuteReader()
        {
            Apply();
            return _command.ExecuteReader();
        }

        public object? ExecuteScalar()
        {
            Apply();
            return _command.ExecuteScalar();
        }

        public void Dispose() => _command.Dispose();

        private void Apply()
        {
            if (!_positional)
            {
                foreach (var (name, value) in _values)
                {
                    _command.Parameters.Add(new SqliteParameter(name, value));
                }

                return;
            }

            var sql = _command.CommandText;
            var values = _values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal);
            var matched = new List<string>();
            var positional = ToPositional(sql, values.Keys, matched);
            _command.CommandText = positional;
            foreach (var name in matched)
            {
                _command.Parameters.Add(new DuckDBParameter { Value = values[name] });
            }
        }

        /// <summary>
        /// Rewrites named placeholders (<c>@name</c>, <c>$name</c>, <c>:name</c>) to
        /// positional <c>?</c> markers. Only whole identifier tokens are replaced, and
        /// quoted string literals/identifiers and comments are left untouched, so a
        /// parameter name that is a prefix of another name or appears in a literal is safe.
        /// </summary>
        internal static string ToPositional(string sql, IReadOnlyCollection<string> names, List<string>? matched = null)
        {
            ArgumentNullException.ThrowIfNull(sql);
            ArgumentNullException.ThrowIfNull(names);

            var known = new HashSet<string>(names, StringComparer.Ordinal);
            var builder = new StringBuilder(sql.Length);
            var index = 0;
            while (index < sql.Length)
            {
                var current = sql[index];

                if (current is '\'' or '"')
                {
                    index = CopyQuoted(sql, index, builder);
                    continue;
                }

                if (current == '-' && index + 1 < sql.Length && sql[index + 1] == '-')
                {
                    index = CopyLineComment(sql, index, builder);
                    continue;
                }

                if (current is '@' or '$' or ':'
                    && index + 1 < sql.Length
                    && (char.IsLetter(sql[index + 1]) || sql[index + 1] == '_')
                    && (current != ':' || (index == 0 || sql[index - 1] != ':') && sql[index + 1] != ':'))
                {
                    var end = index + 1;
                    while (end < sql.Length && (char.IsLetterOrDigit(sql[end]) || sql[end] == '_'))
                    {
                        end++;
                    }

                    var token = sql[index..end];
                    if (known.Contains(token))
                    {
                        builder.Append('?');
                        matched?.Add(token);
                        index = end;
                        continue;
                    }

                    builder.Append(token);
                    index = end;
                    continue;
                }

                builder.Append(current);
                index++;
            }

            return builder.ToString();
        }

        private static int CopyQuoted(string sql, int index, StringBuilder builder)
        {
            var quote = sql[index];
            builder.Append(quote);
            index++;
            while (index < sql.Length)
            {
                var current = sql[index];
                builder.Append(current);
                index++;
                if (current != quote)
                {
                    continue;
                }

                if (index < sql.Length && sql[index] == quote)
                {
                    builder.Append(quote);
                    index++;
                    continue;
                }

                break;
            }

            return index;
        }

        private static int CopyLineComment(string sql, int index, StringBuilder builder)
        {
            while (index < sql.Length)
            {
                var current = sql[index];
                builder.Append(current);
                index++;
                if (current == '\n')
                {
                    break;
                }
            }

            return index;
        }
    }
}
