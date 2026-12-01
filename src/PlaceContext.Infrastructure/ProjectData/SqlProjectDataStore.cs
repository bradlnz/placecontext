using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using System.Text.Json;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Mcp;
using PlaceContext.Application.ProjectData;
using PlaceContext.Application.Secrets;
using PlaceContext.Application.Shared;

namespace PlaceContext.Infrastructure.ProjectData;

/// <summary>
/// Each project's own database, realised as a private Postgres schema plus a matching restricted LOGIN
/// role. Every execution authenticates as that role with <c>search_path</c> pinned to the project's schema,
/// so Postgres itself enforces the isolation: the role holds privileges on its own schema only —
/// it cannot see another project's tables or the platform's (which live in <c>public</c>, where
/// this role has no table grants). Provisioning is idempotent and happens lazily on first use.
/// </summary>
public sealed class SqlProjectDataStore : IProjectDataStore, IProjectDataReader, ISdkProjectDataReader
{
    private const int MaxRows = 500;
	private const int MaxSdkResultCharacters = 262_144;
	private const int MaxSdkResultColumns = 128;
    private const long MaxReadRows = 100000;
    private const string StatementTimeout = "10s";
    private const int ProvisioningMaxAttempts = 3;

    private readonly string _connectionString;
    private readonly IProjectDatabaseConnectionResolver? _dbResolver;
    private readonly ILogger<SqlProjectDataStore>? _log;
    private readonly IDataEncryptor? _enc;
    private readonly bool _encryptAtRest;
    private static string DataPurpose => IDataEncryptor.Purpose.ProjectData;

    // Schemas this process has already provisioned successfully. Once a schema lands here,
    // EnsureProvisionedAsync short-circuits the DDL batch entirely — this is what removes the
    // vast majority of concurrent GRANT/REVOKE/CREATE SCHEMA catalog-tuple races (Postgres
    // "tuple concurrently updated", SQLSTATE XX000) that fire when many requests hit an
    // already-provisioned schema at once (e.g. the paginated/debounced-search Records tab).
    // Populated ONLY after a successful provisioning pass — a failed attempt is never cached.
    private static readonly ConcurrentDictionary<string, byte> ProvisionedSchemas = new();

    /// <summary>Test hook: true once <paramref name="schema"/> has been provisioned in this process.</summary>
    internal static bool IsProvisionedInProcess(string schema) => ProvisionedSchemas.Keys.Any(key => key.EndsWith(":" + schema, StringComparison.Ordinal));

    /// <summary>Test hook: clears the in-process provisioning cache so tests don't leak state.</summary>
    internal static void ResetProvisioningCacheForTests() => ProvisionedSchemas.Clear();

    public SqlProjectDataStore(IConfiguration config, IProjectDatabaseConnectionResolver? dbResolver = null, ILogger<SqlProjectDataStore>? log = null, IDataEncryptor? enc = null)
    {
        _connectionString = config.GetSection("PlaceContext")["ConnectionString"]
            ?? new PlaceContextOptions().ConnectionString;
        _dbResolver = dbResolver;
        _log = log;
        _enc = enc;
        // Encryption-at-rest for project-data cells is OFF by default: a jsonb column can't hold
        // ciphertext (it isn't valid JSON), so encrypting cells broke every insert that touched a
        // jsonb column (22P02) and silently dropped the batch. Opt back in with
        // PlaceContext:EncryptProjectDataAtRest=true only once that path handles jsonb.
        _encryptAtRest = config.GetValue("PlaceContext:EncryptProjectDataAtRest", false);
    }

    /// <summary>
    /// The project's effective database: Vault-configured external Postgres when present, else the
    /// shared cluster DB. Tests / non-DI callers without a resolver always get the cluster default.
    /// </summary>
    private async Task<ProjectDatabaseConnection> ResolveDatabaseAsync(Guid projectId, CancellationToken ct)
        => _dbResolver is null
            ? new ProjectDatabaseConnection(_connectionString, IsExternal: false)
            : await _dbResolver.ResolveAsync(projectId, ct);

    private async Task<NpgsqlConnection> OpenConnectionAsync(ProjectDatabaseConnection resolved, Guid projectId, CancellationToken ct)
    {
        var connectionString = resolved.ConnectionString;
        if (!resolved.IsExternal)
        {
            var schema = SchemaFor(projectId);
            var settings = new NpgsqlConnectionStringBuilder(connectionString);
            var password = ProjectPassword(settings, schema);
            var cacheKey = ProvisioningKey(connectionString, schema);
            if (!ProvisionedSchemas.ContainsKey(cacheKey))
            {
                await using var owner = new NpgsqlConnection(connectionString);
                await owner.OpenAsync(ct);
                await EnsureProvisionedAsync(owner, schema, connectionString, ct);
            }
            settings.Database ??= settings.Username;
            settings.Username = schema;
            settings.Password = password;
            settings.SearchPath = schema;
            settings.Options = null;
            settings.PersistSecurityInfo = false;
            connectionString = settings.ConnectionString;
        }
        var conn = new NpgsqlConnection(connectionString);
        try
        {
            await conn.OpenAsync(ct);
            return conn;
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    // Shared across replicas without storing another credential; rotate with the platform DB password.
    private static string ProjectPassword(NpgsqlConnectionStringBuilder settings, string schema)
    {
        if (string.IsNullOrEmpty(settings.Password))
            throw new InvalidOperationException("Project SQL isolation requires a password in the platform database connection string.");
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(settings.Password),
            Encoding.UTF8.GetBytes($"placecontext.project-sql.v1:{settings.Database ?? settings.Username}:{schema}")));
    }

