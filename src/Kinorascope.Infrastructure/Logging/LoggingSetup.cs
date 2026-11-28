using Microsoft.Extensions.Logging;
using NLog;
using NLog.Config;
using NLog.Extensions.Logging;
using NLog.Targets;

namespace Kinorascope.Infrastructure.Logging;

/// <summary>
/// NLog configuration: daily log file, separate warnings/errors file, debugger output; all levels;
/// minimum level switchable at runtime. No database target.
/// </summary>
public static class LoggingSetup
{
    private static readonly LoggingRule[] SwitchableRules = new LoggingRule[2];

    /// <summary>Configures NLog and plugs it into Microsoft.Extensions.Logging.</summary>
    /// <param name="builder">The logging builder.</param>
    /// <param name="logsFolder">Absolute folder for the log files (inside the data folder).</param>
    /// <param name="minimumLevel">Minimum level name (Trace, Debug, Info, Warn, Error, Fatal).</param>
    /// <returns>The same builder.</returns>
    public static ILoggingBuilder AddKinorascopeLogging(this ILoggingBuilder builder, string logsFolder, string minimumLevel)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var configuration = new LoggingConfiguration();
        const string layout = "${longdate:universalTime=false} ${level:uppercase=true:padding=-5} ${logger:shortName=true} ${message}${onexception:${newline}${exception:format=tostring}}";

        var daily = new FileTarget("daily")
        {
            FileName = Path.Combine(logsFolder, "kinorascope-${shortdate}.log"),
            Layout = layout,
            MaxArchiveDays = 30,
            ArchiveAboveSize = 50 * 1024 * 1024,
            KeepFileOpen = true,
        };
        var errors = new FileTarget("errors")
        {
            FileName = Path.Combine(logsFolder, "errors-${shortdate}.log"),
            Layout = layout,
            MaxArchiveDays = 30,
            KeepFileOpen = true,
        };
        var debugger = new DebuggerTarget("debugger") { Layout = layout };

        var level = ParseLevel(minimumLevel);
        SwitchableRules[0] = new LoggingRule("*", level, NLog.LogLevel.Fatal, daily);
        SwitchableRules[1] = new LoggingRule("*", level, NLog.LogLevel.Fatal, debugger);
        configuration.LoggingRules.Add(SwitchableRules[0]);
        configuration.LoggingRules.Add(SwitchableRules[1]);
        configuration.AddRule(NLog.LogLevel.Warn, NLog.LogLevel.Fatal, errors);

        // EF Core is very chatty below Warn.
        configuration.LoggingRules.Insert(0, new LoggingRule("Microsoft.EntityFrameworkCore.*", NLog.LogLevel.Trace, NLog.LogLevel.Info, new NullTarget()) { Final = true });

        LogManager.Configuration = configuration;
        builder.ClearProviders();
        builder.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Trace);
        builder.AddNLog();
        return builder;
    }

    /// <summary>Changes the minimum level of the main targets without restarting.</summary>
    /// <param name="minimumLevel">Level name.</param>
    public static void ChangeMinimumLevel(string minimumLevel)
    {
        var level = ParseLevel(minimumLevel);
        foreach (var rule in SwitchableRules.Where(r => r is not null))
        {
            rule.SetLoggingLevels(level, NLog.LogLevel.Fatal);
        }

        LogManager.ReconfigExistingLoggers();
    }

    /// <summary>Flushes and closes all targets (call at shutdown).</summary>
    public static void Shutdown() => LogManager.Shutdown();

    private static NLog.LogLevel ParseLevel(string? name)
    {
        try
        {
            return NLog.LogLevel.FromString(string.IsNullOrWhiteSpace(name) ? "Info" : name);
        }
        catch (ArgumentException)
        {
            return NLog.LogLevel.Info;
        }
    }
}
