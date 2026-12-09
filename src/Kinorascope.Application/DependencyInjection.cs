using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Collection;
using Kinorascope.Application.Jobs;
using Kinorascope.Application.Reports;
using Kinorascope.Application.Transcoding;
using Kinorascope.Application.Usage;

namespace Kinorascope.Application;

/// <summary>Registers the application layer: use-case handlers (scoped) and shared services.</summary>
public static class DependencyInjection
{
    /// <summary>Adds the application services.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddKinorascopeApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Shared state
        services.AddSingleton<QuotaTracker>();

        // The AI providers: every adapter adds its IVisionQualityAssessor (Claude Code, the Anthropic API); the handler takes them in the
        // user's order through AiProviders, each one behind its guard. Claude Code's quota ping and health check are placeholders until its
        // adapter (Full edition only) replaces them.
        services.TryAddSingleton<UnavailableAiProvider>();
        services.TryAddSingleton<IAiQuotaProbe>(provider => provider.GetRequiredService<UnavailableAiProvider>());
        services.TryAddSingleton<IAiProviderHealthCheck>(provider => provider.GetRequiredService<UnavailableAiProvider>());

        // Reference database placeholder until an adapter (TMDB, Full edition only) registers the real one.
        // Every reference adapter adds its ISeriesMetadataSource / IFilmMetadataSource beside the others; the handlers take them through
        // MetadataSources (the services turned on, in the user's order).
        services.AddSingleton<MetadataSources>();
        services.AddScoped<CheckFilmRuntimesHandler>();

        // Catalog
        services.AddScoped<LibraryRootsSynchronizer>();
        services.AddScoped<AddLibraryHandler>();
        services.AddScoped<UpdateLibraryHandler>();
        services.AddScoped<RemoveLibraryHandler>();
        services.AddScoped<GetLibrarySummariesHandler>();
        services.AddScoped<ScanLibraryHandler>();
        services.AddScoped<VerifiedEncodesReader>();
        services.AddScoped<SyncLibrariesHandler>();
        services.AddScoped<RecordStorageBaselineHandler>();
        services.AddScoped<GetStorageHistoryHandler>();
        services.AddScoped<QueryCatalogHandler>();
        services.AddScoped<GetMediaItemDetailHandler>();
        services.AddScoped<InspectMediaItemHandler>();
        services.AddScoped<SetUserVerdictHandler>();

        // Analysis
        services.AddScoped<CaptureFramesHandler>();
        services.AddScoped<AssessQualityHandler>();
        services.AddScoped<AnalyzeItemsHandler>();
        services.AddScoped<RescoreHandler>();
        services.AddScoped<ExportAnalysisDatasetHandler>();

        // Jobs (Phase 5)
        services.AddScoped<PlanJobHandler>();
        services.AddScoped<CreateJobHandler>();
        services.AddScoped<GetJobOverviewHandler>();
        services.AddSingleton<JobRunner>();
        services.AddSingleton<IJobPipelineGate>(provider => provider.GetRequiredService<JobRunner>());
        services.AddSingleton<IJobStarter>(provider => provider.GetRequiredService<JobRunner>());

        // Reports (Phase 6)
        services.AddScoped<GetDashboardHandler>();
        services.AddScoped<GetSeriesRollupsHandler>();
        services.AddScoped<ExportCatalogCsvHandler>();
        services.AddScoped<ExportReplaceReportHandler>();
        services.AddScoped<ExportSeriesRollupHandler>();
        services.AddScoped<GetStorageUsageHandler>();
        services.AddScoped<PurgeSupersededFramesHandler>();
        services.AddScoped<PurgeMissingItemsHandler>();
        services.AddScoped<ListMissingItemsHandler>();

        // Duplicates
        services.AddScoped<GetDuplicatesHandler>();
        services.AddScoped<KeepDuplicateGroupHandler>();
        services.AddScoped<ExportDuplicatesHandler>();

        // Transcoding — re-encoding to H.265 (Phase 11)
        services.AddScoped<TranscodePreparation>();
        services.AddScoped<AddToTranscodeQueueHandler>();
        services.AddScoped<AddGoProFolderHandler>();
        services.AddScoped<UpdateTranscodeEntryHandler>();
        services.AddScoped<RemoveTranscodeEntriesHandler>();
        services.AddScoped<ExcludeEntriesHandler>();
        services.AddScoped<ExcludeFilesHandler>();
        services.AddScoped<ReturnToCandidatesHandler>();
        services.AddScoped<GetEncodeExclusionsHandler>();
        services.AddScoped<MoveTranscodeEntryHandler>();
        services.AddScoped<RequeueTranscodeEntryHandler>();
        services.AddScoped<KeepNotVerifiedHandler>();
        services.AddScoped<PreviewTranscodeHandler>();
        services.AddScoped<GetTranscodeQueueHandler>();
        services.AddScoped<GetTranscodeHistoryHandler>();
        services.AddScoped<GetTranscodeCandidatesHandler>();
        services.AddScoped<RunTestSegmentHandler>();
        services.AddScoped<GetCompareFramesHandler>();
        services.AddScoped<OpenFilmCompareHandler>();
        services.AddScoped<GetFilmCompareFramesHandler>();
        services.AddScoped<AnalyseAndSuggestHandler>();
        services.AddScoped<GetSuggestionTuningHandler>();
        services.AddScoped<AcceptSuggestionsHandler>();
        services.AddScoped<PlanWaitingTracksHandler>();
        services.AddScoped<ListTempFilesHandler>();
        services.AddScoped<CleanTempFilesHandler>();
        services.AddSingleton<Health.HealthCheckActivity>();
        services.AddSingleton<IToolUseMonitor, ToolUseMonitor>();
        services.AddScoped<ListDownloadedToolsHandler>();
        services.AddScoped<RemoveDownloadedToolsHandler>();
        services.AddSingleton<TranscodeQueueRunner>();
        services.AddSingleton<TranscodeSuggestRunner>();
        services.AddSingleton<TranscodeWorkCoordinator>();

