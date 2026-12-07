using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.ProjectData;
using PlaceContext.Application.Shared;
using PlaceContext.Domain.Entities;
using PlaceContext.Domain.Repositories;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Features;

public sealed class SaveDataMappingHandler : ICommandHandler<SaveDataMappingCommand, DataMappingView>
{
    private readonly IDataMappingRepository _mappings;
    private readonly IJobRepository _jobs;
    private readonly IJobChainRepository _chains;
    private readonly IUnitOfWork _uow;
    private readonly IClock _clock;
    private readonly IProjectDataStore? _store;

    public SaveDataMappingHandler(IDataMappingRepository mappings, IJobRepository jobs,
        IJobChainRepository chains, IUnitOfWork uow, IClock clock, IProjectDataStore? store = null)
    {
        _mappings = mappings;
        _jobs = jobs;
        _chains = chains;
        _uow = uow;
        _clock = clock;
        _store = store;
    }

    public async Task<DataMappingView> HandleAsync(SaveDataMappingCommand command, CancellationToken ct = default)
    {
        // The source is a job's runs or a chain's final output — either way it must exist in
        // this project.
        string sourceName;
        async Task<string> ResolveSourceNameAsync()
        {
            string resolvedSourceName;
            if (command.SourceKind == "chain")
            {
                var chain = await _chains.GetByIdAsync(command.JobId, ct)
                    ?? throw new InvalidOperationException($"Chain {command.JobId} not found.");
                if (chain.ProjectId != command.ProjectId)
                {
                    throw new InvalidOperationException("The mapping's chain must belong to the same project.");
                }
                resolvedSourceName = chain.Name;
                return resolvedSourceName;
            }
            {
                var job = await _jobs.GetByIdAsync(command.JobId, ct)
                    ?? throw new InvalidOperationException($"Job {command.JobId} not found.");
                if (job.ProjectId != command.ProjectId)
                {
                    throw new InvalidOperationException("The mapping's job must belong to the same project.");
                }
                resolvedSourceName = job.Name;
                return resolvedSourceName;
            }
        }
        sourceName = await ResolveSourceNameAsync();
        var fields = command.Fields
            .Select(f => new DataFieldMapping(f.SourcePath?.Trim() ?? "", f.Column.Trim(), f.Type.Trim(), f.FixedLabels).ThrowIfInvalid())
            .ToList();

        // Guard the silent-drop failure at its source: if the target table already exists, a field
        // pointed at a column it doesn't have would fail every insert at ingest time (the run still
        // reports "Succeeded" while the whole batch vanishes). Reject it here, up front, where the
        // user can act — a not-yet-created table is unconstrained (it's built from these fields).
        if (_store is not null)
        {
            var existing = await _store.ListColumnsAsync(command.ProjectId, command.TargetTable.Trim(), ct);
            if (existing.Count > 0)
            {
                var have = existing.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var missing = fields.Where(field => !field.IsLabels).Select(f => f.Column).Where(c => !have.Contains(c)).Distinct().ToList();
				foreach (var label in fields.Where(field => field.IsLabels))
				{
					var column = existing.FirstOrDefault(c => string.Equals(c.Name, label.Column, StringComparison.OrdinalIgnoreCase));
					if (column is not null && column.Type != "jsonb")
						throw new InvalidOperationException($"Use a JSONB column for labels. '{label.Column}' is '{column.Type}'.");
				}
                if (missing.Count > 0)
                {
                    throw new InvalidOperationException(
                                        $"Table '{command.TargetTable.Trim()}' has no column(s) {string.Join(", ", missing.Select(m => $"'{m}'"))}. " +
                                        $"Its columns are: {string.Join(", ", existing.Select(c => c.Name))}. " +
                                        "Point the field(s) at an existing column, or add the column on the Data tab first.");
                }
            }
        }

        DataMapping mapping;
        async Task<DataMapping> SaveMappingAsync()
        {
            DataMapping resolvedMapping;
            if (command.MappingId is { } id)
            {
                resolvedMapping = await _mappings.GetByIdAsync(id, ct)
                    ?? throw new InvalidOperationException($"Data mapping {id} not found.");
				if (resolvedMapping.ProjectId != command.ProjectId)
					throw new InvalidOperationException("The mapping must belong to the same project.");
                resolvedMapping.Update(command.TargetTable, command.RowsPath, fields, command.Enabled, _clock.UtcNow);
                await _mappings.UpdateAsync(resolvedMapping, ct);
                return resolvedMapping;
            }
            resolvedMapping = DataMapping.Create(command.ProjectId, command.JobId, command.TargetTable,
                command.RowsPath, fields, _clock.UtcNow, command.Enabled, command.SourceKind);
            await _mappings.AddAsync(resolvedMapping, ct);
            return resolvedMapping;
        }
        mapping = await SaveMappingAsync();
        await _uow.SaveChangesAsync(ct);
        return DataMappingViewMapper.ToView(mapping, sourceName);
    }
}