    private static string ProvisioningKey(string connectionString, string schema)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(connectionString))) + ":" + schema;

    private static async Task SetupSessionAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid projectId, ProjectDatabaseConnection resolved, CancellationToken ct)
    {
        await using var setup = conn.CreateCommand();
        setup.Transaction = tx;
        setup.CommandText = resolved.IsExternal
            ? $"SET LOCAL statement_timeout = '{StatementTimeout}'"
            : $"SET LOCAL search_path TO \"{SchemaFor(projectId)}\"; SET LOCAL statement_timeout = '{StatementTimeout}'";
        await setup.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The schema whose tables a project sees: its private cluster schema, or (on an external
    /// DB) the database's default search-path schema, resolved so it can be bound as a parameter.</summary>
    private static async Task<string> EffectiveListSchemaAsync(NpgsqlConnection conn, ProjectDatabaseConnection resolved, Guid projectId, CancellationToken ct)
    {
        if (!resolved.IsExternal)
        {
            return SchemaFor(projectId);
        }
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT current_schema()";
        return await cmd.ExecuteScalarAsync(ct) as string ?? "public";
    }

    /// <summary>Encrypt a cell for storage; disabled/null encryptor (tests) or empty values pass through.</summary>
    private string? ProtectCell(string? value)
        => value is null || _enc is null || !_encryptAtRest ? value : _enc.Protect(value, DataPurpose);

    /// <summary>Decrypt a cell for portal/API display; legacy plaintext passes through.</summary>
    private string? UnprotectCell(string? value)
        => value is null || _enc is null ? value : _enc.Unprotect(value, DataPurpose);

    /// <summary>Schema/role name for a project: "proj_" + the guid without dashes (fits PG's 63-char limit).</summary>
    internal static string SchemaFor(Guid projectId) => "proj_" + projectId.ToString("N");

    // DDL can't be parameterised, so identifiers are validated then quote-escaped. A valid identifier
    // is a letter/underscore start, then letters/digits/underscores, ≤ 63 chars (Postgres's limit).
    private static readonly Regex IdentRe = new(@"^[A-Za-z_][A-Za-z0-9_]{0,62}$", RegexOptions.Compiled);

    // Column types the wizard offers — an allow-list, so a type string can't smuggle in SQL.
    internal static readonly IReadOnlyDictionary<string, string> AllowedTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["text"] = DataColumnTypes.Text,
        ["integer"] = DataColumnTypes.Integer,
        ["bigint"] = DataColumnTypes.Bigint,
        ["numeric"] = DataColumnTypes.Numeric,
        ["boolean"] = DataColumnTypes.Boolean,
        ["timestamptz"] = DataColumnTypes.Timestamptz,
        ["date"] = DataColumnTypes.Date,
        ["uuid"] = DataColumnTypes.Uuid,
        ["jsonb"] = DataColumnTypes.Jsonb,
    };

    private static string Ident(string name, string what)
    {
        if (string.IsNullOrWhiteSpace(name) || !IdentRe.IsMatch(name))
        {
            throw new ArgumentException($"Invalid {what} '{name}'. Use letters, digits and underscores (max 63, no leading digit).");
        }
        return name;
    }

    /// <summary>
    /// Identifier check for a table/view being <em>created or renamed to</em>. Also rejects names
    /// reserved for the <c>/api/v1/{{entity-name}}</c> surface (see <see cref="ProjectDataReservedNames"/>).
    /// Existing reserved tables (if any) remain readable via the normal Ident path.
    /// </summary>
    private static string TableIdent(string name, string what = "table name")
    {
        Ident(name, what);
        ProjectDataReservedNames.EnsureAllowed(name, what);
        return name;
    }

    private static string QuoteIdent(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    public async Task<ProjectQueryResult> QueryAsync(Guid projectId, string sql, CancellationToken ct = default)
		=> await QueryCoreAsync(projectId, sql, await ResolveDatabaseAsync(projectId, ct), null, null, ct);

	public async Task<ProjectQueryResult> QueryManagedAsync(Guid projectId, string sql,
		IReadOnlyDictionary<string, JsonElement> parameters, CancellationToken ct)
	{
		try
		{
			var resolved = await ResolveDatabaseAsync(projectId, ct);
			if (resolved.IsExternal)
			{
				throw new UnauthorizedAccessException("SDK functions may query only the managed project database.");
			}
			return await QueryCoreAsync(projectId, sql, resolved, parameters, MaxSdkResultCharacters, ct);
		}
		catch (Exception error) when (error is NpgsqlException or InvalidOperationException or ArgumentException)
		{
			throw new SdkProjectDataQueryException(error);
		}
	}

	private async Task<ProjectQueryResult> QueryCoreAsync(Guid projectId, string sql,
		ProjectDatabaseConnection resolved, IReadOnlyDictionary<string, JsonElement>? parameters,
		int? maxResultCharacters, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            throw new ArgumentException("A SQL query is required.");
        }
        await using var conn = await OpenConnectionAsync(resolved, projectId, ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SetupSessionAsync(conn, tx, projectId, resolved, ct);
        await using (var mode = new NpgsqlCommand("SET TRANSACTION READ ONLY", conn, tx))
        {
            await mode.ExecuteNonQueryAsync(ct);
        }
        // A batch command is one statement: embedded transaction control cannot escape read-only mode.
        await using var batch = new NpgsqlBatch(conn, tx);
		var command = new NpgsqlBatchCommand(
			$"SELECT * FROM (\n{sql.Trim().TrimEnd(';')}\n) AS chart_data LIMIT {MaxRows + 1}");
		if (parameters is not null)
		{
			foreach (var (name, value) in parameters)
			{
				command.Parameters.Add(ToSdkParameter(name, value));
			}
		}
		batch.BatchCommands.Add(command);
		var characters = 0L;
		var truncated = false;
        var columns = new List<string>();
        var rows = new List<IReadOnlyList<string?>>();
        await using (var reader = await batch.ExecuteReaderAsync(ct))
        {
			if (maxResultCharacters is not null && reader.FieldCount > MaxSdkResultColumns)
			{
				throw new InvalidOperationException("The approved query projects too many columns.");
			}
            for (var i = 0; i < reader.FieldCount; i++)
            {
                columns.Add(reader.GetName(i));
				characters += columns[^1].Length;
            }
            while (await reader.ReadAsync(ct))
            {
                var row = new string?[reader.FieldCount];
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    row[i] = await reader.IsDBNullAsync(i, ct) ? null : UnprotectCell(reader.GetValue(i).ToString());
					characters += row[i]?.Length ?? 0;
                }
				if (maxResultCharacters is { } limit && characters > limit)
				{
					truncated = true;
					break;
				}
                rows.Add(row);
            }
        }
        await tx.RollbackAsync(ct);
        return new ProjectQueryResult(columns, rows.Take(MaxRows).ToList(), 0, truncated || rows.Count > MaxRows);
    }

	private static NpgsqlParameter ToSdkParameter(string name, JsonElement value) => value.ValueKind switch
	{
		JsonValueKind.String => new(name, NpgsqlDbType.Text) { Value = value.GetString()! },
		JsonValueKind.Number when value.TryGetInt64(out var integer) => new(name, NpgsqlDbType.Bigint) { Value = integer },
		JsonValueKind.Number when value.TryGetDecimal(out var number) => new(name, NpgsqlDbType.Numeric) { Value = number },
		JsonValueKind.True or JsonValueKind.False => new(name, NpgsqlDbType.Boolean) { Value = value.GetBoolean() },
		JsonValueKind.Null => new(name, NpgsqlDbType.Text) { Value = DBNull.Value },
		_ => throw new ArgumentException("SDK query parameters must be scalar JSON values."),
	};

    public async Task<ProjectQueryResult> ExecuteAsync(Guid projectId, string sql, CancellationToken ct = default)
    {
        var resolved = await ResolveDatabaseAsync(projectId, ct);
        await using var conn = await OpenConnectionAsync(resolved, projectId, ct);

        // The connection authenticates as the project role, so RESET ROLE cannot recover platform privileges.
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SetupSessionAsync(conn, tx, projectId, resolved, ct);

        var columns = new List<string>();
        var rows = new List<IReadOnlyList<string?>>();
        var affected = 0;
        var truncated = false;

        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            do
            {
                if (reader.FieldCount == 0)
                {
                    continue;
                }                // A later result set replaces an earlier one — "the last SELECT wins".
                columns.Clear();
                rows.Clear();
                truncated = false;
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    columns.Add(reader.GetName(i));
                } while (await reader.ReadAsync(ct))
                {
                    if (rows.Count >= MaxRows)
                    {
                        truncated = true;
                        break;
                    }
                    var row = new string?[reader.FieldCount];
                    for (var i = 0; i < reader.FieldCount; i++)
                    {
                        row[i] = await reader.IsDBNullAsync(i, ct) ? null : UnprotectCell(reader.GetValue(i).ToString());
                    }
                    rows.Add(row);
                }
            }
            while (await reader.NextResultAsync(ct));
            affected = reader.RecordsAffected < 0 ? 0 : reader.RecordsAffected;
        }

        await tx.CommitAsync(ct);
        return new ProjectQueryResult(columns, rows, affected, truncated);
    }

    // ── Pagination math + predicate building, split out as pure static helpers so they're testable
    // without a live Postgres connection (see NpgsqlProjectDataStorePagingTests). ──
    internal const int MaxPageSize = 200;

    internal static int ClampPage(int page) => Math.Max(1, page);

    internal static int ClampPageSize(int pageSize) => Math.Clamp(pageSize, 1, MaxPageSize);

    internal static long OffsetFor(int page, int pageSize) => (long)(ClampPage(page) - 1) * ClampPageSize(pageSize);

    /// <summary>
    /// The "search every column" WHERE clause (each column already quoted/validated) — null when
    /// there's no search term or the table has no columns. The clause never embeds the search
    /// term itself; callers bind it as the <c>@search</c> parameter.
    /// </summary>
    internal static string? BuildSearchWhereClause(IReadOnlyList<string> columns, string? search)
    {
        if (string.IsNullOrWhiteSpace(search) || columns.Count == 0)
        {
            return null;
        }
        var predicates = columns.Select(c => $"{QuoteIdent(c)}::text ILIKE @search");
        return " WHERE " + string.Join(" OR ", predicates);
    }

    /// <summary>
    /// The ORDER BY for paged reads. <paramref name="sortColumn"/> is only used when it is one of
    /// the table's actual columns (whitelist check — the value is never interpolated unchecked);
    /// anything else falls back to the default first-column ordering. The first column stays as a
    /// tiebreaker so paging remains stable when the sort key has duplicates.
    /// </summary>
    internal static string BuildOrderByClause(IReadOnlyList<string> columns, string? sortColumn, bool sortDescending)
    {
        if (string.IsNullOrWhiteSpace(sortColumn) || !columns.Contains(sortColumn, StringComparer.Ordinal))
        {
            return " ORDER BY 1";
        }
        var dir = sortDescending ? "DESC" : "ASC";
        return $" ORDER BY {QuoteIdent(sortColumn)} {dir} NULLS LAST, 1";
    }

    public async Task<ProjectTablePageResult> QueryTablePageAsync(Guid projectId, string tableName, string? search,
        int page, int pageSize, string? sortColumn = null, bool sortDescending = false, CancellationToken ct = default, bool includeTotalCount = true)
    {
        Ident(tableName, "table name");
        page = ClampPage(page);
        pageSize = ClampPageSize(pageSize);

        var resolved = await ResolveDatabaseAsync(projectId, ct);
        await using var conn = await OpenConnectionAsync(resolved, projectId, ct);

        await using var tx = await conn.BeginTransactionAsync(ct);
        await SetupSessionAsync(conn, tx, projectId, resolved, ct);

        var quoted = QuoteIdent(tableName);

        // Read column names without fetching table rows; quote the same projection for each page.
        var columns = new List<string>();
        await using (var colCmd = conn.CreateCommand())
        {
            colCmd.Transaction = tx;
            colCmd.CommandText = """
                SELECT attname FROM pg_attribute
                WHERE attrelid = to_regclass(@table) AND attnum > 0 AND NOT attisdropped
                ORDER BY attnum
                """;
            colCmd.Parameters.AddWithValue("table", quoted);
            await using var colReader = await colCmd.ExecuteReaderAsync(ct);
            while (await colReader.ReadAsync(ct))
            {
                columns.Add(colReader.GetString(0));
            }
        }

        // Encrypted text cells cannot be matched with SQL ILIKE — search filters after decrypt.
        var searchInMemory = _enc is not null && !string.IsNullOrWhiteSpace(search);
        var whereSql = searchInMemory ? "" : (BuildSearchWhereClause(columns, search) ?? "");
        var hasSearch = whereSql.Length > 0;

        long total = 0;
        if (includeTotalCount && !searchInMemory)
        {
            await using var countCmd = conn.CreateCommand();
            countCmd.Transaction = tx;
            countCmd.CommandText = $"SELECT count(*) FROM {quoted}{whereSql}";
            if (hasSearch)
            {
                countCmd.Parameters.AddWithValue(ToolNames.Search, $"%{search}%");
            }
            total = Convert.ToInt64(await countCmd.ExecuteScalarAsync(ct) ?? 0L);
        }

        var projection = string.Join(", ", columns.Select(QuoteIdent));
        var rows = new List<IReadOnlyList<string?>>();
        var offset = OffsetFor(page, pageSize);
        // ORDER BY 1 is the fallback anchor when no valid sort column is given (the table has
        // no guaranteed primary key visible here). With cell encryption on, DB-side sorting
        // sorts ciphertext — a known limitation (encryption is off by default).
        var orderBy = BuildOrderByClause(columns, sortColumn, sortDescending);
        await using (var pageCmd = conn.CreateCommand())
        {
            pageCmd.Transaction = tx;
            void ApplySearch()
            {
                if (searchInMemory)
                {
                    // Bounded decrypt-then-filter window (same cap as ExecuteAsync).
                    pageCmd.CommandText = $"SELECT {projection} FROM {quoted}{orderBy} LIMIT @take";
                    pageCmd.Parameters.AddWithValue("take", MaxRows);
                    return;
                }
                pageCmd.CommandText = $"SELECT {projection} FROM {quoted}{whereSql}{orderBy} LIMIT @take OFFSET @skip";
                if (hasSearch)
                {
                    pageCmd.Parameters.AddWithValue(ToolNames.Search, $"%{search}%");
                }
                pageCmd.Parameters.AddWithValue("take", pageSize + (includeTotalCount ? 0 : 1));
                pageCmd.Parameters.AddWithValue("skip", offset);
            }
            ApplySearch();
            await using var reader = await pageCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var row = new string?[reader.FieldCount];
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    row[i] = await reader.IsDBNullAsync(i, ct) ? null : UnprotectCell(reader.GetValue(i).ToString());
                }
                rows.Add(row);
            }
        }

        var totalCountIsExact = true;
        if (searchInMemory)
        {
            var term = search!.Trim();
            var matched = rows.Where(r => r.Any(c =>
                c is not null && c.Contains(term, StringComparison.OrdinalIgnoreCase))).ToList();
            total = matched.Count;
            rows = matched.Skip((int)offset).Take(pageSize).ToList();
        }

        if (!includeTotalCount && !searchInMemory)
        {
            total = rows.Count == 0 ? 0 : offset + rows.Count;
            totalCountIsExact = rows.Count <= pageSize && (rows.Count > 0 || offset == 0);
            if (rows.Count > pageSize)
            {
                rows.RemoveAt(rows.Count - 1);
            }
        }

        await tx.CommitAsync(ct);
        return new ProjectTablePageResult(columns, rows, total, page, pageSize, totalCountIsExact);
    }

    public async Task<ProjectTableReadResult> ReadTableAsync(
        Guid projectId, string tableName, long maxRows = 10000, CancellationToken ct = default)
    {
        Ident(tableName, "table name");
        if (maxRows is <= 0 or > MaxReadRows)
        {
            throw new ArgumentException($"Read at most {MaxReadRows:N0} rows.");
        }
        var resolved = await ResolveDatabaseAsync(projectId, ct);
        await using var conn = await OpenConnectionAsync(resolved, projectId, ct);
        var schema = await EffectiveListSchemaAsync(conn, resolved, projectId, ct);
        var qualified = $"{QuoteIdent(schema)}.{QuoteIdent(tableName)}";

        // Column metadata (names + Postgres type names) — same shape as ListColumnsAsync, so the
        // date/timestamp handling below is driven by the real column types.
        var columns = new List<(string Name, string TypeName)>();
        await using (var metaCmd = conn.CreateCommand())
        {
            metaCmd.CommandText = """
                SELECT a.attname, format_type(a.atttypid, a.atttypmod)
                FROM pg_attribute a
                JOIN pg_class c ON c.oid = a.attrelid
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = @schema AND c.relname = @table AND a.attnum > 0 AND NOT a.attisdropped
                ORDER BY a.attnum
                """;
            metaCmd.Parameters.AddWithValue("schema", schema);
            metaCmd.Parameters.AddWithValue("table", tableName);
            await using var reader = await metaCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                columns.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        // Canonical text forms so OpenSearch indexes cleanly: dates/timestamps become ISO-8601 and
        // jsonb is its JSON text. Everything else casts to text as-is.
        var selectList = columns.Select(c => MaterializeExpression(c.Name, c.TypeName)).ToList();

        long total;
        using (var countCmd = conn.CreateCommand())
        {
            countCmd.CommandText = $"SELECT count(*) FROM {qualified}";
            total = Convert.ToInt64(await countCmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        }

        var rows = new List<IReadOnlyList<string?>>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"SELECT {string.Join(", ", selectList)} FROM {qualified} LIMIT @maxRows";
            cmd.Parameters.AddWithValue("maxRows", maxRows);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var row = new string?[reader.FieldCount];
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i).ToString();
                }
                rows.Add(row);
            }
        }
        return new ProjectTableReadResult(
            columns.Select(c => c.Name).ToList(),
            columns.Select(c => c.TypeName).ToList(),
            rows,
            total,
            Truncated: rows.Count < total);
    }

    private static string MaterializeExpression(string column, string typeName)
    {
        var quoted = QuoteIdent(column);
        return typeName switch
        {
            "date" => $"to_char({quoted}, 'YYYY-MM-DD')",
            "timestamp with time zone" => $"to_char(timezone('utc', {quoted}), 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"')",
            "timestamp without time zone" => $"to_char({quoted}, 'YYYY-MM-DD\"T\"HH24:MI:SS.US')",
            _ => $"{quoted}::text",
        };
    }

    public async Task<IReadOnlyList<ProjectTableInfo>> ListTablesAsync(Guid projectId, CancellationToken ct = default)
    {
        var resolved = await ResolveDatabaseAsync(projectId, ct);
        await using var conn = await OpenConnectionAsync(resolved, projectId, ct);

        // A table the project role does not own is system-written and read-only for the project
        // (the role holds SELECT at most — see AppendReadOnlyRowsAsync). On an external database the
        // connecting user owns its own tables, so nothing is read-only from the store's point of view.
        var listSchema = await EffectiveListSchemaAsync(conn, resolved, projectId, ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.relname, GREATEST(c.reltuples, 0)::bigint,
                   pg_get_userbyid(c.relowner) <> n.nspname,
                   c.relkind = 'v'
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema AND c.relkind IN ('r', 'v')
            ORDER BY c.relname
            """;
        cmd.Parameters.AddWithValue("schema", listSchema);
        var tables = new List<ProjectTableInfo>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            tables.Add(new ProjectTableInfo(reader.GetString(0), reader.GetInt64(1),
                        resolved.IsExternal ? false : reader.GetBoolean(2), reader.GetBoolean(3)));
        }
        return tables;
    }

    public async Task CreateTableAsync(Guid projectId, string tableName, IReadOnlyList<ProjectColumnSpec> columns, CancellationToken ct = default)
    {
        TableIdent(tableName);
        if (columns is null || columns.Count == 0)
        {
            throw new ArgumentException("A table needs at least one column.");
        }
        var defs = new List<string>();
        var pkCols = new List<string>();
        foreach (var c in columns)
        {
            Ident(c.Name, "column name");
            if (!AllowedTypes.TryGetValue(c.Type, out var pgType))
            {
                throw new ArgumentException($"Unsupported column type '{c.Type}'.");
            }
            var def = $"{QuoteIdent(c.Name)} {pgType}";
            if (c.NotNull || c.PrimaryKey)
            {
                def += " NOT NULL";
            }
            defs.Add(def);
            if (c.PrimaryKey)
            {
                pkCols.Add(QuoteIdent(c.Name));
            }
        }
        if (pkCols.Count > 0)
        {
            defs.Add($"PRIMARY KEY ({string.Join(", ", pkCols)})");
        }
        // Runs as the project role in its own schema — same isolation as ExecuteAsync.
        await RunAsRoleAsync(projectId,
            $"CREATE TABLE {QuoteIdent(tableName)} ({string.Join(", ", defs)})", ct);
    }

    public Task RenameTableAsync(Guid projectId, string from, string to, CancellationToken ct = default)
    {
        Ident(from, "table name");
        TableIdent(to, "new table name");
        return RunAsRoleAsync(projectId, $"ALTER TABLE {QuoteIdent(from)} RENAME TO {QuoteIdent(to)}", ct);
    }

    public Task DropTableAsync(Guid projectId, string tableName, CancellationToken ct = default)
    {
        Ident(tableName, "table name");
        return RunAsRoleAsync(projectId, $"DROP TABLE {QuoteIdent(tableName)}", ct);
    }

    public async Task<IReadOnlyList<ProjectTableSchema>> ListTableSchemasAsync(Guid projectId, CancellationToken ct = default)
    {
        var resolved = await ResolveDatabaseAsync(projectId, ct);
        await using var conn = await OpenConnectionAsync(resolved, projectId, ct);
        var schema = await EffectiveListSchemaAsync(conn, resolved, projectId, ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.relname, a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull,
                   COALESCE(i.indisprimary, false)
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
            LEFT JOIN pg_index i ON i.indrelid = c.oid AND i.indisprimary AND a.attnum = ANY(i.indkey)
            WHERE n.nspname = @schema AND c.relkind IN ('r', 'v')
            ORDER BY c.relname, a.attnum
            """;
        cmd.Parameters.AddWithValue("schema", schema);
        var tables = new Dictionary<string, List<ProjectColumnInfo>>(StringComparer.Ordinal);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var name = reader.GetString(0);
            if (!tables.TryGetValue(name, out var columns))
            {
                tables[name] = columns = [];
            }
            columns.Add(new(reader.GetString(1), reader.GetString(2), reader.GetBoolean(3), reader.GetBoolean(4)));
        }
        return tables.Select(table => new ProjectTableSchema(table.Key, table.Value)).ToList();
    }

    public async Task<IReadOnlyList<ProjectColumnInfo>> ListColumnsAsync(Guid projectId, string tableName, CancellationToken ct = default)
    {
        Ident(tableName, "table name");
        var resolved = await ResolveDatabaseAsync(projectId, ct);
        await using var conn = await OpenConnectionAsync(resolved, projectId, ct);
        var schema = await EffectiveListSchemaAsync(conn, resolved, projectId, ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull,
                   COALESCE(i.indisprimary, false)
            FROM pg_attribute a
            JOIN pg_class c ON c.oid = a.attrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            LEFT JOIN pg_index i ON i.indrelid = c.oid AND i.indisprimary AND a.attnum = ANY(i.indkey)
            WHERE n.nspname = @schema AND c.relname = @table AND a.attnum > 0 AND NOT a.attisdropped
            ORDER BY a.attnum
            """;
        cmd.Parameters.AddWithValue("schema", schema);
        cmd.Parameters.AddWithValue("table", tableName);
        var columns = new List<ProjectColumnInfo>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            columns.Add(new ProjectColumnInfo(reader.GetString(0), reader.GetString(1), reader.GetBoolean(2), reader.GetBoolean(3)));
        }
        return columns;
    }

    public Task AddColumnAsync(Guid projectId, string tableName, ProjectColumnSpec column, CancellationToken ct = default)
    {
        Ident(tableName, "table name");
        Ident(column.Name, "column name");
        if (!AllowedTypes.TryGetValue(column.Type, out var pgType))
        {
            throw new ArgumentException($"Unsupported column type '{column.Type}'.");
        }
        if (column.PrimaryKey)
        {
            throw new ArgumentException("A primary key can only be set when the table is created.");
        }
        var def = $"{QuoteIdent(column.Name)} {pgType}";
        if (column.NotNull)
        {
            def += " NOT NULL"; // Postgres rejects this if the table already has rows.
        }
        return RunAsRoleAsync(projectId, $"ALTER TABLE {QuoteIdent(tableName)} ADD COLUMN {def}", ct);
    }

    public Task DropColumnAsync(Guid projectId, string tableName, string columnName, CancellationToken ct = default)
    {
        Ident(tableName, "table name");
        Ident(columnName, "column name");
        return RunAsRoleAsync(projectId, $"ALTER TABLE {QuoteIdent(tableName)} DROP COLUMN {QuoteIdent(columnName)}", ct);
    }

    public async Task<string> ExportTableCsvAsync(Guid projectId, string tableName, CancellationToken ct = default)
    {
        Ident(tableName, "table name");
        var result = await ExecuteAsync(projectId, $"SELECT * FROM {QuoteIdent(tableName)}", ct);
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", result.Columns.Select(CsvField)));
        foreach (var row in result.Rows)
        {
            sb.AppendLine(string.Join(",", row.Select(v => CsvField(v ?? ""))));
        }
        return sb.ToString();
    }

    private static string CsvField(string s) =>
        s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r')
            ? "\"" + s.Replace("\"", "\"\"") + "\""
            : s;

    public async Task AppendReadOnlyRowsAsync(Guid projectId, string tableName, IReadOnlyList<ProjectColumnSpec> columns,
        IReadOnlyList<IReadOnlyList<string?>> rows, CancellationToken ct = default)
    {
        // May CREATE TABLE IF NOT EXISTS — block reserved API path names.
        TableIdent(tableName);
        if (columns is null || columns.Count == 0)
        {
            throw new ArgumentException("A table needs at least one column.");
        }
        var pgTypes = new string[columns.Count];
        for (var i = 0; i < columns.Count; i++)
        {
            Ident(columns[i].Name, "column name");
            if (!AllowedTypes.TryGetValue(columns[i].Type, out var pgType))
            {
                throw new ArgumentException($"Unsupported column type '{columns[i].Type}'.");
            }
            pgTypes[i] = pgType;
        }
        if (rows.Any(r => r.Count != columns.Count))
        {
            throw new ArgumentException("Every row must have exactly one value per column.");
        }
        // Read-only system tables are a cluster concept (the platform owns them and claws back
        // write access from the project role). An external database has no such platform ownership.
        var resolved = await ResolveDatabaseAsync(projectId, ct);
        if (resolved.IsExternal)
        {
            throw new NotSupportedException(
                        "Read-only system tables are only available on the cluster database, not an external one.");
        }
        var schema = SchemaFor(projectId);
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await EnsureProvisionedAsync(conn, schema, _connectionString, ct);

        // Everything runs as the PLATFORM user, not the project role: the platform owns the table,
        // so the role cannot ALTER, DROP, or (after the revoke) write it — Postgres enforces the
        // read-only contract, the UI merely reflects it.
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var setup = conn.CreateCommand())
        {
            setup.Transaction = tx;
            setup.CommandText = $"SET LOCAL statement_timeout = '{StatementTimeout}'";
            await setup.ExecuteNonQueryAsync(ct);
        }

        // Serialize platform writers before deciding whether the system table needs to be created.
        await AcquireSchemaAdvisoryLockAsync(conn, tx, schema, ct);

        // A same-named table the project role owns is a user table — refuse rather than hijack it.
        string? existingOwner;
        await using (var owner = conn.CreateCommand())
        {
            owner.Transaction = tx;
            owner.CommandText = """
                SELECT pg_get_userbyid(c.relowner)
                FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = @schema AND c.relname = @table AND c.relkind = 'r'
                """;
            owner.Parameters.AddWithValue("schema", schema);
            owner.Parameters.AddWithValue("table", tableName);
            existingOwner = await owner.ExecuteScalarAsync(ct) as string;
            if (existingOwner == schema)
            {
                throw new InvalidOperationException(
                                $"Table '{tableName}' already exists as a project-owned table — cannot repurpose it as a read-only system table.");
            }
        }

        var qualified = $"\"{schema}\".{QuoteIdent(tableName)}";

        await using (var create = conn.CreateCommand())
        {
            var defs = columns.Select((c, i) => $"{QuoteIdent(c.Name)} {pgTypes[i]}" + (c.NotNull ? " NOT NULL" : ""));
            // Reconcile an already-existing table: add any spec column it lacks (flattened data-map
            // leaves appear as payloads evolve). Nullable on purpose — Postgres rejects adding a
            // NOT NULL column to a non-empty table, and every new row supplies the values anyway.
            var adds = columns.Select((c, i) => $"ADD COLUMN IF NOT EXISTS {QuoteIdent(c.Name)} {pgTypes[i]}");
            create.Transaction = tx;
            // The revoke also undoes the schema's ALTER DEFAULT PRIVILEGES auto-grant on this table.
            // Fail on a concurrent project-owned table creation before executing privileged writes.
            create.CommandText =
                (existingOwner is null ? $"CREATE TABLE {qualified} ({string.Join(", ", defs)}); " : "") +
                $"ALTER TABLE {qualified} {string.Join(", ", adds)}; " +
                $"REVOKE ALL ON TABLE {qualified} FROM \"{schema}\"; " +
                $"GRANT SELECT ON TABLE {qualified} TO \"{schema}\"";
            await create.ExecuteNonQueryAsync(ct);
        }

        await InsertRowsAsync(conn, tx, qualified, columns, pgTypes, rows, ct);

        await tx.CommitAsync(ct);
    }

    public async Task<int> ImportRowsAsync(Guid projectId, string tableName, IReadOnlyList<ProjectColumnSpec> columns,
        IReadOnlyList<IReadOnlyList<string?>> rows, bool createTable, CancellationToken ct = default)
    {
        // Creating a new table under a reserved name would steal /api/v1/{name}; imports into an
        // already-existing reserved table (legacy) still go through Ident only.
        void ValidateTableAccess()
        {
            if (createTable)
            {
                TableIdent(tableName);
                return;
            }
            Ident(tableName, "table name");
        }
        ValidateTableAccess();
        if (columns is null || columns.Count == 0)
        {
            throw new ArgumentException("A table needs at least one column.");
        }
        var pgTypes = new string[columns.Count];
        for (var i = 0; i < columns.Count; i++)
        {
            Ident(columns[i].Name, "column name");
            if (!AllowedTypes.TryGetValue(columns[i].Type, out var pgType))
            {
                throw new ArgumentException($"Unsupported column type '{columns[i].Type}'.");
            }
            pgTypes[i] = pgType;
        }
        if (rows.Any(r => r.Count != columns.Count))
        {
            throw new ArgumentException("Every row must have exactly one value per column.");
        }
        var resolved = await ResolveDatabaseAsync(projectId, ct);
        await using var conn = await OpenConnectionAsync(resolved, projectId, ct);

        // Runs as the PROJECT ROLE inside its schema on the cluster DB, so the created table is
        // project-owned and stays fully writable/alterable/droppable — the CSV import produces a
        // normal user table, not a locked-down system one. On an external DB the connecting user
        // is already the owner. Same isolation as ExecuteAsync/CreateTableAsync.
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SetupSessionAsync(conn, tx, projectId, resolved, ct);

        if (createTable)
        {
            var defs = columns.Select((c, i) => $"{QuoteIdent(c.Name)} {pgTypes[i]}" + (c.NotNull ? " NOT NULL" : ""));
            await using var create = conn.CreateCommand();
            create.Transaction = tx;
            create.CommandText = $"CREATE TABLE IF NOT EXISTS {QuoteIdent(tableName)} ({string.Join(", ", defs)})";
            await create.ExecuteNonQueryAsync(ct);
        }

        var inserted = await InsertRowsAsync(conn, tx, QuoteIdent(tableName), columns, pgTypes, rows, ct);

        await tx.CommitAsync(ct);
        return inserted;
    }

    private async Task<int> InsertRowsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string table,
        IReadOnlyList<ProjectColumnSpec> columns, IReadOnlyList<string> pgTypes,
        IReadOnlyList<IReadOnlyList<string?>> rows, CancellationToken ct)
    {
        var cols = string.Join(", ", columns.Select(c => QuoteIdent(c.Name)));
        var placeholders = string.Join(", ", columns.Select((_, i) => $"@p{i}::{pgTypes[i]}"));
        var statement = $"INSERT INTO {table} ({cols}) VALUES ({placeholders})";
        var inserted = 0;
        // Bound buffered parameters while sharing one round trip per chunk and one transaction for all rows.
        foreach (var chunk in rows.Chunk(250))
        {
            await using var batch = new NpgsqlBatch(conn, tx);
            foreach (var row in chunk)
            {
                var insert = new NpgsqlBatchCommand(statement);
                for (var i = 0; i < columns.Count; i++)
                {
                    var cell = row[i];
                    if (cell is not null && pgTypes[i] is DataColumnTypes.Text or DataColumnTypes.Jsonb)
                    {
                        cell = ProtectCell(cell);
                    }
                    insert.Parameters.Add(new NpgsqlParameter($"p{i}", NpgsqlTypes.NpgsqlDbType.Text)
                    {
                        Value = (object?)cell ?? DBNull.Value
                    });
                }
                batch.BatchCommands.Add(insert);
            }
            inserted += await batch.ExecuteNonQueryAsync(ct);
        }
        return inserted;
    }

    public async Task InsertRowAsync(Guid projectId, string tableName, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        Ident(tableName, "table name");
        if (values is null || values.Count == 0)
        {
            throw new ArgumentException("At least one column value is required.");
        }
        var cols = values.Keys.ToList();
        foreach (var c in cols)
        {
            Ident(c, "column name");
        }
        var resolved = await ResolveDatabaseAsync(projectId, ct);
        await using var conn = await OpenConnectionAsync(resolved, projectId, ct);

        await using var tx = await conn.BeginTransactionAsync(ct);
        await SetupSessionAsync(conn, tx, projectId, resolved, ct);

        var colTypes = await LoadColumnTypesAsync(conn, tx, tableName, cols, ct);
        var colList = string.Join(", ", cols.Select(QuoteIdent));
        var placeholders = string.Join(", ", cols.Select((c, i) => $"@p{i}::{colTypes[c]}"));
        await using (var insert = conn.CreateCommand())
        {
            insert.Transaction = tx;
            insert.CommandText = $"INSERT INTO {QuoteIdent(tableName)} ({colList}) VALUES ({placeholders})";
            for (var i = 0; i < cols.Count; i++)
            {
                var cell = values[cols[i]];
                if (cell is not null && colTypes[cols[i]] is DataColumnTypes.Text or DataColumnTypes.Jsonb or "varchar")
                {
                    cell = ProtectCell(cell);
                }
                insert.Parameters.Add(new NpgsqlParameter($"p{i}", NpgsqlTypes.NpgsqlDbType.Text)
                {
                    Value = (object?)cell ?? DBNull.Value
                });
            }
            await insert.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task<int> UpdateRowsAsync(Guid projectId, string tableName, IReadOnlyDictionary<string, string?> keys,
        IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        Ident(tableName, "table name");
        if (keys is null || keys.Count == 0)
        {
            throw new ArgumentException("At least one key column is required.");
        }
        if (values is null || values.Count == 0)
        {
            throw new ArgumentException("At least one value column is required.");
        }
        var keyCols = keys.Keys.ToList();
        var valCols = values.Keys.ToList();
        foreach (var c in keyCols.Concat(valCols))
        {
            Ident(c, "column name");
        }
        var resolved = await ResolveDatabaseAsync(projectId, ct);
        await using var conn = await OpenConnectionAsync(resolved, projectId, ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SetupSessionAsync(conn, tx, projectId, resolved, ct);

        var allCols = keyCols.Concat(valCols).Distinct(StringComparer.Ordinal).ToList();
        var colTypes = await LoadColumnTypesAsync(conn, tx, tableName, allCols, ct);
        var sets = string.Join(", ", valCols.Select((c, i) => $"{QuoteIdent(c)} = @v{i}::{colTypes[c]}"));
        var wheres = string.Join(" AND ", keyCols.Select((c, i) =>
            keys[c] is null
                ? $"{QuoteIdent(c)} IS NULL"
                : $"{QuoteIdent(c)}::text = @k{i}"));
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"UPDATE {QuoteIdent(tableName)} SET {sets} WHERE {wheres}";
        for (var i = 0; i < valCols.Count; i++)
        {
            var cell = values[valCols[i]];
            if (cell is not null && colTypes[valCols[i]] is DataColumnTypes.Text or DataColumnTypes.Jsonb or "varchar")
            {
                cell = ProtectCell(cell);
            }
            cmd.Parameters.Add(new NpgsqlParameter($"v{i}", NpgsqlTypes.NpgsqlDbType.Text)
            {
                Value = (object?)cell ?? DBNull.Value
            });
        }
        for (var i = 0; i < keyCols.Count; i++)
        {
            if (keys[keyCols[i]] is null)
            {
                continue;
            }            // Match on plaintext or ciphertext for legacy/encrypted cells.
            cmd.Parameters.Add(new NpgsqlParameter($"k{i}", NpgsqlTypes.NpgsqlDbType.Text)
            {
                Value = keys[keyCols[i]]!
            });
        }
        var n = await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return n;
    }

    public async Task<int> DeleteRowsAsync(Guid projectId, string tableName, IReadOnlyDictionary<string, string?> keys, CancellationToken ct = default)
    {
        Ident(tableName, "table name");
        if (keys is null || keys.Count == 0)
        {
            throw new ArgumentException("At least one key column is required.");
        }
        var keyCols = keys.Keys.ToList();
        foreach (var c in keyCols)
        {
            Ident(c, "column name");
        }
        var resolved = await ResolveDatabaseAsync(projectId, ct);
        await using var conn = await OpenConnectionAsync(resolved, projectId, ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SetupSessionAsync(conn, tx, projectId, resolved, ct);

        var wheres = string.Join(" AND ", keyCols.Select((c, i) =>
            keys[c] is null ? $"{QuoteIdent(c)} IS NULL" : $"{QuoteIdent(c)}::text = @k{i}"));
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"DELETE FROM {QuoteIdent(tableName)} WHERE {wheres}";
        for (var i = 0; i < keyCols.Count; i++)
        {
            if (keys[keyCols[i]] is null)
            {
                continue;
            }
            cmd.Parameters.Add(new NpgsqlParameter($"k{i}", NpgsqlTypes.NpgsqlDbType.Text)
            {
                Value = keys[keyCols[i]]!
            });
        }
        var n = await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return n;
    }

    private async Task<Dictionary<string, string>> LoadColumnTypesAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string tableName, IReadOnlyList<string> columns, CancellationToken ct)
    {
        // Default text; refine from information_schema when available.
        var map = columns.ToDictionary(c => c, _ => DataColumnTypes.Text, StringComparer.Ordinal);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT column_name, data_type, udt_name
            FROM information_schema.columns
            WHERE table_schema = current_schema() AND table_name = @t
            """;
        cmd.Parameters.AddWithValue("t", tableName);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var name = r.GetString(0);
            if (!map.ContainsKey(name))
            {
                continue;
            }
            var udt = r.GetString(2);
            map[name] = udt switch
            {
                "int4" => DataColumnTypes.Integer,
                "int8" => DataColumnTypes.Bigint,
                "bool" => DataColumnTypes.Boolean,
                "numeric" or "float4" or "float8" => DataColumnTypes.Numeric,
                "uuid" => DataColumnTypes.Uuid,
                "timestamptz" or "timestamp" => DataColumnTypes.Timestamptz,
                "date" => DataColumnTypes.Date,
                "jsonb" or "json" => DataColumnTypes.Jsonb,
                _ => DataColumnTypes.Text,
            };
        }
        return map;
    }

    // Run a single non-query statement inside the project's schema as its role (DDL helper). On an
    // external database the connecting user is the owner, so the statement runs as them directly.
    private async Task RunAsRoleAsync(Guid projectId, string statement, CancellationToken ct)
    {
        var resolved = await ResolveDatabaseAsync(projectId, ct);
        await using var conn = await OpenConnectionAsync(resolved, projectId, ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SetupSessionAsync(conn, tx, projectId, resolved, ct);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = statement;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    // Idempotent: schema + restricted login; existing project-owned tables keep their owner.
    // System tables (platform-owned, e.g. job_run_data) are clawed back to SELECT-only afterwards,
    // because the blanket grant would otherwise re-open writes on every provisioning pass.
    //
    // Three layers of defense against Postgres "tuple concurrently updated" (SQLSTATE XX000),
    // which the GRANT/REVOKE/ALTER DEFAULT PRIVILEGES/CREATE SCHEMA statements below can hit when
    // two sessions provision the same schema at once (the catalog rows they touch — pg_namespace,
    // pg_class.relacl, pg_default_acl — aren't protected by normal row-level serialization):
    //   1. an in-process "already provisioned" cache, so a hot schema only pays for this once;
    //   2. Postgres advisory locks for the shared database ACL and project schema DDL;
    //   3. a short retry backstop for the residual XX000 / 40001 / 40P01 races.
    private async Task EnsureProvisionedAsync(NpgsqlConnection conn, string schema, string connectionString, CancellationToken ct)
    {
        var cacheKey = ProvisioningKey(connectionString, schema);
        var password = ProjectPassword(new NpgsqlConnectionStringBuilder(connectionString), schema);
        if (ProvisionedSchemas.ContainsKey(cacheKey))
        {
            return;
        }
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var tx = await conn.BeginTransactionAsync(ct);

                // CONNECT grants update one shared database ACL, even for different project roles.
                await AcquireSchemaAdvisoryLockAsync(conn, tx, "project-provision:" + conn.Database, ct);
                await AcquireSchemaAdvisoryLockAsync(conn, tx, schema, ct);

                await using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = $"""
                        CREATE SCHEMA IF NOT EXISTS "{schema}";
                        DO $$ BEGIN CREATE ROLE "{schema}" NOLOGIN; EXCEPTION WHEN duplicate_object THEN NULL; END $$;
                        ALTER ROLE "{schema}" LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{password}';
                        GRANT CONNECT ON DATABASE "{conn.Database.Replace("\"", "\"\"")}" TO "{schema}";
                        GRANT USAGE, CREATE ON SCHEMA "{schema}" TO "{schema}";
                        GRANT ALL ON ALL TABLES IN SCHEMA "{schema}" TO "{schema}";
                        GRANT ALL ON ALL SEQUENCES IN SCHEMA "{schema}" TO "{schema}";
                        ALTER DEFAULT PRIVILEGES IN SCHEMA "{schema}" GRANT ALL ON TABLES TO "{schema}";
                        ALTER DEFAULT PRIVILEGES IN SCHEMA "{schema}" GRANT ALL ON SEQUENCES TO "{schema}";
                        REVOKE ALL ON SCHEMA public FROM "{schema}";
                        DO $$ DECLARE t name;
                        BEGIN
                          FOR t IN SELECT c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                                   WHERE n.nspname = '{schema}' AND c.relkind = 'r' AND pg_get_userbyid(c.relowner) <> '{schema}'
                          LOOP
                            EXECUTE format('REVOKE ALL ON TABLE %I.%I FROM %I', '{schema}', t, '{schema}');
                            EXECUTE format('GRANT SELECT ON TABLE %I.%I TO %I', '{schema}', t, '{schema}');
                          END LOOP;
                        END $$;
                        """;
                    await cmd.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);

                // Only cache on success — a failed/rolled-back attempt must re-run next time.
                ProvisionedSchemas.TryAdd(cacheKey, 0);
                return;
            }
            catch (PostgresException ex) when (attempt < ProvisioningMaxAttempts && IsTransientConcurrencyError(ex))
            {
                _log?.LogWarning(ex,
                    "Transient catalog contention provisioning schema {Schema} (attempt {Attempt}/{MaxAttempts}); retrying.",
                    schema, attempt, ProvisioningMaxAttempts);
                await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), ct);
            }
        }
    }

    // pg_advisory_xact_lock auto-releases at transaction end (commit or rollback) — no explicit
    // unlock needed. hashtextextended folds the schema name to a stable 64-bit lock key.
    private static async Task AcquireSchemaAdvisoryLockAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string schema, CancellationToken ct)
    {
        await using var lockCmd = conn.CreateCommand();
        lockCmd.Transaction = tx;
        lockCmd.CommandText = "SELECT pg_advisory_xact_lock(hashtextextended(@schema, 0))";
        lockCmd.Parameters.AddWithValue("schema", schema);
        await lockCmd.ExecuteNonQueryAsync(ct);
    }

    // XX000 = internal_error (Postgres's generic bucket for "tuple concurrently updated" on shared
    // catalog rows), 40001 = serialization_failure, 40P01 = deadlock_detected. All three are safe
    // to retry: the DDL is idempotent and nothing has committed.
    private static bool IsTransientConcurrencyError(PostgresException ex) =>
        ex.SqlState is "XX000" or "40001" or "40P01";
}
