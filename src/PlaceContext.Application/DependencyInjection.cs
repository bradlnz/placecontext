using Microsoft.Extensions.DependencyInjection;
using PlaceContext.Application.Artifacts;
using PlaceContext.Application.DataSources;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.DatabaseInspection;
using PlaceContext.Application.Features;
using PlaceContext.Application.Observability;
using PlaceContext.Application.ProjectData;
using PlaceContext.Application.SavedQueries;
using PlaceContext.Domain.Services;

namespace PlaceContext.Application;

/// <summary>
/// Composition for the Application layer: the dispatcher, the pure domain services it needs, the
/// facade, and every command/query handler registered against its closed interface so the
/// reflection dispatcher can resolve it. Mirrors CodeRag's <c>AddApplication()</c>.
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<IDispatcher, Dispatcher>();
        services.AddScoped<PlaceContextService>();
        services.AddScoped<DatabaseInspectionAccess>();
        services.AddScoped<DataSources.DataSourcePipeline>();
        services.AddScoped<SourceQueueApproval>();
        services.AddScoped<ICommandHandler<ConfigureSourceQueueCommand, DataSourceDefinition>, ConfigureSourceQueueHandler>();
        services.AddScoped<IQueryHandler<ListSourceQueuesQuery, IReadOnlyList<Jobs.ChainQueueDefinition>>, ListSourceQueuesHandler>();
        services.AddScoped<ICommandHandler<ConfigureSourceProcessingCommand, DataSourceDefinition>, ConfigureSourceProcessingHandler>();
        services.AddScoped<IQueryHandler<ReadJobSourceRecordsQuery, IReadOnlyList<SourceRecord>>, ReadJobSourceRecordsHandler>();
        services.AddScoped<ICommandHandler<WriteJobSourceRecordsCommand, SourceSyncResult>, WriteJobSourceRecordsHandler>();
        services.AddScoped<ICommandHandler<ReceiveDataFeedCommand, SourceSyncResult>, ReceiveDataFeedHandler>();
        services.AddScoped<IQueryHandler<SearchProjectSourcesQuery, IReadOnlyList<DataSourceSearchResult>>, SearchProjectSourcesHandler>();
        services.AddScoped<IQueryHandler<DiscoverDataSourceQuery, IReadOnlyList<SourceDataset>>, DiscoverDataSourceHandler>();
        services.AddScoped<ICommandHandler<CreateDataSourceCommand, DataSourceDefinition>, CreateDataSourceHandler>();
        services.AddScoped<ICommandHandler<DeleteDataSourceCommand, bool>, DeleteDataSourceHandler>();
        services.AddScoped<ICommandHandler<SyncDataSourceCommand, SourceSyncResult>, SyncDataSourceHandler>();
        services.AddScoped<IQueryHandler<ListDataSourcesQuery, IReadOnlyList<DataSourceDefinition>>, ListDataSourcesHandler>();
        services.AddScoped<IQueryHandler<SearchDataSourceQuery, DataSourceSearchResult>, SearchDataSourceHandler>();
        services.AddScoped<IQueryHandler<ReadSourceRecordsQuery, IReadOnlyList<SourceRecord>>, ReadSourceRecordsHandler>();
        services.AddScoped<ICommandHandler<CreateSourceWorkflowCommand, Guid>, CreateSourceWorkflowHandler>();
        services.AddScoped<ICommandHandler<SyncJobDataSourceCommand, SourceSyncResult>, SyncJobDataSourceHandler>();

        services.AddScoped<IQueryHandler<ListDatabaseTablesQuery, IReadOnlyList<DatabaseTable>>, ListDatabaseTablesHandler>();
        services.AddScoped<IQueryHandler<ReadDatabaseTableQuery, DatabaseTablePage>, ReadDatabaseTableHandler>();
        services.AddScoped<IQueryHandler<QueryDatabaseQuery, PlaceContext.Application.ProjectData.ProjectQueryResult>, QueryDatabaseHandler>();
        services.AddScoped<AgentWorkflows.IAgentWorkflows, AgentWorkflows.AgentWorkflowService>();
        services.AddScoped<Communications.CommunicationProviderService>();
        services.AddScoped<NetworkFlowService>();

        // Pure domain services (no I/O) used by handlers.
        services.AddSingleton<DecisionTreeAssembler>();
        services.AddSingleton<TokenCostCalculator>();
        // Knowledge graph (replaces the graphify reader).
        services.AddScoped<IDecisionTreeProvider, DecisionTreeProvider>();

        // Trigger + event application services (event fan-out, schedule scanning, run watching).
        services.AddScoped<EventDispatchService>();
        services.AddScoped<ScheduleScanService>();
        services.AddScoped<RunStatusWatchService>();
        services.AddScoped<PostJobActionService>();
        services.AddScoped<JobRunDataRecorder>();
        services.AddScoped<DataMappingIngestionService>();
        services.AddScoped<EntityTagService>();
        services.AddScoped<RecordLinkService>();
        services.AddScoped<ProjectChartService>();

        services.AddScoped<IQueryHandler<GetTenantBrandingQuery, TenantBranding>, GetTenantBrandingHandler>();
        services.AddScoped<ICommandHandler<SetTenantBrandingCommand, bool>, SetTenantBrandingHandler>();

        services.AddScoped<Jobs.ArtifactReader>();
        services.AddScoped<IQueryHandler<GetJobChainQuery, JobChainView?>, GetJobChainHandler>();
        services.AddScoped<Jobs.JobInputFileService>();
        services.AddScoped<Mcp.McpOAuthService>();
        services.AddScoped<Build.BuildChatAgent>();
        services.AddScoped<Build.IWorkflowAgentRunner, Build.WorkflowAgentRunner>();

        // Commands.
        services.AddScoped<ICommandHandler<CreateProjectCommand, ProjectSummaryView>, CreateProjectHandler>();
        services.AddScoped<ICommandHandler<RegisterProjectCommand, ProjectSummaryView>, RegisterProjectHandler>();
        services.AddScoped<ICommandHandler<RebuildGraphCommand, ProjectSummaryView>, RebuildGraphHandler>();
        services.AddScoped<ICommandHandler<RecordActivityCommand, ActivityRecordView>, RecordActivityHandler>();
        services.AddScoped<ICommandHandler<AddDecisionCommand, DecisionView>, AddDecisionHandler>();
        services.AddScoped<ICommandHandler<ScaffoldSkillCommand, SkillScaffoldView>, ScaffoldSkillHandler>();
        services.AddScoped<ICommandHandler<SetupHermesCommand, SkillScaffoldView>, SetupHermesHandler>();
        services.AddScoped<ICommandHandler<SetGlobalRequirementsCommand, RequirementsView>, SetGlobalRequirementsHandler>();
        services.AddScoped<ICommandHandler<SetProjectRequirementsCommand, RequirementsView>, SetProjectRequirementsHandler>();
        services.AddScoped<ICommandHandler<RecordUsageCommand, UsageEntryView>, RecordUsageHandler>();
        services.AddScoped<ICommandHandler<OnboardCommand, OnboardResultView>, OnboardHandler>();
        services.AddScoped<ICommandHandler<CreateJobCommand, JobView>, CreateJobHandler>();
        services.AddScoped<ICommandHandler<CodeSync.InvokeCodePathCommand, CodeSync.CodeRunReference>, CodeSync.InvokeCodePathHandler>();
        services.AddScoped<ICommandHandler<CodeSync.CodeRunCommand, CodeSync.CodeRunReference>, CodeSync.CodeRunHandler>();
        services.AddScoped<ICommandHandler<CodeSync.SdkWorkerCommand, CodeSync.SdkWorkerReply>, CodeSync.SdkWorkerHandler>();
		services.AddScoped<ICommandHandler<CodeSync.QuerySdkDataCommand, ProjectQueryResult>, CodeSync.QuerySdkDataHandler>();
        services.AddScoped<ICommandHandler<CodeSync.SyncCodeCommand, CodeSync.CodeSyncResult>, CodeSync.SyncCodeHandler>();
        services.AddScoped<ICommandHandler<UpdateJobCommand, JobView>, UpdateJobHandler>();
        services.AddScoped<ICommandHandler<RunJobCommand, JobRunDetailView>, RunJobHandler>();
        services.AddScoped<ICommandHandler<SaveJobTestCaseCommand, JobTestCaseView>, SaveJobTestCaseHandler>();
        services.AddScoped<ICommandHandler<DeleteJobTestCaseCommand, bool>, DeleteJobTestCaseHandler>();
        services.AddScoped<ICommandHandler<RunJobTestCaseCommand, JobTestCaseView>, RunJobTestCaseHandler>();
        services.AddScoped<ICommandHandler<UpdateJobTestCodeCommand, JobTestCaseView>, UpdateJobTestCodeHandler>();
        services.AddScoped<ICommandHandler<SaveSearchDashboardCommand, SearchDashboardView>, SaveSearchDashboardHandler>();
        services.AddScoped<ICommandHandler<DeleteSearchDashboardCommand, bool>, DeleteSearchDashboardHandler>();
        services.AddScoped<ICommandHandler<SaveSavedQueryCommand, SavedQueryRecord>, SaveSavedQueryHandler>();
        services.AddScoped<ICommandHandler<DeleteSavedQueryCommand, bool>, DeleteSavedQueryHandler>();
        services.AddScoped<ICommandHandler<TriggerSearchSyncCommand, SearchSyncView>, TriggerSearchSyncHandler>();
        services.AddScoped<ICommandHandler<ReplayRunCommand, JobRunDetailView>, ReplayRunHandler>();
        services.AddScoped<ICommandHandler<UploadJobCodeCommand, JobView>, UploadJobCodeHandler>();
        services.AddScoped<ICommandHandler<DeleteJobCommand, bool>, DeleteJobHandler>();
        services.AddScoped<ICommandHandler<CreateJobChainCommand, JobChainView>, CreateJobChainHandler>();
        services.AddScoped<ICommandHandler<UpdateJobChainCommand, JobChainView>, UpdateJobChainHandler>();
        services.AddScoped<ICommandHandler<DeleteJobChainCommand, bool>, DeleteJobChainHandler>();
        services.AddScoped<ICommandHandler<RunJobChainCommand, ChainRunView>, RunJobChainHandler>();
        services.AddScoped<ICommandHandler<CancelJobRunCommand, bool>, CancelJobRunHandler>();
        services.AddScoped<ICommandHandler<CancelChainRunCommand, bool>, CancelChainRunHandler>();
        services.AddScoped<ICommandHandler<ReplayJobChainCommand, ChainRunView>, ReplayJobChainHandler>();
        services.AddScoped<ICommandHandler<SaveDataMappingCommand, DataMappingView>, SaveDataMappingHandler>();
        services.AddScoped<ICommandHandler<DeleteDataMappingCommand, bool>, DeleteDataMappingHandler>();
        services.AddScoped<ICommandHandler<SaveSqlChartCommand, ProjectChartView>, SaveSqlChartHandler>();
        services.AddScoped<ICommandHandler<DeleteSqlChartCommand, bool>, DeleteSqlChartHandler>();
        services.AddScoped<ICommandHandler<SaveProjectViewCommand, bool>, SaveProjectViewHandler>();
        services.AddScoped<ICommandHandler<DropProjectViewCommand, bool>, DropProjectViewHandler>();
        services.AddScoped<ICommandHandler<SaveDataEntityCommand, DataEntityView>, SaveDataEntityHandler>();
        services.AddScoped<ICommandHandler<DeleteDataEntityCommand, bool>, DeleteDataEntityHandler>();
        services.AddScoped<ICommandHandler<CreateEntityRecordCommand, CreateEntityRecordResult>, CreateEntityRecordHandler>();
        services.AddScoped<ICommandHandler<UpdateEntityRecordCommand, int>, UpdateEntityRecordHandler>();
        services.AddScoped<ICommandHandler<DeleteEntityRecordCommand, int>, DeleteEntityRecordHandler>();
        services.AddScoped<ICommandHandler<CreateTriggerCommand, TriggerView>, CreateTriggerHandler>();
        services.AddScoped<ICommandHandler<UpdateTriggerCommand, TriggerView>, UpdateTriggerHandler>();
        services.AddScoped<ICommandHandler<SetTriggerEnabledCommand, TriggerView>, SetTriggerEnabledHandler>();
        services.AddScoped<ICommandHandler<DeleteTriggerCommand, bool>, DeleteTriggerHandler>();
        services.AddScoped<ICommandHandler<DefineEventTypeCommand, EventTypeView>, DefineEventTypeHandler>();
        services.AddScoped<ICommandHandler<EmitEventCommand, EventOccurrenceView>, EmitEventHandler>();

        // Job execution orchestrator (applies per-job retry policy).
        services.AddScoped<IJobRunner, JobRunner>();

        // MCP connections
        services.AddScoped<ICommandHandler<Features.CreateMcpConnectionCommand, Dtos.McpConnectionView>, Features.CreateMcpConnectionHandler>();
        services.AddScoped<ICommandHandler<Features.UpdateMcpConnectionCommand, Dtos.McpConnectionView>, Features.UpdateMcpConnectionHandler>();
        services.AddScoped<ICommandHandler<Features.DeleteMcpConnectionCommand, bool>, Features.DeleteMcpConnectionHandler>();
        services.AddScoped<ICommandHandler<Features.TestMcpConnectionCommand, Dtos.McpConnectionView>, Features.TestMcpConnectionHandler>();
        services.AddScoped<IQueryHandler<Features.ListMcpConnectionsQuery, IReadOnlyList<Dtos.McpConnectionView>>, Features.ListMcpConnectionsHandler>();

        // Queries.
        services.AddScoped<IQueryHandler<GetProjectsQuery, IReadOnlyList<ProjectSummaryView>>, GetProjectsHandler>();
        services.AddScoped<IQueryHandler<GetProjectByIdQuery, ProjectSummaryView?>, GetProjectByIdHandler>();
        services.AddScoped<IQueryHandler<GetProjectOverviewQuery, ProjectOverviewView>, GetProjectOverviewHandler>();
        services.AddScoped<IQueryHandler<GetTimelineQuery, ActivityTimelineView>, GetTimelineHandler>();
        services.AddScoped<IQueryHandler<GetDecisionsQuery, IReadOnlyList<DecisionView>>, GetDecisionsHandler>();
        services.AddScoped<IQueryHandler<QueryGraphQuery, GraphQueryView>, QueryGraphHandler>();
        services.AddScoped<IQueryHandler<SuggestImprovementsQuery, ImprovementsView>, SuggestImprovementsHandler>();
        services.AddScoped<IQueryHandler<GetGlobalRequirementsQuery, RequirementsView>, GetGlobalRequirementsHandler>();
        services.AddScoped<IQueryHandler<GetProjectRequirementsQuery, RequirementsView>, GetProjectRequirementsHandler>();
        services.AddScoped<IQueryHandler<GetEffectiveRequirementsQuery, EffectiveRequirementsView>, GetEffectiveRequirementsHandler>();
        services.AddScoped<IQueryHandler<GetCostDashboardQuery, CostDashboardView>, GetCostDashboardHandler>();
        services.AddScoped<IQueryHandler<GetRootCostQuery, RootCostView>, GetRootCostHandler>();
        services.AddScoped<IQueryHandler<SearchQuery, SearchResultsView>, SearchHandler>();
        services.AddScoped<IQueryHandler<GetFocusQuery, FocusView>, FocusHandler>();

        // Root-level read models (redesigned portal).
        services.AddScoped<IQueryHandler<GetRootStatsQuery, RootStatsView>, GetRootStatsHandler>();
        services.AddScoped<IQueryHandler<GetRootActivityQuery, RootActivityView>, GetRootActivityHandler>();
        services.AddScoped<IQueryHandler<GetGraphVizQuery, GraphVizView>, GetGraphVizHandler>();
        services.AddScoped<IQueryHandler<GetRecentToolCallsQuery, IReadOnlyList<ToolCallView>>, GetRecentToolCallsHandler>();
        services.AddScoped<IQueryHandler<ListJobsQuery, IReadOnlyList<JobView>>, ListJobsHandler>();
        services.AddScoped<IQueryHandler<ListJobRunsQuery, IReadOnlyList<JobRunView>>, ListJobRunsHandler>();
        services.AddScoped<IQueryHandler<ListDataMappingsQuery, IReadOnlyList<DataMappingView>>, ListDataMappingsHandler>();
        services.AddScoped<IQueryHandler<ListRecentArtifactsQuery, IReadOnlyList<ArtifactFileView>>, ListRecentArtifactsHandler>();
        services.AddScoped<IQueryHandler<ListProjectArtifactsQuery, IReadOnlyList<ArtifactFileView>>, ListProjectArtifactsHandler>();
        services.AddScoped<ICommandHandler<DeleteArtifactCommand, bool>, DeleteArtifactHandler>();
        services.AddScoped<ICommandHandler<DeleteArtifactsCommand, int>, DeleteArtifactsHandler>();
        services.AddScoped<ICommandHandler<CreateArtifactShareCommand, ArtifactShareCreated>, CreateArtifactShareHandler>();
        services.AddScoped<ICommandHandler<RevokeArtifactShareCommand, bool>, RevokeArtifactShareHandler>();
        services.AddScoped<IQueryHandler<GetArtifactShareStatusQuery, ArtifactShareStatus?>, GetArtifactShareStatusHandler>();
        services.AddScoped<IQueryHandler<ListDataEntitiesQuery, IReadOnlyList<DataEntityView>>, ListDataEntitiesHandler>();
        services.AddScoped<IQueryHandler<TaggedRunsQuery, IReadOnlyList<Guid>>, TaggedRunsHandler>();
        services.AddScoped<IQueryHandler<EntityRunsQuery, IReadOnlyList<Guid>>, EntityRunsHandler>();
        services.AddScoped<IQueryHandler<EntityTagPairsQuery, IReadOnlyList<EntityTagPair>>, EntityTagPairsHandler>();
        services.AddScoped<IQueryHandler<GetJobRunQuery, JobRunDetailView?>, GetJobRunHandler>();
        services.AddScoped<IQueryHandler<ListJobTestCasesQuery, IReadOnlyList<JobTestCaseView>>, ListJobTestCasesHandler>();
        services.AddScoped<IQueryHandler<GetJobTestCaseQuery, JobTestCaseView?>, GetJobTestCaseHandler>();
        services.AddScoped<IQueryHandler<ListSearchIndicesQuery, IReadOnlyList<SearchIndexView>>, ListSearchIndicesHandler>();
        services.AddScoped<IQueryHandler<ListSearchFieldsQuery, IReadOnlyList<SearchFieldView>>, ListSearchFieldsHandler>();
        services.AddScoped<IQueryHandler<GetSearchLastUpdatedQuery, SearchLastUpdatedView>, GetSearchLastUpdatedHandler>();
        services.AddScoped<IQueryHandler<SearchDocumentsQuery, SearchResultView>, SearchDocumentsHandler>();
        services.AddScoped<IQueryHandler<SearchSqlDocumentsQuery, ProjectQueryResult>, SearchSqlDocumentsHandler>();
        services.AddScoped<IQueryHandler<ListSearchDashboardsQuery, IReadOnlyList<SearchDashboardView>>, ListSearchDashboardsHandler>();
        services.AddScoped<IQueryHandler<ListSavedQueriesQuery, IReadOnlyList<SavedQueryRecord>>, ListSavedQueriesHandler>();
        services.AddScoped<IQueryHandler<GetProjectRunCountsQuery, IReadOnlyDictionary<string, int>>, GetProjectRunCountsHandler>();
        services.AddScoped<IQueryHandler<ListRecentRunReportsQuery, IReadOnlyList<RunReportView>>, ListRecentRunReportsHandler>();
        services.AddScoped<IQueryHandler<GetJobQuery, JobView?>, GetJobHandler>();
        services.AddScoped<IQueryHandler<ListTriggersQuery, IReadOnlyList<TriggerView>>, ListTriggersHandler>();
        services.AddScoped<IQueryHandler<GetTriggerByIdQuery, TriggerView?>, GetTriggerByIdHandler>();
        services.AddScoped<IQueryHandler<ListJobChainsQuery, IReadOnlyList<JobChainView>>, ListJobChainsHandler>();
        services.AddScoped<IQueryHandler<PollChainRunsQuery, IReadOnlyList<ChainRunPollView>>, PollChainRunsHandler>();
        services.AddScoped<IQueryHandler<ListChainRunsQuery, IReadOnlyList<ChainRunView>>, ListChainRunsHandler>();
        services.AddScoped<IQueryHandler<GetChainRunQuery, ChainRunView?>, GetChainRunHandler>();
        services.AddScoped<IQueryHandler<ListEventTypesQuery, IReadOnlyList<EventTypeView>>, ListEventTypesHandler>();
        services.AddScoped<IQueryHandler<ListEventOccurrencesQuery, IReadOnlyList<EventOccurrenceView>>, ListEventOccurrencesHandler>();
        services.AddScoped<IQueryHandler<SearchRunOutputsQuery, IReadOnlyList<RunOutputMatchView>>, SearchRunOutputsHandler>();

        // Project secrets (vault) — encrypted env injected into job runs.
        services.AddScoped<ICommandHandler<AddProjectSecretCommand, ProjectSecretView>, AddProjectSecretHandler>();
        services.AddScoped<ICommandHandler<DeleteProjectSecretCommand, bool>, DeleteProjectSecretHandler>();
        services.AddScoped<IQueryHandler<ListProjectSecretsQuery, IReadOnlyList<ProjectSecretView>>, ListProjectSecretsHandler>();
        services.AddScoped<IQueryHandler<ListRunArtifactsQuery, IReadOnlyList<RunArtifactLinkView>>, ListRunArtifactsHandler>();
        services.AddScoped<IQueryHandler<ListJobRunArtifactsQuery, IReadOnlyList<RunArtifactLinkView>>, ListJobRunArtifactsHandler>();
        // OCR daemon contract (server-side storage; the daemon deploys later).
        services.AddScoped<OcrResultStorageService>();
        services.AddScoped<IQueryHandler<ListPendingOcrQuery, IReadOnlyList<PendingOcrArtifactView>>, ListPendingOcrHandler>();
        services.AddScoped<ICommandHandler<CompleteOcrCommand, bool>, CompleteOcrHandler>();
        services.AddScoped<ICommandHandler<ExecuteProjectDataCommand, PlaceContext.Application.ProjectData.ProjectQueryResult>, ExecuteProjectDataHandler>();
        services.AddScoped<IQueryHandler<ListProjectDataTablesQuery, IReadOnlyList<PlaceContext.Application.ProjectData.ProjectTableInfo>>, ListProjectDataTablesHandler>();
        services.AddScoped<IQueryHandler<QueryProjectDataQuery, PlaceContext.Application.ProjectData.ProjectQueryResult>, QueryProjectDataHandler>();
        services.AddScoped<IQueryHandler<QueryJobDataQuery, ProjectQueryResult>, QueryJobDataHandler>();
        services.AddScoped<IQueryHandler<ListJobDataTablesQuery, IReadOnlyList<ProjectTableInfo>>, ListJobDataTablesHandler>();
        services.AddScoped<IQueryHandler<QueryProjectTablePageQuery, PlaceContext.Application.ProjectData.ProjectTablePageResult>, QueryProjectTablePageHandler>();
        services.AddScoped<ICommandHandler<CreateProjectTableCommand, bool>, CreateProjectTableHandler>();
        services.AddScoped<ICommandHandler<ImportCsvToProjectTableCommand, ImportCsvResult>, ImportCsvToProjectTableHandler>();
        services.AddScoped<ICommandHandler<MaterializeTableIndexCommand, MaterializeTableIndexResult>, MaterializeTableIndexHandler>();
        services.AddScoped<ICommandHandler<RenameProjectTableCommand, bool>, RenameProjectTableHandler>();
        services.AddScoped<ICommandHandler<DropProjectTableCommand, bool>, DropProjectTableHandler>();
        services.AddScoped<IQueryHandler<ExportProjectTableQuery, string>, ExportProjectTableHandler>();
        services.AddScoped<IQueryHandler<ListProjectTableColumnsQuery, IReadOnlyList<PlaceContext.Application.ProjectData.ProjectColumnInfo>>, ListProjectTableColumnsHandler>();
        services.AddScoped<IQueryHandler<ListProjectTableSchemasQuery, IReadOnlyList<PlaceContext.Application.ProjectData.ProjectTableSchema>>, ListProjectTableSchemasHandler>();
        services.AddScoped<ICommandHandler<AddProjectTableColumnCommand, bool>, AddProjectTableColumnHandler>();
        services.AddScoped<ICommandHandler<DropProjectTableColumnCommand, bool>, DropProjectTableColumnHandler>();
        services.AddScoped<ICommandHandler<GenerateProjectChartCommand, string>, GenerateProjectChartHandler>();
        services.AddScoped<IQueryHandler<ListProjectChartsQuery, IReadOnlyList<ProjectChartView>>, ListProjectChartsHandler>();
        // Backup/restore (tenant settings + job definitions → a portable manifest).
        services.AddScoped<IQueryHandler<ExportManifestQuery, BackupManifest>, ExportManifestHandler>();
        services.AddScoped<ICommandHandler<ImportManifestCommand, ImportResultView>, ImportManifestHandler>();

        // Granular RBAC: a member's permission matrix (role defaults + tenant-scoped overrides).
        services.AddScoped<IQueryHandler<GetUserPermissionsQuery, UserPermissionsView>, GetUserPermissionsHandler>();
        services.AddScoped<ICommandHandler<SetUserPermissionOverrideCommand, UserPermissionsView>, SetUserPermissionOverrideHandler>();

        // Editable roles: list/create/update/delete role definitions (the Access "Roles & permissions" UI).
        services.AddScoped<IQueryHandler<ListRolesQuery, IReadOnlyList<RoleView>>, ListRolesHandler>();
        services.AddScoped<ICommandHandler<CreateRoleCommand, RoleView>, CreateRoleHandler>();
        services.AddScoped<ICommandHandler<UpdateRolePermissionsCommand, RoleView>, UpdateRolePermissionsHandler>();
        services.AddScoped<ICommandHandler<DeleteRoleCommand, bool>, DeleteRoleHandler>();

        // Cluster page: node inventory + promote-to-master + join material (Tailscale fleet).
        services.AddScoped<IQueryHandler<PlaceContext.Application.Cluster.GetClusterInfoQuery, PlaceContext.Application.Cluster.ClusterInfo>,
            PlaceContext.Application.Cluster.GetClusterInfoHandler>();
        services.AddScoped<ICommandHandler<PlaceContext.Application.Cluster.PromoteNodeToMasterCommand, PlaceContext.Application.Cluster.PromoteMasterResult>,
            PlaceContext.Application.Cluster.PromoteNodeToMasterHandler>();
        services.AddScoped<IQueryHandler<PlaceContext.Application.Cluster.GetClusterJoinMaterialQuery, PlaceContext.Application.Cluster.ClusterJoinMaterial?>,
            PlaceContext.Application.Cluster.GetClusterJoinMaterialHandler>();
        services.AddScoped<ICommandHandler<PlaceContext.Application.Cluster.LaunchClusterAgentCommand, PlaceContext.Application.Cluster.LaunchAgentResult>,
            PlaceContext.Application.Cluster.LaunchClusterAgentHandler>();
        services.AddScoped<ICommandHandler<PlaceContext.Application.Cluster.CreateAgentJoinTokenCommand, string>,
            PlaceContext.Application.Cluster.CreateAgentJoinTokenHandler>();
        services.AddScoped<IQueryHandler<GetJobTelemetrySnapshotQuery, PlaceContext.Application.Observability.JobTelemetrySnapshot>, GetJobTelemetrySnapshotHandler>();
        services.AddScoped<IQueryHandler<ListRecentJobRunTelemetryQuery, IReadOnlyList<PlaceContext.Application.Observability.JobRunTelemetry>>, ListRecentJobRunTelemetryHandler>();
        services.AddScoped<IQueryHandler<ListJobRunTelemetryQuery, IReadOnlyList<PlaceContext.Application.Observability.JobRunTelemetry>>, ListJobRunTelemetryHandler>();
        services.AddScoped<IQueryHandler<ListRecentChainRunTelemetryQuery, IReadOnlyList<PlaceContext.Application.Observability.ChainRunTelemetry>>, ListRecentChainRunTelemetryHandler>();
        services.AddScoped<IQueryHandler<ListRecentChainRunsQuery, IReadOnlyList<ChainRunReportView>>, ListRecentChainRunsHandler>();
		services.AddScoped<IQueryHandler<ListDashboardJobActivityQuery, IReadOnlyList<DashboardJobActivityView>>, ListDashboardJobActivityHandler>();
		services.AddScoped<IQueryHandler<ListWorkflowActivityQuery, IReadOnlyList<WorkflowActivityView>>, ListWorkflowActivityHandler>();

        return services;
    }
}
