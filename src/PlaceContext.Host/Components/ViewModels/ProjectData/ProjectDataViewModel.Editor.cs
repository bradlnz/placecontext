using Microsoft.JSInterop;

namespace PlaceContext.Host.Components.ViewModels;

public sealed partial class ProjectDataViewModel
{
    // ── Per-tab SQL editor (Monaco) ───────────────────────────────────────────────────────────
    // A single Monaco editor whose TextModels are keyed per table ("{editorId}::{tableName}" in
    // pcmonaco.js), so switching tabs is an instant model swap and each tab's edits survive
    // switching. The module supplies its own textarea if Monaco cannot load; if interop
    // fails before the module mounts, the page supplies a two-way-bound textarea.
    public const string SqlEditorId = "pcdata-sql-editor";

    public bool SqlEditorMonaco { get; private set; } = true;
    public bool SqlEditorReady
    {
        get; private set;
    }
    public string? SqlEditorActiveTable
    {
        get; private set;
    }
    private string SqlEditorPendingValue { get; set; } = "";

    private int _sqlEditorGeneration;

    public void ResetSqlEditor()
    {
        _sqlEditorGeneration++;
        SqlEditorReady = false;
        SqlEditorActiveTable = null;
        SqlEditorPendingValue = "";
        SqlEditorMonaco = true;
    }

    private async Task MountSqlEditorAsync()
    {
        if (!SqlEditorMonaco || SqlEditorReady || SqlEditorActiveTable is null)
        {
            return;
        }

        var generation = _sqlEditorGeneration;
        // Claim the mount before awaiting interop; tab switches can already update the
        // module's loading textarea while Monaco itself is still downloading.
        SqlEditorReady = true;
        try
        {
            if (!await _js.InvokeAsync<bool>(
                "pcmonaco.init", SqlEditorId, SqlEditorPendingValue, "sql", "vs-dark", SqlEditorActiveTable,
                false, "SQL query", true))
            {
                UseSqlEditorFallback(generation);
            }
        }
        catch (JSDisconnectedException)
        {
            // Reconnecting preserves the DOM. A subsequent interactive render can retry.
            if (generation == _sqlEditorGeneration)
            {
                SqlEditorReady = false;
            }
        }
        catch (JSException)
        {
            UseSqlEditorFallback(generation);
        }
        catch (InvalidOperationException)
        {
            UseSqlEditorFallback(generation);
        }
    }

    private void UseSqlEditorFallback(int generation)
    {
        if (generation == _sqlEditorGeneration && SqlEditorMonaco)
        {
            SqlEditorReady = false;
            SqlEditorMonaco = false;
            NotifyStateChanged();
        }
    }

    public async Task ShowSqlTabAsync(string tableName, string sql)
    {
        var switched = !StringComparer.Ordinal.Equals(SqlEditorActiveTable, tableName);
        SqlEditorActiveTable = tableName;
        SqlEditorPendingValue = sql;
        if (switched && SqlEditorMonaco && SqlEditorReady)
        {
            try
            {
                await _js.InvokeVoidAsync("pcmonaco.openFile", SqlEditorId, tableName, sql, "sql");
            }
            catch
            {
                SqlEditorMonaco = false;
            }
        }
    }

    public async Task SetSqlEditorValueAsync(string sql)
    {
        SqlEditorPendingValue = sql;
        if (SqlEditorMonaco && SqlEditorReady)
        {
            try
            {
                await _js.InvokeVoidAsync("pcmonaco.setValue", SqlEditorId, sql, "sql");
            }
            catch
            {
                SqlEditorMonaco = false;
            }
        }
    }

    public async Task<string?> GetSqlEditorValueAsync()
    {
        if (SqlEditorMonaco && SqlEditorReady)
        {
            try
            {
                var value = await _js.InvokeAsync<string>("pcmonaco.getValue", SqlEditorId);
                if (value is not null)
                {
                    return value;
                }
            }
            catch
            {
                SqlEditorMonaco = false;
            }
        }
        return null;
    }

    public async Task CloseSqlEditorFileAsync(string tableName)
    {
        if (SqlEditorMonaco && SqlEditorReady)
        {
            try
            {
                await _js.InvokeVoidAsync("pcmonaco.closeFile", SqlEditorId, tableName);
            }
            catch
            {
                // The model cache is best-effort; a later destroy()/re-init cleans up.
            }
        }
    }
}