        // Collection — series completeness (Phase 8)
        services.AddScoped<CheckSeriesHandler>();
        services.AddScoped<CheckFilmSeriesHandler>();
        services.AddScoped<Health.CheckFileHealthHandler>();
        services.AddScoped<Health.GetFileHealthHandler>();
        services.AddScoped<Health.GetItemHealthHandler>();
        services.AddScoped<Health.SetHealthIgnoreHandler>();
        services.AddScoped<Health.ChangeExtensionHandler>();
        services.AddScoped<Health.RemuxHandler>();
        services.AddScoped<Health.ExportFileHealthCsvHandler>();
        services.AddScoped<Bitrate.GetBitrateViewHandler>();
        services.AddScoped<Bitrate.MeasureBitrateHandler>();
        services.AddScoped<Bitrate.ReadBitrateFramesHandler>();
        services.AddScoped<Bitrate.GrabBitratePictureHandler>();
        services.AddScoped<Bitrate.GetBitrateOverviewHandler>();
        services.AddScoped<Bitrate.ListRemovableBitrateProfilesHandler>();
        services.AddScoped<Bitrate.RemoveBitrateProfilesHandler>();
        services.AddScoped<Bitrate.GetSeasonTargetsHandler>();
        services.AddScoped<Bitrate.GetBitrateCompareHandler>();
        services.AddScoped<Bitrate.ExportBitrateCsvHandler>();
        services.AddSingleton<Bitrate.BitrateMeasureRunner>();
        services.AddSingleton<Bitrate.BitrateAfterEncode>();
        services.AddScoped<Bitrate.BitrateFilmLinksReader>();
        services.AddScoped<Bitrate.BitrateGraphKeeper>();
        services.AddScoped<Bitrate.GetBitrateTargetsForItemsHandler>();
        services.AddSingleton<Bitrate.BitrateAfterSync>();
        services.AddScoped<GetFilmSeriesHandler>();
        services.AddScoped<DecideFilmMatchHandler>();
        services.AddScoped<SetFilmSeriesIgnoreHandler>();
        services.AddScoped<ExportFilmSeriesCsvHandler>();
        services.AddScoped<GetSeriesCompletenessHandler>();
        services.AddScoped<DecideShowMatchHandler>();
        services.AddScoped<SetSeriesIgnoreHandler>();
        services.AddScoped<SetEpisodeNumberingHandler>();
        services.AddScoped<SetOwnerImdbIdHandler>();
        services.AddScoped<ExportSeriesGapsCsvHandler>();
        services.AddScoped<TestMetadataConnectionHandler>();

        // Online services as plug-ins: which are on, their order per capability, which features work.
        // The desktop app and the probe register their edition; anything else (tests, tools) gets the services its adapters registered.
        services.TryAddSingleton(provider => new OnlineServices.EditionInfo(OnlineServices.AppEdition.Store, provider.GetServices<OnlineServices.ServicePlugin>()));
        services.AddSingleton<OnlineServices.OnlineServiceRegistry>();

        // TMDB data no older than six months (TMDB's terms): refreshed in the background, removed when it cannot be.
        services.AddSingleton<TmdbCheckGate>();
        services.AddSingleton<TmdbDataAgeRunner>();
        services.AddScoped<RefreshShowTmdbDataHandler>();
        services.AddScoped<RefreshFilmTmdbDataHandler>();
        services.AddScoped<RemoveExpiredTmdbDataHandler>();
        services.AddScoped<Health.SyncHealthRuntimesHandler>();

        // Usage
        services.AddScoped<UsageRecorder>();
        services.AddScoped<QuotaGuardService>();
        services.AddScoped<IAiCallGuard, ClaudeCodeQuotaGuard>();
        services.AddScoped<IAiCallGuard, ApiSpendingGuard>();
        services.AddScoped<AiProviders>();
        services.AddScoped<GetApiSpendingHandler>();
        services.AddScoped<TestAnthropicKeyHandler>();
        services.AddScoped<GetQuotaStatusHandler>();
        services.AddScoped<RefreshQuotaHandler>();
        services.AddScoped<GetUsageStatisticsHandler>();
        services.AddScoped<CheckProviderHealthHandler>();
        services.AddScoped<SetClaudeConsentHandler>();

        return services;
    }
}
