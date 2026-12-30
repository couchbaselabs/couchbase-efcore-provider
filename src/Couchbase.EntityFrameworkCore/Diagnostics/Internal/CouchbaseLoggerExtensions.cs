using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Couchbase.EntityFrameworkCore.Internal;
using Microsoft.Extensions.Logging;

namespace Couchbase.EntityFrameworkCore.Diagnostics.Internal;

/// <summary>Logging for Couchbase-specific events.</summary>
public static class CouchbaseLoggerExtensions
{
    internal const string SyncNotSupportedMessage =
        "The Couchbase EF Core provider performs I/O asynchronously only, and synchronous calls (SaveChanges, "
        + "synchronous queries such as ToList or First, BeginTransaction, Commit, EnsureCreated) are disabled by default. "
        + "Use and await the async methods, or opt in to blocking synchronous calls with "
        + "ConfigureWarnings(w => w.Ignore(CouchbaseEventId.SyncNotSupported)).";

    /// <summary>
    /// Logs <see cref="CouchbaseEventId.SyncNotSupported"/>. Configured to throw by default (see
    /// <c>UseCouchbase</c>); when the application ignores or logs it, the caller then runs the
    /// asynchronous operation and blocks on it.
    /// </summary>
    public static void SyncNotSupported<TLoggerCategory>(this IDiagnosticsLogger<TLoggerCategory> diagnostics)
        where TLoggerCategory : LoggerCategory<TLoggerCategory>, new()
    {
        var definition = LogSyncNotSupported(diagnostics);

        if (diagnostics.ShouldLog(definition))
        {
            definition.Log(diagnostics);
        }

        if (diagnostics.NeedsEventData(definition, out var diagnosticSourceEnabled, out var simpleLogEnabled))
        {
            var eventData = new EventData(definition, static (d, _) => ((EventDefinition)d).GenerateMessage());
            diagnostics.DispatchEventData(definition, eventData, diagnosticSourceEnabled, simpleLogEnabled);
        }
    }

    private static EventDefinition LogSyncNotSupported(IDiagnosticsLogger logger)
    {
        var definitions = (CouchbaseLoggingDefinitions)logger.Definitions;
        var definition = definitions.LogSyncNotSupported;
        if (definition == null)
        {
            definition = NonCapturingLazyInitializer.EnsureInitialized(
                ref definitions.LogSyncNotSupported,
                logger,
                static logger => new EventDefinition(
                    logger.Options,
                    CouchbaseEventId.SyncNotSupported,
                    LogLevel.Warning,
                    "CouchbaseEventId.SyncNotSupported",
                    level => LoggerMessage.Define(level, CouchbaseEventId.SyncNotSupported, SyncNotSupportedMessage)));
        }

        return (EventDefinition)definition;
    }

    /// <summary>
    /// A property has a <c>[JsonConverter]</c> attribute, which the provider does not apply.
    /// </summary>
    public static void JsonConverterAttributeIgnoredWarning(
        this IDiagnosticsLogger<DbLoggerCategory.Model.Validation> diagnostics,
        string property,
        string attribute)
    {
        var definition = LogJsonConverterAttributeIgnored(diagnostics);

        if (diagnostics.ShouldLog(definition))
        {
            definition.Log(diagnostics, property, attribute);
        }

        if (diagnostics.NeedsEventData(definition, out var diagnosticSourceEnabled, out var simpleLogEnabled))
        {
            var eventData = new EventData(
                definition, (d, _) => ((EventDefinition<string, string>)d).GenerateMessage(property, attribute));
            diagnostics.DispatchEventData(definition, eventData, diagnosticSourceEnabled, simpleLogEnabled);
        }
    }

    private static EventDefinition<string, string> LogJsonConverterAttributeIgnored(IDiagnosticsLogger logger)
    {
        var definitions = (CouchbaseLoggingDefinitions)logger.Definitions;
        var definition = definitions.LogJsonConverterAttributeIgnored;
        if (definition == null)
        {
            definition = NonCapturingLazyInitializer.EnsureInitialized(
                ref definitions.LogJsonConverterAttributeIgnored,
                logger,
                static logger => new EventDefinition<string, string>(
                    logger.Options,
                    CouchbaseEventId.JsonConverterAttributeIgnoredWarning,
                    LogLevel.Warning,
                    "CouchbaseEventId.JsonConverterAttributeIgnoredWarning",
                    level => LoggerMessage.Define<string, string>(
                        level,
                        CouchbaseEventId.JsonConverterAttributeIgnoredWarning,
                        "The property '{property}' has a {attribute} attribute, which the Couchbase provider does not apply: "
                        + "it writes and reads documents from the model, not with a JSON serializer. "
                        + "Configure a value converter (HasConversion) instead.")));
        }

        return (EventDefinition<string, string>)definition;
    }
}
